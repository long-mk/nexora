using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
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
    private (double w, double h) MiniSize => IsVertical ? (64, 100) : (112, 40);
    private (double w, double h) PeekSize => IsVertical ? (70, 132) : (178, 56);
    private (double w, double h) ExpSize => IsVertical ? (250, 430) : (340, 300);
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
        if (Environment.GetEnvironmentVariable("NEXORA_PILL_SECTION") is { Length: > 0 } sec)
        {
            int si = Array.IndexOf(Sections, sec);
            if (si >= 0) { _section = si; _expanded = true; _peek = false; SetState(); }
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

    private bool _dragging;
    private bool _dragMoved;
    private System.Drawing.Point _dragStartCursor;
    private double _startLeft, _startTop;

    private void Pill_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_expanded) return; // only reposition when collapsed
        _dragging = true;
        _dragMoved = false;
        _startLeft = Left;
        _startTop = Top;
        _dragStartCursor = System.Windows.Forms.Cursor.Position;
        Pill.CaptureMouse();
    }

    private void Pill_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_dragging) return;
        var c = System.Windows.Forms.Cursor.Position;
        double dpi = 1.0;
        var src = PresentationSource.FromVisual(this);
        if (src?.CompositionTarget != null) dpi = src.CompositionTarget.TransformToDevice.M11;
        double dx = (c.X - _dragStartCursor.X) / dpi;
        double dy = (c.Y - _dragStartCursor.Y) / dpi;
        if (!_dragMoved && (Math.Abs(dx) > 4 || Math.Abs(dy) > 4)) _dragMoved = true;
        if (_dragMoved) { Left = _startLeft + dx; Top = _startTop + dy; }
    }

    private void Pill_Click(object sender, MouseButtonEventArgs e)
    {
        if (_dragging && _dragMoved)
        {
            _dragging = false;
            _dragMoved = false;
            Pill.ReleaseMouseCapture();
            SnapToNearest();
            return;
        }
        _dragging = false;
        _expanded = !_expanded;
        _peek = false;
        SetState();
    }

    private void SnapToNearest()
    {
        var wa = SystemParameters.WorkArea;
        double dpi = 1.0;
        var srcP = PresentationSource.FromVisual(this);
        if (srcP?.CompositionTarget != null) dpi = srcP.CompositionTarget.TransformToDevice.M11;
        var tl = Pill.PointToScreen(new Point(0, 0));
        var br = Pill.PointToScreen(new Point(Pill.ActualWidth, Pill.ActualHeight));
        double cx = (tl.X + br.X) / 2 / dpi, cy = (tl.Y + br.Y) / 2 / dpi;
        double dTop = cy - wa.Y, dBottom = wa.Bottom - cy, dLeft = cx - wa.X, dRight = wa.Right - cx;
        double min = Math.Min(Math.Min(dTop, dBottom), Math.Min(dLeft, dRight));
        if (min == dTop) _edge = Edge.Top;
        else if (min == dBottom) _edge = Edge.Bottom;
        else if (min == dLeft) _edge = Edge.Left;
        else _edge = Edge.Right;

        if (_edge is Edge.Top or Edge.Bottom)
            _align = cx < wa.X + wa.Width / 3 ? Align.Start : cx > wa.X + 2 * wa.Width / 3 ? Align.End : Align.Center;
        else
            _align = cy < wa.Y + wa.Height / 3 ? Align.Start : cy > wa.Y + 2 * wa.Height / 3 ? Align.End : Align.Center;

        ApplyEdge();
        SavePlacement();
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
        Animate(ExpSize.w, ExpandedLength());
        PlayEnter();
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
        // Right-click disabled by design (positioning/actions live in the Dashboard).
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
        if (_expanded)
        {
            Nav.Visibility = Visibility.Visible;
            SectionBody.Visibility = Visibility.Visible;
            PeekLabel.Visibility = Visibility.Collapsed;
            UpdateHeader();
            RenderSection();
            Animate(ExpSize.w, ExpandedLength());
            ShowAmbient(true);
            PlayEnter();
        }
        else
        {
            var (w, h) = _peek ? PeekSize : MiniSize;
            Animate(w, h);
            Nav.Visibility = Visibility.Collapsed;
            SectionBody.Visibility = Visibility.Collapsed;
            PeekLabel.Visibility = _peek && !IsVertical ? Visibility.Visible : Visibility.Collapsed;
            PeekLabel.Text = _peek && !IsVertical && CoreNative.AbiVersion() > 0 ? "NEXORA" : "";
            UpdateHeader();
            ShowAmbient(false);
        }
    }

    private bool _ambientStarted;
    private void ShowAmbient(bool on)
    {
        if (!on) { Ambient.Visibility = Visibility.Collapsed; return; }
        if (Application.Current.Resources["AccentBrush"] is SolidColorBrush ab)
        {
            var a = ab.Color;
            var g = new LinearGradientBrush { StartPoint = new Point(0, 1), EndPoint = new Point(0, 0) };
            g.GradientStops.Add(new GradientStop(Color.FromArgb(90, a.R, a.G, a.B), 0));
            g.GradientStops.Add(new GradientStop(Color.FromArgb(0, a.R, a.G, a.B), 0.72));
            Ambient.Background = g;
        }
        Ambient.Visibility = Visibility.Visible;
        if (!_ambientStarted)
        {
            _ambientStarted = true;
            var breathe = new DoubleAnimation(0.55, 1.0, TimeSpan.FromSeconds(3.6))
            { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut } };
            Ambient.BeginAnimation(UIElement.OpacityProperty, breathe);
        }
    }

    /// nusa-style enter: fade + slide the section body when the section changes.
    private void PlayEnter()
    {
        var tt = new TranslateTransform(0, 8);
        SectionBody.RenderTransform = tt;
        SectionBody.BeginAnimation(UIElement.OpacityProperty, null);
        SectionBody.Opacity = 0;
        SectionBody.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(220)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        tt.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(300)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
    }

    /// Expanded height = header + rendered section content (clamped to the work area).
    private double MeasureExpandedHeight()
    {
        if (Pill.Child is not FrameworkElement fe) return ExpSize.h;
        fe.Measure(new Size(ExpSize.w, double.PositiveInfinity));
        double h = fe.DesiredSize.Height + Pill.BorderThickness.Top + Pill.BorderThickness.Bottom;
        double max = Math.Max(140, SystemParameters.WorkArea.Height - 60);
        return Math.Max(90, Math.Min(h, max));
    }

    private double _cachedLen;
    /// Default expanded length = the LONGEST section (measured once), so the pill size is stable
    /// across sections (no jump) and never clips the biggest one.
    private double ExpandedLength()
    {
        if (_cachedLen > 0) return _cachedLen;
        double max = 0;
        int saved = _section;
        try
        {
            for (int i = 0; i < Sections.Length; i++)
            {
                _section = i;
                RenderSection();
                if (Pill.Child is FrameworkElement fe)
                {
                    fe.Measure(new Size(ExpSize.w, double.PositiveInfinity));
                    max = Math.Max(max, fe.DesiredSize.Height);
                }
            }
        }
        finally { _section = saved; RenderSection(); }
        double cap = Math.Max(160, SystemParameters.WorkArea.Height - 70);
        _cachedLen = Math.Max(120, Math.Min(max + 24 + Pill.BorderThickness.Top + Pill.BorderThickness.Bottom, cap));
        return _cachedLen;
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
                    AddGauge("CPU", m.Cpu, $"{m.Cpu:F0}%");
                    double memPct = m.MemTotal > 0 ? m.MemUsed * 100.0 / m.MemTotal : 0;
                    AddGauge("RAM", memPct, $"{m.MemUsed / 1073741824.0:F1}/{m.MemTotal / 1073741824.0:F0} GB");
                    if (m.HasBattery == 1) AddGauge("Pin", m.BatteryPercent, $"{m.BatteryPercent}% {(m.Charging == 1 ? "⚡" : "")}");
                    else AddLine("Pin: không có", 11, true);
                    AddLine($"Uptime {FormatUptime(m.UptimeSecs)}", 11, true);
                }
                else AddLine("Không đọc được metrics", 12, true);
                break;
            case "Hardware":
                {
                    using var doc = JsonDocument.Parse(CoreNative.Call("hardware.info"));
                    var r = doc.RootElement;
                    AddLine(r.GetProperty("cpuBrand").GetString() ?? "—", 12, false);
                    AddLine($"{r.GetProperty("physicalCores").GetInt32()}C / {r.GetProperty("logicalCores").GetInt32()}T · {r.GetProperty("cpuArch").GetString()}", 11, true);
                    if (CoreNative.TryGetMetrics(out var hm))
                    {
                        AddGauge("RAM", hm.MemTotal > 0 ? hm.MemUsed * 100.0 / hm.MemTotal : 0, $"{hm.MemUsed / 1073741824.0:F1}/{hm.MemTotal / 1073741824.0:F0} GB");
                        AddGauge("CPU", hm.Cpu, $"{hm.Cpu:F0}%");
                    }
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
                BuildMusicWidget();
                break;
            case "Shelf":
                {
                    int cnt = 0;
                    using (var doc = JsonDocument.Parse(CoreNative.Call("shelf.list")))
                    {
                        foreach (var it in doc.RootElement.EnumerateArray())
                        {
                            string nm = it.GetProperty("name").GetString() ?? "";
                            string pth = it.GetProperty("path").GetString() ?? "";
                            bool ok = it.GetProperty("exists").GetBoolean();
                            var b = new Button
                            {
                                Content = (ok ? "\uE8A5 " : "\uE783 ") + (nm.Length > 30 ? nm[..30] + "…" : nm),
                                FontFamily = new FontFamily("Segoe UI"),
                                HorizontalAlignment = HorizontalAlignment.Stretch,
                                HorizontalContentAlignment = HorizontalAlignment.Left,
                                Margin = new Thickness(0, 2, 0, 2),
                                Padding = new Thickness(6, 4, 6, 4),
                                Background = (Brush)Application.Current.Resources["CardBrush"],
                                Foreground = ok ? FgB : MutedB,
                                BorderThickness = new Thickness(0),
                                Cursor = Cursors.Hand,
                                IsEnabled = ok,
                            };
                            string op = pth;
                            b.Click += (_, _) => { try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(op) { UseShellExecute = true }); } catch { } };
                            SectionBody.Children.Add(b);
                            if (++cnt >= 5) break;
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

    private static Brush FgB => (Brush)Application.Current.Resources["FgBrush"];

    private static Brush MutedB => (Brush)Application.Current.Resources["MutedBrush"];
    private static Brush AccentB => (Brush)Application.Current.Resources["AccentBrush"];

    private void AddGauge(string label, double pct, string value)
    {
        pct = Math.Clamp(pct, 0, 100);
        var sp = new StackPanel { Margin = new Thickness(0, 3, 0, 3) };
        var top = new Grid();
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.Children.Add(new TextBlock { Text = label, Foreground = MutedB, FontSize = 11 });
        var v = new TextBlock { Text = value, Foreground = FgB, FontSize = 11, HorizontalAlignment = HorizontalAlignment.Right };
        Grid.SetColumn(v, 1);
        top.Children.Add(v);
        sp.Children.Add(top);
        sp.Children.Add(new ProgressBar
        {
            Value = pct,
            Maximum = 100,
            Height = 6,
            Margin = new Thickness(0, 3, 0, 0),
            Background = (Brush)Application.Current.Resources["BorderBrush"],
            Foreground = AccentB,
            BorderThickness = new Thickness(0),
        });
        SectionBody.Children.Add(sp);
    }

    private StackPanel BuildEqualizer(bool playing)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Bottom, Height = 30, Margin = new Thickness(8, 0, 0, 0) };
        double[] hs = { 12, 26, 8, 20, 14, 28, 10 };
        double[] ds = { 0.6, 0.85, 0.5, 0.75, 0.65, 0.9, 0.55 };
        var grey = new SolidColorBrush(Color.FromRgb(0x55, 0x5A, 0x62));
        for (int i = 0; i < hs.Length; i++)
        {
            var bar = new Rectangle
            {
                Width = 4,
                Margin = new Thickness(1.5, 0, 1.5, 0),
                RadiusX = 2,
                RadiusY = 2,
                Fill = playing ? AccentB : grey,
                Height = playing ? 6 : 5,
                VerticalAlignment = VerticalAlignment.Bottom,
            };
            if (playing)
                bar.BeginAnimation(FrameworkElement.HeightProperty, new DoubleAnimation(4, hs[i], TimeSpan.FromSeconds(ds[i]))
                { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut } });
            sp.Children.Add(bar);
        }
        return sp;
    }

    private void BuildMusicWidget()
    {
        string title = "", artist = "", status = "";
        bool playing = false;
        if (!string.IsNullOrEmpty(MusicPlayer.CurrentName))
        {
            title = MusicPlayer.CurrentName;
            playing = MusicPlayer.IsPlaying;
            status = playing ? "NEXORA · đang phát" : "NEXORA · tạm dừng";
        }
        else
        {
            var np = MusicMonitor.Current;
            if (np is not null && !string.IsNullOrEmpty(np.Title))
            {
                title = np.Title; artist = np.Artist; playing = np.Status == "Đang phát";
                status = $"{np.Status} · {np.Source}";
            }
        }

        if (string.IsNullOrEmpty(title)) { AddLine("Không có gì đang phát", 12, true); return; }

        if (IsVertical)
        {
            // Side dock: stack vertically to fit the narrow bar.
            var artV = new Border
            {
                Width = 64, Height = 64, CornerRadius = new CornerRadius(10), Background = AccentB,
                HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 2, 0, 8),
                Child = new TextBlock { Text = "\uEC4F", FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 26, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
            };
            SectionBody.Children.Add(artV);
            SectionBody.Children.Add(new TextBlock { Text = title, Foreground = FgB, FontSize = 13, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, MaxWidth = 180 });
            if (!string.IsNullOrEmpty(artist))
                SectionBody.Children.Add(new TextBlock { Text = artist, Foreground = MutedB, FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis, TextAlignment = TextAlignment.Center, MaxWidth = 180 });
            SectionBody.Children.Add(new TextBlock { Text = status, Foreground = MutedB, FontSize = 10, TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 2, 0, 0) });
            var eqWrap = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 0) };
            eqWrap.Children.Add(BuildEqualizer(playing));
            SectionBody.Children.Add(eqWrap);
        }
        else
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            var art = new Border
            {
                Width = 44, Height = 44, CornerRadius = new CornerRadius(8),
                Background = AccentB, Margin = new Thickness(0, 0, 10, 0),
                Child = new TextBlock { Text = "\uEC4F", FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 20, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
            };
            var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, MaxWidth = 190 };
            info.Children.Add(new TextBlock { Text = title, Foreground = FgB, FontSize = 13, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
            if (!string.IsNullOrEmpty(artist))
                info.Children.Add(new TextBlock { Text = artist, Foreground = MutedB, FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis });
            info.Children.Add(new TextBlock { Text = status, Foreground = MutedB, FontSize = 10 });
            row.Children.Add(art);
            row.Children.Add(info);
            row.Children.Add(BuildEqualizer(playing));
            SectionBody.Children.Add(row);
        }

        var btn = new Button
        {
            Content = playing ? "\uE769" : "\uE768",
            FontFamily = new FontFamily("Segoe MDL2 Assets"),
            Width = 34, Height = 34, Margin = new Thickness(0, 8, 0, 0),
            HorizontalAlignment = IsVertical ? HorizontalAlignment.Center : HorizontalAlignment.Left,
            Background = (Brush)Application.Current.Resources["CardBrush"],
            Foreground = FgB, BorderThickness = new Thickness(0), Cursor = Cursors.Hand,
        };
        btn.Click += (_, _) => { MusicPlayer.Toggle(); RenderSection(); Animate(ExpSize.w, ExpandedLength()); };
        SectionBody.Children.Add(btn);
    }

    private void AddLine(string text, double size, bool muted)
    {
        SectionBody.Children.Add(new TextBlock
        {
            Text = text,
            FontSize = size,
            Margin = new Thickness(0, 2, 0, 2),
            TextTrimming = TextTrimming.CharacterEllipsis,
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
        var ease = new ExponentialEase { Exponent = 5, EasingMode = EasingMode.EaseOut };
        var dur = TimeSpan.FromMilliseconds(280);
        Pill.BeginAnimation(WidthProperty, new DoubleAnimation(w, dur) { EasingFunction = ease });
        Pill.BeginAnimation(HeightProperty, new DoubleAnimation(h, dur) { EasingFunction = ease });
    }

    private void ApplyEdge()
    {
        var wa = SystemParameters.WorkArea;
        _cachedLen = 0; // orientation/width changed → recompute longest-section length
        ArrowL.Visibility = ArrowR.Visibility = IsVertical ? Visibility.Collapsed : Visibility.Visible;
        Inner.Margin = IsVertical ? new Thickness(9, 12, 9, 12) : new Thickness(14, 10, 14, 10);
        ClockText.FontSize = IsVertical ? 13 : 14;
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
