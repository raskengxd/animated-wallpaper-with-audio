using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LiveCenterWallpaper.Models;
using LiveCenterWallpaper.Native;
using LiveCenterWallpaper.Services;
using Forms = System.Windows.Forms;

namespace LiveCenterWallpaper.Windows;

public partial class WallpaperWindow : Window, IDisposable
{
    private readonly DesktopWallpaperService _desktopService;
    private readonly DesktopHostForm _hostForm;
    private readonly DispatcherTimer _embeddedFadeTimer;
    private readonly DispatcherTimer _gifTimer;

    private List<GifFrame>? _gifFrames;
    private int _gifFrameIndex;

    private double _naturalWidth = 1920;
    private double _naturalHeight = 1080;
    private bool _hasMedia;
    private bool _isVideoMode;
    private bool _isVideoPausedByFullscreen;
    private bool _isEmbeddedMuted = true;

    private double _currentEmbeddedVolume;
    private double _targetEmbeddedVolume;
    private double _embeddedFadeStep;

    private AppConfig _config = new();
    private Win32.RECT _monitorBounds;
    private Win32.RECT _mediaRect;
    private TimeSpan? _pendingRestorePosition;
    private bool _disposed;

    private const int FadeTickMs = 16;

    public int MonitorIndex { get; }
    public IntPtr Hwnd { get; private set; } = IntPtr.Zero;
    public IntPtr HostHwnd => _hostForm.IsHandleCreated ? _hostForm.Handle : IntPtr.Zero;
    public Win32.RECT CurrentMonitorBounds => _monitorBounds;
    public Win32.RECT CurrentMediaRect => _mediaRect;
    public bool IsPausedByFullscreen => _isVideoPausedByFullscreen;

    public WallpaperWindow(DesktopWallpaperService desktopService, int monitorIndex)
    {
        InitializeComponent();
        _desktopService = desktopService;
        MonitorIndex = Math.Max(0, monitorIndex);
        _hostForm = new DesktopHostForm();

        _embeddedFadeTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(FadeTickMs)
        };
        _embeddedFadeTimer.Tick += OnEmbeddedFadeTick;

        _gifTimer = new DispatcherTimer();
        _gifTimer.Tick += OnGifTick;

        SourceInitialized += OnSourceInitialized;
        Loaded += OnLoaded;
        DpiChanged += OnDpiChanged;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (HostHwnd != IntPtr.Zero && _desktopService.HostParentHwnd != IntPtr.Zero)
        {
            _desktopService.PositionWindowInParent(HostHwnd, _desktopService.HostParentHwnd, _monitorBounds, frameChanged: false);
        }
        if (Hwnd != IntPtr.Zero)
        {
            Win32.SetWindowPos(
                Hwnd,
                IntPtr.Zero,
                0, 0,
                _monitorBounds.Width,
                _monitorBounds.Height,
                Win32.SWP_NOZORDER | Win32.SWP_NOACTIVATE | Win32.SWP_SHOWWINDOW);
        }
        UpdateMediaLayout();
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        var helper = new WindowInteropHelper(this);
        Hwnd = helper.Handle;

        UpdateMonitorBounds();

        // Attach the native WS_EX_LAYERED WinForms host directly into Progman/WorkerW.
        _hostForm.Show();
        IntPtr hostHandle = _hostForm.Handle;
        _desktopService.AttachWindow(hostHandle, _monitorBounds);

        // Embed this WPF window as a child filling the host window completely.
        long wpfStyle = Win32.GetWindowLongPtr(Hwnd, Win32.GWL_STYLE);
        wpfStyle &= ~(Win32.WS_POPUP | 0x00080000L);
        wpfStyle |= Win32.WS_CHILD;
        Win32.SetWindowLongPtr(Hwnd, Win32.GWL_STYLE, wpfStyle);

        Win32.SetParent(Hwnd, hostHandle);
        Win32.SetWindowPos(
            Hwnd,
            IntPtr.Zero,
            0, 0,
            _monitorBounds.Width,
            _monitorBounds.Height,
            Win32.SWP_NOZORDER | Win32.SWP_NOACTIVATE | Win32.SWP_FRAMECHANGED | Win32.SWP_SHOWWINDOW);

