using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using LiveCenterWallpaper.Models;
using Forms = System.Windows.Forms;

namespace LiveCenterWallpaper.Services;

public sealed class TrayIconService : IDisposable
{
    private static readonly (int Seconds, string Label)[] IntervalPresets =
    [
        (10, "10 seconds"),
        (30, "30 seconds"),
        (60, "1 minute"),
        (300, "5 minutes"),
        (900, "15 minutes"),
        (1800, "30 minutes"),
        (3600, "1 hour")
    ];

    private readonly Forms.NotifyIcon _notifyIcon;
    private readonly Forms.ContextMenuStrip _menu;
    private readonly Icon _trayIcon;
    private readonly Font _menuFont;
    private AppConfig _lastConfig = new();
    private bool _disposed;

    public event Action? ToggleMuteRequested;
    public event Action<string>? TriggerModeChanged;
    public event Action? AddMediaRequested;
    public event Action? NextMediaRequested;
    public event Action<int>? SelectPlaylistItemRequested;
    public event Action<int>? RemovePlaylistItemRequested;
    public event Action? ToggleAutoRotateRequested;
    public event Action<int>? RotationIntervalChanged;
    public event Action<int>? ToggleMonitorRequested;
    public event Action? SelectAllMonitorsRequested;
    public event Action? ChooseExternalAudioRequested;
    public event Action<string>? AudioSourceChanged;
    public event Action? TogglePauseOnFullscreenRequested;
    public event Action? ToggleAutoStartRequested;
    public event Action? OpenSettingsRequested;
    public event Action? ExitRequested;

    public TrayIconService()
    {
        _trayIcon = CreateAppIcon();
        _menuFont = new Font("Segoe UI", 9.5f, FontStyle.Regular, GraphicsUnit.Point);

        _menu = CreateDarkMenu();
        _menu.Opening += (_, _) => RebuildMenu(_lastConfig);

        _notifyIcon = new Forms.NotifyIcon
        {
            Icon = _trayIcon,
            Text = "LiveCenterWallpaper",
            ContextMenuStrip = _menu,
            Visible = true
        };

        _notifyIcon.DoubleClick += (_, _) => OpenSettingsRequested?.Invoke();
    }

    public void UpdateState(AppConfig config)
    {
        _lastConfig = config.Clone();
        RebuildMenu(_lastConfig);
    }

    private Forms.ContextMenuStrip CreateDarkMenu()
    {
        var menu = new Forms.ContextMenuStrip
        {
            Renderer = new DarkMenuRenderer(),
            ShowImageMargin = true,
            ShowCheckMargin = false,
            Font = _menuFont,
            BackColor = DarkPalette.Background,
            ForeColor = DarkPalette.Text,
            Padding = new Forms.Padding(0, 6, 0, 6),
            AutoSize = true
        };
        return menu;
    }

