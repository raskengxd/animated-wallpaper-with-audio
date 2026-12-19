using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using LiveCenterWallpaper.Models;
using Forms = System.Windows.Forms;

namespace LiveCenterWallpaper.Windows;

public partial class SettingsWindow : Window
{
    private readonly AppConfig _workingConfig;
    private readonly Action<AppConfig> _onLiveApply;
    private readonly Action _onAddMedia;
    private readonly Action _onNextMedia;
    private readonly Action<int> _onSelectMedia;
    private readonly Action<int> _onRemoveMedia;
    private readonly Action _onChooseAudio;
    private readonly List<System.Windows.Controls.CheckBox> _monitorChecks = [];
    private bool _isInitializing = true;

    public SettingsWindow(
        AppConfig currentConfig,
        Action<AppConfig> onLiveApply,
        Action onAddMedia,
        Action onNextMedia,
        Action<int> onSelectMedia,
        Action<int> onRemoveMedia,
        Action onChooseAudio)
    {
        InitializeComponent();

        _workingConfig = currentConfig.Clone();
        _onLiveApply = onLiveApply;
        _onAddMedia = onAddMedia;
        _onNextMedia = onNextMedia;
        _onSelectMedia = onSelectMedia;
        _onRemoveMedia = onRemoveMedia;
        _onChooseAudio = onChooseAudio;

        PopulateMonitors();
        SyncControlsFromConfig(_workingConfig);
        _isInitializing = false;
    }

    public void RefreshFromConfig(AppConfig latestConfig)
    {
        _isInitializing = true;
        _workingConfig.MediaPath = latestConfig.MediaPath;
        _workingConfig.MediaType = latestConfig.MediaType;
        _workingConfig.Playlist = latestConfig.Playlist.Select(p => p.Clone()).ToList();
        _workingConfig.CurrentPlaylistIndex = latestConfig.CurrentPlaylistIndex;
        _workingConfig.AutoRotateEnabled = latestConfig.AutoRotateEnabled;
        _workingConfig.RotationIntervalSeconds = latestConfig.RotationIntervalSeconds;
        _workingConfig.AudioSource = latestConfig.AudioSource;
        _workingConfig.ExternalAudioPath = latestConfig.ExternalAudioPath;
        _workingConfig.IsMuted = latestConfig.IsMuted;
        _workingConfig.TriggerMode = latestConfig.TriggerMode;
        _workingConfig.PauseOnFullscreen = latestConfig.PauseOnFullscreen;
        _workingConfig.AutoStart = latestConfig.AutoStart;
        _workingConfig.MonitorIndices = [.. latestConfig.MonitorIndices];
        _workingConfig.MonitorIndex = latestConfig.MonitorIndex;
        SyncControlsFromConfig(_workingConfig);
        _isInitializing = false;
    }

    private void PopulateMonitors()
    {
        MonitorsPanel.Children.Clear();
        _monitorChecks.Clear();
        var screens = Forms.Screen.AllScreens;
        for (int i = 0; i < screens.Length; i++)
        {
            var s = screens[i];
            string label = $"Monitor {i + 1}: {s.Bounds.Width}×{s.Bounds.Height}" + (s.Primary ? " (Primary)" : "");
            var cb = new System.Windows.Controls.CheckBox
            {
                Content = label,
                Tag = i,
                Margin = new Thickness(0, 3, 0, 3)
            };
            cb.Checked += MonitorCheck_Changed;
            cb.Unchecked += MonitorCheck_Changed;
            _monitorChecks.Add(cb);
            MonitorsPanel.Children.Add(cb);
        }
    }

    private void PopulatePlaylist(AppConfig config)
    {
        PlaylistBox.Items.Clear();
        for (int i = 0; i < config.Playlist.Count; i++)
        {
            var item = config.Playlist[i];
            string name = Path.GetFileName(item.Path);
            string type = string.Equals(item.MediaType, "image", StringComparison.OrdinalIgnoreCase) ? "Image" : "Video";
            string prefix = i == config.CurrentPlaylistIndex ? "▶ " : "   ";
            PlaylistBox.Items.Add($"{prefix}{name}  [{type}]");
        }

        if (config.Playlist.Count > 0)
        {
            PlaylistBox.SelectedIndex = Math.Clamp(config.CurrentPlaylistIndex, 0, config.Playlist.Count - 1);
        }
    }