        UpdateMediaLayout();
    }

    private void OnDpiChanged(object sender, System.Windows.DpiChangedEventArgs e)
    {
        UpdateMediaLayout();
        KickVideoPlaybackIfNeeded();
    }

    public void ApplyConfig(AppConfig config, bool reloadMedia = false)
    {
        string previousPath = _config.MediaPath;
        string previousType = _config.MediaType;

        _config = config.Clone();
        _config.MonitorIndex = MonitorIndex;
        _config.Normalize();

        if (_monitorBounds.Width == 0)
        {
            UpdateMonitorBounds();
            if (HostHwnd != IntPtr.Zero)
            {
                _desktopService.PositionWindowInParent(HostHwnd, _desktopService.HostParentHwnd, _monitorBounds);
            }
            if (Hwnd != IntPtr.Zero)
            {
                Win32.SetWindowPos(
                    Hwnd,
                    IntPtr.Zero,
                    0, 0,
                    _monitorBounds.Width,
                    _monitorBounds.Height,
                    Win32.SWP_NOZORDER | Win32.SWP_NOACTIVATE | Win32.SWP_SHOWWINDOW);
            }
        }

        bool mediaChanged = reloadMedia ||
                            !string.Equals(previousPath, _config.MediaPath, StringComparison.OrdinalIgnoreCase) ||
                            !string.Equals(previousType, _config.MediaType, StringComparison.OrdinalIgnoreCase);

        if (mediaChanged)
        {
            LoadMedia(_config.MediaPath, _config.MediaType);
        }
        else
        {
            UpdateMediaLayout();
        }
    }

    public void KickVideoPlaybackIfNeeded()
    {
        if (!_isVideoMode || VideoPlayer.Source == null || _isVideoPausedByFullscreen)
        {
            return;
        }

        try
        {
            _pendingRestorePosition = VideoPlayer.Position;
            var source = VideoPlayer.Source;
            double vol = _currentEmbeddedVolume;
            VideoPlayer.Stop();
            VideoPlayer.Close();
            VideoPlayer.Source = source;
            VideoPlayer.Volume = vol;
            VideoPlayer.Play();
        }
        catch
        {
            // Ignore transient playback kick errors
        }
    }

    public void LoadMedia(string filePath, string mediaType)
    {
        StopAndClearMedia();

        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            _hasMedia = false;
            _mediaRect = default;
            return;
        }

        _isVideoMode = string.Equals(mediaType, "video", StringComparison.OrdinalIgnoreCase);
        _hasMedia = true;

        if (_isVideoMode)
        {
            LoadVideo(filePath);
        }
        else
        {
            LoadImage(filePath);
        }
    }

    private void LoadVideo(string filePath)
    {
        try
        {
            ImageViewer.Visibility = Visibility.Collapsed;
            VideoPlayer.Visibility = Visibility.Visible;
            VideoPlayer.Volume = 0.0;
            _currentEmbeddedVolume = 0.0;
            _targetEmbeddedVolume = 0.0;
            _isEmbeddedMuted = true;
            _isVideoPausedByFullscreen = false;

            VideoPlayer.Source = new Uri(filePath, UriKind.Absolute);
            VideoPlayer.Play();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed to load video '{filePath}': {ex.Message}");
            _hasMedia = false;
        }
    }

    private void LoadImage(string filePath)
    {
        try
        {
            VideoPlayer.Visibility = Visibility.Collapsed;
            ImageViewer.Visibility = Visibility.Visible;

            string ext = Path.GetExtension(filePath).ToLowerInvariant();
            if (ext == ".gif")
            {
                LoadAnimatedGif(filePath);
            }
            else
            {
                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.UriSource = new Uri(filePath, UriKind.Absolute);
                bitmap.EndInit();
                bitmap.Freeze();

                _naturalWidth = Math.Max(1, bitmap.PixelWidth);
                _naturalHeight = Math.Max(1, bitmap.PixelHeight);
                ImageViewer.Source = bitmap;
                UpdateMediaLayout();
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed to load image '{filePath}': {ex.Message}");
            _hasMedia = false;
        }
    }

    private void LoadAnimatedGif(string filePath)
    {
        using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var decoder = new GifBitmapDecoder(fs, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);

        if (decoder.Frames.Count == 0)
        {
            return;
        }

        _naturalWidth = Math.Max(1, decoder.Frames[0].PixelWidth);
        _naturalHeight = Math.Max(1, decoder.Frames[0].PixelHeight);

        var frames = new List<GifFrame>(decoder.Frames.Count);
        foreach (var frame in decoder.Frames)
        {
            int delayMs = 100;
            if (frame.Metadata is BitmapMetadata meta)
            {
                try
                {
                    if (meta.GetQuery("/grctlext/Delay") is ushort delayCs && delayCs > 0)
                    {
                        delayMs = Math.Max(20, delayCs * 10);
                    }
                }
                catch
                {
                    delayMs = 100;
                }
            }

            frame.Freeze();
            frames.Add(new GifFrame(frame, TimeSpan.FromMilliseconds(delayMs)));
        }

        _gifFrames = frames;
        _gifFrameIndex = 0;
        ImageViewer.Source = frames[0].Image;
        UpdateMediaLayout();

        if (frames.Count > 1)
        {
            _gifTimer.Interval = frames[0].Delay;
            _gifTimer.Start();
        }
    }

    private void OnGifTick(object? sender, EventArgs e)
    {
        if (_gifFrames == null || _gifFrames.Count <= 1 || _isVideoPausedByFullscreen)
        {
            return;
        }

        _gifFrameIndex = (_gifFrameIndex + 1) % _gifFrames.Count;
        var frame = _gifFrames[_gifFrameIndex];
        ImageViewer.Source = frame.Image;
        _gifTimer.Interval = frame.Delay;
    }

    private void VideoPlayer_MediaOpened(object sender, RoutedEventArgs e)
    {
        if (VideoPlayer.NaturalVideoWidth > 0 && VideoPlayer.NaturalVideoHeight > 0)
        {
            _naturalWidth = VideoPlayer.NaturalVideoWidth;
            _naturalHeight = VideoPlayer.NaturalVideoHeight;
        }

        if (_pendingRestorePosition.HasValue)
        {
            var pos = _pendingRestorePosition.Value;
            _pendingRestorePosition = null;
            try
            {
                if (pos > TimeSpan.Zero && (!VideoPlayer.NaturalDuration.HasTimeSpan || pos < VideoPlayer.NaturalDuration.TimeSpan))
                {
                    VideoPlayer.Position = pos;
                }
            }
            catch { }
        }

        UpdateMediaLayout();

        if (_isVideoPausedByFullscreen)
        {
            VideoPlayer.Pause();
        }
    }

    private void VideoPlayer_MediaEnded(object sender, RoutedEventArgs e)
    {
        if (!_isVideoMode) return;

        VideoPlayer.Position = TimeSpan.Zero;
        if (!_isVideoPausedByFullscreen)
        {
            VideoPlayer.Play();
        }
    }

    private void VideoPlayer_MediaFailed(object? sender, ExceptionRoutedEventArgs e)
    {
        Debug.WriteLine($"VideoPlayer MediaFailed: {e.ErrorException?.Message}");
    }

    public void UpdateMonitorBounds()
    {
        var screens = Forms.Screen.AllScreens;
        if (screens.Length == 0)
        {
            _monitorBounds = new Win32.RECT
            {
                Left = 0,
                Top = 0,
                Right = (int)SystemParameters.PrimaryScreenWidth,
                Bottom = (int)SystemParameters.PrimaryScreenHeight
            };
            return;
        }

        int index = Math.Clamp(MonitorIndex, 0, screens.Length - 1);
        var bounds = screens[index].Bounds;
        _monitorBounds = new Win32.RECT
        {
            Left = bounds.Left,
            Top = bounds.Top,
            Right = bounds.Right,
            Bottom = bounds.Bottom
        };
    }

    public void UpdateMediaLayout()
    {
        if (!_hasMedia || _monitorBounds.Width <= 0 || _monitorBounds.Height <= 0)
        {
            _mediaRect = default;
            return;
        }

        double scale = Math.Clamp(_config.ScalePercent, 10, 100) / 100.0;
        double maxW = _monitorBounds.Width * scale;
        double maxH = _monitorBounds.Height * scale;

        double aspectRatio = Math.Max(0.01, _naturalWidth / Math.Max(1.0, _naturalHeight));
        double drawW = maxW;
        double drawH = drawW / aspectRatio;

        if (drawH > maxH)
        {
            drawH = maxH;
            drawW = drawH * aspectRatio;
        }

        int physW = Math.Max(1, (int)Math.Round(drawW));
        int physH = Math.Max(1, (int)Math.Round(drawH));

        int physLocalX = (_monitorBounds.Width - physW) / 2 + _config.OffsetX;
        int physLocalY = (_monitorBounds.Height - physH) / 2 + _config.OffsetY;

        // Global physical screen coordinates — matches GetCursorPos directly under PerMonitorV2.
        _mediaRect = new Win32.RECT
        {
            Left = _monitorBounds.Left + physLocalX,
            Top = _monitorBounds.Top + physLocalY,
            Right = _monitorBounds.Left + physLocalX + physW,
            Bottom = _monitorBounds.Top + physLocalY + physH
        };

        // Convert physical pixels to WPF device-independent units for exact rendering alignment.
        DpiScale dpi = VisualTreeHelper.GetDpi(this);
        double dipX = physLocalX / Math.Max(0.1, dpi.DpiScaleX);
        double dipY = physLocalY / Math.Max(0.1, dpi.DpiScaleY);
        double dipW = physW / Math.Max(0.1, dpi.DpiScaleX);
        double dipH = physH / Math.Max(0.1, dpi.DpiScaleY);

        FrameworkElement activeElement = _isVideoMode ? VideoPlayer : ImageViewer;
        Canvas.SetLeft(activeElement, dipX);
        Canvas.SetTop(activeElement, dipY);
        activeElement.Width = dipW;
        activeElement.Height = dipH;
    }

    public void SetEmbeddedTargetVolume(double volume, int fadeDurationMs)
    {
        if (!_isVideoMode || VideoPlayer.Source == null)
        {
            return;
        }

        double clamped = Math.Clamp(volume, 0.0, 1.0);
        _targetEmbeddedVolume = clamped;
        _isEmbeddedMuted = clamped <= 0.0001;

        if (fadeDurationMs <= FadeTickMs)
        {
            _embeddedFadeTimer.Stop();
            _currentEmbeddedVolume = clamped;
            VideoPlayer.Volume = clamped;
            return;
        }

        double distance = Math.Abs(_targetEmbeddedVolume - _currentEmbeddedVolume);
        if (distance < 0.001)
        {
            _embeddedFadeTimer.Stop();
            return;
        }

        double ticks = Math.Max(1.0, fadeDurationMs / (double)FadeTickMs);
        _embeddedFadeStep = distance / ticks;

        if (!_embeddedFadeTimer.IsEnabled)
        {
            _embeddedFadeTimer.Start();
        }
    }

    public void SetPausedByFullscreen(bool paused)
    {
        if (_isVideoPausedByFullscreen == paused)
        {
            return;
        }

        _isVideoPausedByFullscreen = paused;

        if (_isVideoMode && VideoPlayer.Source != null)
        {
            if (paused)
            {
                _embeddedFadeTimer.Stop();
                VideoPlayer.Volume = 0.0;
                _currentEmbeddedVolume = 0.0;
                VideoPlayer.Pause();
            }
            else
            {
                VideoPlayer.Play();
                if (!_isEmbeddedMuted)
                {
                    SetEmbeddedTargetVolume(_targetEmbeddedVolume, _config.FadeDurationMs);
                }
            }
        }
        else if (_gifFrames != null && _gifFrames.Count > 1)
        {
            if (paused) _gifTimer.Stop();
            else _gifTimer.Start();
        }
    }

    private void OnEmbeddedFadeTick(object? sender, EventArgs e)
    {
        if (_currentEmbeddedVolume < _targetEmbeddedVolume)
        {
            _currentEmbeddedVolume = Math.Min(_targetEmbeddedVolume, _currentEmbeddedVolume + _embeddedFadeStep);
        }
        else if (_currentEmbeddedVolume > _targetEmbeddedVolume)
        {
            _currentEmbeddedVolume = Math.Max(_targetEmbeddedVolume, _currentEmbeddedVolume - _embeddedFadeStep);
        }

        VideoPlayer.Volume = Math.Clamp(_currentEmbeddedVolume, 0.0, 1.0);

        if (Math.Abs(_currentEmbeddedVolume - _targetEmbeddedVolume) < 0.001)
        {
            _currentEmbeddedVolume = _targetEmbeddedVolume;
            VideoPlayer.Volume = _currentEmbeddedVolume;
            _embeddedFadeTimer.Stop();
        }
    }

    public void StopAndClearMedia()
    {
        _embeddedFadeTimer.Stop();
        _gifTimer.Stop();

        try
        {
            VideoPlayer.Stop();
            VideoPlayer.Close();
            VideoPlayer.Source = null;
            VideoPlayer.Volume = 0.0;
        }
        catch
        {
            // Ignore cleanup errors
        }

        ImageViewer.Source = null;
        _gifFrames = null;
        _gifFrameIndex = 0;

        VideoPlayer.Visibility = Visibility.Collapsed;
        ImageViewer.Visibility = Visibility.Collapsed;
        _currentEmbeddedVolume = 0.0;
        _targetEmbeddedVolume = 0.0;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        StopAndClearMedia();
        SourceInitialized -= OnSourceInitialized;
        Loaded -= OnLoaded;
        DpiChanged -= OnDpiChanged;

        try
        {
            if (_hostForm.IsHandleCreated)
            {
                Win32.SetParent(_hostForm.Handle, IntPtr.Zero);
            }
            _hostForm.Close();
            _hostForm.Dispose();
        }
        catch { }
    }

    private sealed record GifFrame(BitmapSource Image, TimeSpan Delay);
}