    private void RebuildMenu(AppConfig config)
    {
        while (_menu.Items.Count > 0)
        {
            var item = _menu.Items[0];
            _menu.Items.RemoveAt(0);
            item.Dispose();
        }

        // Section 1: Hint + Playlist + Quick media controls (matches reference screenshot top section)
        var hint = new Forms.ToolStripMenuItem("Point at a media item to switch or remove it")
        {
            Enabled = false,
            Tag = "hint"
        };
        _menu.Items.Add(hint);

        if (config.Playlist.Count == 0)
        {
            var emptyItem = new Forms.ToolStripMenuItem("No media added yet")
            {
                Enabled = false,
                Tag = "hint"
            };
            _menu.Items.Add(emptyItem);
        }
        else
        {
            for (int i = 0; i < config.Playlist.Count; i++)
            {
                int index = i;
                var entry = config.Playlist[i];
                string fileName = Path.GetFileName(entry.Path);
                if (fileName.Length > 42)
                {
                    fileName = fileName[..39] + "...";
                }
                string typeBadge = string.Equals(entry.MediaType, "image", StringComparison.OrdinalIgnoreCase)
                    ? "Image"
                    : "Video";

                var item = new Forms.ToolStripMenuItem($"{fileName}  [{typeBadge}]")
                {
                    Checked = i == config.CurrentPlaylistIndex,
                    Tag = i == config.CurrentPlaylistIndex ? "check" : "none"
                };

                var sub = CreateSubMenu();
                var playNow = new Forms.ToolStripMenuItem("Play now");
                playNow.Click += (_, _) => SelectPlaylistItemRequested?.Invoke(index);
                var remove = new Forms.ToolStripMenuItem("Remove from playlist");
                remove.Click += (_, _) => RemovePlaylistItemRequested?.Invoke(index);
                sub.Items.Add(playNow);
                sub.Items.Add(remove);
                item.DropDown = sub;
                item.Click += (_, _) => SelectPlaylistItemRequested?.Invoke(index);

                _menu.Items.Add(item);
            }
        }

        var addMedia = new Forms.ToolStripMenuItem("Add media files...");
        addMedia.Click += (_, _) => AddMediaRequested?.Invoke();
        _menu.Items.Add(addMedia);

        var nextMedia = new Forms.ToolStripMenuItem("Next media")
        {
            Enabled = config.Playlist.Count > 1
        };
        nextMedia.Click += (_, _) => NextMediaRequested?.Invoke();
        _menu.Items.Add(nextMedia);

        var autoRotate = new Forms.ToolStripMenuItem("Auto-rotate playlist")
        {
            Checked = config.AutoRotateEnabled,
            Tag = config.AutoRotateEnabled ? "check" : "none"
        };
        autoRotate.Click += (_, _) => ToggleAutoRotateRequested?.Invoke();
        _menu.Items.Add(autoRotate);

        _menu.Items.Add(new Forms.ToolStripSeparator());

        // Section 2: Trigger mode (radio bullets) + Mute + Monitors + Audio source
        bool isHover = string.Equals(config.TriggerMode, "hover", StringComparison.OrdinalIgnoreCase);
        var hoverItem = new Forms.ToolStripMenuItem("Play audio on hover")
        {
            Checked = isHover,
            Tag = isHover ? "radio" : "none"
        };
        hoverItem.Click += (_, _) => TriggerModeChanged?.Invoke("hover");
        _menu.Items.Add(hoverItem);

        var clickItem = new Forms.ToolStripMenuItem("Play audio on click")
        {
            Checked = !isHover,
            Tag = !isHover ? "radio" : "none"
        };
        clickItem.Click += (_, _) => TriggerModeChanged?.Invoke("click");
        _menu.Items.Add(clickItem);

        var muteItem = new Forms.ToolStripMenuItem("Mute all audio")
        {
            Checked = config.IsMuted,
            Tag = config.IsMuted ? "check" : "none"
        };
        muteItem.Click += (_, _) => ToggleMuteRequested?.Invoke();
        _menu.Items.Add(muteItem);

        // Monitors submenu
        var monitorsItem = new Forms.ToolStripMenuItem("Show wallpaper on");
        var monitorsSub = CreateSubMenu();
        var screens = Forms.Screen.AllScreens;
        var selectedMonitors = config.MonitorIndices.ToHashSet();

        for (int i = 0; i < screens.Length; i++)
        {
            int monIndex = i;
            var s = screens[i];
            string label = $"Monitor {i + 1}: {s.Bounds.Width}×{s.Bounds.Height}" + (s.Primary ? " (Primary)" : "");
            bool isChecked = selectedMonitors.Contains(i);
            var monItem = new Forms.ToolStripMenuItem(label)
            {
                Checked = isChecked,
                Tag = isChecked ? "check" : "none"
            };
            monItem.Click += (_, _) => ToggleMonitorRequested?.Invoke(monIndex);
            monitorsSub.Items.Add(monItem);
        }

        if (screens.Length > 1)
        {
            monitorsSub.Items.Add(new Forms.ToolStripSeparator());
            var allItem = new Forms.ToolStripMenuItem("All monitors");
            allItem.Click += (_, _) => SelectAllMonitorsRequested?.Invoke();
            monitorsSub.Items.Add(allItem);
        }
        monitorsItem.DropDown = monitorsSub;
        _menu.Items.Add(monitorsItem);

        // Audio source submenu
        var audioItem = new Forms.ToolStripMenuItem("Audio source");
        var audioSub = CreateSubMenu();

        bool isEmbedded = string.Equals(config.AudioSource, "embedded", StringComparison.OrdinalIgnoreCase);
        bool isExternal = string.Equals(config.AudioSource, "external", StringComparison.OrdinalIgnoreCase);
        bool isNone = string.Equals(config.AudioSource, "none", StringComparison.OrdinalIgnoreCase);

        var embeddedItem = new Forms.ToolStripMenuItem("Embedded video audio")
        {
            Checked = isEmbedded,
            Tag = isEmbedded ? "radio" : "none"
        };
        embeddedItem.Click += (_, _) => AudioSourceChanged?.Invoke("embedded");

        var externalItem = new Forms.ToolStripMenuItem("External audio file")
        {
            Checked = isExternal,
            Tag = isExternal ? "radio" : "none"
        };
        externalItem.Click += (_, _) => AudioSourceChanged?.Invoke("external");

        var noneItem = new Forms.ToolStripMenuItem("No audio")
        {
            Checked = isNone,
            Tag = isNone ? "radio" : "none"
        };
        noneItem.Click += (_, _) => AudioSourceChanged?.Invoke("none");

        var chooseAudioItem = new Forms.ToolStripMenuItem("Choose external audio...");
        chooseAudioItem.Click += (_, _) => ChooseExternalAudioRequested?.Invoke();

        audioSub.Items.Add(embeddedItem);
        audioSub.Items.Add(externalItem);
        audioSub.Items.Add(noneItem);
        audioSub.Items.Add(new Forms.ToolStripSeparator());
        audioSub.Items.Add(chooseAudioItem);
        audioItem.DropDown = audioSub;
        _menu.Items.Add(audioItem);

        _menu.Items.Add(new Forms.ToolStripSeparator());

        // Section 3: Switch interval + Pause on fullscreen + Start with Windows + Settings
        var intervalItem = new Forms.ToolStripMenuItem("Switch media every");
        var intervalSub = CreateSubMenu();
        foreach (var (seconds, label) in IntervalPresets)
        {
            int sec = seconds;
            bool isCurrent = config.RotationIntervalSeconds == seconds;
            var preset = new Forms.ToolStripMenuItem(label)
            {
                Checked = isCurrent,
                Tag = isCurrent ? "radio" : "none"
            };
            preset.Click += (_, _) => RotationIntervalChanged?.Invoke(sec);
            intervalSub.Items.Add(preset);
        }
        intervalItem.DropDown = intervalSub;
        _menu.Items.Add(intervalItem);

        var pauseFsItem = new Forms.ToolStripMenuItem("Pause on fullscreen")
        {
            Checked = config.PauseOnFullscreen,
            Tag = config.PauseOnFullscreen ? "check" : "none"
        };
        pauseFsItem.Click += (_, _) => TogglePauseOnFullscreenRequested?.Invoke();
        _menu.Items.Add(pauseFsItem);

        var autoStartItem = new Forms.ToolStripMenuItem("Start with Windows")
        {
            Checked = config.AutoStart,
            Tag = config.AutoStart ? "check" : "none"
        };
        autoStartItem.Click += (_, _) => ToggleAutoStartRequested?.Invoke();
        _menu.Items.Add(autoStartItem);

        var settingsItem = new Forms.ToolStripMenuItem("Settings...");
        settingsItem.Click += (_, _) => OpenSettingsRequested?.Invoke();
        _menu.Items.Add(settingsItem);

        _menu.Items.Add(new Forms.ToolStripSeparator());

        // Section 4: Exit
        var exitItem = new Forms.ToolStripMenuItem("Exit");
        exitItem.Click += (_, _) => ExitRequested?.Invoke();
        _menu.Items.Add(exitItem);
    }

