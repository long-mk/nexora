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
using System.Threading.Tasks;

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
    private bool _measuring;   // true while ExpandedLength() renders every section just to measure → skip async image loads
    private int _renderEpoch;  // bumped each RenderSection so stale async loads don't touch the tree
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };

    // Built dynamically from enabled feature-modules (see RebuildSections). Clock is always present.
    private List<string> Sections = new() { "Clock" };

    private static readonly Dictionary<string, string> SectionGlyphs = new()
    {
        ["Clock"] = "\uE823", ["System"] = "\uE9D9", ["Music"] = "\uEC4F", ["Clipboard"] = "\uE77F",
        ["Notifications"] = "\uEA8F", ["Productivity"] = "\uE73E", ["Screen"] = "\uE7F4",
        ["Hardware"] = "\uE950", ["Shelf"] = "\uE8B7",
    };

    // Sizes per orientation (logical px).
    private (double w, double h) MiniSize => IsVertical ? (64, 100) : (120, 46);
    private (double w, double h) PeekSize => IsVertical ? (70, 132) : (188, 58);
    private (double w, double h) ExpSize => IsVertical ? (300, 540) : (440, 400);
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
            ("overview","Overview"),("system","System"),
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
        RebuildSections();          // sections from enabled modules (before restoring the saved one)
        ModuleManager.Changed += RefreshModules; // live-refresh when a module is toggled in the Dashboard
        Theme.Changed += () => Dispatcher.BeginInvoke(RenderSection); // re-render pill content on light/dark switch
        YtmClient.SessionChanged += () => Dispatcher.BeginInvoke(() => { if (_expanded && _section >= 0 && _section < Sections.Count && Sections[_section] == "Music") { RenderSection(); Animate(ExpSize.w, ExpandedLength()); } }); // login/logout refreshes the pill Music section at once
        try { MediaSession.Init(new System.Windows.Interop.WindowInteropHelper(this).Handle); } catch { } // OS media keys + lock-screen transport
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
            int si = Sections.IndexOf(sec);
            if (si >= 0) { _section = si; _expanded = true; _peek = false; SetState(); }
        }
        // One-shot trim once the UI has settled, so the pill's idle footprint is low from the start.
        var boot = new DispatcherTimer { Interval = TimeSpan.FromSeconds(9) };
        boot.Tick += (_, _) => { boot.Stop(); MemoryTrim.TrimWorkingSet(); };
        boot.Start();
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
                    _ => Edge.Top, // vertical (left/right) docking removed → coerce to top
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
            if (doc.RootElement.TryGetProperty("island_section", out var v) && v.ValueKind == JsonValueKind.String)
            {
                int idx = Sections.IndexOf(v.GetString() ?? "");
                if (idx >= 0) _section = idx;
            }
        }
        catch { /* keep default */ }
    }

    private void SaveSection()
    {
        if (_section >= 0 && _section < Sections.Count) Settings.Set("island_section", Sections[_section]);
    }

    /// Rebuild the visible section list from enabled modules, preserving the current section if still present.
    private void RebuildSections()
    {
        string cur = (_section >= 0 && _section < Sections.Count) ? Sections[_section] : "Clock";
        var list = new List<string> { "Clock" };
        foreach (var (id, sec) in ModuleManager.PillSections)
            if (ModuleManager.IsEnabled(id)) list.Add(sec);
        Sections = list;
        int idx = list.IndexOf(cur);
        _section = idx >= 0 ? idx : 0;
    }

    /// Public entry the app calls when feature-modules change: refresh sections + re-measure + re-render.
    public void RefreshModules()
    {
        RebuildSections();
        _cachedLen = 0; // section set changed → the longest-section measurement is stale
        UpdateHeader();
        if (_expanded) { RenderSection(); Animate(ExpSize.w, ExpandedLength()); }
        else SetState();
    }

    private string CurrentSectionName() =>
        (_section >= 0 && _section < Sections.Count) ? Sections[_section] : (Sections.Count > 0 ? Sections[0] : "Clock");

    private void Tick()
    {
        long ms = CoreNative.NowUnixMs();
        var t = DateTimeOffset.FromUnixTimeMilliseconds(ms).LocalDateTime;
        string curSec = CurrentSectionName();
        if (_expanded && (curSec == "System" || curSec == "Clock")) RenderSection();
        if (_expanded && curSec == "Music") UpdateMusicSeek();

        int unread = 0;
        try { using var udoc = JsonDocument.Parse(CoreNative.Call("notifications.unread")); unread = udoc.RootElement.GetInt32(); }
        catch { }

        bool active = MusicPlayer.IsPlaying || ProdScheduler.TimerRunning || ProdScheduler.PomoRunning || unread > 0;
        SetDotActive(active);

        if (!_expanded) ApplyClosedVisual(t, unread);

        // When idle (collapsed), periodically return the resident set to the OS so the pill's reported
        // memory stays low. Cheap (no GC); runs ~every 40s.
        if (!_expanded && ++_idleTicks >= 40) { _idleTicks = 0; MemoryTrim.TrimWorkingSet(); }
    }

    private int _idleTicks;

    // Equalizer bars currently animating (Forever). Tracked so we can stop their clocks when the pill
    // collapses — otherwise the software-rendered layered window keeps repainting every frame for a
    // section the user can't even see.
    private readonly List<System.Windows.Shapes.Rectangle> _eqBars = new();

    private string _npShown = "";
    private int _shotFilter;   // 0=all, 1=today, 2=last 7 days
    private double _npW;
    private int _badgeShown = -1;
    /// Collapsed pill: width auto-fits the playing track title (measured) when internal playback is
    /// active, otherwise the clock. Also a small unread badge. Only re-animates width on real changes.
    private void ApplyClosedVisual(DateTime t, int unread)
    {
        bool np = !IsVertical && Settings.Bool("pill_nowplaying", true)
                  && MusicPlayer.IsPlaying && !string.IsNullOrEmpty(MusicPlayer.Title);
        if (np)
        {
            string title = MusicPlayer.Title;
            if (title.Length > 40) title = title[..40] + "…";
            if (title != _npShown) { _npShown = title; NpGlyph.Visibility = Visibility.Visible; ClockText.Text = title; }
        }
        else
        {
            ClockText.Text = t.ToString(IsVertical ? "HH\nmm" : "HH:mm");
            if (_npShown.Length > 0) { _npShown = ""; NpGlyph.Visibility = Visibility.Collapsed; }
        }
        bool showBadge = !IsVertical && unread > 0 && ModuleManager.IsEnabled("notifications");
        if (showBadge)
        {
            int v = unread > 99 ? 99 : unread;
            if (v != _badgeShown) { _badgeShown = v; UnreadBadgeText.Text = unread > 99 ? "99+" : v.ToString(); }
            UnreadBadge.Visibility = Visibility.Visible;
        }
        else if (_badgeShown != -1 || UnreadBadge.Visibility == Visibility.Visible)
        {
            _badgeShown = -1; UnreadBadge.Visibility = Visibility.Collapsed;
        }
        if (IsVertical) return;
        // width = inner margins(28) + dot(9)+gap(9) + [glyph(13)+gap(7) if np] + measured text + [badge(34)]
        double textW = 0;
        if (np) { ClockText.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity)); textW = Math.Ceiling(ClockText.DesiredSize.Width); }
        double target = 32 + 18 + (np ? 23 : 0) + textW + (showBadge ? 36 : 0);
        target = Math.Max(MiniSize.w, Math.Min(300, target));
        if (Math.Abs(target - _npW) > 1) { _npW = target; Animate(target, MiniSize.h); }
    }

    private bool _dotActive;
    private bool _dotPulsing;
    /// Active status dot gently pulses, but ONLY while the pill is expanded (user is looking at it).
    /// When collapsed the dot is steady (accent if active, dim if idle) so the always-visible pill
    /// doesn't force a software repaint every frame. Only re-animates on real state change.
    private void SetDotActive(bool active)
    {
        _dotActive = active;
        bool shouldPulse = active && _expanded;
        if (shouldPulse)
        {
            if (!_dotPulsing)
            {
                _dotPulsing = true;
                var pulse = new DoubleAnimation(0.55, 1.0, TimeSpan.FromSeconds(1.1))
                { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut } };
                Dot.BeginAnimation(UIElement.OpacityProperty, pulse);
            }
        }
        else
        {
            if (_dotPulsing) { Dot.BeginAnimation(UIElement.OpacityProperty, null); _dotPulsing = false; }
            Dot.Opacity = active ? 1.0 : 0.32;
        }
    }

    /// Stops every perpetual animation the pill runs, so a collapsed/idle pill is a fully static surface
    /// (WPF won't repaint it at all until something actually changes). Called on collapse.
    private void StopIdleAnimations()
    {
        Ambient.BeginAnimation(UIElement.OpacityProperty, null);
        if (_dotPulsing) { Dot.BeginAnimation(UIElement.OpacityProperty, null); _dotPulsing = false; }
        Dot.Opacity = _dotActive ? 1.0 : 0.32;
        foreach (var b in _eqBars) { try { b.BeginAnimation(FrameworkElement.HeightProperty, null); } catch { } }
    }

    private bool _dragging;

    // Music seek bar live refs (set when the Music section is rendered; null otherwise).
    private System.Windows.Controls.Slider? _mSeek;
    private TextBlock? _mNow, _mTotal;
    private bool _mDragging;
    private static string FmtTs(TimeSpan t) => t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{(int)t.TotalMinutes}:{t.Seconds:00}";

    // Update the seek slider + time labels from MusicPlayer without a full re-render.
    private void UpdateMusicSeek()
    {
        if (_mSeek is null) return;
        var pos = MusicPlayer.Position; var dur = MusicPlayer.Duration;
        _mSeek.Maximum = Math.Max(1, dur.TotalSeconds);
        if (!_mDragging) _mSeek.Value = Math.Min(pos.TotalSeconds, _mSeek.Maximum);
        if (_mNow is not null) _mNow.Text = FmtTs(pos);
        if (_mTotal is not null) _mTotal.Text = dur.TotalSeconds > 0 ? FmtTs(dur) : "--:--";
    }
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
        bool wasDragging = _dragging;
        bool moved = _dragMoved;
        _dragging = false;
        _dragMoved = false;
        // CRITICAL: release the mouse capture taken in Pill_MouseDown, otherwise the pill keeps capturing
        // every pointer event after the first expand-click and child buttons (open file / image / copy) die.
        if (Pill.IsMouseCaptured) Pill.ReleaseMouseCapture();

        if (wasDragging && moved) { SnapToNearest(); return; } // finished a drag → snap, don't toggle

        // Click while expanded on interactive content (body / nav) must NOT collapse the pill.
        if (_expanded && (IsInside(e.OriginalSource as DependencyObject, SectionBody)
                       || IsInside(e.OriginalSource as DependencyObject, Nav)))
            return;
        _expanded = !_expanded;
        _peek = false;
        SetState();
    }

    /// True if `node` is a descendant of (or equal to) `ancestor`, walking visual then logical parents.
    private static bool IsInside(DependencyObject? node, DependencyObject? ancestor)
    {
        if (node is null || ancestor is null) return false;
        while (node is not null)
        {
            if (ReferenceEquals(node, ancestor)) return true;
            node = node is Visual
                ? VisualTreeHelper.GetParent(node)
                : LogicalTreeHelper.GetParent(node);
        }
        return false;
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
        // Horizontal edges only: snap to top or bottom (vertical-edge docking removed).
        _edge = (cy - wa.Y) <= (wa.Bottom - cy) ? Edge.Top : Edge.Bottom;
        _align = cx < wa.X + wa.Width / 3 ? Align.Start : cx > wa.X + 2 * wa.Width / 3 ? Align.End : Align.Center;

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

    private void ArrowR_Click(object sender, RoutedEventArgs e) { GoSection(1); }
    private void ArrowL_Click(object sender, RoutedEventArgs e) { GoSection(Sections.Count - 1); }

    /// Wheel split by zone so scrolling and section-nav never fight:
    /// • over the scrollable body → plain wheel scrolls the content (event left unhandled → ScrollViewer).
    /// • over the header/nav (not the body) → wheel switches sections.
    /// • Shift + wheel anywhere → switches sections (power shortcut).
    /// Uses delta accumulation + a cooldown so a touchpad (many tiny delta events) switches ONE section per
    /// gesture, not several — matching a physical wheel's one-notch-one-switch feel.
    private double _wheelAccum;
    private DateTime _lastWheel = DateTime.MinValue;
    private DateTime _lastSwitch = DateTime.MinValue;
    private void Pill_PreviewWheel(object sender, MouseWheelEventArgs e)
    {
        if (!_expanded) return;
        bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift;
        if (!shift && BodyScroll.IsMouseOver) return; // pointer over content → let it scroll
        e.Handled = true;
        var now = DateTime.UtcNow;
        if ((now - _lastWheel).TotalMilliseconds > 200) _wheelAccum = 0; // gap since last event = new gesture
        _lastWheel = now;
        _wheelAccum += e.Delta;
        if (Math.Abs(_wheelAccum) < 120) return;                                  // not enough to commit a switch
        if ((now - _lastSwitch).TotalMilliseconds < 240) { _wheelAccum = 0; return; } // cooldown between switches
        int dir = _wheelAccum < 0 ? 1 : Sections.Count - 1;
        _wheelAccum = 0; _lastSwitch = now;
        GoSection(dir);
    }

    /// Change section by `step` (forward or wrap-around-back) and re-render. Shared by wheel + nav arrows.
    private void GoSection(int step)
    {
        _section = (_section + step) % Sections.Count;
        SaveSection();
        UpdateHeader();
        RenderSection();
        BodyScroll.ScrollToVerticalOffset(0);
        Animate(ExpSize.w, ExpandedLength());
        PlayEnter(step > 0 ? 1 : step < 0 ? -1 : 0);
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
        int idx = Sections.IndexOf("Shelf");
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
            _dash.Closed += (_, _) =>
            {
                _dash = null;
                // Dashboard (thumbnails, lists) is the heavy surface — return its memory to the OS.
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
                    t.Tick += (_, __) => { t.Stop(); MemoryTrim.Run(); };
                    t.Start();
                }), DispatcherPriority.ApplicationIdle);
            };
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
            BodyScroll.Visibility = Visibility.Visible;
            FadeIn(Nav); FadeIn(BodyScroll);
            PeekLabel.Visibility = Visibility.Collapsed;
            UnreadBadge.Visibility = Visibility.Collapsed; _badgeShown = -1;
            NpGlyph.Visibility = Visibility.Collapsed; _npShown = ""; _npW = 0;
            ClockText.Text = DateTimeOffset.FromUnixTimeMilliseconds(CoreNative.NowUnixMs()).LocalDateTime.ToString(IsVertical ? "HH\nmm" : "HH:mm");
            UpdateHeader();
            RenderSection();
            Animate(ExpSize.w, ExpandedLength());
            ShowAmbient(true);
            SetDotActive(_dotActive);
            PlayEnter();
        }
        else
        {
            var (w, h) = _peek ? PeekSize : MiniSize;
            Animate(w, h);
            Nav.Visibility = Visibility.Collapsed;
            BodyScroll.Visibility = Visibility.Collapsed;
            BodyScroll.ScrollToVerticalOffset(0);
            PeekLabel.Visibility = _peek && !IsVertical ? Visibility.Visible : Visibility.Collapsed;
            PeekLabel.Text = _peek && !IsVertical && CoreNative.AbiVersion() > 0 ? "NEXORA" : "";
            UpdateHeader();
            ShowAmbient(false);
            StopIdleAnimations();
            int unread = 0; try { unread = JsonDocument.Parse(CoreNative.Call("notifications.unread")).RootElement.GetInt32(); } catch { }
            ApplyClosedVisual(DateTimeOffset.FromUnixTimeMilliseconds(CoreNative.NowUnixMs()).LocalDateTime, unread);
        }
    }

    private bool _ambientStarted;
    private void ShowAmbient(bool on)
    {
        if (!on)
        {
            // Clear the Forever clock (Visibility.Collapsed alone would keep it running + repainting).
            Ambient.BeginAnimation(UIElement.OpacityProperty, null);
            Ambient.Opacity = 0.75;
            Ambient.Visibility = Visibility.Collapsed;
            _ambientStarted = false;
            return;
        }
        if (Application.Current.Resources["AccentBrush"] is SolidColorBrush ab)
        {
            var a = ab.Color;
            var g = new LinearGradientBrush { StartPoint = new Point(0, 1), EndPoint = new Point(0, 0) };
            g.GradientStops.Add(new GradientStop(Color.FromArgb(90, a.R, a.G, a.B), 0));
            g.GradientStops.Add(new GradientStop(Color.FromArgb(0, a.R, a.G, a.B), 0.72));
            Ambient.Background = g;
        }
        Ambient.Visibility = Visibility.Visible;
        var breathe = new DoubleAnimation(0.55, 1.0, TimeSpan.FromSeconds(3.6))
        { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut } };
        Ambient.BeginAnimation(UIElement.OpacityProperty, breathe);
    }

    /// nusa-style enter: fade + slide the section body when the section changes.
    /// dir > 0 slides in from the right (next), < 0 from the left (prev), 0 from the bottom (first open).
    private void PlayEnter(int dir = 0)
    {
        var tt = new TranslateTransform(dir > 0 ? 14 : dir < 0 ? -14 : 0, dir == 0 ? 8 : 0);
        SectionBody.RenderTransform = tt;
        SectionBody.BeginAnimation(UIElement.OpacityProperty, null);
        SectionBody.Opacity = 0;
        SectionBody.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(200)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        tt.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(280)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        tt.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(280)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
    }

    // Fade an element in (used when the header nav / body first appear on expand, so they don't pop).
    private static void FadeIn(UIElement e, int ms = 220)
    {
        e.BeginAnimation(UIElement.OpacityProperty, null);
        e.Opacity = 0;
        e.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(ms)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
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
        _measuring = true;
        try
        {
            for (int i = 0; i < Sections.Count; i++)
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
        finally { _measuring = false; _section = saved; RenderSection(); }
        double cap = Math.Max(160, SystemParameters.WorkArea.Height - 70);
        _cachedLen = Math.Max(120, Math.Min(max + 24 + Pill.BorderThickness.Top + Pill.BorderThickness.Bottom, cap));
        return _cachedLen;
    }

    private void UpdateHeader()
    {
        string name = CurrentSectionName();
        SectionName.Text = name;
        SectionGlyph.Text = SectionGlyphs.TryGetValue(name, out var g) ? g : "\uE823";
    }

    private void RenderSection()
    {
        _renderEpoch++;
        _mSeek = null; _mNow = null; _mTotal = null; _mDragging = false;
        _eqBars.Clear();
        SectionBody.Children.Clear();
        string name = CurrentSectionName();
        switch (name)
        {
            case "Clock":
                {
                    var now = DateTimeOffset.FromUnixTimeMilliseconds(CoreNative.NowUnixMs()).LocalDateTime;
                    string[] wd = { "Chủ nhật", "Thứ 2", "Thứ 3", "Thứ 4", "Thứ 5", "Thứ 6", "Thứ 7" };
                    // Big clock + seconds
                    var timeRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                    timeRow.Children.Add(new TextBlock { Text = now.ToString("HH:mm"), FontSize = 34, FontWeight = FontWeights.Bold, Foreground = FgB, LineHeight = 34 });
                    timeRow.Children.Add(new TextBlock { Text = ":" + now.ToString("ss"), FontSize = 15, Foreground = MutedB, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(3, 0, 0, 7) });
                    SectionBody.Children.Add(timeRow);
                    SectionBody.Children.Add(new TextBlock { Text = $"{wd[(int)now.DayOfWeek]} · {now:dd/MM/yyyy}", FontSize = 13, Foreground = MutedB, Margin = new Thickness(0, 0, 0, 10) });
                    // Day-progress bar (fraction of the day elapsed) — real data, no fake.
                    double frac = (now.Hour * 3600 + now.Minute * 60 + now.Second) / 86400.0;
                    var track = new Grid { Height = 6, Margin = new Thickness(0, 0, 0, 4) };
                    track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(frac, GridUnitType.Star) });
                    track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1 - frac, GridUnitType.Star) });
                    track.Background = (Brush)Application.Current.Resources["TrackBrush"];
                    var fill = new Border { CornerRadius = new CornerRadius(3), Background = (Brush)Application.Current.Resources["AccentBrush"] };
                    Grid.SetColumn(fill, 0);
                    track.Children.Add(fill);
                    SectionBody.Children.Add(track);
                    int leftH = 23 - now.Hour, leftM = 59 - now.Minute;
                    SectionBody.Children.Add(new TextBlock { Text = $"Đã trôi {frac * 100:F0}% ngày · còn {leftH}h {leftM}p", FontSize = 11, Foreground = MutedB, Margin = new Thickness(0, 0, 0, 12) });
                    // "Hôm nay": tasks + reminders due today (ms), sorted by time.
                    long dayStart = new DateTimeOffset(now.Year, now.Month, now.Day, 0, 0, 0, TimeZoneInfo.Local.GetUtcOffset(now)).ToUnixTimeMilliseconds();
                    long dayEnd = dayStart + 86400000L;
                    var todays = new List<(long at, string kind, string text)>();
                    using (var d1 = JsonDocument.Parse(CoreNative.Call("tasks.list")))
                        foreach (var t in d1.RootElement.EnumerateArray())
                        {
                            if (t.GetProperty("done").GetBoolean()) continue;
                            if (!t.TryGetProperty("dueAt", out var du) || du.ValueKind != JsonValueKind.Number) continue;
                            long at = du.GetInt64();
                            if (at >= dayStart && at < dayEnd)
                                todays.Add((at, "Việc", t.GetProperty("title").GetString() ?? ""));
                        }
                    using (var d2 = JsonDocument.Parse(CoreNative.Call("reminders.list")))
                        foreach (var r in d2.RootElement.EnumerateArray())
                        {
                            if (r.GetProperty("done").GetBoolean()) continue;
                            long at = r.GetProperty("remindAt").GetInt64();
                            if (at >= dayStart && at < dayEnd)
                                todays.Add((at, "Nhắc", r.GetProperty("body").GetString() ?? ""));
                        }
                    todays.Sort((a, b) => a.at.CompareTo(b.at));
                    var hdr = new TextBlock { Text = todays.Count > 0 ? $"HÔM NAY · {todays.Count}" : "HÔM NAY", FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = MutedB, Margin = new Thickness(0, 0, 0, 4) };
                    SectionBody.Children.Add(hdr);
                    if (todays.Count == 0)
                        AddLine("Trống lịch hôm nay", 12, true);
                    else foreach (var (at, kind, text) in todays.Take(8))
                    {
                        var row = new Grid { Margin = new Thickness(0, 2, 0, 2) };
                        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                        var chip = new Border { CornerRadius = new CornerRadius(5), Padding = new Thickness(6, 2, 6, 2), VerticalAlignment = VerticalAlignment.Center, Background = (Brush)Application.Current.Resources["NavSelBrush"] };
                        chip.Child = new TextBlock { Text = kind, FontSize = 10, FontWeight = FontWeights.SemiBold, Foreground = (Brush)Application.Current.Resources["AccentBrush"] };
                        var body = new TextBlock { Text = text, FontSize = 13, Foreground = FgB, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(8, 0, 8, 0) };
                        var tm = new TextBlock { Text = DateTimeOffset.FromUnixTimeMilliseconds(at).LocalDateTime.ToString("HH:mm"), FontSize = 12, Foreground = MutedB, VerticalAlignment = VerticalAlignment.Center };
                        Grid.SetColumn(body, 1); Grid.SetColumn(tm, 2);
                        row.Children.Add(chip); row.Children.Add(body); row.Children.Add(tm);
                        SectionBody.Children.Add(row);
                    }
                    break;
                }
            case "System":
                if (CoreNative.TryGetMetrics(out var m))
                {
                    AddGauge("CPU", m.Cpu, $"{m.Cpu:F0}%");
                    double memPct = m.MemTotal > 0 ? m.MemUsed * 100.0 / m.MemTotal : 0;
                    AddGauge("RAM", memPct, $"{m.MemUsed / 1073741824.0:F1}/{m.MemTotal / 1073741824.0:F0} GB");
                    if (m.HasBattery == 1) AddGauge("Pin", m.BatteryPercent, $"{m.BatteryPercent}% · {(m.Charging == 1 ? "đang sạc" : "pin")}");
                    else AddLine("Pin: không có", 12, true);
                    // Fixed drives (real data via DriveInfo, same source as the Dashboard).
                    try
                    {
                        int shown = 0;
                        foreach (var d in System.IO.DriveInfo.GetDrives())
                        {
                            if (shown >= 2) break;
                            try
                            {
                                if (!d.IsReady || d.DriveType != System.IO.DriveType.Fixed || d.TotalSize <= 0) continue;
                                double usedPct = (d.TotalSize - d.AvailableFreeSpace) * 100.0 / d.TotalSize;
                                AddGauge(d.Name.TrimEnd('\\'), usedPct, $"{(d.TotalSize - d.AvailableFreeSpace) / 1073741824.0:F0}/{d.TotalSize / 1073741824.0:F0} GB");
                                shown++;
                            }
                            catch { }
                        }
                    }
                    catch { }
                    AddLine($"Uptime {FormatUptime(m.UptimeSecs)}", 12, true);
                }
                else AddLine("Không đọc được metrics", 12, true);
                break;
            case "Hardware":
                {
                    using var doc = JsonDocument.Parse(CoreNative.Call("hardware.info"));
                    var r = doc.RootElement;
                    AddLine(r.GetProperty("cpuBrand").GetString() ?? "—", 12, false);
                    AddLine($"{r.GetProperty("physicalCores").GetInt32()}C / {r.GetProperty("logicalCores").GetInt32()}T · {r.GetProperty("cpuArch").GetString()}", 11, true);
                    long memT = r.GetProperty("memTotal").GetInt64();
                    AddLine($"RAM {memT / 1073741824.0:F0} GB (tổng)", 11, true);
                    AddLine($"{r.GetProperty("osName").GetString()} {r.GetProperty("osVersion").GetString()}", 11, true);
                    AddLine($"Máy: {r.GetProperty("hostname").GetString() ?? "—"}", 11, true);
                    break;
                }
            case "Notifications":
                BuildNotifWidget();
                break;
            case "Productivity":
                BuildTasksWidget();
                break;
            case "Clipboard":
                {
                    var clips = new List<(long id, string text, bool pinned, string kind, long created)>();
                    using (var doc = JsonDocument.Parse(CoreNative.Call("clipboard.list")))
                    {
                        foreach (var c in doc.RootElement.EnumerateArray())
                        {
                            long id = c.TryGetProperty("id", out var i) ? i.GetInt64() : 0;
                            string s = c.TryGetProperty("content", out var cc) ? (cc.GetString() ?? "") : "";
                            bool pinned = c.TryGetProperty("pinned", out var p) && p.ValueKind == JsonValueKind.True;
                            string kind = c.TryGetProperty("kind", out var k) ? (k.GetString() ?? "text") : "text";
                            long created = c.TryGetProperty("createdAt", out var cr) && cr.ValueKind == JsonValueKind.Number ? cr.GetInt64() : 0;
                            if (!string.IsNullOrEmpty(s)) clips.Add((id, s, pinned, kind, created));
                            if (clips.Count >= 30) break;
                        }
                    }
                    if (clips.Count == 0) { AddLine("Chưa có gì", 12, true); break; }
                    foreach (var (id, text, pinned, kind, created) in clips)
                    {
                        var row = new Grid { Margin = new Thickness(0, 2, 0, 2) };
                        for (int col = 0; col < 4; col++)
                            row.ColumnDefinitions.Add(new ColumnDefinition { Width = col == 0 ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
                        var txt = new TextBlock
                        {
                            Text = text.Length > 46 ? text[..46] + "…" : text,
                            Foreground = FgB,
                            FontSize = 13.5,
                            VerticalAlignment = VerticalAlignment.Center,
                            TextTrimming = TextTrimming.CharacterEllipsis,
                            Margin = new Thickness(6, 0, 4, 0),
                        };
                        var pin = new Button
                        {
                            Style = (Style)Resources["PillIconBtn"],
                            Content = pinned ? "\uE840" : "\uE718", // Pinned / Pin
                            FontFamily = new FontFamily("Segoe MDL2 Assets"),
                            FontSize = 13, Width = 26, Height = 26,
                            ToolTip = pinned ? "Bỏ ghim" : "Ghim lên đầu",
                            Foreground = pinned ? (Brush)Application.Current.Resources["AccentBrush"] : FgB,
                            Cursor = Cursors.Hand,
                        };
                        Grid.SetColumn(pin, 1);
                        long cid = id;
                        pin.Click += (_, _) => { CoreNative.Call("clipboard.pin", JsonSerializer.Serialize(new { id = cid })); RefreshNow(); };
                        var cp = new Button
                        {
                            Style = (Style)Resources["PillIconBtn"],
                            Content = "\uE8C8", FontFamily = new FontFamily("Segoe MDL2 Assets"),
                            FontSize = 14, Width = 26, Height = 26, ToolTip = "Copy lại",
                            Foreground = FgB, Cursor = Cursors.Hand,
                        };
                        Grid.SetColumn(cp, 2);
                        string ctext = text;
                        cp.Click += (_, _) => CopyClip(ctext, cp);
                        var del = new Button
                        {
                            Style = (Style)Resources["PillIconBtn"],
                            Content = "\uE74D", FontFamily = new FontFamily("Segoe MDL2 Assets"),
                            FontSize = 13, Width = 26, Height = 26, ToolTip = "Xóa khỏi lịch sử",
                            Foreground = FgB, Cursor = Cursors.Hand,
                        };
                        Grid.SetColumn(del, 3);
                        long did = id;
                        del.Click += (_, _) => { CoreNative.Call("clipboard.delete", JsonSerializer.Serialize(new { id = did })); RefreshNow(); };
                        row.Children.Add(txt); row.Children.Add(pin); row.Children.Add(cp); row.Children.Add(del);
                        var cstack = new StackPanel();
                        cstack.Children.Add(row);
                        var cmeta = new List<string> { kind == "image" ? "Ảnh" : kind == "text" ? "Văn bản" : kind };
                        if (created > 0) cmeta.Add(Ago(created));
                        cmeta.Add(text.Length + " ký tự");
                        cstack.Children.Add(new TextBlock { Text = string.Join("  ·  ", cmeta), FontSize = 10.5, Foreground = MutedB, Margin = new Thickness(8, 0, 8, 4), TextTrimming = TextTrimming.CharacterEllipsis });
                        var card = new Border
                        {
                            Background = (Brush)Application.Current.Resources["CardBrush"],
                            CornerRadius = new CornerRadius(6),
                            Child = cstack,
                        };
                        SectionBody.Children.Add(card);
                    }
                    break;
                }
            case "Screen":
                {
                    if (_measuring) { AddLine("Đang tải ảnh…", 12, false); break; }
                    var bar = new Grid { Margin = new Thickness(0, 0, 0, 6) };
                    bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    var chips = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                    string[] labels = { "Tất cả", "Hôm nay", "7 ngày" };
                    for (int i = 0; i < labels.Length; i++)
                    {
                        int fi = i;
                        var c = MakeShotChip(labels[i], _shotFilter == fi);
                        c.MouseLeftButtonUp += (_, ev) => { ev.Handled = true; _shotFilter = fi; RefreshNow(); };
                        chips.Children.Add(c);
                    }
                    Grid.SetColumn(chips, 0);
                    var cap = new Button
                    {
                        Style = (Style)Resources["PillIconBtn"],
                        Content = "\uE722", // Camera glyph
                        FontFamily = new FontFamily("Segoe MDL2 Assets"),
                        FontSize = 15, Width = 30, Height = 26,
                        ToolTip = "Chụp màn hình", Foreground = FgB, Cursor = Cursors.Hand,
                    };
                    cap.Click += (_, _) => { ScreenToolsService.CaptureToFolder(); RefreshNow(); };
                    Grid.SetColumn(cap, 1);
                    bar.Children.Add(chips); bar.Children.Add(cap);
                    SectionBody.Children.Add(bar);
                    var status = new TextBlock { Text = "Đang tải ảnh…", Foreground = MutedB, FontSize = 12, Margin = new Thickness(0, 2, 0, 2) };
                    var wrap = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
                    SectionBody.Children.Add(status);
                    SectionBody.Children.Add(wrap);
                    _ = LoadShotsAsync(wrap, status, _renderEpoch);
                    break;
                }
            case "Music":
                BuildMusicWidget();
                break;
            case "Shelf":
                {
                    var entries = new List<(long id, string name, string path, bool ok, long added, string grp)>();
                    using (var doc = JsonDocument.Parse(CoreNative.Call("shelf.list")))
                    {
                        foreach (var it in doc.RootElement.EnumerateArray())
                        {
                            long id = it.TryGetProperty("id", out var i) ? i.GetInt64() : 0;
                            string nm = it.GetProperty("name").GetString() ?? "";
                            string pth = it.GetProperty("path").GetString() ?? "";
                            bool ok = it.GetProperty("exists").GetBoolean();
                            long added = it.TryGetProperty("addedAt", out var a) && a.ValueKind == JsonValueKind.Number ? a.GetInt64() : 0;
                            string grp = it.TryGetProperty("grp", out var g) ? (g.GetString() ?? "") : "";
                            entries.Add((id, nm, pth, ok, added, grp));
                            if (entries.Count >= 30) break;
                        }
                    }
                    if (entries.Count == 0) { AddLine("Kệ trống", 12, true); break; }
                    foreach (var (id, nm, pth, ok, added, grp) in entries)
                    {
                        string op = pth;
                        bool isDir = ok && System.IO.Directory.Exists(pth);
                        var card = new Border
                        {
                            Background = (Brush)Application.Current.Resources["CardBrush"],
                            CornerRadius = new CornerRadius(7),
                            Margin = new Thickness(0, 2, 0, 2),
                        };
                        var stack = new StackPanel();
                        var row = new Grid();
                        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                        var nameBtn = new Button
                        {
                            Style = (Style)Resources["PillCardBtn"],
                            Content = (!ok ? "\uE783 " : isDir ? "\uE8B7 " : ExtGlyph(nm) + " ") + (nm.Length > 30 ? nm[..30] + "…" : nm),
                            FontFamily = new FontFamily("Segoe UI Variable Text"),
                            HorizontalContentAlignment = HorizontalAlignment.Left,
                            Foreground = ok ? FgB : MutedB,
                            Cursor = ok ? Cursors.Hand : Cursors.Arrow,
                            IsEnabled = ok,
                            ToolTip = isDir ? "Mở thư mục" : "Chọn ứng dụng để mở",
                        };
                        if (isDir) nameBtn.Click += (_, _) => OpenShell(op); else nameBtn.Click += (_, _) => OpenWithDialog(op);
                        var quickBtn = new Button
                        {
                            Style = (Style)Resources["PillIconBtn"],
                            Content = "\uE8A7", // OpenInNewWindow / ↗ glyph
                            FontFamily = new FontFamily("Segoe MDL2 Assets"),
                            FontSize = 13,
                            Width = 28,
                            Height = 26,
                            Margin = new Thickness(4, 0, 0, 0),
                            Foreground = ok ? FgB : MutedB,
                            Cursor = ok ? Cursors.Hand : Cursors.Arrow,
                            IsEnabled = ok,
                            ToolTip = isDir ? "Mở thư mục" : "Mở bằng app mặc định",
                        };
                        Grid.SetColumn(quickBtn, 1);
                        quickBtn.Click += (_, _) => OpenShell(op);
                        var delBtn = new Button
                        {
                            Style = (Style)Resources["PillIconBtn"],
                            Content = "\uE74D", // Delete glyph
                            FontFamily = new FontFamily("Segoe MDL2 Assets"),
                            FontSize = 13,
                            Width = 28,
                            Height = 26,
                            Margin = new Thickness(4, 0, 0, 0),
                            Foreground = MutedB,
                            Cursor = Cursors.Hand,
                            ToolTip = "Xóa khỏi kệ (không xóa file gốc)",
                        };
                        Grid.SetColumn(delBtn, 2);
                        long sid = id;
                        delBtn.Click += (_, _) => { CoreNative.Call("shelf.delete", JsonSerializer.Serialize(new { id = sid })); RefreshNow(); };
                        row.Children.Add(nameBtn);
                        row.Children.Add(quickBtn);
                        row.Children.Add(delBtn);
                        stack.Children.Add(row);
                        // Meta line: size · date added · group (real data via FileInfo + addedAt).
                        var parts = new List<string>();
                        try
                        {
                            if (isDir)
                            {
                                int n = System.IO.Directory.GetFileSystemEntries(pth).Length;
                                parts.Add(n + (n == 1 ? " mục" : " mục"));
                            }
                            else if (ok) { var fi = new System.IO.FileInfo(pth); if (fi.Exists) parts.Add(HumanSize(fi.Length)); }
                        }
                        catch { }
                        if (added > 0) parts.Add(DateTimeOffset.FromUnixTimeMilliseconds(added).LocalDateTime.ToString("dd/MM HH:mm"));
                        if (!string.IsNullOrEmpty(grp)) parts.Add(grp);
                        if (!ok) parts.Add("mất file");
                        if (parts.Count > 0)
                            stack.Children.Add(new TextBlock { Text = string.Join("  ·  ", parts), FontSize = 10.5, Foreground = MutedB, Margin = new Thickness(8, 0, 8, 4), TextTrimming = TextTrimming.CharacterEllipsis });
                        card.Child = stack;
                        SectionBody.Children.Add(card);
                    }
                    break;
                }
            default:
                AddLine(name, 14, false);
                break;
        }
    }

    private static Brush FgB => (Brush)Application.Current.Resources["FgBrush"];

    private static Brush MutedB => (Brush)Application.Current.Resources["MutedBrush"];
    private static Brush AccentB => (Brush)Application.Current.Resources["AccentBrush"];

    // Last rendered value per gauge label, so re-renders animate the fill smoothly instead of snapping.
    private readonly Dictionary<string, double> _gaugePrev = new();
    private void AddGauge(string label, double pct, string value)
    {
        pct = Math.Clamp(pct, 0, 100);
        double from = _gaugePrev.TryGetValue(label, out var p) ? p : 0;
        _gaugePrev[label] = pct;
        var sp = new StackPanel { Margin = new Thickness(0, 3, 0, 3) };
        var top = new Grid();
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.Children.Add(new TextBlock { Text = label, Foreground = MutedB, FontSize = 12 });
        var v = new TextBlock { Text = value, Foreground = FgB, FontSize = 12, HorizontalAlignment = HorizontalAlignment.Right };
        Grid.SetColumn(v, 1);
        top.Children.Add(v);
        sp.Children.Add(top);
        var bar = new ProgressBar
        {
            Style = (Style)Resources["PillProgressBar"],
            Value = from,
            Maximum = 100,
            Height = 6,
            Margin = new Thickness(0, 3, 0, 0),
            Foreground = AccentB,
        };
        bar.BeginAnimation(System.Windows.Controls.Primitives.RangeBase.ValueProperty,
            new DoubleAnimation(pct, TimeSpan.FromMilliseconds(500)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        sp.Children.Add(bar);
        SectionBody.Children.Add(sp);
    }

    private StackPanel BuildEqualizer(bool playing)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Bottom, Height = 30, Margin = new Thickness(8, 0, 0, 0) };
        double[] hs = { 12, 26, 8, 20, 14, 28, 10 };
        double[] ds = { 0.6, 0.85, 0.5, 0.75, 0.65, 0.9, 0.55 };
        var grey = (Brush)Application.Current.Resources["MutedBrush"];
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
            if (playing) _eqBars.Add(bar);
        }
        return sp;
    }

    private void BuildMusicWidget()
    {
        string title = "", artist = "", status = "";
        bool playing = false;
        bool internalSrc = false;
        if (MusicPlayer.UsingYouTube || !string.IsNullOrEmpty(MusicPlayer.CurrentName))
        {
            title = MusicPlayer.Title; artist = MusicPlayer.Artist;
            playing = MusicPlayer.IsPlaying;
            internalSrc = true;
            status = playing ? (MusicPlayer.UsingYouTube ? "YouTube Music · đang phát" : "NEXORA · đang phát")
                             : (MusicPlayer.UsingYouTube ? "YouTube Music · tạm dừng" : "NEXORA · tạm dừng");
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

        if (string.IsNullOrEmpty(title))
        {
            if (YtmClient.Session is not { HasAuth: true })
            {
                var login = new Button
                {
                    Style = (Style)Resources["PillCardBtn"],
                    Content = "Đăng nhập YouTube Music",
                    Foreground = FgB, Cursor = Cursors.Hand, HorizontalAlignment = HorizontalAlignment.Stretch,
                    Margin = new Thickness(0, 2, 0, 2), Padding = new Thickness(10, 8, 10, 8),
                };
                login.Click += (_, _) =>
                {
                    try
                    {
                        var w = new YtmLoginWindow { Owner = this };
                        if (w.ShowDialog() == true) { RenderSection(); }
                    }
                    catch { }
                };
                SectionBody.Children.Add(login);
                return;
            }
            AddLine("Không có gì đang phát", 12, true); return;
        }

        if (IsVertical)
        {
            // Side dock: stack vertically to fit the narrow bar.
            var artV = BuildArt(64, 10, 26);
            artV.HorizontalAlignment = HorizontalAlignment.Center;
            artV.Margin = new Thickness(0, 2, 0, 8);
            SectionBody.Children.Add(artV);
            SectionBody.Children.Add(new TextBlock { Text = title, Foreground = FgB, FontSize = 14, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, MaxWidth = 180 });
            if (!string.IsNullOrEmpty(artist))
                SectionBody.Children.Add(new TextBlock { Text = artist, Foreground = MutedB, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, TextAlignment = TextAlignment.Center, MaxWidth = 180 });
            SectionBody.Children.Add(new TextBlock { Text = status, Foreground = MutedB, FontSize = 11.5, TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 2, 0, 0) });
            var eqWrap = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 0) };
            eqWrap.Children.Add(BuildEqualizer(playing));
            SectionBody.Children.Add(eqWrap);
        }
        else
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            var art = BuildArt(44, 8, 20);
            art.Margin = new Thickness(0, 0, 10, 0);
            var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, MaxWidth = 190 };
            info.Children.Add(new TextBlock { Text = title, Foreground = FgB, FontSize = 14, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
            if (!string.IsNullOrEmpty(artist))
                info.Children.Add(new TextBlock { Text = artist, Foreground = MutedB, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis });
            info.Children.Add(new TextBlock { Text = status, Foreground = MutedB, FontSize = 11.5 });
            row.Children.Add(art);
            row.Children.Add(info);
            row.Children.Add(BuildEqualizer(playing));
            SectionBody.Children.Add(row);
        }

        if (internalSrc)
        {
            // Seek bar: now ─ slider ─ total. Dragging pauses live updates; release seeks.
            var seek = new System.Windows.Controls.Slider { Minimum = 0, Maximum = 1, Margin = new Thickness(2, 8, 2, 2), IsMoveToPointEnabled = true };
            var now = new TextBlock { Text = "0:00", FontSize = 11.5, Foreground = MutedB, VerticalAlignment = VerticalAlignment.Center, MinWidth = 30 };
            var total = new TextBlock { Text = "--:--", FontSize = 11.5, Foreground = MutedB, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right, MinWidth = 30, TextAlignment = TextAlignment.Right };
            seek.PreviewMouseLeftButtonDown += (_, _) => _mDragging = true;
            seek.PreviewMouseLeftButtonUp += (_, _) => { if (_mDragging) { _mDragging = false; try { MusicPlayer.Seek(seek.Value); } catch { } } };
            seek.LostMouseCapture += (_, _) => { if (_mDragging) { _mDragging = false; try { MusicPlayer.Seek(seek.Value); } catch { } } };
            var seekRow = new Grid();
            seekRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            seekRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            seekRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(now, 0); Grid.SetColumn(seek, 1); Grid.SetColumn(total, 2);
            seekRow.Children.Add(now); seekRow.Children.Add(seek); seekRow.Children.Add(total);
            SectionBody.Children.Add(seekRow);
            _mSeek = seek; _mNow = now; _mTotal = total; UpdateMusicSeek();

            // Transport: shuffle · prev · play/pause · next · repeat.
            var ctl = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 4, 0, 0) };
            Button MB(string glyph, double fs, string tip, RoutedEventHandler act) => new Button
            {
                Style = (Style)Resources["PillIconBtn"], Content = glyph, FontFamily = new FontFamily("Segoe MDL2 Assets"),
                FontSize = fs, Width = fs > 16 ? 40 : 32, Height = fs > 16 ? 40 : 32, Margin = new Thickness(4, 0, 4, 0),
                Cursor = Cursors.Hand, ToolTip = tip, Foreground = FgB,
            };
            var shuffle = MB("\uE8B1", 14, "Phát ngẫu nhiên", null);
            shuffle.Foreground = MusicPlayer.Shuffle ? AccentB : MutedB;
            shuffle.Click += (_, _) => { MusicPlayer.Shuffle = !MusicPlayer.Shuffle; RenderSection(); };
            var prev = MB("\uE892", 15, "Bài trước", null); prev.Click += (_, _) => { MusicPlayer.Prev(); };
            var play = MB(playing ? "\uE769" : "\uE768", 18, playing ? "Tạm dừng" : "Phát", null);
            play.Click += (_, _) => { MusicPlayer.Toggle(); RenderSection(); Animate(ExpSize.w, ExpandedLength()); };
            var next = MB("\uE893", 15, "Bài kế", null); next.Click += (_, _) => { MusicPlayer.Next(); };
            var rep = MusicPlayer.Repeat;
            var repeat = MB(rep == MusicPlayer.RepeatMode.One ? "\uE8ED" : "\uE8EE", 14, "Lặp lại", null);
            repeat.Foreground = rep == MusicPlayer.RepeatMode.Off ? MutedB : AccentB;
            repeat.Click += (_, _) => { MusicPlayer.Repeat = MusicPlayer.Repeat switch { MusicPlayer.RepeatMode.Off => MusicPlayer.RepeatMode.All, MusicPlayer.RepeatMode.All => MusicPlayer.RepeatMode.One, _ => MusicPlayer.RepeatMode.Off }; RenderSection(); };
            ctl.Children.Add(shuffle); ctl.Children.Add(prev); ctl.Children.Add(play); ctl.Children.Add(next); ctl.Children.Add(repeat);
            SectionBody.Children.Add(ctl);
        }
        else
        {
            AddLine("Nguồn ngoài", 10, true);
        }
    }

    /// Rounded album-art tile; falls back to a music-note glyph when there is no real cover.
    private Border BuildArt(double size, double radius, double glyphSize)
    {
        var b = new Border
        {
            Width = size, Height = size, CornerRadius = new CornerRadius(radius),
            ClipToBounds = true, Background = AccentB,
        };
        var art = MusicPlayer.Art;
        if (art is not null)
            b.Background = new ImageBrush(art) { Stretch = Stretch.UniformToFill };
        else
            b.Child = new TextBlock { Text = "\uEC4F", FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = glyphSize, Foreground = (Brush)FindResource("OnAccentBrush"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        return b;
    }

    /// Copy a clipboard entry back to the OS clipboard and flash a check on the button.
    private void CopyClip(string text, Button b)
    {
        object orig = b.Content;
        try { System.Windows.Clipboard.SetDataObject(text, true); b.Content = "\uE73E"; } // ✓ check
        catch { b.Content = "\uEA39"; } // error glyph
        var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1000) };
        t.Tick += (_, _) => { t.Stop(); b.Content = orig; };
        t.Start();
    }

    /// Enumerate + decode thumbnails off the UI thread so the pill opens instantly, then pop cells in.
    /// Aborts (without touching the tree) if a newer RenderSection has superseded this load.
    private async Task LoadShotsAsync(WrapPanel wrap, TextBlock status, int epoch)
    {
        var all = await Task.Run(() => ScreenToolsService.List(80));
        if (epoch != _renderEpoch) return;
        long nowMs = CoreNative.NowUnixMs();
        var local = DateTimeOffset.FromUnixTimeMilliseconds(nowMs).LocalDateTime;
        long todayStart = new DateTimeOffset(local.Year, local.Month, local.Day, 0, 0, 0, TimeZoneInfo.Local.GetUtcOffset(local)).ToUnixTimeMilliseconds();
        long weekStart = todayStart - 6L * 86400000L;
        IEnumerable<ShotInfo> q = all;
        if (_shotFilter == 1) q = all.Where(x => x.ModifiedMs >= todayStart);
        else if (_shotFilter == 2) q = all.Where(x => x.ModifiedMs >= weekStart);
        var shots = q.Take(16).ToList();
        if (shots.Count == 0) { status.Text = all.Count == 0 ? "Chưa có ảnh" : "Không có ảnh trong bộ lọc"; return; }
        status.Text = $"{shots.Count} ảnh";
        foreach (var s in shots)
        {
            var img = await Task.Run(() => ScreenToolsService.Thumb(s.Path, 240));
            if (epoch != _renderEpoch) return; // section changed → stop
            if (img is null) continue;
            wrap.Children.Add(BuildShotCell(img, s.Path, s.Name, s.ModifiedMs));
        }
        if (wrap.Children.Count == 0 && epoch == _renderEpoch) status.Text = "Không đọc được ảnh";
    }

    private Border MakeShotChip(string label, bool active)
    {
        return new Border
        {
            CornerRadius = new CornerRadius(11),
            Padding = new Thickness(10, 3, 10, 3),
            Margin = new Thickness(0, 0, 6, 0),
            Cursor = Cursors.Hand,
            Background = active ? (Brush)Application.Current.Resources["AccentBrush"] : (Brush)Application.Current.Resources["NavSelBrush"],
            Child = new TextBlock
            {
                Text = label,
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = active ? (Brush)Application.Current.Resources["OnAccentBrush"] : FgB,
            },
        };
    }

    private Border BuildShotCell(ImageSource src, string path, string name, long modifiedMs)
    {
        var pic = new Image { Source = src, Width = 118, Height = 86, Stretch = Stretch.UniformToFill };
        var cell = new Border
        {
            Width = 118,
            Height = 86,
            Margin = new Thickness(0, 0, 6, 6),
            CornerRadius = new CornerRadius(7),
            Background = (Brush)Application.Current.Resources["CardBrush"],
            Clip = new RectangleGeometry(new Rect(0, 0, 118, 86), 7, 7),
            Cursor = Cursors.Hand,
            ToolTip = name,
        };
        var grid = new Grid();
        grid.Children.Add(pic);
        if (modifiedMs > 0)
        {
            string dt = DateTimeOffset.FromUnixTimeMilliseconds(modifiedMs).LocalDateTime.ToString("dd/MM HH:mm");
            var badge = new Border
            {
                VerticalAlignment = VerticalAlignment.Bottom,
                HorizontalAlignment = HorizontalAlignment.Left,
                Background = new SolidColorBrush(Color.FromArgb(150, 0, 0, 0)),
                Padding = new Thickness(5, 1, 6, 2),
                CornerRadius = new CornerRadius(0, 6, 0, 0),
                Child = new TextBlock { Text = dt, FontSize = 9.5, Foreground = Brushes.White },
            };
            grid.Children.Add(badge);
        }
        cell.Child = grid;
        cell.MouseLeftButtonUp += (_, ev) => { ev.Handled = true; OpenShell(path); };
        var st = new ScaleTransform(1, 1);
        cell.RenderTransform = st;
        cell.RenderTransformOrigin = new Point(0.5, 0.5);
        cell.MouseEnter += (_, _) => { st.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1.06, TimeSpan.FromMilliseconds(120))); st.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1.06, TimeSpan.FromMilliseconds(120))); };
        cell.MouseLeave += (_, _) => { st.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(120))); st.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(120))); };
        return cell;
    }

    /// Map a filename extension to a Segoe MDL2 glyph (folder/photo/music/video/page).
    private static string ExtGlyph(string name)
    {
        string ext = System.IO.Path.GetExtension(name ?? "").TrimStart('.').ToLowerInvariant();
        switch (ext)
        {
            case "png": case "jpg": case "jpeg": case "gif": case "bmp": case "webp": case "heic": case "tif": case "tiff": return "\uE91B"; // Photo
            case "mp3": case "wav": case "flac": case "m4a": case "aac": case "ogg": case "opus": case "wma": return "\uEC4F"; // Music
            case "mp4": case "mkv": case "avi": case "mov": case "webm": case "wmv": case "flv": return "\uE714"; // Video
            case "zip": case "rar": case "7z": case "tar": case "gz": return "\uE8B7"; // Archive/Folder-ish
            case "exe": case "msi": case "appx": return "\uE7FC"; // Install
            case "": return "\uE8B7"; // no extension → folder
            default: return "\uE8A5"; // Page/document
        }
    }

    /// Human-readable byte size (B/KB/MB/GB).
    private static string HumanSize(long bytes)
    {
        if (bytes < 1024) return bytes + " B";
        double kb = bytes / 1024.0; if (kb < 1024) return kb.ToString("0.#") + " KB";
        double mb = kb / 1024.0; if (mb < 1024) return mb.ToString("0.#") + " MB";
        return (mb / 1024.0).ToString("0.##") + " GB";
    }

    /// Open a file with its Windows default handler (Photos, Word, …).
    private static void OpenShell(string path)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true }); }
        catch { }
    }

    /// Show the Windows "Open with / Pick an app" chooser (same as Explorer). Uses the Shell.Application
    /// "openas" verb — the classic `rundll32 shell32.dll,OpenAs_RunDLL` is a silent no-op on Windows 11.
    /// Runs on the UI (STA) thread; falls back to the default handler if anything fails.
    private static void OpenWithDialog(string path)
    {
        if (string.IsNullOrEmpty(path) || !System.IO.File.Exists(path)) { OpenShell(path); return; }
        try
        {
            Type? t = Type.GetTypeFromProgID("Shell.Application");
            if (t is null) { OpenShell(path); return; }
            object shellObj = Activator.CreateInstance(t)!;
            try
            {
                dynamic shell = shellObj;
                string? dir = System.IO.Path.GetDirectoryName(path);
                string file = System.IO.Path.GetFileName(path);
                dynamic folder = shell.Namespace(dir);
                if (folder is not null)
                {
                    dynamic item = folder.ParseName(file);
                    if (item is not null) { item.InvokeVerb("openas"); return; }
                }
                OpenShell(path); // couldn't resolve the item → at least open with default
            }
            finally { System.Runtime.InteropServices.Marshal.ReleaseComObject(shellObj); }
        }
        catch { OpenShell(path); } // picker couldn't launch → still open with the default handler
    }

    private void AddLine(string text, double size, bool muted)
    {
        SectionBody.Children.Add(new TextBlock
        {
            Text = text,
            FontSize = size * 1.12,
            Margin = new Thickness(0, 2.5, 0, 2.5),
            TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = muted ? (Brush)Application.Current.Resources["MutedBrush"] : (Brush)Application.Current.Resources["FgBrush"],
        });
    }

    // "x phút/giờ trước" from a unix-ms timestamp (for the notification list).
    private static string Ago(long msUtc)
    {
        var d = DateTimeOffset.Now - DateTimeOffset.FromUnixTimeMilliseconds(msUtc).LocalDateTime;
        if (d.TotalMinutes < 1) return "vừa xong";
        if (d.TotalHours < 1) return $"{(int)d.TotalMinutes}p trước";
        if (d.TotalDays < 1) return $"{(int)d.TotalHours}h trước";
        return $"{(int)d.TotalDays} ngày trước";
    }

    private void RefreshNow() { RenderSection(); Animate(ExpSize.w, ExpandedLength()); }

    // A compact card row: leading slot + a text stack + trailing slot, with an optional whole-row click.
    private Border MakeRow(UIElement lead, string title, string sub, UIElement trail, Action onClick)
    {
        var g = new Grid { Margin = new Thickness(8, 5, 8, 5) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        if (lead != null) { Grid.SetColumn(lead, 0); g.Children.Add(lead); }
        var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(lead != null ? 8 : 0, 0, 4, 0) };
        sp.Children.Add(new TextBlock { Text = title, FontSize = 13.5, FontWeight = FontWeights.SemiBold, Foreground = FgB, TextTrimming = TextTrimming.CharacterEllipsis });
        if (!string.IsNullOrEmpty(sub)) sp.Children.Add(new TextBlock { Text = sub, FontSize = 12, Foreground = MutedB, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 1, 0, 0) });
        Grid.SetColumn(sp, 1); g.Children.Add(sp);
        if (trail != null) { Grid.SetColumn(trail, 2); g.Children.Add(trail); }
        var card = new Border { Background = (Brush)Application.Current.Resources["CardBrush"], CornerRadius = new CornerRadius(8), Child = g, Margin = new Thickness(0, 2, 0, 2) };
        if (onClick != null) { card.Child = g; var btn = new Button { Style = (Style)Resources["PillCardBtn"], Content = g, Padding = new Thickness(0), HorizontalContentAlignment = HorizontalAlignment.Stretch, Cursor = Cursors.Hand }; card.Child = btn; btn.Click += (_, _) => onClick(); }
        return card;
    }

    private void BuildNotifWidget()
    {
        var items = new List<(long id, string source, string title, string body, long created, bool read)>();
        using (var doc = JsonDocument.Parse(CoreNative.Call("notifications.list")))
            foreach (var n in doc.RootElement.EnumerateArray())
            {
                items.Add((n.GetProperty("id").GetInt64(),
                    n.TryGetProperty("source", out var so) ? (so.GetString() ?? "") : "",
                    n.GetProperty("title").GetString() ?? "",
                    n.TryGetProperty("body", out var b) ? (b.GetString() ?? "") : "",
                    n.GetProperty("createdAt").GetInt64(), n.GetProperty("read").GetBoolean()));
                if (items.Count >= 30) break;
            }
        int unread = items.Count(x => !x.read);
        if (items.Count == 0) { AddLine("Không có thông báo", 12, true); return; }

        var head = new Grid { Margin = new Thickness(0, 0, 0, 2) };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.Children.Add(new TextBlock { Text = unread > 0 ? $"{unread} chưa đọc" : "Tất cả đã đọc", FontSize = 12, Foreground = MutedB, VerticalAlignment = VerticalAlignment.Center });
        if (unread > 0)
        {
            var all = new Button { Style = (Style)Resources["PillIconBtn"], Content = "Đọc hết", FontFamily = new FontFamily("Segoe UI"), FontSize = 11, Height = 24, Padding = new Thickness(8, 0, 8, 0), Foreground = FgB, Cursor = Cursors.Hand, ToolTip = "Đánh dấu tất cả đã đọc" };
            Grid.SetColumn(all, 1); all.Click += (_, _) => { CoreNative.Call("notifications.readAll", "{}"); RefreshNow(); };
            head.Children.Add(all);
        }
        SectionBody.Children.Add(head);

        // Gom nhóm theo app nguồn; nhóm chưa đọc / hoạt động mới nhất nổi lên đầu, trong nhóm xếp mới nhất trước.
        var groups = items
            .GroupBy(x => string.IsNullOrWhiteSpace(x.source) ? "Khác" : x.source)
            .Select(g => new { Key = g.Key, Unread = g.Count(x => !x.read), Latest = g.Max(x => x.created), Rows = g.OrderByDescending(x => x.created).ToList() })
            .OrderByDescending(g => g.Unread > 0)
            .ThenByDescending(g => g.Latest)
            .ToList();
        foreach (var grp in groups)
        {
            int gUnread = grp.Unread;
            var gh = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(2, 6, 0, 2) };
            gh.Children.Add(new TextBlock { Text = "\uE7C7", FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 11, Foreground = MutedB, VerticalAlignment = VerticalAlignment.Center });
            gh.Children.Add(new TextBlock { Text = "  " + grp.Key.ToUpperInvariant() + (gUnread > 0 ? $"  ·  {gUnread} mới" : ""), FontSize = 10.5, FontWeight = FontWeights.SemiBold, Foreground = MutedB, VerticalAlignment = VerticalAlignment.Center });
            SectionBody.Children.Add(gh);
            foreach (var (id, _, title, body, created, read) in grp.Rows)
            {
                long cid = id; bool rd = read;
                var dot = new Ellipse { Width = 7, Height = 7, VerticalAlignment = VerticalAlignment.Center, Fill = rd ? (Brush)Application.Current.Resources["BorderBrush"] : (Brush)Application.Current.Resources["AccentBrush"], Margin = new Thickness(2, 0, 0, 0) };
                var x = new Button { Style = (Style)Resources["PillIconBtn"], Content = "\uE711", FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 12, Width = 26, Height = 24, Foreground = MutedB, Cursor = Cursors.Hand, ToolTip = "Ẩn" };
                x.Click += (_, _) => { CoreNative.Call("notifications.dismiss", $"{{\"id\":{cid}}}"); RefreshNow(); };
                Action act = () => { if (!rd) CoreNative.Call("notifications.markRead", $"{{\"id\":{cid}}}"); RefreshNow(); };
                SectionBody.Children.Add(MakeRow(dot, title, (string.IsNullOrEmpty(body) ? "" : body + " · ") + Ago(created), x, act));
            }
        }
    }

    private void BuildTasksWidget()
    {
        var items = new List<(long id, string title, bool done, long? due)>();
        using (var doc = JsonDocument.Parse(CoreNative.Call("tasks.list")))
            foreach (var t in doc.RootElement.EnumerateArray())
            {
                long? due = t.TryGetProperty("dueAt", out var d) && d.ValueKind == JsonValueKind.Number ? d.GetInt64() : null;
                items.Add((t.GetProperty("id").GetInt64(), t.GetProperty("title").GetString() ?? "", t.GetProperty("done").GetBoolean(), due));
            }
        int total = items.Count, doneCount = items.Count(x => x.done), open = total - doneCount;
        if (total == 0) { AddLine("Chưa có việc nào", 12, true); return; }
        long nowMs = CoreNative.NowUnixMs();
        int overdueCount = items.Count(x => !x.done && x.due.HasValue && x.due.Value < nowMs);
        // Sắp: việc quá hạn → việc có hạn gần → việc không hạn → việc đã xong (xuống cuối).
        items = items
            .OrderBy(x => x.done ? 1 : 0)
            .ThenBy(x => (!x.done && x.due.HasValue && x.due.Value < nowMs) ? 0 : 1)
            .ThenBy(x => x.due ?? long.MaxValue)
            .ToList();

        // Header + progress bar (done/total, real counts).
        var head = new TextBlock { Text = $"Hoàn thành {doneCount}/{total} · còn {open} việc" + (overdueCount > 0 ? $" · {overdueCount} quá hạn" : ""), FontSize = 12, Foreground = MutedB, Margin = new Thickness(0, 0, 0, 4) };
        SectionBody.Children.Add(head);
        double fracp = total > 0 ? doneCount * 100.0 / total : 0;
        var ptrack = new Grid { Height = 6, Margin = new Thickness(0, 0, 0, 8) };
        ptrack.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(fracp, GridUnitType.Star) });
        ptrack.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(100 - fracp, GridUnitType.Star) });
        ptrack.Background = (Brush)Application.Current.Resources["TrackBrush"];
        var pfill = new Border { CornerRadius = new CornerRadius(3), Background = (Brush)Application.Current.Resources["AccentBrush"] };
        Grid.SetColumn(pfill, 0);
        ptrack.Children.Add(pfill);
        SectionBody.Children.Add(ptrack);

        foreach (var (id, title, done, due) in items.Take(20))
        {
            long tid = id; bool dn = done;
            bool overdue = !done && due.HasValue && due.Value < nowMs;
            var box = new Border { Width = 18, Height = 18, CornerRadius = new CornerRadius(5), BorderThickness = new Thickness(1.5), VerticalAlignment = VerticalAlignment.Center, BorderBrush = dn ? (Brush)Application.Current.Resources["AccentBrush"] : MutedB, Background = dn ? (Brush)Application.Current.Resources["AccentBrush"] : Brushes.Transparent, Child = dn ? new TextBlock { Text = "\u2713", FontSize = 12, FontWeight = FontWeights.Bold, Foreground = (Brush)Application.Current.Resources["OnAccentBrush"], HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } : null };
            string sub = due.HasValue
                ? (overdue ? "Quá hạn · " : "Hạn: ") + DateTimeOffset.FromUnixTimeMilliseconds(due.Value).LocalDateTime.ToString("dd/MM HH:mm")
                : null;
            Action act = () => { CoreNative.Call("tasks.toggle", $"{{\"id\":{tid}}}"); RefreshNow(); };
            var row = MakeRow(box, title, sub, null, act);
            if (row.Child is Button bb && bb.Content is Grid gg && gg.Children.Count > 1 && gg.Children[1] is StackPanel stp && stp.Children.Count > 0)
            {
                if (dn && stp.Children[0] is TextBlock tb0) tb0.TextDecorations = TextDecorations.Strikethrough;
                if (overdue && stp.Children.Count > 1 && stp.Children[1] is TextBlock tbSub)
                { tbSub.Foreground = (Brush)Application.Current.Resources["AccentBrush"]; tbSub.FontWeight = FontWeights.SemiBold; }
            }
            SectionBody.Children.Add(row);
        }
    }

    private static string FormatUptime(ulong secs)
    {
        var ts = TimeSpan.FromSeconds(secs);
        return ts.TotalDays >= 1 ? $"{(int)ts.TotalDays} ngày {ts.Hours}h" : $"{ts.Hours}h {ts.Minutes}m";
    }

    private void Animate(double w, double h)
    {
        var ease = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.34 };
        var dur = TimeSpan.FromMilliseconds(320);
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
