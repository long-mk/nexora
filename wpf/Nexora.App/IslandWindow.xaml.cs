using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Nexora.App;

public partial class IslandWindow : Window
{
    private enum Edge { Top, Bottom, Left, Right }
    private enum Align { Start, Center, End }
    private Edge _edge = Edge.Top;
    private Align _align = Align.Center;
    private bool _expanded;
    private bool _peek;
    private int _section;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };

    private static readonly string[] Sections =
        { "Clock", "System", "Music", "Clipboard", "Notifications", "Productivity", "Screen", "Hardware", "Shelf" };

    // Sizes per orientation (logical px).
    private (double w, double h) MiniSize => IsVertical ? (44, 150) : (160, 42);
    private (double w, double h) PeekSize => IsVertical ? (52, 190) : (210, 56);
    private (double w, double h) ExpSize => IsVertical ? (220, 430) : (360, 300);
    private bool IsVertical => _edge is Edge.Left or Edge.Right;

    public IslandWindow()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        _timer.Tick += (_, _) => Tick();
    }

    private HotkeyManager? _hotkeys;
    private CommandPaletteWindow? _palette;

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hotkeys = new HotkeyManager(this);
        LoadHotkeys();
    }

    public static (uint mods, uint vk) ParseHk(string s, uint dMods, uint dVk)
    {
        var parts = s.Split('|');
        if (parts.Length == 2 && uint.TryParse(parts[0], out var m) && uint.TryParse(parts[1], out var v)) return (m, v);
        return (dMods, dVk);
    }

    public void LoadHotkeys()
    {
        if (_hotkeys is null) return;
        _hotkeys.UnregisterAll();
        var pal = ParseHk(Settings.Str("hk_palette", ""), HotkeyManager.MOD_CONTROL | HotkeyManager.MOD_ALT | HotkeyManager.MOD_SHIFT, 0x4B);
        var dash = ParseHk(Settings.Str("hk_dashboard", ""), HotkeyManager.MOD_CONTROL | HotkeyManager.MOD_ALT, 0x44);
        var isl = ParseHk(Settings.Str("hk_island", ""), HotkeyManager.MOD_CONTROL | HotkeyManager.MOD_ALT, 0x49);
        _hotkeys.Register(pal.mods, pal.vk, TogglePalette);
        _hotkeys.Register(dash.mods, dash.vk, () => ShowDashboard());
        _hotkeys.Register(isl.mods, isl.vk, ToggleExpand);
    }

    private void ToggleExpand()
    {
        _expanded = !_expanded;
        _peek = false;
        SetState();
    }

    private void TogglePalette()
    {
        if (_palette is { IsLoaded: true }) { _palette.Close(); return; }
        _palette = new CommandPaletteWindow(BuildCommands());
        _palette.Closed += (_, _) => _palette = null;
        _palette.Show();
        _palette.Activate();
    }

    private List<CommandItem> BuildCommands()
    {
        var list = new List<CommandItem>
        {
            new("Mở Dashboard", "cửa sổ quản lý", () => ShowDashboard()),
            new("Chụp màn hình", "vào thư mục Screenshots", () => ScreenToolsService.CaptureToFolder()),
            new("Đổi chủ đề (tối/sáng)", "appearance", () =>
            {
                Settings.Set("theme", Settings.Str("theme", "dark") == "dark" ? "light" : "dark");
                Theme.Apply();
            }),
            new("Đóng Island", "ẩn pill", ToggleExpand),
            new("Thoát NEXORA", "quit", () => Application.Current.Shutdown()),
        };
        foreach (var (tag, label) in new[]
        {
            ("overview","Overview"),("system","System"),("hardware","Hardware"),
            ("notif","Notifications"),("prod","Productivity"),("reminders","Reminders"),
            ("clip","Clipboard"),("screen","Screen Tools"),("music","Music"),
            ("shelf","File Shelf"),("settings","Settings"),
        })
        {
            string t = tag;
            list.Add(new CommandItem($"Tới {label}", "dashboard", () => ShowDashboard(t)));
        }
        return list;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        LoadEdge();
        LoadSection();
        ApplyEdge();
        Tick();
        _timer.Start();
        if (Environment.GetEnvironmentVariable("NEXORA_OPEN_DASH") is { Length: > 0 } d)
        {
            if (d == "palette") TogglePalette();
            else ShowDashboard(d == "1" ? null : d);
        }
        if (Environment.GetEnvironmentVariable("NEXORA_MUSIC_PLAY") == "1")
        {
            MusicPlayer.Scan(MusicPlayer.DefaultDir);
            if (MusicPlayer.Playlist.Count > 0) MusicPlayer.PlayIndex(0);
        }
    }

    private void LoadEdge()
    {
        try
        {
            using var doc = JsonDocument.Parse(CoreNative.Call("settings.get"));
            if (doc.RootElement.TryGetProperty("island_edge", out var v) && v.ValueKind == JsonValueKind.String)
                _edge = v.GetString() switch
                {
                    "bottom" => Edge.Bottom,
                    "left" => Edge.Left,
                    "right" => Edge.Right,
                    _ => Edge.Top,
                };
            if (doc.RootElement.TryGetProperty("island_align", out var av) && av.ValueKind == JsonValueKind.String)
                _align = av.GetString() switch { "start" => Align.Start, "end" => Align.End, _ => Align.Center };
        }
        catch { /* keep default */ }
    }

    private void LoadSection()
    {
        try
        {
            using var doc = JsonDocument.Parse(CoreNative.Call("settings.get"));
            if (doc.RootElement.TryGetProperty("island_section", out var v) && v.ValueKind == JsonValueKind.String
                && int.TryParse(v.GetString(), out var s) && s >= 0 && s < Sections.Length)
                _section = s;
        }
        catch { /* keep default */ }
    }

    private void SaveSection() => Settings.Set("island_section", _section.ToString());

    private void Tick()
    {
        long ms = CoreNative.NowUnixMs();
        var t = DateTimeOffset.FromUnixTimeMilliseconds(ms).LocalDateTime;
        ClockText.Text = t.ToString(IsVertical ? "HH\nmm" : "HH:mm");
        if (_expanded && Sections[_section] == "System") RenderSection();

        bool active = MusicPlayer.IsPlaying || ProdScheduler.TimerRunning || ProdScheduler.PomoRunning;
        if (!active)
        {
            try { active = JsonDocument.Parse(CoreNative.Call("notifications.unread")).RootElement.GetInt32() > 0; }
            catch { }
        }
        Dot.Opacity = active ? 1.0 : 0.32;
    }

    private void Pill_Click(object sender, MouseButtonEventArgs e)
    {
        _expanded = !_expanded;
        _peek = false;
        SetState();
    }

    private void Pill_Enter(object sender, MouseEventArgs e)
    {
        if (_expanded) return;
        _peek = true;
        SetState();
    }

    private void Pill_Leave(object sender, MouseEventArgs e)
    {
        if (!_peek) return;
        _peek = false;
        SetState();
    }

    private void Pill_Wheel(object sender, MouseWheelEventArgs e)
    {
        if (!_expanded) return;
        _section = (_section + (e.Delta < 0 ? 1 : Sections.Length - 1)) % Sections.Length;
        SaveSection();
        UpdateHeader();
        RenderSection();
    }

    private void Pill_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void Pill_Drop(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        var files = (string[])e.Data.GetData(DataFormats.FileDrop);
        foreach (var f in files)
            CoreNative.Call("shelf.add", JsonSerializer.Serialize(new { path = f, name = System.IO.Path.GetFileName(f) }));
        int idx = Array.IndexOf(Sections, "Shelf");
        if (idx >= 0) { _section = idx; SaveSection(); }
        _expanded = true;
        _peek = false;
        SetState();
    }

    private void Pill_RightClick(object sender, MouseButtonEventArgs e)
    {
        var menu = new ContextMenu();
        AddItem(menu, "Mở Dashboard", () => ShowDashboard());
        menu.Items.Add(new Separator());
        AddItem(menu, "Đặt trên", () => SetEdge(Edge.Top));
        AddItem(menu, "Đặt dưới", () => SetEdge(Edge.Bottom));
        AddItem(menu, "Đặt trái", () => SetEdge(Edge.Left));
        AddItem(menu, "Đặt phải", () => SetEdge(Edge.Right));
        var corners = new MenuItem { Header = "Góc" };
        AddSub(corners, "Trên · trái", () => SetCorner(Edge.Top, Align.Start));
        AddSub(corners, "Trên · phải", () => SetCorner(Edge.Top, Align.End));
        AddSub(corners, "Dưới · trái", () => SetCorner(Edge.Bottom, Align.Start));
        AddSub(corners, "Dưới · phải", () => SetCorner(Edge.Bottom, Align.End));
        menu.Items.Add(corners);
        menu.Items.Add(new Separator());
        AddItem(menu, "Thoát", () => Application.Current.Shutdown());
        menu.IsOpen = true;
        e.Handled = true;
    }

    private DashboardWindow? _dash;
    public void ShowDashboard(string? page = null)
    {
        if (_dash is null)
        {
            _dash = new DashboardWindow();
            _dash.Closed += (_, _) => _dash = null;
            _dash.Show();
        }
        else
        {
            _dash.Activate();
        }
        if (!string.IsNullOrEmpty(page)) _dash.Navigate(page);
    }

    private static void AddItem(ContextMenu menu, string text, Action onClick)
    {
        var mi = new MenuItem { Header = text };
        mi.Click += (_, _) => onClick();
        menu.Items.Add(mi);
    }

    private static void AddSub(MenuItem parent, string text, Action onClick)
    {
        var mi = new MenuItem { Header = text };
        mi.Click += (_, _) => onClick();
        parent.Items.Add(mi);
    }

    private void SetEdge(Edge edge)
    {
        _edge = edge;
        _align = Align.Center;
        ApplyEdge();
        SavePlacement();
    }

    private void SetCorner(Edge edge, Align align)
    {
        _edge = edge;
        _align = align;
        ApplyEdge();
        SavePlacement();
    }

    private void SavePlacement()
    {
        string key = _edge switch
        {
            Edge.Bottom => "bottom",
            Edge.Left => "left",
            Edge.Right => "right",
            _ => "top",
        };
        string a = _align switch { Align.Start => "start", Align.End => "end", _ => "center" };
        CoreNative.Call("settings.set", JsonSerializer.Serialize(new { key = "island_edge", value = key }));
        CoreNative.Call("settings.set", JsonSerializer.Serialize(new { key = "island_align", value = a }));
    }

    private void SetState()
    {
        var (w, h) = _expanded ? ExpSize : _peek ? PeekSize : MiniSize;
        Animate(w, h);
        Nav.Visibility = _expanded ? Visibility.Visible : Visibility.Collapsed;
        SectionBody.Visibility = _expanded ? Visibility.Visible : Visibility.Collapsed;
        PeekLabel.Visibility = _peek && !_expanded ? Visibility.Visible : Visibility.Collapsed;
        PeekLabel.Text = _expanded ? "" : (CoreNative.AbiVersion() > 0 ? "NEXORA" : "");
        UpdateHeader();
        if (_expanded) RenderSection();
    }

    private void UpdateHeader()
    {
        SectionName.Text = Sections[_section];
        SectionGlyph.Text = Glyphs[_section];
    }

    private static readonly string[] Glyphs = { "\uE823", "\uE9D9", "\uEC4F", "\uE77F", "\uEA8F", "\uE73E", "\uE7F4", "\uE950", "\uE8B7" };

    private void RenderSection()
    {
        SectionBody.Children.Clear();
        string name = Sections[_section];
        switch (name)
        {
            case "Clock":
                AddLine(DateTimeOffset.FromUnixTimeMilliseconds(CoreNative.NowUnixMs()).LocalDateTime.ToString("dd/MM/yyyy"), 12, false);
                AddLine("NEXORA · core " + CoreNative.Version(), 11, true);
                break;
            case "System":
                if (CoreNative.TryGetMetrics(out var m))
                {
                    double memGb = m.MemTotal / 1073741824.0;
                    double usedGb = m.MemUsed / 1073741824.0;
                    AddLine($"CPU   {m.Cpu:F0}%", 13, false);
                    AddLine($"RAM   {usedGb:F1} / {memGb:F1} GB", 13, false);
                    AddLine(m.HasBattery == 1 ? $"Pin   {m.BatteryPercent}% {(m.Charging == 1 ? "(đang sạc)" : "")}" : "Pin   không có", 13, false);
                    AddLine($"Uptime {FormatUptime(m.UptimeSecs)}", 12, true);
                }
                else AddLine("Không đọc được metrics", 12, true);
                break;
            case "Hardware":
                {
                    using var doc = JsonDocument.Parse(CoreNative.Call("hardware.info"));
                    var r = doc.RootElement;
                    AddLine(r.GetProperty("cpuBrand").GetString() ?? "—", 12, false);
                    AddLine($"{r.GetProperty("physicalCores").GetInt32()}C / {r.GetProperty("logicalCores").GetInt32()}T", 12, false);
                    long mt = r.GetProperty("memTotal").GetInt64(), mu = r.GetProperty("memUsed").GetInt64();
                    AddLine($"RAM {mu / 1073741824.0:F1}/{mt / 1073741824.0:F0} GB", 12, false);
                    break;
                }
            case "Notifications":
                {
                    int n = JsonDocument.Parse(CoreNative.Call("notifications.unread")).RootElement.GetInt32();
                    AddLine($"{n} thông báo chưa đọc", 13, false);
                    break;
                }
            case "Productivity":
                {
                    int open = 0;
                    using (var doc = JsonDocument.Parse(CoreNative.Call("tasks.list")))
                        foreach (var t in doc.RootElement.EnumerateArray())
                            if (!t.GetProperty("done").GetBoolean()) open++;
                    AddLine($"{open} việc đang mở", 13, false);
                    break;
                }
            case "Clipboard":
                {
                    int shown = 0;
                    using (var doc = JsonDocument.Parse(CoreNative.Call("clipboard.list")))
                    {
                        foreach (var c in doc.RootElement.EnumerateArray())
                        {
                            string s = c.GetProperty("content").GetString() ?? "";
                            AddLine(s.Length > 40 ? s[..40] + "…" : s, 12, false);
                            if (++shown >= 4) break;
                        }
                    }
                    if (shown == 0) AddLine("Chưa có gì", 12, true);
                    break;
                }
            case "Screen":
                {
                    var shots = ScreenToolsService.List(5);
                    AddLine($"{shots.Count} ảnh · Screen Tools", 13, false);
                    if (shots.Count > 0)
                    {
                        string nm = shots[0].Name;
                        AddLine(nm.Length > 34 ? nm[..34] + "…" : nm, 11, true);
                    }
                    break;
                }
            case "Music":
                {
                    if (!string.IsNullOrEmpty(MusicPlayer.CurrentName))
                    {
                        string t = MusicPlayer.CurrentName;
                        AddLine(t.Length > 34 ? t[..34] + "…" : t, 13, false);
                        AddLine(MusicPlayer.IsPlaying ? "▶ NEXORA đang phát" : "⏸ NEXORA (tạm dừng)", 11, true);
                    }
                    else
                    {
                        var np = MusicMonitor.Current;
                        if (np is null || string.IsNullOrEmpty(np.Title)) AddLine("Không có gì đang phát", 12, false);
                        else
                        {
                            AddLine(np.Title.Length > 34 ? np.Title[..34] + "…" : np.Title, 13, false);
                            AddLine(np.Artist.Length > 34 ? np.Artist[..34] + "…" : np.Artist, 12, true);
                            AddLine($"{np.Status} · {np.Source}", 11, true);
                        }
                    }
                    break;
                }
            case "Shelf":
                {
                    int cnt = 0;
                    using (var doc = JsonDocument.Parse(CoreNative.Call("shelf.list")))
                    {
                        foreach (var it in doc.RootElement.EnumerateArray())
                        {
                            string nm = it.GetProperty("name").GetString() ?? "";
                            bool ok = it.GetProperty("exists").GetBoolean();
                            AddLine((ok ? "" : "⚠ ") + (nm.Length > 34 ? nm[..34] + "…" : nm), 12, false);
                            if (++cnt >= 4) break;
                        }
                    }
                    if (cnt == 0) AddLine("Kệ trống", 12, true);
                    break;
                }
            default:
                AddLine(name, 14, false);
                AddLine("Chưa port sang WPF (sắp tới)", 11, true);
                break;
        }
    }

    private void AddLine(string text, double size, bool muted)
    {
        SectionBody.Children.Add(new TextBlock
        {
            Text = text,
            FontSize = size,
            Margin = new Thickness(0, 2, 0, 2),
            Foreground = muted ? new SolidColorBrush(Color.FromRgb(0x9A, 0xA0, 0xA6)) : new SolidColorBrush(Color.FromRgb(0xF2, 0xF3, 0xF5)),
        });
    }

    private static string FormatUptime(ulong secs)
    {
        var ts = TimeSpan.FromSeconds(secs);
        return ts.TotalDays >= 1 ? $"{(int)ts.TotalDays} ngày {ts.Hours}h" : $"{ts.Hours}h {ts.Minutes}m";
    }

    private void Animate(double w, double h)
    {
        var ease = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.18 };
        var dur = TimeSpan.FromMilliseconds(240);
        Pill.BeginAnimation(WidthProperty, new DoubleAnimation(w, dur) { EasingFunction = ease });
        Pill.BeginAnimation(HeightProperty, new DoubleAnimation(h, dur) { EasingFunction = ease });
    }

    private void ApplyEdge()
    {
        var wa = SystemParameters.WorkArea;
        double AlignH() => _align switch { Align.Start => wa.X, Align.End => wa.Right - Width, _ => wa.X + (wa.Width - Width) / 2 };
        double AlignV() => _align switch { Align.Start => wa.Y, Align.End => wa.Bottom - Height, _ => wa.Y + (wa.Height - Height) / 2 };
        HorizontalAlignment PillH() => _align switch { Align.Start => HorizontalAlignment.Left, Align.End => HorizontalAlignment.Right, _ => HorizontalAlignment.Center };
        VerticalAlignment PillV() => _align switch { Align.Start => VerticalAlignment.Top, Align.End => VerticalAlignment.Bottom, _ => VerticalAlignment.Center };

        switch (_edge)
        {
            case Edge.Bottom:
                Left = AlignH(); Top = wa.Bottom - Height;
                Pill.HorizontalAlignment = PillH(); Pill.VerticalAlignment = VerticalAlignment.Bottom;
                Pill.CornerRadius = new CornerRadius(21, 21, 0, 0);
                break;
            case Edge.Left:
                Left = wa.X; Top = AlignV();
                Pill.HorizontalAlignment = HorizontalAlignment.Left; Pill.VerticalAlignment = PillV();
                Pill.CornerRadius = new CornerRadius(0, 21, 21, 0);
                break;
            case Edge.Right:
                Left = wa.Right - Width; Top = AlignV();
                Pill.HorizontalAlignment = HorizontalAlignment.Right; Pill.VerticalAlignment = PillV();
                Pill.CornerRadius = new CornerRadius(21, 0, 0, 21);
                break;
            default: // Top
                Left = AlignH(); Top = wa.Y;
                Pill.HorizontalAlignment = PillH(); Pill.VerticalAlignment = VerticalAlignment.Top;
                Pill.CornerRadius = new CornerRadius(0, 0, 21, 21);
                break;
        }
        SetState();
    }
}