    private Forms.ToolStripDropDownMenu CreateSubMenu()
    {
        return new Forms.ToolStripDropDownMenu
        {
            Renderer = new DarkMenuRenderer(),
            ShowImageMargin = true,
            ShowCheckMargin = false,
            Font = _menuFont,
            BackColor = DarkPalette.Background,
            ForeColor = DarkPalette.Text,
            Padding = new Forms.Padding(0, 6, 0, 6)
        };
    }

    private static Icon CreateAppIcon()
    {
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);

            using var bgBrush = new SolidBrush(Color.FromArgb(255, 18, 18, 22));
            g.FillEllipse(bgBrush, 1, 1, 30, 30);

            using var ringPen = new Pen(Color.FromArgb(255, 96, 165, 250), 2.5f);
            g.DrawEllipse(ringPen, 2.5f, 2.5f, 27, 27);

            PointF[] playTriangle =
            [
                new(12.5f, 9.5f),
                new(23.5f, 16f),
                new(12.5f, 22.5f)
            ];
            using var triBrush = new SolidBrush(Color.White);
            g.FillPolygon(triBrush, playTriangle);
        }

        IntPtr hIcon = bmp.GetHicon();
        return Icon.FromHandle(hIcon);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _notifyIcon.Visible = false;
        _menu.Dispose();
        _notifyIcon.Dispose();
        _menuFont.Dispose();
        _trayIcon.Dispose();
    }

    private static class DarkPalette
    {
        public static readonly Color Background = Color.FromArgb(43, 43, 43);       // #2B2B2B
        public static readonly Color Border = Color.FromArgb(63, 63, 63);           // #3F3F3F
        public static readonly Color Hover = Color.FromArgb(62, 62, 62);            // #3E3E3E
        public static readonly Color Separator = Color.FromArgb(68, 68, 68);        // #444444
        public static readonly Color Text = Color.FromArgb(240, 240, 240);          // #F0F0F0
        public static readonly Color MutedText = Color.FromArgb(142, 142, 142);     // #8E8E8E
        public static readonly Color Arrow = Color.FromArgb(204, 204, 204);         // #CCCCCC
    }

    private sealed class DarkColorTable : Forms.ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground => DarkPalette.Background;
        public override Color ImageMarginGradientBegin => DarkPalette.Background;
        public override Color ImageMarginGradientMiddle => DarkPalette.Background;
        public override Color ImageMarginGradientEnd => DarkPalette.Background;
        public override Color MenuBorder => DarkPalette.Border;
        public override Color MenuItemBorder => Color.Transparent;
        public override Color MenuItemSelected => DarkPalette.Hover;
        public override Color MenuItemSelectedGradientBegin => DarkPalette.Hover;
        public override Color MenuItemSelectedGradientEnd => DarkPalette.Hover;
        public override Color SeparatorDark => DarkPalette.Separator;
        public override Color SeparatorLight => Color.Transparent;
    }

    private sealed class DarkMenuRenderer : Forms.ToolStripProfessionalRenderer
    {
        public DarkMenuRenderer() : base(new DarkColorTable())
        {
            RoundedEdges = false;
        }

        protected override void OnRenderToolStripBackground(Forms.ToolStripRenderEventArgs e)
        {
            using var brush = new SolidBrush(DarkPalette.Background);
            e.Graphics.FillRectangle(brush, e.AffectedBounds);
        }

        protected override void OnRenderToolStripBorder(Forms.ToolStripRenderEventArgs e)
        {
            var rect = new Rectangle(0, 0, e.ToolStrip.Width - 1, e.ToolStrip.Height - 1);
            using var pen = new Pen(DarkPalette.Border, 1f);
            e.Graphics.DrawRectangle(pen, rect);
        }

        protected override void OnRenderImageMargin(Forms.ToolStripRenderEventArgs e)
        {
            // Keep uniform dark surface without a contrasting left gutter.
        }

        protected override void OnRenderMenuItemBackground(Forms.ToolStripItemRenderEventArgs e)
        {
            if (!e.Item.Selected || !e.Item.Enabled)
            {
                return;
            }

            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            var rect = new Rectangle(4, 1, e.Item.Width - 8, e.Item.Height - 2);
            using var brush = new SolidBrush(DarkPalette.Hover);
            using var path = CreateRoundedRect(rect, 4);
            e.Graphics.FillPath(brush, path);
        }

        protected override void OnRenderItemText(Forms.ToolStripItemTextRenderEventArgs e)
        {
            e.Graphics.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            bool isHint = e.Item.Tag is "hint";
            e.TextColor = isHint || !e.Item.Enabled ? DarkPalette.MutedText : DarkPalette.Text;
            var rect = new Rectangle(e.TextRectangle.X + 4, e.TextRectangle.Y, e.TextRectangle.Width, e.TextRectangle.Height);
            Forms.TextRenderer.DrawText(e.Graphics, e.Text, e.TextFont, rect, e.TextColor,
                Forms.TextFormatFlags.Left | Forms.TextFormatFlags.VerticalCenter | Forms.TextFormatFlags.SingleLine | Forms.TextFormatFlags.EndEllipsis);
        }

        protected override void OnRenderItemCheck(Forms.ToolStripItemImageRenderEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            string tag = e.Item.Tag as string ?? "check";
            int cy = e.Item.Height / 2;
            int cx = 14;

            if (tag == "radio")
            {
                using var brush = new SolidBrush(DarkPalette.Text);
                e.Graphics.FillEllipse(brush, cx - 2.5f, cy - 2.5f, 5f, 5f);
            }
            else
            {
                using var pen = new Pen(DarkPalette.Text, 1.5f)
                {
                    StartCap = LineCap.Round,
                    EndCap = LineCap.Round,
                    LineJoin = LineJoin.Round
                };
                PointF[] pts =
                [
                    new(cx - 4.5f, cy + 0.2f),
                    new(cx - 1.2f, cy + 3.5f),
                    new(cx + 4.5f, cy - 3.0f)
                ];
                e.Graphics.DrawLines(pen, pts);
            }
        }

        protected override void OnRenderArrow(Forms.ToolStripArrowRenderEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            int cx = e.ArrowRectangle.Left + e.ArrowRectangle.Width / 2;
            int cy = e.ArrowRectangle.Top + e.ArrowRectangle.Height / 2;

            using var pen = new Pen(e.Item?.Enabled == false ? DarkPalette.MutedText : DarkPalette.Arrow, 1.3f)
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Round,
                LineJoin = LineJoin.Round
            };
            PointF[] chevron =
            [
                new(cx - 2.2f, cy - 3.8f),
                new(cx + 2.0f, cy),
                new(cx - 2.2f, cy + 3.8f)
            ];
            e.Graphics.DrawLines(pen, chevron);
        }

        protected override void OnRenderSeparator(Forms.ToolStripSeparatorRenderEventArgs e)
        {
            int y = e.Item.Height / 2;
            using var pen = new Pen(DarkPalette.Separator, 1f);
            e.Graphics.DrawLine(pen, 8, y, e.Item.Width - 8, y);
        }

        private static GraphicsPath CreateRoundedRect(Rectangle bounds, int radius)
        {
            var path = new GraphicsPath();
            int d = radius * 2;
            path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
            path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
            path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
            path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }
    }
}