    private void MonitorCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_isInitializing) return;

        if (_monitorChecks.All(c => c.IsChecked != true) && sender is System.Windows.Controls.CheckBox cb)
        {
            _isInitializing = true;
            cb.IsChecked = true;
            _isInitializing = false;
            return;
        }

        PushLiveConfig();
    }

    private void SelectAllMonitors_Click(object sender, RoutedEventArgs e)
    {
        _isInitializing = true;
        foreach (var cb in _monitorChecks)
        {
            cb.IsChecked = true;
        }
        _isInitializing = false;
        PushLiveConfig();
    }

    private void SyncControlsFromConfig(AppConfig config)
    {
        PopulatePlaylist(config);
        AutoRotateCheck.IsChecked = config.AutoRotateEnabled;
        RotationIntervalBox.Text = config.RotationIntervalSeconds.ToString();

        ExternalAudioBox.Text = config.ExternalAudioPath;

        SelectComboByTag(AudioSourceBox, config.AudioSource);
        SelectComboByTag(TriggerModeBox, config.TriggerMode);

        var selected = config.MonitorIndices.Count > 0 ? config.MonitorIndices.ToHashSet() : [config.MonitorIndex];
        bool anyMatched = false;
        foreach (var cb in _monitorChecks)
        {
            int idx = (int)cb.Tag;
            bool isSelected = selected.Contains(idx);
            cb.IsChecked = isSelected;
            if (isSelected) anyMatched = true;
        }
        if (!anyMatched && _monitorChecks.Count > 0)
        {
            _monitorChecks[0].IsChecked = true;
        }

        ScaleSlider.Value = config.ScalePercent;
        VolumeSlider.Value = Math.Round(config.Volume * 100);
        OffsetXSlider.Value = config.OffsetX;
        OffsetYSlider.Value = config.OffsetY;
        FadeSlider.Value = config.FadeDurationMs;

        MuteAllCheck.IsChecked = config.IsMuted;
        PauseFullscreenCheck.IsChecked = config.PauseOnFullscreen;
        AutoStartCheck.IsChecked = config.AutoStart;

        UpdateLabels();
        UpdateExternalAudioVisibility();
    }

    private static void SelectComboByTag(System.Windows.Controls.ComboBox box, string tag)
    {
        foreach (ComboBoxItem item in box.Items)
        {
            if (string.Equals(item.Tag?.ToString(), tag, StringComparison.OrdinalIgnoreCase))
            {
                box.SelectedItem = item;
                return;
            }
        }
        if (box.Items.Count > 0) box.SelectedIndex = 0;
    }

    private void UpdateLabels()
    {
        ScaleValueText.Text = $"{(int)ScaleSlider.Value}%";
        VolumeValueText.Text = $"{(int)VolumeSlider.Value}%";
        OffsetXText.Text = $"{(int)OffsetXSlider.Value} px";
        OffsetYText.Text = $"{(int)OffsetYSlider.Value} px";
        FadeValueText.Text = $"{(int)FadeSlider.Value} ms";
    }

    private void UpdateExternalAudioVisibility()
    {
        var selected = (AudioSourceBox.SelectedItem as ComboBoxItem)?.Tag?.ToString();
        ExternalAudioRow.IsEnabled = string.Equals(selected, "external", StringComparison.OrdinalIgnoreCase);
        ExternalAudioRow.Opacity = ExternalAudioRow.IsEnabled ? 1.0 : 0.45;
    }

    private void AudioSourceBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializing) return;
        UpdateExternalAudioVisibility();
        PushLiveConfig();
    }

    private void RotationIntervalBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_isInitializing) return;
        if (int.TryParse(RotationIntervalBox.Text.Trim(), out int seconds) && seconds >= 5)
        {
            _workingConfig.RotationIntervalSeconds = Math.Clamp(seconds, 5, 86400);
            PushLiveConfig();
        }
    }

    private void LiveControl_Changed(object sender, RoutedEventArgs e)
    {
        if (_isInitializing) return;
        UpdateLabels();
        PushLiveConfig();
    }

    private void PushLiveConfig()
    {
        _workingConfig.AutoRotateEnabled = AutoRotateCheck.IsChecked == true;
        if (int.TryParse(RotationIntervalBox.Text.Trim(), out int seconds) && seconds >= 5)
        {
            _workingConfig.RotationIntervalSeconds = Math.Clamp(seconds, 5, 86400);
        }

        _workingConfig.AudioSource = (AudioSourceBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "embedded";
        _workingConfig.TriggerMode = (TriggerModeBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "hover";

        var selectedMonitors = _monitorChecks
            .Where(c => c.IsChecked == true)
            .Select(c => (int)c.Tag)
            .OrderBy(i => i)
            .ToList();
        if (selectedMonitors.Count == 0 && _monitorChecks.Count > 0)
        {
            selectedMonitors.Add(0);
        }

        _workingConfig.MonitorIndices = selectedMonitors;
        _workingConfig.MonitorIndex = selectedMonitors.Count > 0 ? selectedMonitors[0] : 0;
        _workingConfig.ScalePercent = (int)ScaleSlider.Value;
        _workingConfig.Volume = VolumeSlider.Value / 100.0;
        _workingConfig.OffsetX = (int)OffsetXSlider.Value;
        _workingConfig.OffsetY = (int)OffsetYSlider.Value;
        _workingConfig.FadeDurationMs = (int)FadeSlider.Value;
        _workingConfig.IsMuted = MuteAllCheck.IsChecked == true;
        _workingConfig.PauseOnFullscreen = PauseFullscreenCheck.IsChecked == true;
        _workingConfig.AutoStart = AutoStartCheck.IsChecked == true;
        _workingConfig.Normalize();

        _onLiveApply(_workingConfig.Clone());
    }

    private void AddMedia_Click(object sender, RoutedEventArgs e) => _onAddMedia();

    private void NextMedia_Click(object sender, RoutedEventArgs e) => _onNextMedia();

    private void RemoveMedia_Click(object sender, RoutedEventArgs e)
    {
        if (PlaylistBox.SelectedIndex >= 0)
        {
            _onRemoveMedia(PlaylistBox.SelectedIndex);
        }
    }

    private void PlaylistBox_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (PlaylistBox.SelectedIndex >= 0)
        {
            _onSelectMedia(PlaylistBox.SelectedIndex);
        }
    }

    private void ChooseAudio_Click(object sender, RoutedEventArgs e) => _onChooseAudio();

    private void ResetOffset_Click(object sender, RoutedEventArgs e)
    {
        OffsetXSlider.Value = 0;
        OffsetYSlider.Value = 0;
    }

    private void SaveClose_Click(object sender, RoutedEventArgs e)
    {
        PushLiveConfig();
        Close();
    }
}
