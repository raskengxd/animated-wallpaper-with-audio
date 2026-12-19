using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using LiveCenterWallpaper.Models;
using LiveCenterWallpaper.Services;
using LiveCenterWallpaper.Windows;
using Forms = System.Windows.Forms;
using MessageBox = System.Windows.MessageBox;

namespace LiveCenterWallpaper;

public partial class App : System.Windows.Application
{
    private static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".mkv", ".webm", ".mov", ".avi", ".wmv", ".m4v"
    };

    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".webp", ".gif", ".bmp"
    };

    private readonly Dictionary<int, WallpaperWindow> _wallpaperWindows = new();

    private Mutex? _singleInstanceMutex;
    private ConfigService _configService = null!;
    private DesktopWallpaperService _desktopService = null!;
    private AudioService _audioService = null!;
    private TrayIconService _trayService = null!;
    private InteractionService _interactionService = null!;
    private SettingsWindow? _settingsWindow;
    private DispatcherTimer _fullscreenTimer = null!;
    private DispatcherTimer _rotationTimer = null!;

    private AppConfig _config = new();
    private int? _activeClickMonitorIndex;
    private bool _allFullscreenPaused;
    private bool _isShuttingDown;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _singleInstanceMutex = new Mutex(true, "Local\\LiveCenterWallpaper_SingleInstance", out bool createdNew);
        if (!createdNew)
        {
            MessageBox.Show(
                "LiveCenterWallpaper is already running. Check the system tray icon.",
                "LiveCenterWallpaper",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            Shutdown();
            return;
        }

        _configService = new ConfigService();
        _config = _configService.Load();
        _config.AutoStart = AutoStartService.IsEnabled() || _config.AutoStart;

        _desktopService = new DesktopWallpaperService();
        _audioService = new AudioService();
        _trayService = new TrayIconService();

        SyncWallpaperWindows(reloadMedia: true);
        ApplyAudioSource(reloadExternal: true);

        _interactionService = new InteractionService(Dispatcher, BuildHitTargets);
        _interactionService.HoverStateChanged += OnHoverStateChanged;
        _interactionService.MediaLeftClicked += OnMediaLeftClicked;
        _interactionService.Start();

        WireTrayEvents();
        _trayService.UpdateState(_config);

        _fullscreenTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(500)
        };
        _fullscreenTimer.Tick += OnFullscreenCheckTick;
        _fullscreenTimer.Start();

        _rotationTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher);
        _rotationTimer.Tick += OnRotationTick;
        UpdateRotationTimer();

        SessionEnding += OnSessionEnding;
        Exit += OnAppExit;

        UpdateEffectiveAudioVolume();
    }

    private IReadOnlyList<MonitorHitTarget> BuildHitTargets()
    {
        var list = new List<MonitorHitTarget>(_wallpaperWindows.Count);
        foreach (var (index, win) in _wallpaperWindows)
        {
            list.Add(new MonitorHitTarget(index, win.Hwnd, win.HostHwnd, win.CurrentMediaRect));
        }
        return list;
    }

    private void SyncWallpaperWindows(bool reloadMedia)
    {
        int screenCount = Math.Max(1, Forms.Screen.AllScreens.Length);
        var desiredIndices = _config.MonitorIndices
            .Where(i => i >= 0 && i < screenCount)
            .Distinct()
            .OrderBy(i => i)
            .ToList();

        if (desiredIndices.Count == 0)
        {
            desiredIndices.Add(0);
        }

        var desiredSet = desiredIndices.ToHashSet();

        var toRemove = _wallpaperWindows.Keys.Where(k => !desiredSet.Contains(k)).ToList();
        foreach (int idx in toRemove)
        {
            if (_wallpaperWindows.TryGetValue(idx, out var win))
            {
                _wallpaperWindows.Remove(idx);
                if (_activeClickMonitorIndex == idx)
                {
                    _activeClickMonitorIndex = null;
                }
                CloseWallpaperWindow(win, refreshDesktop: false);
            }
        }

        foreach (int idx in desiredIndices)
        {
            if (!_wallpaperWindows.TryGetValue(idx, out var win))
            {
                win = new WallpaperWindow(_desktopService, idx);
                _wallpaperWindows[idx] = win;
                win.Show();
                win.ApplyConfig(_config, reloadMedia: true);
            }
            else
            {
                win.ApplyConfig(_config, reloadMedia: reloadMedia);
            }
        }
    }

    private void CloseWallpaperWindow(WallpaperWindow win, bool refreshDesktop)
    {
        try
        {
            IntPtr hostHwnd = win.HostHwnd;
            win.Dispose();
            if (refreshDesktop)
            {
                _desktopService?.DetachAndRefreshDesktop(hostHwnd);
            }
            else
            {
                _desktopService?.DetachWindowOnly(hostHwnd);
            }
            win.Close();
        }
        catch { }
    }

    private void WireTrayEvents()
    {
        _trayService.ToggleMuteRequested += () =>
        {
            _config.IsMuted = !_config.IsMuted;
            SaveAndRefreshUi();
            UpdateEffectiveAudioVolume();
        };

        _trayService.TriggerModeChanged += mode =>
        {
            _config.TriggerMode = mode;
            if (mode == "hover")
            {
                _activeClickMonitorIndex = null;
            }
            SaveAndRefreshUi();
            UpdateEffectiveAudioVolume();
        };

        _trayService.AddMediaRequested += AddMediaFiles;
        _trayService.NextMediaRequested += AdvanceToNextMedia;
        _trayService.SelectPlaylistItemRequested += SelectPlaylistItem;
        _trayService.RemovePlaylistItemRequested += RemovePlaylistItem;

        _trayService.ToggleAutoRotateRequested += () =>
        {
            _config.AutoRotateEnabled = !_config.AutoRotateEnabled;
            UpdateRotationTimer();
            SaveAndRefreshUi();
        };

        _trayService.RotationIntervalChanged += seconds =>
        {
            _config.RotationIntervalSeconds = Math.Clamp(seconds, 5, 86400);
            _config.AutoRotateEnabled = true;
            UpdateRotationTimer();
            SaveAndRefreshUi();
        };

        _trayService.ToggleMonitorRequested += monIndex =>
        {
            var list = _config.MonitorIndices.ToList();
            if (list.Contains(monIndex))
            {
                if (list.Count <= 1) return; // Keep at least one monitor active
                list.Remove(monIndex);
            }
            else
            {
                list.Add(monIndex);
            }

            _config.MonitorIndices = list;
            _config.Normalize();
            SyncWallpaperWindows(reloadMedia: false);
            SaveAndRefreshUi();
            UpdateEffectiveAudioVolume();
        };

        _trayService.SelectAllMonitorsRequested += () =>
        {
            int count = Math.Max(1, Forms.Screen.AllScreens.Length);
            _config.MonitorIndices = Enumerable.Range(0, count).ToList();
            _config.Normalize();
            SyncWallpaperWindows(reloadMedia: false);
            SaveAndRefreshUi();
            UpdateEffectiveAudioVolume();
        };

        _trayService.ChooseExternalAudioRequested += ChooseExternalAudioFile;

        _trayService.AudioSourceChanged += source =>
        {
            _config.AudioSource = source;
            if (source == "external" && string.IsNullOrWhiteSpace(_config.ExternalAudioPath))
            {
                ChooseExternalAudioFile();
                return;
            }

            ApplyAudioSource(reloadExternal: true);
            SaveAndRefreshUi();
            UpdateEffectiveAudioVolume();
        };

        _trayService.TogglePauseOnFullscreenRequested += () =>
        {
            _config.PauseOnFullscreen = !_config.PauseOnFullscreen;
            SaveAndRefreshUi();
        };

        _trayService.ToggleAutoStartRequested += () =>
        {
            _config.AutoStart = !_config.AutoStart;
            AutoStartService.SetEnabled(_config.AutoStart);
            SaveAndRefreshUi();
        };

        _trayService.OpenSettingsRequested += OpenSettingsWindow;
        _trayService.ExitRequested += () => Shutdown();
    }

    private void SaveAndRefreshUi()
    {
        _configService.Save(_config);
        _trayService.UpdateState(_config);
        _settingsWindow?.RefreshFromConfig(_config);
    }

    private void UpdateRotationTimer()
    {
        _rotationTimer.Stop();
        if (_config.AutoRotateEnabled && _config.Playlist.Count > 1 && _config.RotationIntervalSeconds >= 5)
        {
            _rotationTimer.Interval = TimeSpan.FromSeconds(_config.RotationIntervalSeconds);
            _rotationTimer.Start();
        }
    }

    private void OnRotationTick(object? sender, EventArgs e)
    {
        if (!_config.AutoRotateEnabled || _config.Playlist.Count <= 1 || _allFullscreenPaused)
        {
            return;
        }

        AdvanceToNextMedia();
    }

    private void AdvanceToNextMedia()
    {
        if (_config.Playlist.Count == 0) return;
        int nextIndex = (_config.CurrentPlaylistIndex + 1) % _config.Playlist.Count;
        SelectPlaylistItem(nextIndex);
    }

    private void SelectPlaylistItem(int index)
    {
        if (_config.Playlist.Count == 0) return;

        int clamped = Math.Clamp(index, 0, _config.Playlist.Count - 1);
        _config.CurrentPlaylistIndex = clamped;
        _config.MediaPath = _config.Playlist[clamped].Path;
        _config.MediaType = _config.Playlist[clamped].MediaType;

        if (_config.MediaType == "image" && _config.AudioSource == "embedded")
        {
            _config.AudioSource = !string.IsNullOrWhiteSpace(_config.ExternalAudioPath) ? "external" : "none";
        }

        _activeClickMonitorIndex = null;
        SyncWallpaperWindows(reloadMedia: true);
        ApplyAudioSource(reloadExternal: false);
        UpdateRotationTimer();
        SaveAndRefreshUi();
        UpdateEffectiveAudioVolume();
    }

    private void RemovePlaylistItem(int index)
    {
        if (index < 0 || index >= _config.Playlist.Count) return;

        bool removedCurrent = index == _config.CurrentPlaylistIndex;
        _config.Playlist.RemoveAt(index);

        if (_config.Playlist.Count == 0)
        {
            _config.CurrentPlaylistIndex = 0;
            _config.MediaPath = string.Empty;
            SyncWallpaperWindows(reloadMedia: true);
        }
        else if (removedCurrent)
        {
            _config.CurrentPlaylistIndex = index % _config.Playlist.Count;
            _config.MediaPath = _config.Playlist[_config.CurrentPlaylistIndex].Path;
            _config.MediaType = _config.Playlist[_config.CurrentPlaylistIndex].MediaType;
            SyncWallpaperWindows(reloadMedia: true);
        }
        else if (index < _config.CurrentPlaylistIndex)
        {
            _config.CurrentPlaylistIndex--;
        }

        UpdateRotationTimer();
        SaveAndRefreshUi();
        UpdateEffectiveAudioVolume();
    }

    private void OnHoverStateChanged(int? hoveredMonitorIndex)
    {
        if (string.Equals(_config.TriggerMode, "hover", StringComparison.OrdinalIgnoreCase))
        {
            UpdateEffectiveAudioVolume();
        }
    }

    private void OnMediaLeftClicked(int monitorIndex)
    {
        if (!string.Equals(_config.TriggerMode, "click", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _activeClickMonitorIndex = _activeClickMonitorIndex == monitorIndex ? null : monitorIndex;
        UpdateEffectiveAudioVolume();
    }

    private void OnFullscreenCheckTick(object? sender, EventArgs e)
    {
        bool anyChange = false;
        bool allPaused = _wallpaperWindows.Count > 0;

        foreach (var win in _wallpaperWindows.Values)
        {
            bool shouldPause = _config.PauseOnFullscreen &&
                               FullscreenDetector.IsFullscreenAppActive(win.CurrentMonitorBounds, win.Hwnd);

            if (shouldPause != win.IsPausedByFullscreen)
            {
                win.SetPausedByFullscreen(shouldPause);
                anyChange = true;
            }

            if (!shouldPause)
            {
                allPaused = false;
            }
        }

        if (allPaused != _allFullscreenPaused)
        {
            _allFullscreenPaused = allPaused;
            if (allPaused)
            {
                _audioService.Pause();
            }
            else if (string.Equals(_config.AudioSource, "external", StringComparison.OrdinalIgnoreCase))
            {
                _audioService.Resume();
            }
            anyChange = true;
        }

        if (anyChange)
        {
            UpdateEffectiveAudioVolume();
        }
    }

    private void ApplyAudioSource(bool reloadExternal)
    {
        if (string.Equals(_config.AudioSource, "external", StringComparison.OrdinalIgnoreCase))
        {
            foreach (var win in _wallpaperWindows.Values)
            {
                win.SetEmbeddedTargetVolume(0.0, 0);
            }

            if (reloadExternal || !string.Equals(_audioService.CurrentPath, _config.ExternalAudioPath, StringComparison.OrdinalIgnoreCase))
            {
                _audioService.Load(_config.ExternalAudioPath);
            }
        }
        else
        {
            _audioService.StopAndDisposePlayer();
        }
    }

    private void UpdateEffectiveAudioVolume()
    {
        int? activeMonitor = null;

        if (!_config.IsMuted && _config.AudioSource != "none")
        {
            activeMonitor = string.Equals(_config.TriggerMode, "click", StringComparison.OrdinalIgnoreCase)
                ? _activeClickMonitorIndex
                : _interactionService.HoveredMonitorIndex;
        }

        if (activeMonitor.HasValue &&
            _wallpaperWindows.TryGetValue(activeMonitor.Value, out var activeWin) &&
            activeWin.IsPausedByFullscreen)
        {
            activeMonitor = null;
        }

        double target = activeMonitor.HasValue ? _config.Volume : 0.0;
        int fadeMs = _config.FadeDurationMs;

        if (string.Equals(_config.AudioSource, "external", StringComparison.OrdinalIgnoreCase))
        {
            foreach (var win in _wallpaperWindows.Values)
            {
                win.SetEmbeddedTargetVolume(0.0, 0);
            }
            _audioService.SetTargetVolume(target, fadeMs);
        }
        else if (string.Equals(_config.AudioSource, "embedded", StringComparison.OrdinalIgnoreCase) &&
                 string.Equals(_config.MediaType, "video", StringComparison.OrdinalIgnoreCase))
        {
            _audioService.SetTargetVolume(0.0, 0);
            foreach (var (idx, win) in _wallpaperWindows)
            {
                double winTarget = activeMonitor == idx ? target : 0.0;
                win.SetEmbeddedTargetVolume(winTarget, fadeMs);
            }
        }
        else
        {
            _audioService.SetTargetVolume(0.0, fadeMs);
            foreach (var win in _wallpaperWindows.Values)
            {
                win.SetEmbeddedTargetVolume(0.0, fadeMs);
            }
        }
    }

    private void AddMediaFiles()
    {
        using var dialog = new Forms.OpenFileDialog
        {
            Title = "Select videos or images",
            Multiselect = true,
            Filter = "All media files|*.mp4;*.mkv;*.webm;*.mov;*.avi;*.wmv;*.m4v;*.png;*.jpg;*.jpeg;*.webp;*.gif;*.bmp|" +
                     "Videos|*.mp4;*.mkv;*.webm;*.mov;*.avi;*.wmv;*.m4v|" +
                     "Images|*.png;*.jpg;*.jpeg;*.webp;*.gif;*.bmp|" +
                     "All files|*.*"
        };

        if (dialog.ShowDialog() != Forms.DialogResult.OK || dialog.FileNames.Length == 0)
        {
            return;
        }

        int firstAddedIndex = -1;
        foreach (string path in dialog.FileNames)
        {
            string ext = Path.GetExtension(path);
            string mediaType = ImageExtensions.Contains(ext) ? "image" : "video";
            int existing = _config.Playlist.FindIndex(p => string.Equals(p.Path, path, StringComparison.OrdinalIgnoreCase));
            if (existing >= 0)
            {
                if (firstAddedIndex < 0) firstAddedIndex = existing;
                continue;
            }

            _config.Playlist.Add(new PlaylistItem { Path = path, MediaType = mediaType });
            if (firstAddedIndex < 0) firstAddedIndex = _config.Playlist.Count - 1;
        }

        if (firstAddedIndex >= 0)
        {
            SelectPlaylistItem(firstAddedIndex);
        }
        else
        {
            UpdateRotationTimer();
            SaveAndRefreshUi();
        }
    }

    private void ChooseExternalAudioFile()
    {
        using var dialog = new Forms.OpenFileDialog
        {
            Title = "Select audio file",
            Filter = "Audio files|*.mp3;*.wav;*.ogg;*.flac;*.m4a;*.aac;*.wma|" +
                     "All files|*.*"
        };

        if (dialog.ShowDialog() != Forms.DialogResult.OK)
        {
            return;
        }

        _config.ExternalAudioPath = dialog.FileName;
        _config.AudioSource = "external";

        ApplyAudioSource(reloadExternal: true);
        SaveAndRefreshUi();
        UpdateEffectiveAudioVolume();
    }

    private void OpenSettingsWindow()
    {
        if (_settingsWindow != null)
        {
            _settingsWindow.RefreshFromConfig(_config);
            _settingsWindow.Activate();
            return;
        }

        _settingsWindow = new SettingsWindow(
            _config,
            onLiveApply: ApplyConfigFromSettings,
            onAddMedia: AddMediaFiles,
            onNextMedia: AdvanceToNextMedia,
            onSelectMedia: SelectPlaylistItem,
            onRemoveMedia: RemovePlaylistItem,
            onChooseAudio: ChooseExternalAudioFile);

        _settingsWindow.Closed += (_, _) =>
        {
            _settingsWindow = null;
            _configService.Save(_config);
        };

        _settingsWindow.Show();
        _settingsWindow.Activate();
    }

    private void ApplyConfigFromSettings(AppConfig updated)
    {
        bool audioSourceChanged = !string.Equals(_config.AudioSource, updated.AudioSource, StringComparison.OrdinalIgnoreCase);
        bool autoStartChanged = _config.AutoStart != updated.AutoStart;
        bool triggerChanged = !string.Equals(_config.TriggerMode, updated.TriggerMode, StringComparison.OrdinalIgnoreCase);
        bool rotationChanged = _config.AutoRotateEnabled != updated.AutoRotateEnabled ||
                               _config.RotationIntervalSeconds != updated.RotationIntervalSeconds;

        _config = updated.Clone();
        _config.Normalize();

        if (triggerChanged && _config.TriggerMode == "hover")
        {
            _activeClickMonitorIndex = null;
        }

        if (autoStartChanged)
        {
            AutoStartService.SetEnabled(_config.AutoStart);
        }

        SyncWallpaperWindows(reloadMedia: false);

        if (audioSourceChanged)
        {
            ApplyAudioSource(reloadExternal: true);
        }

        if (rotationChanged)
        {
            UpdateRotationTimer();
        }

        SaveAndRefreshUi();
        UpdateEffectiveAudioVolume();
    }

    private void OnSessionEnding(object sender, SessionEndingCancelEventArgs e)
    {
        CleanupAll();
    }

    private void OnAppExit(object sender, ExitEventArgs e)
    {
        CleanupAll();
    }

    private void CleanupAll()
    {
        if (_isShuttingDown) return;
        _isShuttingDown = true;

        try { _rotationTimer?.Stop(); } catch { }
        try { _fullscreenTimer?.Stop(); } catch { }
        try { _interactionService?.Dispose(); } catch { }
        try { _audioService?.Dispose(); } catch { }

        try
        {
            var windows = _wallpaperWindows.Values.ToList();
            _wallpaperWindows.Clear();
            for (int i = 0; i < windows.Count; i++)
            {
                bool isLast = i == windows.Count - 1;
                CloseWallpaperWindow(windows[i], refreshDesktop: isLast);
            }
        }
        catch { }

        try { _trayService?.Dispose(); } catch { }
        try { _configService?.Save(_config); } catch { }

        try
        {
            _singleInstanceMutex?.ReleaseMutex();
            _singleInstanceMutex?.Dispose();
            _singleInstanceMutex = null;
        }
        catch { }
    }
}
