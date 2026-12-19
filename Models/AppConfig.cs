using System.Text.Json.Serialization;

namespace LiveCenterWallpaper.Models;

public sealed class PlaylistItem
{
    [JsonPropertyName("path")]
    public string Path { get; set; } = string.Empty;

    /// <summary>"video" or "image"</summary>
    [JsonPropertyName("mediaType")]
    public string MediaType { get; set; } = "video";

    public PlaylistItem Clone() => new()
    {
        Path = Path,
        MediaType = MediaType
    };
}

public sealed class AppConfig
{
    [JsonPropertyName("mediaPath")]
    public string MediaPath { get; set; } = string.Empty;

    /// <summary>"video" or "image"</summary>
    [JsonPropertyName("mediaType")]
    public string MediaType { get; set; } = "video";

    [JsonPropertyName("playlist")]
    public List<PlaylistItem> Playlist { get; set; } = [];

    [JsonPropertyName("currentPlaylistIndex")]
    public int CurrentPlaylistIndex { get; set; } = 0;

    [JsonPropertyName("autoRotateEnabled")]
    public bool AutoRotateEnabled { get; set; } = false;

    [JsonPropertyName("rotationIntervalSeconds")]
    public int RotationIntervalSeconds { get; set; } = 60;

    /// <summary>"embedded", "external", or "none"</summary>
    [JsonPropertyName("audioSource")]
    public string AudioSource { get; set; } = "embedded";

    [JsonPropertyName("externalAudioPath")]
    public string ExternalAudioPath { get; set; } = string.Empty;

    /// <summary>"hover" or "click"</summary>
    [JsonPropertyName("triggerMode")]
    public string TriggerMode { get; set; } = "hover";

    [JsonPropertyName("volume")]
    public double Volume { get; set; } = 0.7;

    [JsonPropertyName("scalePercent")]
    public int ScalePercent { get; set; } = 60;

    [JsonPropertyName("offsetX")]
    public int OffsetX { get; set; } = 0;

    [JsonPropertyName("offsetY")]
    public int OffsetY { get; set; } = 0;

    [JsonPropertyName("monitorIndex")]
    public int MonitorIndex { get; set; } = 0;

    [JsonPropertyName("monitorIndices")]
    public List<int> MonitorIndices { get; set; } = [0];

    [JsonPropertyName("autoStart")]
    public bool AutoStart { get; set; } = false;

    [JsonPropertyName("pauseOnFullscreen")]
    public bool PauseOnFullscreen { get; set; } = true;

    [JsonPropertyName("isMuted")]
    public bool IsMuted { get; set; } = false;

    [JsonPropertyName("fadeDurationMs")]
    public int FadeDurationMs { get; set; } = 200;

    public void Normalize()
    {
        MediaPath ??= string.Empty;
        ExternalAudioPath ??= string.Empty;

        MediaType = NormalizeMediaType(MediaType);

        Playlist ??= [];
        Playlist = Playlist
            .Where(item => item != null && !string.IsNullOrWhiteSpace(item.Path))
            .Select(item => new PlaylistItem
            {
                Path = item.Path,
                MediaType = NormalizeMediaType(item.MediaType)
            })
            .ToList();

        // Backwards compatibility: seed playlist from mediaPath if playlist is empty.
        if (Playlist.Count == 0 && !string.IsNullOrWhiteSpace(MediaPath))
        {
            Playlist.Add(new PlaylistItem
            {
                Path = MediaPath,
                MediaType = MediaType
            });
            CurrentPlaylistIndex = 0;
        }

        if (Playlist.Count > 0)
        {
            CurrentPlaylistIndex = Math.Clamp(CurrentPlaylistIndex, 0, Playlist.Count - 1);
            MediaPath = Playlist[CurrentPlaylistIndex].Path;
            MediaType = Playlist[CurrentPlaylistIndex].MediaType;
        }
        else
        {
            CurrentPlaylistIndex = 0;
        }

        RotationIntervalSeconds = Math.Clamp(RotationIntervalSeconds, 5, 86400);

        AudioSource = AudioSource?.ToLowerInvariant() switch
        {
            "external" => "external",
            "none" => "none",
            _ => "embedded"
        };

        TriggerMode = TriggerMode?.ToLowerInvariant() switch
        {
            "click" => "click",
            _ => "hover"
        };

        Volume = Math.Clamp(Volume, 0.0, 1.0);
        ScalePercent = Math.Clamp(ScalePercent, 10, 100);
        OffsetX = Math.Clamp(OffsetX, -4000, 4000);
        OffsetY = Math.Clamp(OffsetY, -4000, 4000);
        MonitorIndex = Math.Max(0, MonitorIndex);
        if (MonitorIndices == null || MonitorIndices.Count == 0)
        {
            MonitorIndices = [MonitorIndex];
        }
        else
        {
            MonitorIndices = MonitorIndices
                .Where(i => i >= 0)
                .Distinct()
                .OrderBy(i => i)
                .ToList();

            if (MonitorIndices.Count == 0)
            {
                MonitorIndices = [MonitorIndex];
            }
            else
            {
                MonitorIndex = MonitorIndices[0];
            }
        }
        FadeDurationMs = Math.Clamp(FadeDurationMs, 0, 2000);
    }

    private static string NormalizeMediaType(string? value) =>
        string.Equals(value, "image", StringComparison.OrdinalIgnoreCase) ? "image" : "video";

    public AppConfig Clone()
    {
        return new AppConfig
        {
            MediaPath = MediaPath,
            MediaType = MediaType,
            Playlist = Playlist.Select(p => p.Clone()).ToList(),
            CurrentPlaylistIndex = CurrentPlaylistIndex,
            AutoRotateEnabled = AutoRotateEnabled,
            RotationIntervalSeconds = RotationIntervalSeconds,
            AudioSource = AudioSource,
            ExternalAudioPath = ExternalAudioPath,
            TriggerMode = TriggerMode,
            Volume = Volume,
            ScalePercent = ScalePercent,
            OffsetX = OffsetX,
            OffsetY = OffsetY,
            MonitorIndex = MonitorIndex,
            MonitorIndices = [.. MonitorIndices],
            AutoStart = AutoStart,
            PauseOnFullscreen = PauseOnFullscreen,
            IsMuted = IsMuted,
            FadeDurationMs = FadeDurationMs
        };
    }
}
