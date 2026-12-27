using System;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace Nexora.App;

public partial class DashboardWindow : Window
{
    private static Brush Fg => (Brush)Application.Current.Resources["FgBrush"];
    private static Brush Muted => (Brush)Application.Current.Resources["MutedBrush"];
    private static Brush CardBg => (Brush)Application.Current.Resources["CardBrush"];
    private static Brush Hover => (Brush)Application.Current.Resources["HoverBrush"];
    private static Brush Track => (Brush)Application.Current.Resources["TrackBrush"];

    // Dynamic resource reference for code-built elements, so their colour follows a live
    // theme switch even when Theme.Apply swaps the brush object (a captured snapshot would go stale).
    private static void Ref(FrameworkElement e, DependencyProperty p, string key) => e.SetResourceReference(p, key);

    public DashboardWindow()
    {
        InitializeComponent();
        foreach (var btn in new FrameworkElement[] { MExpandBtn, MPrevBtn, MPlayBtn, MNextBtn, MShuffle, MRepeat, NPPrevBtn, NPPlayBtn, NPNextBtn, NPShuffle, NPRepeat, SleepBtn, KaraokeBtn, ImmersiveBtn })
            PressFx(btn, 0.9);
        UpdateRepeatUI();
        for (int h = 0; h < 24; h++) ReminderTime.Items.Add($"{h:00}:00");
        ReminderTime.SelectedIndex = Math.Min(23, DateTime.Now.Hour + 1);
        ReminderDate.SelectedDate = DateTime.Today;
        PreviewKeyDown += Dash_PreviewKeyDown;
        Loaded += (_, _) => { YtmClient.Session ??= YtmSession.Load(); UpdateLoginBtn(); EnsureAccount(); ApplyModuleVisibility(); Show("overview");
            if (Settings.Bool("music_immersive", false) && ModuleManager.IsEnabled("music")) ToggleImmersive(true); };
        ModuleManager.Changed += OnModulesChanged;
        Theme.Changed += OnThemeChanged;
        YtmClient.SessionChanged += OnSessionChanged;
        Closed += OnDashClosed;
    }

    private void OnModulesChanged() => Dispatcher.Invoke(ApplyModuleVisibility);
    private void OnThemeChanged() => Dispatcher.Invoke(() =>
    {
        ApplyTitleBar(); ResetBackdrop(); Show(_page);
        // Lyrics/karaoke build their own per-line brushes from a colour snapshot, so they
        // must be rebuilt on a theme switch or their text keeps the old (now invisible) colour.
        _lastLine = -2; RenderLyrics();
        if (NowPlaying.Visibility == Visibility.Visible) UpdateNowPlaying();
        if (KaraokeView.Visibility == Visibility.Visible) BuildKaraoke();
    });
    private void OnSessionChanged() => Dispatcher.Invoke(() =>
    {
        UpdateLoginBtn();
        UpdateYtAccountUi();
        _likedRequested = false; // new account → reload the liked set on next YouTube play
        _heartQueriedFor = "";   // re-sync the heart from next for the new account
        if (_page == "music") { _homeLoaded = false; _allShown.Clear(); _ = LoadHome(); }
    });
    private void OnMusicFailed(string msg) => Dispatcher.BeginInvoke(() => SetStatus(msg));
    private void OnLyricsChanged() => Dispatcher.BeginInvoke(() =>
    {
        _lastLine = -2;
        RenderLyrics();
        if (NowPlaying.Visibility == Visibility.Visible) UpdateNowPlaying();
        if (KaraokeView.Visibility == Visibility.Visible) BuildKaraoke();
    });
    private void OnDashClosed(object? sender, EventArgs e)
    {
        ModuleManager.Changed -= OnModulesChanged;
        Theme.Changed -= OnThemeChanged;
        YtmClient.SessionChanged -= OnSessionChanged;
        if (_musicSubscribed)
        {
            _musicSubscribed = false;
            MusicPlayer.Changed -= UpdateMusicUi;
            MusicPlayer.Failed -= OnMusicFailed;
            MusicPlayer.LyricsChanged -= OnLyricsChanged;
        }
        if (_vizHooked) { System.Windows.Media.CompositionTarget.Rendering -= Viz_Render; _vizHooked = false; }
        if (_kHooked) { System.Windows.Media.CompositionTarget.Rendering -= Karaoke_Tick; _kHooked = false; }
        _autoRefresh?.Stop();
        _suggestTimer?.Stop();
        try { ExitFs(); } catch { }
    }

    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int val, int size);

    /// Dark immersive title bar so the caption matches the theme instead of the OS accent (was red).
    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        try
        {
            var wa = SystemParameters.WorkArea;
            MaxHeight = wa.Height; MaxWidth = wa.Width;
            if (Height > wa.Height - 16) Height = wa.Height - 16;
            if (Width > wa.Width - 16) Width = wa.Width - 16;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Top = Math.Max(wa.Top, Top);
        }
        catch { }
        ApplyTitleBar();
    }

    /// Match the native caption/border to the active theme (was always dark → looked off in light mode)
    /// and round the window corners so it doesn't read as a flat box (DWM, no Mica needed).
    private void ApplyTitleBar()
    {
        try
        {
            var h = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            bool light = Settings.Str("theme", "dark") == "light";
            int dark = light ? 0 : 1;
            DwmSetWindowAttribute(h, 20, ref dark, sizeof(int)); // DWMWA_USE_IMMERSIVE_DARK_MODE
            DwmSetWindowAttribute(h, 19, ref dark, sizeof(int)); // pre-2004 immersive-dark value
            int caption = light ? 0x00F6F4F3 : 0x00141414; // DWMWA_CAPTION_COLOR (COLORREF 0x00BBGGRR)
            DwmSetWindowAttribute(h, 35, ref caption, sizeof(int));
            int border = light ? 0x00DADCE0 : 0x002A2A2A; // DWMWA_BORDER_COLOR
            DwmSetWindowAttribute(h, 34, ref border, sizeof(int));
            int round = 2; // DWMWA_WINDOW_CORNER_PREFERENCE = DWMWCP_ROUND
            DwmSetWindowAttribute(h, 33, ref round, sizeof(int));
        }
        catch { /* older Windows / non-composited: ignore */ }
    }

    // Dashboard nav/page id → feature-module that gates it (infrastructure pages are always visible).
    private static readonly Dictionary<string, string> PageModule = new()
    {
        ["system"] = "system", ["notif"] = "notifications",
        ["prod"] = "productivity", ["reminders"] = "productivity", ["clip"] = "clipboard",
        ["screen"] = "screen-tools", ["music"] = "music", ["shelf"] = "file-shelf",
    };

    /// Hide nav buttons for disabled modules; if the current page is hidden, jump to Overview.
    private void ApplyModuleVisibility()
    {
        void Set(Button b, string page)
        {
            bool vis = !PageModule.TryGetValue(page, out var id) || ModuleManager.IsEnabled(id);
            b.Visibility = vis ? Visibility.Visible : Visibility.Collapsed;
        }
        Set(NavSystem, "system"); Set(NavNotif, "notif");
        Set(NavProd, "prod"); Set(NavReminders, "reminders"); Set(NavClip, "clip");
        Set(NavScreen, "screen"); Set(NavMusic, "music"); Set(NavShelf, "shelf");

        if (PageModule.TryGetValue(_page, out var curId) && !ModuleManager.IsEnabled(curId))
            Show("overview");
        else if (_page == "overview")
            LoadOverview(); // live-refresh cards when a module is toggled while Overview is open
    }

    private void Nav_Click(object sender, RoutedEventArgs e) => Show((string)((Button)sender).Tag);

    public void Navigate(string page) => Show(page);

    private string _page = "overview";
    private void Show(string page)
    {
        _page = page;
        if (_immersive && page != "music") { ToggleImmersive(false); } // immersive is Music-only
        if (page != "music") StopAutoRefresh();
        HighlightNav(page);
        PageOverview.Visibility = On(page, "overview");
        PageSystem.Visibility = On(page, "system");
        PageNotif.Visibility = On(page, "notif");
        PageProd.Visibility = On(page, "prod");
        PageReminders.Visibility = On(page, "reminders");
        PageClip.Visibility = On(page, "clip");
        PageScreen.Visibility = On(page, "screen");
        PageMusic.Visibility = On(page, "music");
        PageShelf.Visibility = On(page, "shelf");
        PageSettings.Visibility = On(page, "settings");
        switch (page)
        {
            case "overview": LoadOverview(); break;
            case "system": LoadSystem(); break;
            case "notif": LoadNotif(); break;
            case "prod": LoadProd(); break;
            case "reminders": LoadReminders(); break;
            case "clip": LoadClip(); break;
            case "screen": LoadScreen(); break;
            case "music": LoadMusic(); break;
            case "shelf": LoadShelf(); break;
            case "settings": LoadSettings(); break;
        }
        SetPageMeta(page);
        AnimatePageIn(page);
    }

    private static Visibility On(string cur, string page) => cur == page ? Visibility.Visible : Visibility.Collapsed;

    private static readonly Dictionary<string, (string title, string sub)> PageMeta = new()
    {
        ["overview"] = ("Overview", "Tổng quan hệ thống & các chức năng đang bật"),
        ["system"] = ("System", "Hiệu năng CPU / RAM / pin & phần cứng thời gian thực"),
        ["notif"] = ("Notifications", "Trung tâm thông báo"),
        ["prod"] = ("Productivity", "Công việc, ghi chú, hẹn giờ & Pomodoro"),
        ["reminders"] = ("Reminders", "Nhắc nhở định kỳ"),
        ["clip"] = ("Clipboard", "Lịch sử clipboard"),
        ["screen"] = ("Screen Tools", "Ảnh chụp màn hình"),
        ["music"] = ("Music", "Trình phát & phương tiện đang chạy"),
        ["shelf"] = ("File Shelf", "Kệ file nhanh"),
        ["settings"] = ("Settings", "Giao diện, chức năng, dữ liệu & phím tắt"),
    };

    private void SetPageMeta(string page)
    {
        if (PageMeta.TryGetValue(page, out var m)) { PageTitle.Text = m.title; PageSubtitle.Text = m.sub; }
    }

    /// Fade + slide the newly-shown page in (nusa-style transition).
    private void AnimatePageIn(string page)
    {
        UIElement? v = page switch
        {
            "overview" => PageOverview, "system" => PageSystem,
            "notif" => PageNotif, "prod" => PageProd, "reminders" => PageReminders,
            "clip" => PageClip, "screen" => PageScreen, "music" => PageMusic,
            "shelf" => PageShelf, "settings" => PageSettings, _ => null,
        };
        if (v is FrameworkElement fe)
        {
            var tt = new TranslateTransform(0, 14);
            fe.RenderTransform = tt;
            fe.BeginAnimation(UIElement.OpacityProperty, null);
            fe.Opacity = 0;
            fe.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(220)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
            tt.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(280)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        }
    }

    private bool _sidebarCollapsed;
    private void ToggleSidebar_Click(object sender, RoutedEventArgs e)
    {
        _sidebarCollapsed = !_sidebarCollapsed;
        double target = _sidebarCollapsed ? 68 : 236;
        SidebarBorder.BeginAnimation(FrameworkElement.WidthProperty,
            new DoubleAnimation(target, TimeSpan.FromMilliseconds(200)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut } });
        foreach (var b in new[] { NavOverview, NavSystem, NavNotif, NavProd, NavReminders, NavClip, NavScreen, NavMusic, NavShelf, NavSettings })
        {
            if (b.Content is StackPanel sp && sp.Children.Count > 1 && sp.Children[1] is UIElement lbl)
                lbl.Visibility = _sidebarCollapsed ? Visibility.Collapsed : Visibility.Visible;
            b.HorizontalContentAlignment = _sidebarCollapsed ? HorizontalAlignment.Center : HorizontalAlignment.Left;
            b.Padding = _sidebarCollapsed ? new Thickness(0, 10, 0, 10) : new Thickness(12, 10, 12, 10);
        }
        BrandGroup.Visibility = _sidebarCollapsed ? Visibility.Collapsed : Visibility.Visible;
        CollapseBtn.HorizontalAlignment = _sidebarCollapsed ? HorizontalAlignment.Center : HorizontalAlignment.Right;
        CollapseBtn.Content = _sidebarCollapsed ? "\uE701" : "\uE700";
        CollapseBtn.ToolTip = _sidebarCollapsed ? "Mở rộng thanh bên" : "Thu gọn thanh bên";
    }

    // Immersive Music: hide sidebar + topbar so the Music page fills the whole window.
    private bool _immersive;
    private void Immersive_Click(object sender, RoutedEventArgs e) => ToggleImmersive(!_immersive);
    private void ToggleImmersive(bool on)
    {
        if (on && !ModuleManager.IsEnabled("music")) return; // feature only exists while Music is enabled
        _immersive = on;
        if (on && _page != "music") Show("music");
        double target = on ? 0 : (_sidebarCollapsed ? 68 : 236);
        SidebarBorder.BeginAnimation(FrameworkElement.WidthProperty,
            new DoubleAnimation(target, TimeSpan.FromMilliseconds(240)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut } });
        Topbar.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
        PagesHost.Margin = on ? new Thickness(0) : new Thickness(30, 6, 30, 24);
        ImmersiveBtn.Content = on ? "\uE73F" : "\uE740";
        ImmersiveBtn.ToolTip = on ? "Thoát chế độ toàn cửa sổ" : "Chiếm toàn cửa sổ";
        Settings.Set("music_immersive", on ? "1" : "0"); // remember across launches
    }

    private void HighlightNav(string page)
    {
        var sel = (Brush)Application.Current.Resources["NavSelBrush"];
        var fg = (Brush)Application.Current.Resources["FgBrush"];
        var muted = (Brush)Application.Current.Resources["MutedBrush"];
        foreach (var b in new[] { NavOverview, NavSystem, NavNotif, NavProd, NavReminders, NavClip, NavScreen, NavMusic, NavShelf, NavSettings })
        {
            bool on = (string)b.Tag == page;
            b.Background = on ? sel : Brushes.Transparent;
            b.Foreground = on ? fg : muted;
        }
    }

    private static JsonElement J(string op, string? arg = null)
    {
        string raw = CoreNative.Call(op, arg);
        return JsonDocument.Parse(raw).RootElement.Clone();
    }

    private static Border Card(string title, string value, double? fraction = null, string? glyph = null)
    {
        var accent = (Brush)Application.Current.Resources["AccentBrush"];
        var sp = new StackPanel();

        var head = new StackPanel { Orientation = Orientation.Horizontal };
        if (!string.IsNullOrEmpty(glyph))
            head.Children.Add(new TextBlock { Text = glyph, FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 14, Foreground = Muted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
        head.Children.Add(new TextBlock { Text = title.ToUpperInvariant(), Foreground = Muted, FontSize = 11, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        sp.Children.Add(head);

        sp.Children.Add(new TextBlock { Text = value, Foreground = Fg, FontSize = 30, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 10, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis });

        if (fraction is double f && f > 0)
        {
            f = Math.Clamp(f, 0, 1);
            var bar = new Grid { Height = 4, Margin = new Thickness(0, 16, 0, 0) };
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(f, GridUnitType.Star) });
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1 - f, GridUnitType.Star) });
            var track = new Border { Background = Track, CornerRadius = new CornerRadius(2), Height = 4 };
            Grid.SetColumnSpan(track, 2); bar.Children.Add(track);
            var fill = new Border { Background = accent, CornerRadius = new CornerRadius(2), Height = 4 };
            Grid.SetColumn(fill, 0); bar.Children.Add(fill);
            sp.Children.Add(bar);
        }

        var baseBorderColor = ((SolidColorBrush)Application.Current.Resources["BorderBrush"]).Color;
        var revealColor = (Color)Application.Current.Resources["RevealColor"];
        var bb = new SolidColorBrush(baseBorderColor);
        var card = new Border
        {
            Background = CardBg,
            BorderBrush = bb,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(16),
            Padding = new Thickness(20),
            Margin = new Thickness(0, 0, 14, 14),
            MinWidth = 210,
            Child = sp,
            RenderTransform = new TranslateTransform(0, 0),
            Effect = new System.Windows.Media.Effects.DropShadowEffect { Color = Colors.Black, BlurRadius = 14, ShadowDepth = 3, Opacity = 0.10 },
        };
        var lift = (TranslateTransform)card.RenderTransform;
        card.MouseEnter += (_, _) =>
        {
            lift.BeginAnimation(TranslateTransform.YProperty,
                new System.Windows.Media.Animation.DoubleAnimation(-3, TimeSpan.FromMilliseconds(160)) { EasingFunction = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut } });
            bb.BeginAnimation(SolidColorBrush.ColorProperty,
                new System.Windows.Media.Animation.ColorAnimation(revealColor, TimeSpan.FromMilliseconds(150)));
        };
        card.MouseLeave += (_, _) =>
        {
            lift.BeginAnimation(TranslateTransform.YProperty,
                new System.Windows.Media.Animation.DoubleAnimation(0, TimeSpan.FromMilliseconds(160)) { EasingFunction = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut } });
            bb.BeginAnimation(SolidColorBrush.ColorProperty,
                new System.Windows.Media.Animation.ColorAnimation(baseBorderColor, TimeSpan.FromMilliseconds(200)));
        };
        return card;
    }

    // Modern list row: rounded 12, subtle border, hover highlight.
    private static Border RowShell(UIElement content, bool clickable = false)
    {
        var b = new Border
        {
            Background = CardBg,
            BorderBrush = (Brush)Application.Current.Resources["BorderBrush"],
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(14, 12, 12, 12),
            Margin = new Thickness(0, 0, 0, 10),
            Cursor = clickable ? System.Windows.Input.Cursors.Hand : System.Windows.Input.Cursors.Arrow,
            Child = content,
        };
        b.MouseEnter += (_, _) => b.Background = Hover;
        b.MouseLeave += (_, _) => b.Background = CardBg;
        return b;
    }

    private static Button IconAct(string glyph, string tip, RoutedEventHandler click)
    {
        var b = new Button { Content = glyph, ToolTip = tip, Style = (Style)Application.Current.Resources["IconBtn"], Foreground = Muted };
        b.Click += click;
        return b;
    }

    private static string FmtUptime(ulong secs)
    {
        var ts = TimeSpan.FromSeconds(secs);
        return ts.TotalDays >= 1 ? $"{(int)ts.TotalDays}d {ts.Hours}h" : $"{ts.Hours}h {ts.Minutes}m";
    }

    private void LoadOverview()
    {
        OverviewInfo.Text = "";
        OverviewCards.Children.Clear();

        // Each card only shows when its feature-module is enabled (tắt module → ẩn thẻ trên Overview).

        // Now playing (music) — app-level, not machine metrics (those live in System).
        if (ModuleManager.IsEnabled("music"))
        {
            string np = MusicPlayer.IsPlaying
                ? (string.IsNullOrWhiteSpace(MusicPlayer.Title) ? "Đang phát" : MusicPlayer.Title)
                : "Không phát gì";
            OverviewCards.Children.Add(Card("Đang phát", np, null, "\uE768"));
        }

        if (ModuleManager.IsEnabled("notifications"))
        {
            int unread = 0; try { foreach (var _ in J("notifications.list", "{\"includeDismissed\":false}").EnumerateArray()) unread++; } catch { }
            OverviewCards.Children.Add(Card("Chưa đọc", unread.ToString(), null, "\uE7E7"));
        }

        if (ModuleManager.IsEnabled("productivity"))
        {
            int rem = 0; try { foreach (var _ in J("reminders.list").EnumerateArray()) rem++; } catch { }
            OverviewCards.Children.Add(Card("Việc cần làm", rem.ToString(), null, "\uE7C5"));
        }

        if (ModuleManager.IsEnabled("file-shelf"))
        {
            int sh = 0; try { foreach (var _ in J("shelf.list").EnumerateArray()) sh++; } catch { }
            OverviewCards.Children.Add(Card("File trên kệ", sh.ToString(), null, "\uE8B7"));
        }

        if (CoreNative.TryGetMetrics(out var m))
            OverviewCards.Children.Add(Card("Uptime", FmtUptime(m.UptimeSecs), null, "\uE917"));
    }

    private void LoadSystem()
    {
        SystemCards.Children.Clear();
        if (CoreNative.TryGetMetrics(out var m))
        {
            SystemCards.Children.Add(Card("CPU", $"{m.Cpu:F0}%", m.Cpu / 100.0, "\uE9D9"));
            SystemCards.Children.Add(Card("RAM", $"{m.MemUsed / 1073741824.0:F1} / {m.MemTotal / 1073741824.0:F1} GB", m.MemTotal > 0 ? (double)m.MemUsed / m.MemTotal : 0, "\uE968"));
            SystemCards.Children.Add(Card("Battery", m.HasBattery == 1 ? $"{m.BatteryPercent}% {(m.Charging == 1 ? "· sạc" : "")}" : "Không có pin", m.HasBattery == 1 ? m.BatteryPercent / 100.0 : null, "\uE83F"));
            SystemCards.Children.Add(Card("Uptime", FmtUptime(m.UptimeSecs), null, "\uE917"));
        }
        else SystemCards.Children.Add(Card("System", "unavailable"));
        LoadHardware(); // specs + disks now live inside the merged System page
    }

    private void RefreshSystem(object sender, RoutedEventArgs e) => LoadSystem();

    private void LoadHardware()
    {
        DiskList.Items.Clear();
        var h = J("hardware.info");
        foreach (var d in h.GetProperty("disks").EnumerateArray())
        {
            long total = d.GetProperty("total").GetInt64();
            long free = d.GetProperty("free").GetInt64();
            double used = total > 0 ? (1.0 - (double)free / total) : 0;
            var row = new Border { Background = CardBg, CornerRadius = new CornerRadius(8), Padding = new Thickness(12), Margin = new Thickness(0, 0, 0, 6) };
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock
            {
                Text = $"{d.GetProperty("name").GetString()}  ({d.GetProperty("mount").GetString()})  ·  {d.GetProperty("fs").GetString()}",
                Foreground = Fg,
                FontWeight = FontWeights.SemiBold,
            });
            sp.Children.Add(new ProgressBar
            {
                Value = used * 100,
                Maximum = 100,
                Height = 8,
                Margin = new Thickness(0, 6, 0, 4),
                Foreground = (Brush)Application.Current.Resources["AccentBrush"],
                Background = (Brush)Application.Current.Resources["BorderBrush"],
            });
            sp.Children.Add(new TextBlock
            {
                Text = $"Còn trống {free / 1073741824.0:F1} / {total / 1073741824.0:F0} GB",
                Foreground = Muted,
                FontSize = 12,
            });
            row.Child = sp;
            DiskList.Items.Add(row);
        }
    }

    private void LoadReminders()
    {
        ReminderList.Items.Clear();
        foreach (var r in J("reminders.list").EnumerateArray())
        {
            long id = r.GetProperty("id").GetInt64();
            bool done = r.GetProperty("done").GetBoolean();
            long at = r.GetProperty("remindAt").GetInt64();
            var dt = DateTimeOffset.FromUnixTimeMilliseconds(at).LocalDateTime;
            var row = RowShell(null);
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var chk = new CheckBox { IsChecked = done, VerticalAlignment = VerticalAlignment.Center };
            chk.Click += (_, _) => { CoreNative.Call("reminders.complete", $"{{\"id\":{id}}}"); LoadReminders(); };
            Grid.SetColumn(chk, 0);
            g.Children.Add(chk);
            var sp = new StackPanel { Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            sp.Children.Add(new TextBlock { Text = r.GetProperty("body").GetString(), Foreground = Fg, FontSize = 14, TextWrapping = TextWrapping.Wrap, TextDecorations = done ? TextDecorations.Strikethrough : null, Opacity = done ? 0.6 : 1 });
            sp.Children.Add(new TextBlock { Text = dt.ToString("'Giao việc' dd/MM/yyyy · HH:mm"), Foreground = Muted, FontSize = 12, Margin = new Thickness(0, 2, 0, 0) });
            Grid.SetColumn(sp, 1);
            g.Children.Add(sp);
            var del = IconAct("\uE74D", "Xoá", (_, _) => { CoreNative.Call("reminders.delete", $"{{\"id\":{id}}}"); LoadReminders(); });
            del.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(del, 2);
            g.Children.Add(del);
            row.Child = g;
            ReminderList.Items.Add(row);
        }
    }

    private void AddReminder(object sender, RoutedEventArgs e)
    {
        string body = ReminderInput.Text.Trim();
        if (body.Length == 0) return;
        var date = ReminderDate.SelectedDate ?? DateTime.Today;
        int hour = 0;
        if (ReminderTime.SelectedItem is string s && s.Contains(':')) hour = int.Parse(s[..2]);
        var when = date.Date.AddHours(hour);
        long ms = new DateTimeOffset(when).ToUnixTimeMilliseconds();
        CoreNative.Call("reminders.add", JsonSerializer.Serialize(new { body, remindAt = ms }));
        ReminderInput.Text = "";
        ReminderInput.Focus();
        LoadReminders();
    }

    private void LoadNotif()
    {
        NotifList.Items.Clear();
        foreach (var n in J("notifications.list", "{\"includeDismissed\":false}").EnumerateArray())
        {
            bool read = n.TryGetProperty("read", out var rp) && rp.ValueKind == JsonValueKind.True;
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock { Text = n.GetProperty("title").GetString(), Foreground = Fg, FontWeight = FontWeights.SemiBold, FontSize = 14, TextTrimming = TextTrimming.CharacterEllipsis });
            if (n.TryGetProperty("body", out var body) && body.ValueKind == JsonValueKind.String)
                sp.Children.Add(new TextBlock { Text = body.GetString(), Foreground = Muted, FontSize = 12, Margin = new Thickness(0, 2, 0, 0), TextWrapping = TextWrapping.Wrap });
            Grid.SetColumn(sp, 0);
            g.Children.Add(sp);
            long id = n.GetProperty("id").GetInt64();
            var del = IconAct("\uE711", "Bỏ qua", (_, _) => { CoreNative.Call("notifications.dismiss", $"{{\"id\":{id}}}"); LoadNotif(); });
            del.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(del, 1);
            g.Children.Add(del);
            var row = RowShell(g, clickable: !read);
            row.Opacity = read ? 0.55 : 1.0;
            // unread accent dot on the left edge
            if (!read)
            {
                var gridWrap = new Grid();
                gridWrap.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                gridWrap.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                var dot = new Border { Width = 7, Height = 7, CornerRadius = new CornerRadius(4), Background = (Brush)Application.Current.Resources["AccentBrush"], VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
                Grid.SetColumn(dot, 0); gridWrap.Children.Add(dot);
                Grid.SetColumn(row, 1); gridWrap.Children.Add(row);
                NotifList.Items.Add(gridWrap);
            }
            else NotifList.Items.Add(row);
            long mid = id; bool mread = read;
            if (!mread) row.MouseLeftButtonUp += (_, _) => { CoreNative.Call("notifications.markRead", $"{{\"id\":{mid}}}"); LoadNotif(); };
        }
        if (NotifList.Items.Count == 0)
            NotifList.Items.Add(new TextBlock { Text = "Không có thông báo nào.", Foreground = Muted, Margin = new Thickness(0, 4, 0, 0) });
    }

    private void MarkAllRead(object sender, RoutedEventArgs e) { CoreNative.Call("notifications.readAll"); LoadNotif(); }
    private void ClearNotifs(object sender, RoutedEventArgs e) { CoreNative.Call("notifications.clear"); LoadNotif(); }
    private void LoadProd()
    {
        WireProd();
        UpdateProdDisplays();
        TaskList.Items.Clear();
        foreach (var t in J("tasks.list").EnumerateArray())
        {
            long id = t.GetProperty("id").GetInt64();
            bool done = t.GetProperty("done").GetBoolean();
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var chk = new CheckBox { Content = t.GetProperty("title").GetString(), Foreground = Fg, IsChecked = done, VerticalAlignment = VerticalAlignment.Center, FontSize = 14 };
            chk.Click += (_, _) => { CoreNative.Call("tasks.toggle", $"{{\"id\":{id}}}"); LoadProd(); };
            Grid.SetColumn(chk, 0); g.Children.Add(chk);
            var del = IconAct("\uE74D", "Xoá", (_, _) => { CoreNative.Call("tasks.delete", $"{{\"id\":{id}}}"); LoadProd(); });
            del.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(del, 1); g.Children.Add(del);
            TaskList.Items.Add(RowShell(g));
        }

        NoteList.Items.Clear();
        foreach (var nt in J("notes.list").EnumerateArray())
        {
            long id = nt.GetProperty("id").GetInt64();
            bool pinned = nt.GetProperty("pinned").GetBoolean();
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock { Text = nt.GetProperty("body").GetString(), Foreground = Fg, TextWrapping = TextWrapping.Wrap, FontSize = 13.5 });
            if (pinned)
                sp.Children.Insert(0, new TextBlock { Text = "\uE718", FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 12, Foreground = (Brush)Application.Current.Resources["AccentBrush"], Margin = new Thickness(0, 0, 0, 4) });
            var ops = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
            var pin = IconAct(pinned ? "\uE77A" : "\uE718", pinned ? "Bỏ ghim" : "Ghim", (_, _) => { CoreNative.Call("notes.pin", $"{{\"id\":{id}}}"); LoadProd(); });
            var edit = IconAct("\uE70F", "Sửa", (_, _) => { NoteInput.Text = nt.GetProperty("body").GetString() ?? ""; _editNoteId = id; NoteInput.Focus(); });
            var del = IconAct("\uE74D", "Xoá", (_, _) => { CoreNative.Call("notes.delete", $"{{\"id\":{id}}}"); LoadProd(); });
            ops.Children.Add(pin); ops.Children.Add(edit); ops.Children.Add(del);
            sp.Children.Add(ops);
            NoteList.Items.Add(RowShell(sp));
        }
    }

    private void AddTask(object sender, RoutedEventArgs e)
    {
        string t = TaskInput.Text.Trim();
        if (t.Length == 0) return;
        CoreNative.Call("tasks.add", JsonSerializer.Serialize(new { title = t }));
        TaskInput.Text = "";
        TaskInput.Focus();
        LoadProd();
    }

    private void TaskInput_KeyDown(object sender, KeyEventArgs e) { if (e.Key == Key.Enter) AddTask(this, new RoutedEventArgs()); }
    private void NoteInput_KeyDown(object sender, KeyEventArgs e) { if (e.Key == Key.Enter) AddNote(this, new RoutedEventArgs()); }
    private void ReminderInput_KeyDown(object sender, KeyEventArgs e) { if (e.Key == Key.Enter) AddReminder(this, new RoutedEventArgs()); }

    private long? _editNoteId;

    private void AddNote(object sender, RoutedEventArgs e)
    {
        string t = NoteInput.Text.Trim();
        if (t.Length == 0) return;
        if (_editNoteId is { } nid)
            CoreNative.Call("notes.update", JsonSerializer.Serialize(new { id = nid, body = t }));
        else
            CoreNative.Call("notes.add", JsonSerializer.Serialize(new { body = t }));
        _editNoteId = null;
        NoteInput.Text = "";
        NoteInput.Focus();
        LoadProd();
    }

    private bool _prodSubscribed;
    private void WireProd()
    {
        if (_prodSubscribed) return;
        _prodSubscribed = true;
        ProdScheduler.Changed += UpdateProdDisplays;
    }
    private void UpdateProdDisplays()
    {
        Dispatcher.Invoke(() =>
        {
            TimerDisplay.Text = ProdScheduler.Fmt(ProdScheduler.TimerRemainingSec);
            PomoDisplay.Text = ProdScheduler.Fmt(ProdScheduler.PomoRemainingSec);
            PomoPhase.Text = ProdScheduler.PomoRunning
                ? (ProdScheduler.PomoOnBreak ? $"Đang nghỉ · hiệp {ProdScheduler.PomoCycles + 1}" : $"Đang làm · hiệp {ProdScheduler.PomoCycles + 1}")
                : (ProdScheduler.PomoRemainingSec > 0 ? "Tạm dừng" : "Sẵn sàng");
        });
    }

    private void TimerStartBtn(object sender, RoutedEventArgs e)
    {
        int min = int.TryParse(TimerMin.Text.Trim(), out var m) ? m : 0;
        if (min > 0) ProdScheduler.TimerStart(min * 60);
    }
    private void TimerStopBtn(object sender, RoutedEventArgs e) => ProdScheduler.TimerStop();
    private void PomoStartBtn(object sender, RoutedEventArgs e) => ProdScheduler.PomoStart();
    private void PomoPauseBtn(object sender, RoutedEventArgs e) => ProdScheduler.PomoPause();
    private void PomoResetBtn(object sender, RoutedEventArgs e) => ProdScheduler.PomoReset();

    private void LoadClip()
    {
        ClipList.Items.Clear();
        string q = ClipSearch.Text.Trim();
        var arg = JsonSerializer.Serialize(new { query = q });
        foreach (var c in J("clipboard.list", arg).EnumerateArray())
        {
            long id = c.GetProperty("id").GetInt64();
            string content = c.GetProperty("content").GetString() ?? "";
            string kind = c.TryGetProperty("kind", out var kp) ? kp.GetString() ?? "text" : "text";
            bool pinned = c.GetProperty("pinned").GetBoolean();
            var row = new Border
            {
                Background = CardBg,
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(10),
                Margin = new Thickness(0, 0, 0, 6),
            };
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            bool isImg = kind == "image" && File.Exists(content);
            FrameworkElement left;
            if (isImg)
            {
                var img = new Image { Height = 60, Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Left };
                try { img.Source = ScreenToolsService.Thumb(content, 200); } catch { }
                left = new StackPanel { Children = { img, new TextBlock { Text = (pinned ? "📌 " : "") + "Ảnh clipboard", Foreground = Muted, FontSize = 11, Margin = new Thickness(0, 4, 0, 0) } } };
            }
            else
            {
                left = new TextBlock
                {
                    Text = (pinned ? "📌 " : "") + (content.Length > 160 ? content[..160] + "…" : content),
                    Foreground = Fg,
                    TextWrapping = TextWrapping.Wrap,
                    VerticalAlignment = VerticalAlignment.Center,
                };
            }
            Grid.SetColumn(left, 0);
            g.Children.Add(left);
            var ops = new StackPanel { Orientation = Orientation.Horizontal };
            string clipText = content;
            if (isImg)
                ops.Children.Add(ClipBtn("Sao chép", () => { try { Clipboard.SetImage(new BitmapImage(new Uri(clipText))); } catch { } }));
            else
                ops.Children.Add(ClipBtn("Sao chép", () => { try { Clipboard.SetText(clipText); } catch { } }));
            ops.Children.Add(ClipBtn(pinned ? "Bỏ ghim" : "Ghim", () => { CoreNative.Call("clipboard.pin", $"{{\"id\":{id}}}"); LoadClip(); }));
            ops.Children.Add(ClipBtn("Xoá", () => { CoreNative.Call("clipboard.delete", $"{{\"id\":{id}}}"); LoadClip(); }));
            Grid.SetColumn(ops, 1);
            g.Children.Add(ops);
            row.Child = g;
            ClipList.Items.Add(row);
        }
        if (ClipList.Items.Count == 0)
            ClipList.Items.Add(new TextBlock { Text = "Chưa có gì trong clipboard history.", Foreground = Muted });
    }

    private Button ClipBtn(string text, Action onClick)
    {
        var b = new Button { Content = text, Style = (Style)FindResource("GhostBtn"), Margin = new Thickness(6, 0, 0, 0) };
        b.Click += (_, _) => onClick();
        return b;
    }

    private void ClipSearch_Changed(object sender, TextChangedEventArgs e) => LoadClip();
    private void RefreshClip(object sender, RoutedEventArgs e) => LoadClip();
    private void ClearClipboard(object sender, RoutedEventArgs e) { CoreNative.Call("clipboard.clear"); LoadClip(); }

    private readonly List<string> _shotPaths = new();
    private int _screenEpoch;

    private async void LoadScreen()
    {
        int epoch = ++_screenEpoch;
        ShotGrid.Children.Clear();
        _shotPaths.Clear();

        if (ShotRetention.Items.Count == 0)
            foreach (var label in new[] { "Không", "7", "30", "90" }) ShotRetention.Items.Add(label);
        int days = int.TryParse(Settings.Str("screenshots_retention_days", "0"), out var dd) ? dd : 0;
        _loadingSettings = true;
        ShotRetention.SelectedIndex = days switch { 7 => 1, 30 => 2, 90 => 3, _ => 0 };
        _loadingSettings = false;

        // Enumerate + decode thumbnails off the UI thread so the page never freezes. Cap the grid for speed.
        var shots = await Task.Run(() => ScreenToolsService.List(120));
        if (epoch != _screenEpoch) return;
        foreach (var s in shots) _shotPaths.Add(s.Path);
        ShotDirInfo.Text = $"{shots.Count} ảnh  ·  {ScreenToolsService.ScreenshotsDir()}";

        for (int i = 0; i < shots.Count; i++)
        {
            var s = shots[i];
            int idx = i;
            var th = await Task.Run(() => ScreenToolsService.Thumb(s.Path, 220));
            if (epoch != _screenEpoch) return; // navigated away → stop
            var imgBox = new Grid { Width = 170, Height = 100 };
            var art = new Border { CornerRadius = new CornerRadius(9), ClipToBounds = true, Background = (Brush)Application.Current.Resources["CardBrush"] };
            art.Clip = new System.Windows.Media.RectangleGeometry(new Rect(0, 0, 170, 100), 9, 9);
            if (th != null) art.Child = new Image { Source = th, Stretch = Stretch.UniformToFill };
            imgBox.Children.Add(art);

            var tt = new TranslateTransform(0, 0);
            var cell = new Border
            {
                Background = CardBg,
                BorderBrush = (Brush)Application.Current.Resources["BorderBrush"],
                BorderThickness = new Thickness(1),
                Margin = new Thickness(0, 0, 12, 12),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(6),
                Width = 182,
                Cursor = System.Windows.Input.Cursors.Hand,
                RenderTransform = tt,
                Child = new StackPanel { Children = { imgBox, new TextBlock { Text = s.Name, Foreground = Muted, FontSize = 10, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(2, 6, 2, 0) } } },
            };

            var delBtn = new Button
            {
                Content = "\uE74D", ToolTip = "Xoá vào Thùng rác", Style = (Style)Application.Current.Resources["IconBtn"],
                Width = 26, Height = 26, FontSize = 13, Foreground = System.Windows.Media.Brushes.White,
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 6, 6, 0), Opacity = 0,
            };
            string pth = s.Path;
            delBtn.Click += (_, _) => _ = DeleteShot(cell, pth);
            imgBox.Children.Add(delBtn);

            cell.MouseEnter += (_, _) => { delBtn.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(140))); tt.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(-2, TimeSpan.FromMilliseconds(140))); };
            cell.MouseLeave += (_, _) => { delBtn.BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(140))); tt.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(140))); };
            cell.MouseLeftButtonUp += (_, _) => OpenViewer(idx);
            var cm = new ContextMenu();
            var openItem = new MenuItem { Header = "Mở xem" };
            openItem.Click += (_, _) => OpenViewer(idx);
            var delItem = new MenuItem { Header = "Xoá vào Thùng rác" };
            delItem.Click += (_, _) => _ = DeleteShot(cell, pth);
            cm.Items.Add(openItem); cm.Items.Add(delItem);
            cell.ContextMenu = cm;
            ShotGrid.Children.Add(cell);
        }
    }

    /// Move a screenshot to the Recycle Bin off the UI thread (SHFileOperation is blocking), then refresh.
    private async Task DeleteShot(Border cell, string path)
    {
        cell.Opacity = 0.35;
        cell.IsEnabled = false;
        bool ok = await Task.Run(() => ScreenToolsService.Recycle(path));
        if (ok) LoadScreen();
        else { cell.Opacity = 1.0; cell.IsEnabled = true; }
    }

    private void OpenViewer(int idx) => new ShotViewerWindow(new List<string>(_shotPaths), idx, LoadScreen).Show();

    private void CaptureScreen(object sender, RoutedEventArgs e) { ScreenToolsService.CaptureToFolder(); LoadScreen(); }
    private void OpenShotFolder(object sender, RoutedEventArgs e)
    {
        try { string d = ScreenToolsService.ScreenshotsDir(); Directory.CreateDirectory(d); Process.Start(new ProcessStartInfo(d) { UseShellExecute = true }); } catch { }
    }
    private void ShotRetention_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingSettings) return;
        int days = ShotRetention.SelectedIndex switch { 1 => 7, 2 => 30, 3 => 90, _ => 0 };
        Settings.Set("screenshots_retention_days", days.ToString());
        if (days > 0 && ScreenToolsService.Prune(days) > 0) LoadScreen();
    }

    private bool _musicSubscribed;
    private bool _seekDragging;
    private List<YtmSong> _allShown = new();   // flat list backing the currently visible cards
    private bool _homeLoaded;
    private bool _entered;                      // gate passed (signed in or guest)

    private void LoadMusic()
    {
        if (!_musicSubscribed)
        {
            _musicSubscribed = true;
            MusicPlayer.Changed += UpdateMusicUi;
            MusicPlayer.Failed += OnMusicFailed;
            MusicPlayer.LyricsChanged += OnLyricsChanged;
        }
        UpdateLoginBtn();
        EnsureLikedLoaded();
        _entered = true;
        MusicGate.Visibility = Visibility.Collapsed; // no login gate — show the feed immediately (login stays available in Thư viện)
        if (!_homeLoaded) _ = LoadHome();
        ResetBackdrop();
        UpdateMusicUi();
        StartAutoRefresh();
    }

    private System.Windows.Threading.DispatcherTimer? _autoRefresh;
    private void StartAutoRefresh()
    {
        if (_autoRefresh is null)
        {
            _autoRefresh = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMinutes(5) };
            _autoRefresh.Tick += (_, _) => { if (_page == "music" && !MusicPlayer.IsPlaying) { _homeLoaded = false; _ = LoadHome(); } };
        }
        _autoRefresh.Start();
    }
    private void StopAutoRefresh() => _autoRefresh?.Stop();

    // Show the login gate until the user signs in or chooses guest.
    private void ApplyGate()
    {
        bool signedIn = YtmClient.Session is { HasAuth: true };
        if (signedIn) _entered = true;
        MusicGate.Visibility = _entered ? Visibility.Collapsed : Visibility.Visible;
    }
    private void MGuest_Click(object sender, RoutedEventArgs e) { _entered = true; ApplyGate(); _homeLoaded = false; _allShown.Clear(); _ = LoadHome(); SetStatus("Đang ở chế độ khách — một số gợi ý cần đăng nhập."); }
    private void MRefresh_Click(object sender, RoutedEventArgs e) { _homeLoaded = false; _ = LoadHome(_activeChipParams); }

    private static string FmtTs(TimeSpan t) =>
        t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes:00}:{t.Seconds:00}";

    private void SetStatus(string s) => MSearchStatus.Text = s;

    // ---------------- tabs ----------------
    private string _currentPanel = "home";
    private string _prevPanel = "home";
    private void Tab_Checked(object sender, RoutedEventArgs e)
    {
        if (HomePanel is null) return;
        ShowPanel((string)((RadioButton)sender).Tag);
    }
    private void Tab_Click(object sender, RoutedEventArgs e)
    {
        if (HomePanel is null || sender is not RadioButton rb) return;
        string tag = (string)rb.Tag;
        if (_currentPanel == "detail") ShowPanel(tag);
    }
    private void ShowPanel(string tag)
    {
        if (tag != "detail" && _currentPanel != tag) _prevPanel = _currentPanel;
        else if (tag == "detail" && _currentPanel != "detail") _prevPanel = _currentPanel;
        _currentPanel = tag;
        var target = tag switch { "search" => SearchPanel, "library" => LibraryPanel, "detail" => DetailPanel, _ => (Panel)HomePanel };
        foreach (var p in new Panel[] { HomePanel, SearchPanel, LibraryPanel, DetailPanel })
        {
            if (ReferenceEquals(p, target)) { p.Visibility = Visibility.Visible; Fade(p, 1); }
            else { p.Opacity = 0; p.Visibility = Visibility.Collapsed; }
        }
    }
    private void GoBackFromDetail() => ShowPanel(string.IsNullOrEmpty(_prevPanel) || _prevPanel == "detail" ? "home" : _prevPanel);
    private static void Fade(FrameworkElement el, double to)
        => el.BeginAnimation(OpacityProperty, new DoubleAnimation(to, TimeSpan.FromMilliseconds(240)));

    // ---- reusable motion helpers ----
    // Press feedback: scale down while held, spring back on release. Safe for buttons/cards with no existing transform.
    private static void PressFx(FrameworkElement el, double down = 0.94)
    {
        var s = new ScaleTransform(1, 1);
        el.RenderTransformOrigin = new Point(0.5, 0.5);
        el.RenderTransform = s;
        void Set(double v, int ms)
        {
            var d = new DoubleAnimation(v, TimeSpan.FromMilliseconds(ms)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
            s.BeginAnimation(ScaleTransform.ScaleXProperty, d);
            var d2 = new DoubleAnimation(v, TimeSpan.FromMilliseconds(ms)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
            s.BeginAnimation(ScaleTransform.ScaleYProperty, d2);
        }
        el.PreviewMouseLeftButtonDown += (_, _) => Set(down, 90);
        el.MouseLeftButtonUp += (_, _) => Set(1.0, 170);
        el.MouseLeave += (_, _) => Set(1.0, 170);
    }

    // Card motion: hover lift (translate) + press (scale) coexisting via a TransformGroup.
    private static void CardFx(Border card)
    {
        var lift = new TranslateTransform(0, 0);
        var press = new ScaleTransform(1, 1);
        var tg = new TransformGroup(); tg.Children.Add(press); tg.Children.Add(lift);
        card.RenderTransformOrigin = new Point(0.5, 0.5);
        card.RenderTransform = tg;
        void Lift(double y) => lift.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(y, TimeSpan.FromMilliseconds(150)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        void Press(double v, int ms)
        {
            press.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(v, TimeSpan.FromMilliseconds(ms)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
            press.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(v, TimeSpan.FromMilliseconds(ms)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        }
        card.MouseEnter += (_, _) => Lift(-3);
        card.MouseLeave += (_, _) => { Lift(0); Press(1, 150); };
        card.PreviewMouseLeftButtonDown += (_, _) => Press(0.96, 90);
        card.MouseLeftButtonUp += (_, _) => Press(1, 170);
    }

    // Smoothly animate a ScrollViewer's horizontal offset (used by shelf arrows).
    private static void HScroll(ScrollViewer sv, double to, double tau = 34) => SmoothScroll.Of(sv, true).To(to, tau);

    // Slide + fade an overlay in from a Y offset.
    private static void ShowOverlay(FrameworkElement el, double fromY)
    {
        var tt = new TranslateTransform(0, fromY);
        el.RenderTransform = tt;
        el.Opacity = 0;
        el.Visibility = Visibility.Visible;
        el.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(260)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        tt.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(300)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
    }

    // Slide + fade an overlay out, then collapse it.
    private static void HideOverlay(FrameworkElement el, double toY, Action? done = null)
    {
        var tt = el.RenderTransform as TranslateTransform ?? new TranslateTransform(0, 0);
        el.RenderTransform = tt;
        var fo = new DoubleAnimation(0, TimeSpan.FromMilliseconds(220)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }, FillBehavior = FillBehavior.HoldEnd };
        el.BeginAnimation(OpacityProperty, fo);
        var ty = new DoubleAnimation(toY, TimeSpan.FromMilliseconds(240)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn } };
        ty.Completed += (_, _) => { el.Visibility = Visibility.Collapsed; done?.Invoke(); };
        tt.BeginAnimation(TranslateTransform.YProperty, ty);
    }

    // ---------------- song cards ----------------
    private Border BuildCard(YtmSong s)
    {
        var card = new Border { Style = (Style)PageMusic.Resources["MusicCard"], RenderTransform = new ScaleTransform(1, 1) };
        var sp = new StackPanel();

        var imgBox = new Grid { Height = 184 };
        var art = new Border { Width = 184, Height = 184, CornerRadius = new CornerRadius(14), ClipToBounds = true, Background = (Brush)FindResource("CardBrush") };
        art.Clip = new System.Windows.Media.RectangleGeometry(new Rect(0, 0, 184, 184), 14, 14);
        // Load art off the UI thread via the bounded/cached GetArtAsync (a synchronous BitmapImage
        // UriSource for ~25 cards at once is what made pressing Enter lag — matches BuildFeedCard).
        var img = new Image { Stretch = Stretch.UniformToFill };
        art.Child = img;
        if (!string.IsNullOrEmpty(s.ThumbUrl))
        {
            var u = s.ThumbUrl;
            _ = Task.Run(async () => { var bmp = await YtmClient.GetArtAsync(u); if (bmp is not null) await Dispatcher.BeginInvoke(() => img.Source = bmp); });
        }
        imgBox.Children.Add(art);

        // floating play button, revealed on hover
        var play = new Border
        {
            Width = 42, Height = 42, CornerRadius = new CornerRadius(21),
            Background = (Brush)FindResource("AccentBrush"),
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 12, 12), Opacity = 0, IsHitTestVisible = false,
            Effect = new System.Windows.Media.Effects.DropShadowEffect { Color = Colors.Black, BlurRadius = 16, ShadowDepth = 4, Opacity = 0.55 },
            Child = new TextBlock { Text = "\uE768", FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 17, Foreground = (Brush)FindResource("OnAccentBrush"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
        imgBox.Children.Add(play);
        card.MouseEnter += (_, _) => play.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(160)));
        card.MouseLeave += (_, _) => play.BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(160)));
        sp.Children.Add(imgBox);

        sp.Children.Add(new TextBlock { Text = s.Title, Margin = new Thickness(2, 10, 2, 0), FontSize = 13.5, FontWeight = FontWeights.SemiBold, Foreground = (Brush)FindResource("FgBrush"), TextTrimming = TextTrimming.CharacterEllipsis, MaxHeight = 40, TextWrapping = TextWrapping.Wrap });
        sp.Children.Add(new TextBlock { Text = s.Artist, Margin = new Thickness(2, 3, 2, 0), FontSize = 12, Foreground = (Brush)FindResource("MutedBrush"), TextTrimming = TextTrimming.CharacterEllipsis });
        card.Child = sp;
        CardFx(card);
        card.MouseLeftButtonUp += (_, _) => PlayShown(s);
        card.ContextMenu = BuildSongContextMenu(s, () => PlayShown(s), onUnliked: () =>
        {
            if (_libraryMode == "liked" && card.Parent is Panel p) p.Children.Remove(card);
        });
        return card;
    }

    private static TextBlock MenuIcon(string glyph) => new()
    {
        Text = glyph, FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 14,
        Foreground = (Brush)Application.Current.Resources["MutedBrush"], VerticalAlignment = VerticalAlignment.Center,
    };

    private ContextMenu BuildSongContextMenu(YtmSong s, Action? onPlay = null, int queueIndex = -1, Action? onUnliked = null)
    {
        var cm = new ContextMenu();
        var miPlay = new MenuItem { Header = "Phát ngay", Icon = MenuIcon("\uE768") };
        miPlay.Click += (_, _) => { if (onPlay is not null) onPlay(); else MusicPlayer.PlaySongs(new List<YtmSong> { s }, 0); };
        cm.Items.Add(miPlay);

        if (queueIndex < 0)
        {
            var miQ = new MenuItem { Header = "Thêm vào hàng đợi", Icon = MenuIcon("\uE710") };
            miQ.Click += (_, _) => { MusicPlayer.Enqueue(s); SetStatus($"Đã thêm vào hàng đợi · {s.Title}"); };
            cm.Items.Add(miQ);
        }

        if (!string.IsNullOrEmpty(s.VideoId))
        {
            var miLike = new MenuItem { Header = "Yêu thích", Icon = MenuIcon("\uE735") };
            cm.Opened += (_, _) =>
            {
                bool liked = YtmClient.IsKnownLiked(s.VideoId);
                miLike.Header = liked ? "Bỏ thích" : "Yêu thích";
                miLike.Icon = MenuIcon(liked ? "\uEB52" : "\uE735");
                miLike.IsEnabled = YtmClient.Session is { HasAuth: true };
            };
            miLike.Click += async (_, _) =>
            {
                if (YtmClient.Session is not { HasAuth: true }) { SetStatus("Hãy đăng nhập Google để thích bài"); return; }
                bool target = !YtmClient.IsKnownLiked(s.VideoId);
                YtmClient.MarkLiked(s.VideoId, target);
                if (s.VideoId == MusicPlayer.CurrentVideoId) SetLikeButtons(target);
                bool ok = await YtmClient.SetLikedAsync(s.VideoId, target);
                if (!ok)
                {
                    YtmClient.MarkLiked(s.VideoId, !target);
                    if (s.VideoId == MusicPlayer.CurrentVideoId) SetLikeButtons(!target);
                    SetStatus("Không lưu được (thử lại)");
                    return;
                }
                if (s.VideoId == MusicPlayer.CurrentVideoId) _heartQueriedFor = s.VideoId;
                SetStatus(target ? $"Đã thích · {s.Title}" : $"Đã bỏ thích · {s.Title}");
                if (!target) onUnliked?.Invoke();
            };
            cm.Items.Add(miLike);
        }

        if (queueIndex >= 0)
        {
            cm.Items.Add(new Separator());
            var miRm = new MenuItem { Header = "Xoá khỏi hàng đợi", Icon = MenuIcon("\uE74D") };
            miRm.Click += (_, _) => MusicPlayer.RemoveFromQueue(queueIndex);
            cm.Items.Add(miRm);
        }
        return cm;
    }
    private void PlayShown(YtmSong s)
    {
        int idx = _allShown.IndexOf(s);
        MusicPlayer.PlaySongs(idx >= 0 ? _allShown : new List<YtmSong> { s }, idx >= 0 ? idx : 0);
        SetStatus($"{s.Title} — đang mở…");
    }

    private void RenderSongs(Panel into, List<YtmSong> songs)
    {
        into.Children.Clear();
        _allShown = songs;
        var row = new WrapPanel();
        into.Children.Add(row);
        // Build in chunks across frames so a large result set doesn't hitch the UI thread on Enter.
        int i = 0;
        void Chunk()
        {
            int n = 0;
            while (i < songs.Count && n < 8) { row.Children.Add(BuildCard(songs[i])); i++; n++; }
            if (i < songs.Count) Dispatcher.BeginInvoke(new Action(Chunk), System.Windows.Threading.DispatcherPriority.Background);
        }
        Chunk();
    }

    // ---------------- home (Aeri-style: chips + song list + playlist cards) ----------------
    private readonly HashSet<string> _homeShelfTitles = new(StringComparer.OrdinalIgnoreCase);
    private int _homeLoadSeq;
    private string? _activeChipParams;
    private async Task LoadHome(string? chipParams = null)
    {
        _homeLoaded = true;
        _activeChipParams = chipParams;
        int loadSeq = ++_homeLoadSeq;
        ShowPanel("home");
        MusicGate.Visibility = Visibility.Collapsed; // home is showing → never leave the gate overlapping
        SetStatus("Đang tải trang chủ…");
        try
        {
            var home = await YtmClient.HomeRowsAsync(chipParams);
            if (loadSeq != _homeLoadSeq || HomePanel is null) return; // superseded by newer refresh/chip
            HomePanel.Children.Clear();
            _allShown.Clear();
            _homeShelfTitles.Clear();

            if (home.Chips.Count > 0)
            {
                var chips = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
                foreach (var c in home.Chips.Take(14)) chips.Children.Add(BuildChip(c));
                HomePanel.Children.Add(chips);
            }

            if (YtmClient.Session is not { HasAuth: true })
                HomePanel.Children.Add(BuildLoginBanner());

            foreach (var row in home.Rows)
            {
                if (_homeShelfTitles.Add(row.Title)) HomePanel.Children.Add(BuildShelfRow(row));
            }

            if (home.Rows.Count == 0 && home.Chips.Count == 0) HomePanel.Children.Add(EmptyState());

            // "Xem thêm" at the bottom of Home — loads the next page(s) via the page-level continuation.
            AddHomeMore(home.MoreToken);

            SetStatus(home.Rows.Count > 0 ? "Trang chủ" : "Trang chủ trống");
            RefreshAvatar(); // avatar is captured during the home fetch

            // The personalized home can be sparse (esp. lighter accounts / no page continuation) — enrich with
            // standard feeds in the BACKGROUND for guest AND signed-in, deduped by title, so the page feels full.
            {
                int seq = ++_homeSeq;
                _ = Task.Run(async () =>
                {
                    try
                    {
                        var extras = await YtmClient.HomeExtrasAsync();
                        await Dispatcher.BeginInvoke(() =>
                        {
                            if (seq != _homeSeq || loadSeq != _homeLoadSeq || HomePanel is null) return;
                            foreach (var r in extras) if (_homeShelfTitles.Add(r.Title)) InsertBeforeMore(BuildShelfRow(r));
                        });
                    }
                    catch { }
                });
            }
        }
        catch { if (loadSeq != _homeLoadSeq) return; SetStatus("Không tải được trang chủ"); if (HomePanel != null) { HomePanel.Children.Clear(); HomePanel.Children.Add(EmptyState("Không tải được gợi ý", "Kiểm tra mạng hoặc thử Làm mới.")); } }
    }

    private string _homeMoreToken = "";
    private Button? _homeMoreBtn;

    // Insert a shelf/row above the "Xem thêm" button so the button always stays at the very bottom.
    private void InsertBeforeMore(UIElement el)
    {
        if (_homeMoreBtn is not null && HomePanel.Children.Contains(_homeMoreBtn))
            HomePanel.Children.Insert(HomePanel.Children.IndexOf(_homeMoreBtn), el);
        else HomePanel.Children.Add(el);
    }

    private void AddHomeMore(string token)
    {
        _homeMoreToken = token ?? "";
        _homeMoreBtn = null;
        if (string.IsNullOrEmpty(_homeMoreToken)) return;
        var b = new Button { Content = "Xem thêm", Style = (Style)Application.Current.Resources["GhostBtn"], HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 12, 0, 24), MinWidth = 160 };
        b.Click += async (_, _) =>
        {
            if (b.Content as string != "Xem thêm") return;
            int seq = _homeLoadSeq;
            b.IsEnabled = false; b.Content = "Đang tải…";
            var (rows, next) = await YtmClient.HomeMoreAsync(_homeMoreToken);
            if (HomePanel is null || seq != _homeLoadSeq) return;
            int added = 0;
            foreach (var r in rows) if (_homeShelfTitles.Add(r.Title)) { InsertBeforeMore(BuildShelfRow(r)); added++; }
            _homeMoreToken = next;
            if (rows.Count == 0 || string.IsNullOrEmpty(next)) { HomePanel.Children.Remove(b); _homeMoreBtn = null; }
            else { b.Content = "Xem thêm"; b.IsEnabled = true; }
            SetStatus(added > 0 ? $"Đã thêm {added} kệ" : "Không còn gì thêm");
        };
        PressFx(b);
        _homeMoreBtn = b;
        HomePanel.Children.Add(b);
    }

    private int _homeSeq;

    // A titled, horizontally-scrollable strip of cards (mirrors a YouTube Music home shelf).
    private UIElement BuildShelfRow(YtmRow row)
    {
        var panel = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
        // Pixel-scrolling horizontal strip (predictable arrow distance + smooth wheel; cards capped + lazy art for perf).
        var sv = new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, Padding = new Thickness(0, 2, 0, 4), CanContentScroll = false };
        var strip = new StackPanel { Orientation = Orientation.Horizontal };
        bool isLikedShelf = row.Title.Contains("thích", StringComparison.OrdinalIgnoreCase) || row.Title.Contains("liked", StringComparison.OrdinalIgnoreCase);
        var rowSongs = row.Cards.Where(x => x.VideoId is { Length: 11 })
            .Select(x => new YtmSong(x.VideoId, x.Title, x.Subtitle, "", "", x.ThumbUrl)).ToList();
        foreach (var c in row.Cards.Take(18)) strip.Children.Add(BuildFeedCard(c, rowSongs, removeOnUnlike: isLikedShelf));
        if (!string.IsNullOrEmpty(row.Token))
        {
            var more = new Button { Content = "＋ Xem thêm", Style = (Style)Application.Current.Resources["GhostBtn"], Width = 150, Height = 200, Margin = new Thickness(0, 0, 16, 6), VerticalAlignment = VerticalAlignment.Top };
            string tok = row.Token; bool busy = false;
            more.Click += async (_, _) =>
            {
                if (busy) return; busy = true; more.IsEnabled = false; more.Content = "Đang tải…";
                try
                {
                    var (cards, next) = await YtmClient.ContinuationAsync(tok);
                    int at = strip.Children.IndexOf(more);
                    foreach (var c in cards) strip.Children.Insert(at++, BuildFeedCard(c));
                    if (string.IsNullOrEmpty(next) || cards.Count == 0) { strip.Children.Remove(more); }
                    else { tok = next; more.Content = "＋ Xem thêm"; more.IsEnabled = true; busy = false; }
                }
                catch { more.Content = "Lỗi — thử lại"; more.IsEnabled = true; busy = false; }
            };
            strip.Children.Add(more);
            PressFx(more);
        }
        sv.Content = strip;

        var hdr = new Grid { Margin = new Thickness(0, 6, 0, 8) };
        var titleTb = new TextBlock { Text = row.Title, FontSize = 20, FontWeight = FontWeights.Bold, Foreground = (Brush)FindResourceStatic("FgBrush"), VerticalAlignment = VerticalAlignment.Center };
        Ref(titleTb, TextBlock.ForegroundProperty, "FgBrush");
        hdr.Children.Add(titleTb);
        var arrows = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var left = new Button { Content = "\uE76B", Style = (Style)Application.Current.Resources["IconBtn"], Width = 30, Height = 30, Margin = new Thickness(0, 0, 6, 0), ToolTip = "Lùi" };
        var right = new Button { Content = "\uE76C", Style = (Style)Application.Current.Resources["IconBtn"], Width = 30, Height = 30, ToolTip = "Tới" };
        void StepArrow(int dir)
        {
            double page = Math.Max(320, sv.ViewportWidth - 80); // ~one full page of cards, small overlap for context
            HScroll(sv, sv.HorizontalOffset + dir * page, 100); // fast glide (pixel units now → predictable distance)
        }
        left.Click += (_, _) => StepArrow(-1);
        right.Click += (_, _) => StepArrow(1);
        PressFx(left); PressFx(right);
        arrows.Children.Add(left); arrows.Children.Add(right);
        hdr.Children.Add(arrows);

        panel.Children.Add(hdr);
        panel.Children.Add(sv);
        return panel;
    }

    private Border BuildFeedCard(YtmCard c, List<YtmSong>? contextSongs = null, bool removeOnUnlike = false)
    {
        var card = new Border { Width = 176, Margin = new Thickness(0, 0, 16, 6), Cursor = Cursors.Hand };
        var sp = new StackPanel();
        var art = new Border { Width = 164, Height = 164, CornerRadius = new CornerRadius(12), ClipToBounds = true, Background = (Brush)FindResource("FieldBrush") };
        art.Clip = new System.Windows.Media.RectangleGeometry(new Rect(0, 0, 164, 164), 12, 12);
        var gArt = new Grid();
        gArt.Children.Add(new TextBlock { Text = "\uE8D6", FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 34, Foreground = (Brush)FindResource("MutedBrush"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Opacity = 0.5 });
        var img = new Image { Stretch = Stretch.UniformToFill };
        if (!string.IsNullOrEmpty(c.ThumbUrl)) gArt.Children.Add(img);
        art.Child = gArt;
        sp.Children.Add(art);
        var ct = new TextBlock { Text = c.Title, Margin = new Thickness(2, 10, 2, 0), FontSize = 13.5, FontWeight = FontWeights.SemiBold, Foreground = (Brush)FindResource("FgBrush"), TextTrimming = TextTrimming.CharacterEllipsis, MaxHeight = 40, TextWrapping = TextWrapping.Wrap };
        Ref(ct, TextBlock.ForegroundProperty, "FgBrush");
        sp.Children.Add(ct);
        if (!string.IsNullOrEmpty(c.Subtitle)) { var cs = new TextBlock { Text = c.Subtitle, Margin = new Thickness(2, 2, 2, 0), FontSize = 12, Foreground = (Brush)FindResource("MutedBrush"), TextTrimming = TextTrimming.CharacterEllipsis }; Ref(cs, TextBlock.ForegroundProperty, "MutedBrush"); sp.Children.Add(cs); }
        card.Child = sp;

        // Load art only when the card is actually realized (scrolled into view) → no off-screen download/decode bursts.
        if (!string.IsNullOrEmpty(c.ThumbUrl))
        {
            var url = c.ThumbUrl; bool started = false;
            card.Loaded += (_, _) =>
            {
                if (started) return; started = true;
                _ = Task.Run(async () => { var bmp = await YtmClient.GetArtAsync(url); if (bmp is not null) await Dispatcher.BeginInvoke(() => img.Source = bmp); });
            };
        }

        CardFx(card);
        var captured = c;
        card.MouseLeftButtonUp += async (_, _) => await OpenCard(captured, contextSongs);
        if (captured.VideoId is { Length: 11 })
        {
            var song = new YtmSong(captured.VideoId, captured.Title, captured.Subtitle, "", "", captured.ThumbUrl);
            card.ContextMenu = BuildSongContextMenu(song, () => _ = OpenCard(captured, contextSongs), onUnliked: removeOnUnlike ? () =>
            {
                if (card.Parent is Panel p) p.Children.Remove(card);
            } : null);
        }
        else if (!string.IsNullOrEmpty(captured.BrowseId))
        {
            var cm = new ContextMenu();
            var miOpen = new MenuItem { Header = "Mở", Icon = MenuIcon("\uE8A7") };
            miOpen.Click += async (_, _) => await OpenCard(captured, contextSongs);
            cm.Items.Add(miOpen);
            card.ContextMenu = cm;
        }
        return card;
    }

    private async Task OpenCard(YtmCard c, List<YtmSong>? contextSongs = null)
    {
        if (c.VideoId is { Length: 11 })
        {
            if (contextSongs is { Count: > 0 })
            {
                int idx = contextSongs.FindIndex(s => s.VideoId == c.VideoId);
                if (idx >= 0)
                {
                    _allShown = new List<YtmSong>(contextSongs);
                    MusicPlayer.PlaySongs(_allShown, idx);
                    SetStatus($"Đang phát · {c.Title}");
                    return;
                }
            }
            var song = new YtmSong(c.VideoId, c.Title, c.Subtitle, "", "", c.ThumbUrl);
            _allShown = new List<YtmSong> { song };
            MusicPlayer.PlaySongs(new List<YtmSong> { song }, 0);
            SetStatus($"Đang phát · {c.Title}");
            return;
        }
        if (!string.IsNullOrEmpty(c.BrowseId))
        {
            // Artist channels are "UC…"; albums ("MPRE…") and playlists ("PL/VL/RD…") render as a track page.
            if (c.BrowseId.StartsWith("UC")) await ShowArtistPage(c.BrowseId, c.Title, c.ThumbUrl);
            else await ShowAlbumPage(c.BrowseId, c.Title, c.ThumbUrl);
        }
    }

    // ---- artist / album detail pages (rendered into DetailPanel) ----
    private int _detailSeq;
    private Button BuildBackButton()
    {
        var b = new Button
        {
            Content = "← Quay lại",
            Style = (Style)Application.Current.Resources["GhostBtn"],
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 0, 0, 12),
        };
        b.Click += (_, _) => GoBackFromDetail();
        PressFx(b);
        return b;
    }

    private async Task ShowArtistPage(string browseId, string fallbackName, string fallbackThumb = "")
    {
        int seq = ++_detailSeq;
        ShowPanel("detail");
        DetailPanel.Children.Clear();
        DetailPanel.Children.Add(BuildBackButton());
        SetStatus($"Đang mở “{fallbackName}”…");
        var artist = await YtmClient.ArtistPageAsync(browseId);
        if (seq != _detailSeq) return;
        AppLog.Log($"artist {browseId} -> name='{artist?.Name}' rows={artist?.Rows.Count ?? -1}");
        if (artist is null) { DetailPanel.Children.Add(EmptyState("Trống", "Không mở được trang nghệ sĩ.")); SetStatus("Không mở được"); return; }
        string thumb = !string.IsNullOrEmpty(artist.ThumbUrl) ? artist.ThumbUrl : fallbackThumb;
        DetailPanel.Children.Add(BuildDetailHeader(artist.Name, artist.Subtitle, thumb, null, null));
        foreach (var row in artist.Rows) DetailPanel.Children.Add(BuildShelfRow(row));
        SetStatus(artist.Name);
    }

    private async Task ShowAlbumPage(string browseId, string fallbackTitle, string fallbackThumb = "")
    {
        int seq = ++_detailSeq;
        ShowPanel("detail");
        DetailPanel.Children.Clear();
        DetailPanel.Children.Add(BuildBackButton());
        SetStatus($"Đang mở “{fallbackTitle}”…");
        var album = await YtmClient.AlbumPageAsync(browseId);
        if (seq != _detailSeq) return;
        AppLog.Log($"album {browseId} -> title='{album?.Title}' songs={album?.Songs.Count ?? -1}");
        if (album is null || album.Songs.Count == 0) { DetailPanel.Children.Add(EmptyState("Trống", "Không có bài trong mục này.")); SetStatus("Trống"); return; }
        _allShown = album.Songs;
        var songs = album.Songs;
        string displayTitle = !string.IsNullOrEmpty(album.Title) ? album.Title : fallbackTitle;
        string thumb = !string.IsNullOrEmpty(album.ThumbUrl) ? album.ThumbUrl : fallbackThumb;
        DetailPanel.Children.Add(BuildDetailHeader(
            displayTitle, album.Artist, thumb,
            "Phát tất cả", () => { _allShown = songs; MusicPlayer.PlaySongs(songs, 0); },
            "Thêm vào hàng đợi", () => { MusicPlayer.EnqueueRange(songs); SetStatus($"Đã thêm {songs.Count} bài vào hàng đợi"); }));
        var list = new StackPanel { Margin = new Thickness(0, 16, 0, 0) };
        foreach (var s in songs) list.Children.Add(BuildSongRow(s));
        DetailPanel.Children.Add(list);
        SetStatus($"{displayTitle} · {songs.Count} bài");
    }

    // A detail header: big cover + title + subtitle + optional primary/secondary actions.
    private Border BuildDetailHeader(string title, string subtitle, string thumbUrl, string? actionLabel, Action? onAction, string? secondaryLabel = null, Action? onSecondary = null)
    {
        var g = new Grid { Margin = new Thickness(0, 4, 0, 8) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var art = new Border { Width = 150, Height = 150, CornerRadius = new CornerRadius(14), ClipToBounds = true, Background = (Brush)FindResource("FieldBrush") };
        art.Clip = new System.Windows.Media.RectangleGeometry(new Rect(0, 0, 150, 150), 14, 14);
        var img = new Image { Stretch = Stretch.UniformToFill };
        art.Child = img;
        if (!string.IsNullOrEmpty(thumbUrl)) { var u = thumbUrl; _ = Task.Run(async () => { var bmp = await YtmClient.GetArtAsync(u); if (bmp is not null) await Dispatcher.BeginInvoke(() => img.Source = bmp); }); }
        Grid.SetColumn(art, 0); g.Children.Add(art);
        var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(18, 0, 0, 6) };
        var tt = new TextBlock { Text = title, FontSize = 30, FontWeight = FontWeights.Bold, Foreground = (Brush)FindResource("FgBrush"), TextWrapping = TextWrapping.Wrap }; Ref(tt, TextBlock.ForegroundProperty, "FgBrush");
        sp.Children.Add(tt);
        if (!string.IsNullOrEmpty(subtitle)) { var sst = new TextBlock { Text = subtitle, FontSize = 14, Foreground = (Brush)FindResource("MutedBrush"), Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap }; Ref(sst, TextBlock.ForegroundProperty, "MutedBrush"); sp.Children.Add(sst); }
        if (onAction is not null || onSecondary is not null)
        {
            var actRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 16, 0, 0) };
            if (onAction is not null)
            {
                var pb = new Button { Content = actionLabel ?? "Phát", Style = (Style)Application.Current.Resources["PrimaryBtn"] };
                pb.Click += (_, _) => onAction();
                PressFx(pb);
                actRow.Children.Add(pb);
            }
            if (onSecondary is not null)
            {
                var sb = new Button { Content = secondaryLabel ?? "Thêm", Style = (Style)Application.Current.Resources["GhostBtn"], Margin = new Thickness(onAction is not null ? 10 : 0, 0, 0, 0) };
                sb.Click += (_, _) => onSecondary();
                PressFx(sb);
                actRow.Children.Add(sb);
            }
            sp.Children.Add(actRow);
        }
        Grid.SetColumn(sp, 1); g.Children.Add(sp);
        return new Border { Child = g, Margin = new Thickness(0, 0, 0, 4) };
    }

    private Border BuildLoginBanner()
    {
        var dp = new DockPanel { LastChildFill = true };
        var b = new Button { Content = "Đăng nhập", Style = (Style)Application.Current.Resources["PrimaryBtn"], Margin = new Thickness(16, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        b.Click += (s, e) => MLogin_Click(s, e);
        DockPanel.SetDock(b, Dock.Right);
        dp.Children.Add(b);
        var btxt = new TextBlock { Text = "Đăng nhập Google để thấy đầy đủ các kệ cá nhân hoá như YouTube Music — bản khách chỉ hiện vài kệ.", Foreground = (Brush)FindResource("MutedBrush"), FontSize = 13, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap }; Ref(btxt, TextBlock.ForegroundProperty, "MutedBrush");
        dp.Children.Add(btxt);
        var bcard = new Border { Background = (Brush)FindResource("CardBrush"), BorderBrush = (Brush)FindResource("BorderBrush"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(14), Padding = new Thickness(16, 12, 16, 12), Margin = new Thickness(0, 4, 0, 16), Child = dp };
        Ref(bcard, Border.BackgroundProperty, "CardBrush"); Ref(bcard, Border.BorderBrushProperty, "BorderBrush");
        return bcard;
    }

    private static Border EmptyState(string title = "Chưa có nội dung", string sub = "Đăng nhập để nhận gợi ý cá nhân, hoặc bấm Làm mới.")
    {
        var sp = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 40, 0, 40) };
        var g = new TextBlock { Text = "\uE8D6", FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 44, Foreground = (Brush)FindResourceStatic("MutedBrush"), HorizontalAlignment = HorizontalAlignment.Center, Opacity = 0.6 }; Ref(g, TextBlock.ForegroundProperty, "MutedBrush");
        var t = new TextBlock { Text = title, FontSize = 18, FontWeight = FontWeights.SemiBold, Foreground = (Brush)FindResourceStatic("FgBrush"), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 14, 0, 0) }; Ref(t, TextBlock.ForegroundProperty, "FgBrush");
        var s = new TextBlock { Text = sub, FontSize = 13, Foreground = (Brush)FindResourceStatic("MutedBrush"), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center }; Ref(s, TextBlock.ForegroundProperty, "MutedBrush");
        sp.Children.Add(g); sp.Children.Add(t); sp.Children.Add(s);
        return new Border { Child = sp, HorizontalAlignment = HorizontalAlignment.Stretch };
    }

    private static TextBlock SectionHeader(string t) { var b = new TextBlock { Text = t, FontSize = 22, FontWeight = FontWeights.Bold, Foreground = (Brush)FindResourceStatic("FgBrush"), Margin = new Thickness(0, 20, 0, 12) }; Ref(b, TextBlock.ForegroundProperty, "FgBrush"); return b; }
    private static Brush FindResourceStatic(string k) => (Brush)System.Windows.Application.Current.FindResource(k);

    private Button BuildChip(YtmChip c)
    {
        var b = new Button { Content = c.Title, Margin = new Thickness(0, 0, 8, 8), Cursor = Cursors.Hand, FontWeight = FontWeights.SemiBold };
        b.Style = (Style)PageMusic.Resources["ChipBtn"];
        bool isActive = !string.IsNullOrEmpty(c.Params) && c.Params == _activeChipParams;
        if (isActive) { b.Background = (Brush)FindResource("AccentBrush"); b.Foreground = (Brush)FindResource("OnAccentBrush"); }
        b.Click += (_, _) =>
        {
            string? next = isActive ? null : (string.IsNullOrEmpty(c.Params) ? null : c.Params);
            _ = LoadHome(next);
        };
        PressFx(b);
        return b;
    }

    private Border BuildSongRow(YtmSong s)
    {
        var g = new Grid { Margin = new Thickness(0, 4, 16, 4) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var art = new Border { Width = 48, Height = 48, CornerRadius = new CornerRadius(8), ClipToBounds = true, Background = (Brush)FindResource("CardBrush") };
        art.Clip = new System.Windows.Media.RectangleGeometry(new Rect(0, 0, 48, 48), 8, 8);
        var sImg = new Image { Stretch = Stretch.UniformToFill };
        art.Child = sImg;
        if (!string.IsNullOrEmpty(s.ThumbUrl))
        { var u = s.ThumbUrl; _ = Task.Run(async () => { var bmp = await YtmClient.GetArtAsync(u); if (bmp is not null) await Dispatcher.BeginInvoke(() => sImg.Source = bmp); }); }
        Grid.SetColumn(art, 0); g.Children.Add(art);

        var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 8, 0) };
        var stT = new TextBlock { Text = s.Title, FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = (Brush)FindResource("FgBrush"), TextTrimming = TextTrimming.CharacterEllipsis }; Ref(stT, TextBlock.ForegroundProperty, "FgBrush");
        var stA = new TextBlock { Text = s.Artist, FontSize = 12, Foreground = (Brush)FindResource("MutedBrush"), TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 1, 0, 0) }; Ref(stA, TextBlock.ForegroundProperty, "MutedBrush");
        info.Children.Add(stT); info.Children.Add(stA);
        Grid.SetColumn(info, 1); g.Children.Add(info);

        var dur = new TextBlock { Text = s.Duration, Foreground = (Brush)FindResource("MutedBrush"), FontSize = 12, VerticalAlignment = VerticalAlignment.Center }; Ref(dur, TextBlock.ForegroundProperty, "MutedBrush");
        Grid.SetColumn(dur, 2); g.Children.Add(dur);

        var row = new Border { Child = g, CornerRadius = new CornerRadius(10), Padding = new Thickness(8, 6, 12, 6), Cursor = Cursors.Hand, Background = System.Windows.Media.Brushes.Transparent };
        var rowBg = new SolidColorBrush(System.Windows.Media.Colors.Transparent); row.Background = rowBg;
        var hoverC = ((SolidColorBrush)FindResource("HoverBrush")).Color;
        row.MouseEnter += (_, _) => rowBg.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(hoverC, TimeSpan.FromMilliseconds(140)));
        row.MouseLeave += (_, _) => rowBg.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(System.Windows.Media.Colors.Transparent, TimeSpan.FromMilliseconds(180)));
        PressFx(row);
        row.MouseLeftButtonUp += (_, _) => PlayShown(s);
        row.ContextMenu = BuildSongContextMenu(s, () => PlayShown(s));
        return row;
    }

    // ---------------- search ----------------
    private System.Windows.Threading.DispatcherTimer? _suggestTimer;
    private int _suggestSeq;
    private async void MSearch_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { SuggestPopup.IsOpen = false; await DoYtSearch(); }
        else if (e.Key == Key.Escape) SuggestPopup.IsOpen = false;
    }
    private void MSearchClear_Click(object sender, RoutedEventArgs e)
    {
        MSearch.Text = "";
        SuggestPopup.IsOpen = false;
        MSearch.Focus();
    }
    private void MSearch_TextChanged(object sender, TextChangedEventArgs e)
    {
        bool empty = string.IsNullOrEmpty(MSearch.Text);
        if (SearchPh is not null) SearchPh.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        if (MSearchClear is not null) MSearchClear.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        if (string.IsNullOrWhiteSpace(MSearch.Text)) { SuggestPopup.IsOpen = false; return; }
        if (_suggestTimer is null)
        {
            _suggestTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(320) };
            _suggestTimer.Tick += async (_, _) => { _suggestTimer!.Stop(); await LoadSuggestions(); };
        }
        _suggestTimer.Stop(); _suggestTimer.Start();
    }

    private async Task LoadSuggestions()
    {
        string q = MSearch.Text?.Trim() ?? "";
        if (string.IsNullOrWhiteSpace(q)) { SuggestPopup.IsOpen = false; return; }
        int seq = ++_suggestSeq;
        var (queries, songs) = await YtmClient.SearchSuggestionsAsync(q);
        if (seq != _suggestSeq || q != (MSearch.Text?.Trim() ?? "")) return; // stale
        SuggestPanel.Children.Clear();
        foreach (var s in songs) SuggestPanel.Children.Add(BuildSuggestSong(s));
        if (songs.Count > 0 && queries.Count > 0)
            SuggestPanel.Children.Add(new Border { Height = 1, Background = (Brush)Application.Current.Resources["BorderBrush"], Margin = new Thickness(8, 4, 8, 4) });
        foreach (var t in queries) SuggestPanel.Children.Add(BuildSuggestQuery(t));
        SuggestPopup.IsOpen = SuggestPanel.Children.Count > 0 && MSearch.IsFocused;
    }

    private Border SuggestRow(UIElement content, Action onClick)
    {
        var b = new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 8, 10, 8), Cursor = Cursors.Hand, Child = content };
        var bg = new SolidColorBrush(System.Windows.Media.Colors.Transparent); b.Background = bg;
        var hc = ((SolidColorBrush)Application.Current.Resources["HoverBrush"]).Color;
        b.MouseEnter += (_, _) => bg.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(hc, TimeSpan.FromMilliseconds(130)));
        b.MouseLeave += (_, _) => bg.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(System.Windows.Media.Colors.Transparent, TimeSpan.FromMilliseconds(170)));
        PressFx(b);
        b.MouseLeftButtonUp += (_, _) => onClick();
        return b;
    }
    private Border BuildSuggestQuery(string text)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        sp.Children.Add(new TextBlock { Text = "\uE721", FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 14, Foreground = (Brush)Application.Current.Resources["MutedBrush"], VerticalAlignment = VerticalAlignment.Center, Width = 26 });
        sp.Children.Add(new TextBlock { Text = text, Foreground = (Brush)Application.Current.Resources["FgBrush"], FontSize = 13, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
        return SuggestRow(sp, () => { MSearch.Text = text; SuggestPopup.IsOpen = false; _ = DoYtSearch(); });
    }
    private Border BuildSuggestSong(YtmSong s)
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var art = new Border { Width = 40, Height = 40, CornerRadius = new CornerRadius(6), ClipToBounds = true, Background = (Brush)Application.Current.Resources["FieldBrush"] };
        art.Clip = new System.Windows.Media.RectangleGeometry(new Rect(0, 0, 40, 40), 6, 6);
        var img = new Image { Stretch = Stretch.UniformToFill }; art.Child = img;
        if (!string.IsNullOrEmpty(s.ThumbUrl)) { var u = s.ThumbUrl; _ = Task.Run(async () => { var bmp = await YtmClient.GetArtAsync(u); if (bmp is not null) await Dispatcher.BeginInvoke(() => img.Source = bmp); }); }
        Grid.SetColumn(art, 0); g.Children.Add(art);
        var info = new StackPanel { Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        info.Children.Add(new TextBlock { Text = s.Title, FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = (Brush)Application.Current.Resources["FgBrush"], TextTrimming = TextTrimming.CharacterEllipsis });
        info.Children.Add(new TextBlock { Text = s.Artist, FontSize = 11, Foreground = (Brush)Application.Current.Resources["MutedBrush"], TextTrimming = TextTrimming.CharacterEllipsis });
        Grid.SetColumn(info, 1); g.Children.Add(info);
        var song = s;
        var row = SuggestRow(g, () => { SuggestPopup.IsOpen = false; MusicPlayer.PlaySongs(new List<YtmSong> { song }, 0); SetStatus($"Đang phát · {song.Title}"); });
        row.ContextMenu = BuildSongContextMenu(song, () => { SuggestPopup.IsOpen = false; MusicPlayer.PlaySongs(new List<YtmSong> { song }, 0); SetStatus($"Đang phát · {song.Title}"); });
        return row;
    }

    private string _lastQuery = "";
    private int _searchSeq;
    private async Task DoYtSearch()
    {
        string q = MSearch.Text?.Trim() ?? "";
        if (string.IsNullOrEmpty(q)) return;
        _lastQuery = q;
        int seq = ++_searchSeq;
        SuggestPopup.IsOpen = false;
        if (TabSearch is not null) TabSearch.IsChecked = true;
        ShowPanel("search");
        SetStatus("Đang tìm…");
        SearchPanel.Children.Clear();
        SearchPanel.Children.Add(BuildSearchChips(null));
        try
        {
            // Use SearchCardsAsync(q, null) so Artists/Albums/Playlists keep their BrowseId and open
            // their detail pages instead of being mis-parsed as playable songs by SearchAsync.
            var cards = await YtmClient.SearchCardsAsync(q, null);
            if (seq != _searchSeq) return;
            var songContext = cards.Where(x => x.VideoId is { Length: 11 })
                .Select(x => new YtmSong(x.VideoId, x.Title, x.Subtitle, "", "", x.ThumbUrl)).ToList();
            var wrap = new WrapPanel();
            foreach (var c in cards) wrap.Children.Add(BuildFeedCard(c, songContext));
            SearchPanel.Children.Add(wrap);
            SetStatus(cards.Count > 0 ? $"{cards.Count} kết quả" : "Không tìm thấy");
            AppLog.Log($"search '{q}' -> {cards.Count} cards");
        }
        catch (Exception ex) { if (seq != _searchSeq) return; AppLog.Error("DoYtSearch", ex); SetStatus("Lỗi tìm kiếm (kiểm tra mạng)"); }
    }

    // A row of type filters above search results (Songs / Albums / Artists / Playlists) — Aeri's Filter set.
    private WrapPanel BuildSearchChips(string? active)
    {
        var row = new WrapPanel { Margin = new Thickness(0, 4, 0, 14) };
        void Chip(string label, string filter)
        {
            bool isActive = active == label;
            var b = new Button { Content = label, Margin = new Thickness(0, 0, 8, 8), Cursor = Cursors.Hand, FontWeight = FontWeights.SemiBold };
            b.Style = (Style)PageMusic.Resources["ChipBtn"];
            if (isActive) { b.Background = (Brush)FindResource("AccentBrush"); b.Foreground = (Brush)FindResource("OnAccentBrush"); }
            b.Click += (_, _) => _ = isActive ? DoYtSearch() : RunSearchFilter(label, filter);
            PressFx(b);
            row.Children.Add(b);
        }
        Chip("Bài hát", YtmClient.SearchFilters.Songs);
        Chip("Album", YtmClient.SearchFilters.Albums);
        Chip("Nghệ sĩ", YtmClient.SearchFilters.Artists);
        Chip("Playlist", YtmClient.SearchFilters.Playlists);
        return row;
    }

    private async Task RunSearchFilter(string label, string filter)
    {
        if (string.IsNullOrEmpty(_lastQuery)) return;
        int seq = ++_searchSeq;
        if (TabSearch is not null) TabSearch.IsChecked = true;
        ShowPanel("search");
        SetStatus($"Đang tìm {label.ToLower()}…");
        SearchPanel.Children.Clear();
        SearchPanel.Children.Add(BuildSearchChips(label));
        var cards = await YtmClient.SearchCardsAsync(_lastQuery, filter);
        if (seq != _searchSeq) return;
        AppLog.Log($"filter '{label}' '{_lastQuery}' -> {cards.Count} cards");
        if (cards.Count == 0) { SearchPanel.Children.Add(EmptyState("Không tìm thấy " + label.ToLower(), "Thử từ khoá khác.")); SetStatus("Không tìm thấy"); return; }
        if (filter == YtmClient.SearchFilters.Songs)
        {
            // Songs: render as a playable list (clicking plays the whole filtered set, like the default search).
            var songs = cards.Where(c => c.VideoId is { Length: 11 })
                             .Select(c => new YtmSong(c.VideoId, c.Title, c.Subtitle, "", "", c.ThumbUrl)).ToList();
            var host = new StackPanel();
            RenderSongs(host, songs);
            SearchPanel.Children.Add(host);
            SetStatus($"{songs.Count} bài hát");
        }
        else
        {
            var wrap = new WrapPanel();
            foreach (var c in cards) wrap.Children.Add(BuildFeedCard(c));
            SearchPanel.Children.Add(wrap);
            SetStatus($"{cards.Count} {label.ToLower()}");
        }
    }

    // Save the current YouTube queue as a new private playlist on the account (Aeri: playlist/create).
    private async void SaveQueue_Click(object sender, RoutedEventArgs e)
    {
        if (YtmClient.Session is not { HasAuth: true }) { SetStatus("Hãy đăng nhập Google để lưu playlist"); return; }
        if (!MusicPlayer.UsingYouTube || MusicPlayer.YtResults.Count == 0) { SetStatus("Hàng đợi không có bài từ YouTube Music"); return; }
        var ids = new List<string>();
        var seen = new HashSet<string>();
        foreach (var s in MusicPlayer.YtResults) if (s.VideoId is { Length: 11 } && seen.Add(s.VideoId)) ids.Add(s.VideoId);
        if (ids.Count == 0) { SetStatus("Hàng đợi không có bài hợp lệ"); return; }
        var name = ThemedDialog.Prompt(this, "Lưu thành playlist", $"Tạo playlist mới với {ids.Count} bài đang trong hàng đợi.", "Playlist của tôi", "Lưu", "Huỷ");
        if (string.IsNullOrWhiteSpace(name)) return;
        SetStatus("Đang tạo playlist…");
        var (ok, _, err) = await YtmClient.CreatePlaylistAsync(name!, ids);
        SetStatus(ok ? $"Đã lưu playlist “{name}” · {ids.Count} bài" : "Không lưu được: " + err);
    }

    // ---------------- library ----------------
    private string _libraryMode = "";
    private async void MLiked_Click(object sender, RoutedEventArgs e) { _libraryMode = "liked"; await LoadPersonal(() => YtmClient.LikedAsync(), "Yêu thích"); }
    private async void MHistory2_Click(object sender, RoutedEventArgs e) { _libraryMode = "history"; await LoadPersonal(() => YtmClient.HistoryAsync(), "Lịch sử"); }
    private int _libSeq;
    private async Task LoadPersonal(Func<Task<List<YtmSong>>> f, string label)
    {
        if (YtmClient.Session is not { HasAuth: true }) { SetStatus("Hãy đăng nhập Google trước"); return; }
        int seq = ++_libSeq;
        ShowPanel("library");
        SetStatus("Đang tải " + label + "…");
        try
        {
            var list = await f();
            if (seq != _libSeq) return;
            RenderSongs(LibraryResults, list);
            SetStatus(list.Count > 0 ? $"{label} · {list.Count} bài" : $"{label} trống");
        }
        catch { if (seq == _libSeq) SetStatus("Không tải được " + label); }
    }

    // ---- library: playlists / albums / artists as card grids ----
    private async void MPlaylists_Click(object sender, RoutedEventArgs e) { _libraryMode = "playlists"; await LoadLibraryCards("FEmusic_liked_playlists", "Playlist"); }
    private async void MAlbums_Click(object sender, RoutedEventArgs e) { _libraryMode = "albums"; await LoadLibraryCards("FEmusic_liked_albums", "Album"); }
    private async void MArtists_Click(object sender, RoutedEventArgs e) { _libraryMode = "artists"; await LoadLibraryCards("FEmusic_library_corpus_artists", "Nghệ sĩ"); }
    private async Task LoadLibraryCards(string browseId, string label)
    {
        if (YtmClient.Session is not { HasAuth: true }) { SetStatus("Hãy đăng nhập Google trước"); return; }
        int seq = ++_libSeq;
        ShowPanel("library");
        SetStatus("Đang tải " + label + "…");
        var cards = await YtmClient.BrowseCardsAsync(browseId);
        if (seq != _libSeq) return;
        AppLog.Log($"library {browseId} -> {cards.Count} cards");
        LibraryResults.Children.Clear();
        _allShown.Clear();
        if (cards.Count == 0) { LibraryResults.Children.Add(EmptyState(label + " trống", "Bạn chưa có mục nào trong này.")); SetStatus(label + " trống"); return; }
        var wrap = new WrapPanel();
        foreach (var c in cards) wrap.Children.Add(BuildFeedCard(c));
        LibraryResults.Children.Add(wrap);
        SetStatus($"{label} · {cards.Count}");
    }

    // ---- like / unlike (heart) ----
    private bool _likeGuard;
    private async void MLike_Click(object sender, RoutedEventArgs e)
    {
        if (_likeGuard) return;
        var vid = MusicPlayer.CurrentVideoId;
        if (string.IsNullOrEmpty(vid)) { SetStatus("Chưa phát bài nào"); return; }
        if (YtmClient.Session is not { HasAuth: true }) { SetStatus("Hãy đăng nhập Google để thích bài"); SetLikeButtons(false); return; }
        bool nowLiked = (sender as System.Windows.Controls.Primitives.ToggleButton)?.IsChecked == true;
        var btn = sender as System.Windows.Controls.Primitives.ToggleButton;
        YtmClient.MarkLiked(vid!, nowLiked); // optimistic in the cache FIRST → the 500ms UI refresh won't flicker back
        SetLikeButtons(nowLiked);
        if (btn is not null) btn.IsEnabled = false;
        bool ok = await YtmClient.SetLikedAsync(vid!, nowLiked);
        if (btn is not null) btn.IsEnabled = true;
        if (!ok) { YtmClient.MarkLiked(vid!, !nowLiked); SetLikeButtons(!nowLiked); SetStatus("Không lưu được (thử lại)"); }
        else { _heartQueriedFor = vid; SetStatus(nowLiked ? "Đã thích" : "Đã bỏ thích"); } // don't let the next-sync override our own action
    }
    private void SetLikeButtons(bool liked)
    {
        _likeGuard = true;
        if (MLike is not null && MLike.IsChecked != liked) MLike.IsChecked = liked;
        if (NPLike is not null && NPLike.IsChecked != liked) NPLike.IsChecked = liked;
        _likeGuard = false;
    }
    // Re-sync the heart from the authoritative `next` likeStatus once per song, so it survives reloads
    // even when the FEmusic_liked_videos browse list lags (Aeri reads next for the same reason).
    private void EnsureHeartSync(string vid)
    {
        if (string.IsNullOrEmpty(vid) || vid == _heartQueriedFor) return;
        _heartQueriedFor = vid;
        _ = Task.Run(async () =>
        {
            var st = await YtmClient.GetLikeStatusAsync(vid);
            if (st.HasValue && vid == MusicPlayer.CurrentVideoId)
                Dispatcher.BeginInvoke(() => { YtmClient.MarkLiked(vid, st.Value); SetLikeButtons(st.Value); });
        });
    }
    private bool _likedRequested;
    private string _heartQueriedFor = "";   // videoId we've already re-synced from the authoritative next likeStatus
    private void EnsureLikedLoaded()
    {
        if (_likedRequested || YtmClient.Session is not { HasAuth: true }) return;
        _likedRequested = true;
        _ = Task.Run(async () =>
        {
            await YtmClient.LoadLikedSetAsync();
            await Dispatcher.BeginInvoke(() => SetLikeButtons(YtmClient.IsKnownLiked(MusicPlayer.CurrentVideoId)));
        });
    }

    private void UpdateLoginBtn()
    {
        bool signedIn = YtmClient.Session is { HasAuth: true };
        // The logged-in state is shown by the header avatar + name; the library button is only the
        // login entry point, so hide it once signed in (no redundant "Đã đăng nhập" chip).
        if (MLoginBtn is not null)
        {
            MLoginBtn.Content = "Đăng nhập Google";
            MLoginBtn.Visibility = signedIn ? Visibility.Collapsed : Visibility.Visible;
        }
        if (AccountBtn is not null && AccountGlyph is not null)
        {
            var nm = YtmClient.Session?.Name;
            AccountBtn.ToolTip = signedIn ? (string.IsNullOrWhiteSpace(nm) ? "Đã đăng nhập — bấm để mở menu" : nm) : "Đăng nhập Google";
            AccountGlyph.Foreground = signedIn ? (Brush)Application.Current.Resources["AccentBrush"] : (Brush)Application.Current.Resources["MutedBrush"];
        }
        if (AccountName is not null)
        {
            if (ReferenceEquals(AccountName.Tag, null)) { AccountName.SetResourceReference(TextBlock.ForegroundProperty, "FgBrush"); AccountName.Tag = "fg"; }
            var nm = YtmClient.Session?.Name;
            if (signedIn && !string.IsNullOrWhiteSpace(nm)) { AccountName.Text = nm; AccountName.Visibility = Visibility.Visible; }
            else AccountName.Visibility = Visibility.Collapsed;
        }
        RefreshAvatar();
    }

    // Show the real Google avatar when logged in (populated after the home fetch), else the generic glyph.
    private void RefreshAvatar()
    {
        if (AccountImg is null || AccountGlyph is null) return;
        bool signedIn = YtmClient.Session is { HasAuth: true };
        string? raw = signedIn ? YtmClient.Session!.Avatar : null;
        string? url = string.IsNullOrEmpty(raw) ? null : raw!.Split('=')[0] + "=s96-c";
        if (string.IsNullOrEmpty(url)) { AccountImg.Visibility = Visibility.Collapsed; AccountImg.Source = null; AccountGlyph.Visibility = Visibility.Visible; return; }
        if (ReferenceEquals(AccountImg.Tag, url)) return; // already showing this avatar
        AccountImg.Tag = url;
        var u = url!;
        _ = Task.Run(async () =>
        {
            var bmp = await YtmClient.GetArtAsync(u);
            if (bmp is not null) await Dispatcher.BeginInvoke(() => { AccountImg.Source = bmp; AccountImg.Visibility = Visibility.Visible; AccountGlyph.Visibility = Visibility.Collapsed; });
        });
    }

    // Fetch Google name+avatar via the account API when signed in but not yet populated (e.g. older session).
    private void EnsureAccount()
    {
        if (YtmClient.Session is not { HasAuth: true } s) return;
        if (!string.IsNullOrEmpty(s.Avatar) && !string.IsNullOrEmpty(s.Name)) return;
        _ = Task.Run(async () =>
        {
            var (nm, av) = await YtmClient.GetAccountAsync();
            if (string.IsNullOrEmpty(nm) && string.IsNullOrEmpty(av)) return;
            await Dispatcher.BeginInvoke(() =>
            {
                if (!string.IsNullOrEmpty(av)) YtmClient.Session!.Avatar = av;
                if (!string.IsNullOrEmpty(nm)) YtmClient.Session!.Name = nm;
                try { YtmClient.Session!.Save(); } catch { }
                UpdateLoginBtn();
            });
        });
    }

    private void AccountBtn_Click(object sender, RoutedEventArgs e)
    {
        if (YtmClient.Session is { HasAuth: true } s)
        {
            AccountMenu.Children.Clear();
            var who = string.IsNullOrWhiteSpace(s.Name) ? "Đã đăng nhập" : s.Name;
            AccountMenu.Children.Add(new TextBlock { Text = who, FontWeight = FontWeights.SemiBold, FontSize = 14, Margin = new Thickness(4, 2, 4, 8), Foreground = (Brush)Application.Current.Resources["FgBrush"] });
            AccountMenu.Children.Add(BuildMenuRow("Đăng xuất", () => { AccountPopup.IsOpen = false; DoLogout(); }));
            AccountPopup.PlacementTarget = AccountBtn;
            AccountPopup.IsOpen = true;
        }
        else
        {
            // Signed out: the cookie fallback lives here (Music tab), not in the Google login window.
            AccountMenu.Children.Clear();
            AccountMenu.Children.Add(new TextBlock { Text = "Tài khoản YouTube Music", FontWeight = FontWeights.SemiBold, FontSize = 14, Margin = new Thickness(4, 2, 4, 8), Foreground = (Brush)Application.Current.Resources["FgBrush"] });
            AccountMenu.Children.Add(BuildMenuRow("Đăng nhập bằng Google", () => { AccountPopup.IsOpen = false; MLogin_Click(sender, e); }));
            AccountMenu.Children.Add(BuildMenuRow("Dán cookie", () => { AccountPopup.IsOpen = false; OpenCookieLogin(); }));
            AccountPopup.PlacementTarget = AccountBtn;
            AccountPopup.IsOpen = true;
        }
    }

    private void OpenCookieLogin()
    {
        var w = new CookieLoginWindow { Owner = this };
        if (w.ShowDialog() == true) { UpdateLoginBtn(); EnsureAccount(); _entered = true; ApplyGate(); _homeLoaded = false; _allShown.Clear(); _ = LoadHome(); SetStatus("Đã đăng nhập bằng cookie."); }
    }

    private void DoLogout()
    {
        if (!ThemedDialog.Confirm(this, "Đăng xuất", "Đăng xuất khỏi YouTube Music?\n\nBạn sẽ cần đăng nhập lại để nghe nhạc cá nhân hoá.", "Đăng xuất", "Huỷ")) return;
        try { YtmClient.Session?.Clear(); } catch { }
        YtmClient.ClearAccountState();
        MusicPlayer.ClearUrlCache();
        _likedRequested = false;
        _heartQueriedFor = "";
        SetLikeButtons(false);
        YtmClient.Session = null;
        UpdateLoginBtn();
        _homeLoaded = false; _ = LoadHome();
        SetStatus("Đã đăng xuất");
    }

    private Border BuildMenuRow(string text, Action onClick)
    {
        var bg = new SolidColorBrush(System.Windows.Media.Colors.Transparent);
        var b = new Border { Background = bg, CornerRadius = new CornerRadius(7), Padding = new Thickness(12, 9, 14, 9), Cursor = Cursors.Hand };
        var hc = ((SolidColorBrush)Application.Current.Resources["HoverBrush"]).Color;
        b.MouseEnter += (_, _) => bg.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(hc, TimeSpan.FromMilliseconds(120)));
        b.MouseLeave += (_, _) => bg.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(System.Windows.Media.Colors.Transparent, TimeSpan.FromMilliseconds(150)));
        b.Child = new TextBlock { Text = text, Foreground = (Brush)Application.Current.Resources["FgBrush"], FontSize = 13.5, VerticalAlignment = VerticalAlignment.Center };
        b.MouseLeftButtonUp += (_, _) => onClick();
        return b;
    }
    private void MLogin_Click(object sender, RoutedEventArgs e)
    {
        var w = new YtmLoginWindow { Owner = this };
        if (w.ShowDialog() == true) { UpdateLoginBtn(); EnsureAccount(); _entered = true; ApplyGate(); _homeLoaded = false; _allShown.Clear(); _ = LoadHome(); SetStatus("Đã đăng nhập."); }
    }

    // ---- Settings → YouTube Music account (matches Aeri: cookie paste is a hidden fallback here, not in the login window) ----
    private void UpdateYtAccountUi()
    {
        if (YtAcctStatus is null) return;
        var s = YtmClient.Session;
        if (s is { HasAuth: true })
        {
            YtAcctStatus.Text = string.IsNullOrWhiteSpace(s.Name) ? "Đã đăng nhập" : s.Name;
            YtLogoutBtn.Visibility = Visibility.Visible;
        }
        else
        {
            YtAcctStatus.Text = "Chưa đăng nhập";
            YtLogoutBtn.Visibility = Visibility.Collapsed;
        }
    }
    private void YtGoogle_Click(object sender, RoutedEventArgs e) => MLogin_Click(sender, e);
    private void YtLogout_Click(object sender, RoutedEventArgs e) => DoLogout();
    private void YtOpenCookieWin_Click(object sender, RoutedEventArgs e) => OpenCookieLogin();

    // ---------------- queue panel ----------------
    private void MusicScroll_Wheel(object sender, MouseWheelEventArgs e)
    {
        // Force vertical wheel to scroll the content even when the cursor is over a horizontal shelf strip
        // (nested horizontal ScrollViewers otherwise swallow the wheel event).
        // Eased smooth-scroll via a lerp timer (animating the read-only offset DP is overwritten by ScrollViewer).
        if (sender is ScrollViewer sv) { SmoothScroll.Of(sv, false).To(sv.VerticalOffset - e.Delta); e.Handled = true; }
    }

    /// Frame-rate-agnostic eased scroller: interpolates toward a target on the actual render tick
    /// (CompositionTarget.Rendering) with time-based easing, so motion stays fluid at any present rate.
    private sealed class SmoothScroll
    {
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ScrollViewer, SmoothScroll> Table = new();
        private readonly ScrollViewer _sv; private readonly bool _horiz; private double _target;
        private bool _hooked; private DateTime _last; private double _tau = 34;
        private SmoothScroll(ScrollViewer sv, bool horiz) { _sv = sv; _horiz = horiz; }
        public static SmoothScroll Of(ScrollViewer sv, bool horiz)
        {
            if (!Table.TryGetValue(sv, out var s)) { s = new SmoothScroll(sv, horiz); Table.Add(sv, s); }
            return s;
        }
        public void To(double t, double tau = 34)
        {
            double max = _horiz ? _sv.ScrollableWidth : _sv.ScrollableHeight;
            _target = Math.Clamp(t, 0, Math.Max(0, max));
            _tau = Math.Max(6, tau);
            if (!_hooked) { _last = DateTime.UtcNow; System.Windows.Media.CompositionTarget.Rendering += OnRender; _hooked = true; }
        }
        private void OnRender(object? sender, EventArgs e)
        {
            var now = DateTime.UtcNow; double dt = (now - _last).TotalMilliseconds; _last = now;
            double cur = _horiz ? _sv.HorizontalOffset : _sv.VerticalOffset;
            double k = 1 - Math.Exp(-dt / _tau); // time-based ease → identical feel at 60 or 144Hz
            double next = cur + (_target - cur) * k;
            if (Math.Abs(_target - next) < 0.5) { Set(_target); Stop(); }
            else Set(next);
        }
        private void Set(double v) { if (_horiz) _sv.ScrollToHorizontalOffset(v); else _sv.ScrollToVerticalOffset(v); }
        private void Stop() { if (_hooked) { System.Windows.Media.CompositionTarget.Rendering -= OnRender; _hooked = false; } }
    }
    private void MQueueToggle_Click(object sender, RoutedEventArgs e)
    {
        if (QueuePanel.Visibility == Visibility.Visible)
        {
            var tt = new TranslateTransform(0, 0); QueuePanel.RenderTransform = tt;
            var fo = new DoubleAnimation(0, TimeSpan.FromMilliseconds(200)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }, FillBehavior = FillBehavior.HoldEnd };
            QueuePanel.BeginAnimation(OpacityProperty, fo);
            var tx = new DoubleAnimation(40, TimeSpan.FromMilliseconds(220)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn } };
            tx.Completed += (_, _) => QueuePanel.Visibility = Visibility.Collapsed;
            tt.BeginAnimation(TranslateTransform.XProperty, tx);
        }
        else
        {
            RenderQueue();
            var tt = new TranslateTransform(40, 0); QueuePanel.RenderTransform = tt;
            QueuePanel.Opacity = 0; QueuePanel.Visibility = Visibility.Visible;
            QueuePanel.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(240)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
            tt.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(280)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        }
    }
    private int _qVer = -1, _qIndex = -1;
    private void RenderQueue()
    {
        var list = MusicPlayer.YtResults;
        int cur = MusicPlayer.YtIndex;
        int ver = MusicPlayer.QueueVersion;
        if (ver == _qVer && cur == _qIndex) return; // unchanged → skip rebuild & avoid StringBuilder allocation
        _qVer = ver; _qIndex = cur;
        QueueList.Items.Clear();
        if (list.Count == 0)
        {
            QueueList.Items.Add(new TextBlock
            {
                Text = "Hàng đợi trống",
                Foreground = (Brush)FindResource("MutedBrush"),
                FontSize = 13,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(12, 28, 12, 12),
            });
            return;
        }
        for (int i = 0; i < list.Count; i++)
        {
            bool isCur = i == cur;
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var txt = new TextBlock
            {
                Text = $"{list[i].Title} — {list[i].Artist}", FontSize = 12,
                TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center,
                Foreground = isCur ? (Brush)FindResource("OnAccentBrush") : (Brush)FindResource("FgBrush"),
            };
            Grid.SetColumn(txt, 0); grid.Children.Add(txt);

            var btns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(btns, 1);
            var style = (Style)Application.Current.Resources["IconBtn"];
            Button Mk(string glyph, string tip, bool enabled, Action act)
            {
                var b = new Button { Content = glyph, ToolTip = tip, Width = 26, Height = 26, FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 12, Style = style, IsEnabled = enabled };
                b.Click += (_, _) => act();
                return b;
            }
            int idx = i;
            btns.Children.Add(Mk("\uE70E", "Lên", idx > 0, () => MusicPlayer.MoveInQueue(idx, idx - 1)));
            btns.Children.Add(Mk("\uE70D", "Xuống", idx < list.Count - 1, () => MusicPlayer.MoveInQueue(idx, idx + 1)));
            btns.Children.Add(Mk("\uE74D", "Xóa", true, () => MusicPlayer.RemoveFromQueue(idx)));
            grid.Children.Add(btns);

            var row = new Border
            {
                Background = isCur ? (Brush)FindResource("AccentBrush") : System.Windows.Media.Brushes.Transparent,
                CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 5, 8, 5), Margin = new Thickness(10, 0, 10, 6),
                Cursor = Cursors.Hand, Child = grid,
            };
            row.MouseLeftButtonUp += (_, e) => { if (e.OriginalSource is DependencyObject d && FindButton(d) is null) MusicPlayer.PlayYt(idx); };
            row.ContextMenu = BuildSongContextMenu(list[i], () => MusicPlayer.PlayYt(idx), queueIndex: idx);
            QueueList.Items.Add(row);
        }
    }
    private static Button? FindButton(DependencyObject? o)
    {
        while (o != null) { if (o is Button b) return b; o = System.Windows.Media.VisualTreeHelper.GetParent(o); }
        return null;
    }

    // ---------------- now-playing sync ----------------
    private string _lastMTime = "";
    private void UpdateMusicUi()
    {
        Dispatcher.BeginInvoke(new Action(() =>
        {
            string cur = MusicPlayer.Title;
            MNowTitle.Text = string.IsNullOrEmpty(cur) ? "Chưa phát gì" : cur;
            MNowArtist.Text = MusicPlayer.Artist;
            MStatus.Text = MusicPlayer.IsPlaying
                ? (MusicPlayer.UsingYouTube ? "Đang phát · YouTube Music" : "Đang phát · Nhạc trên máy")
                : (string.IsNullOrEmpty(cur) ? "" : "Tạm dừng");
            MPlayBtn.Content = MusicPlayer.IsPlaying ? "\uE769" : "\uE768"; // pause / play (MDL2)
            if (MusicPlayer.UsingYouTube && !string.IsNullOrEmpty(MusicPlayer.CurrentVideoId))
            {
                EnsureLikedLoaded();
                SetLikeButtons(YtmClient.IsKnownLiked(MusicPlayer.CurrentVideoId));
                EnsureHeartSync(MusicPlayer.CurrentVideoId);
            }
            else SetLikeButtons(false);
            var art = MusicPlayer.Art;
            if (!ReferenceEquals(art, _lastArtRef)) { _lastArtRef = art; MArt.Source = art; UpdateBackdrop(art); }
            var pos = MusicPlayer.Position; var dur = MusicPlayer.Duration;
            if (!_seekDragging) { MSeek.Maximum = Math.Max(1, dur.TotalSeconds); MSeek.Value = Math.Min(pos.TotalSeconds, MSeek.Maximum); }
            string mt = $"{FmtTs(pos)} / {(dur.TotalSeconds > 0 ? FmtTs(dur) : "--:--")}";
            if (mt != _lastMTime) { _lastMTime = mt; MTime.Text = mt; }
            if (QueuePanel.Visibility == Visibility.Visible) RenderQueue();
            if (NowPlaying.Visibility == Visibility.Visible) UpdateNowPlaying();
        }));
    }
    private BitmapSource? _lastArtRef;

    // ---------------- Now Playing (full-screen + karaoke lyrics) ----------------
    private void OpenNowPlaying_Click(object sender, RoutedEventArgs e)
    {
        ShowOverlay(NowPlaying, 60);
        RenderLyrics();
        BuildViz();
        UpdateNowPlaying();
        if (!_vizHooked) { System.Windows.Media.CompositionTarget.Rendering += Viz_Render; _vizHooked = true; }
    }
    private void CloseNowPlaying_Click(object sender, RoutedEventArgs e)
    {
        HideOverlay(NowPlaying, 60, () => { if (_vizHooked) { System.Windows.Media.CompositionTarget.Rendering -= Viz_Render; _vizHooked = false; } });
    }

    // ---- Karaoke (full-screen, letter-by-letter wave + glow; behaviour re-implemented, not copied from Aeri) ----
    private sealed class KLetter { public TextBlock Tb = null!; public TranslateTransform Tt = null!; public SolidColorBrush Brush = null!; public double Time; public double Amt; }
    private sealed class KLine { public FrameworkElement Panel = null!; public TranslateTransform Slide = null!; public ScaleTransform Scale = null!; public double Start, End; public readonly List<KLetter> Letters = new(); public bool GlowOn; public bool WordSynced; }
    private readonly List<KLine> _kLines = new();
    private bool _kHooked; private DateTime _kLast;
    private int _kActiveIdx = -1;
    private SolidColorBrush? _kAccent, _kMuted;

    private void Karaoke_Click(object sender, RoutedEventArgs e)
    {
        EnterFs(); // true monitor fullscreen (covers taskbar + sidebar), not just the in-app area
        KaraokeTitle.Text = string.IsNullOrEmpty(MusicPlayer.Title) ? "—" : MusicPlayer.Title;
        KaraokeArtist.Text = MusicPlayer.Artist;
        KaraokeArt.Source = MusicPlayer.Art;
        _kTrackKey = MusicPlayer.CurrentTrackKey;
        ApplyKaraokeBackdrop(MusicPlayer.Art);
        BuildKaraoke();
        ShowOverlay(KaraokeView, 40);
        if (!_kHooked) { System.Windows.Media.CompositionTarget.Rendering += Karaoke_Tick; _kHooked = true; }
    }
    private void CloseKaraoke_Click(object sender, RoutedEventArgs e)
    {
        HideOverlay(KaraokeView, 40, () => { if (_kHooked) { System.Windows.Media.CompositionTarget.Rendering -= Karaoke_Tick; _kHooked = false; } });
        ExitFs();
    }

    // ---- true fullscreen (cover the whole monitor incl. taskbar) for karaoke ----
    private WindowStyle _fsStyle; private ResizeMode _fsResize; private WindowState _fsState; private bool _fsTop; private double _fsMaxW, _fsMaxH; private bool _fsActive;
    private void EnterFs()
    {
        if (_fsActive) return; _fsActive = true;
        _fsStyle = WindowStyle; _fsResize = ResizeMode; _fsState = WindowState; _fsTop = Topmost; _fsMaxW = MaxWidth; _fsMaxH = MaxHeight;
        WindowState = WindowState.Normal;
        MaxWidth = double.PositiveInfinity; MaxHeight = double.PositiveInfinity;
        WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize; Topmost = true;
        WindowState = WindowState.Maximized;
    }
    private void ExitFs()
    {
        if (!_fsActive) return; _fsActive = false;
        WindowState = WindowState.Normal;
        Topmost = _fsTop; WindowStyle = _fsStyle; ResizeMode = _fsResize; MaxWidth = _fsMaxW; MaxHeight = _fsMaxH;
        WindowState = _fsState;
    }

    // Tint the karaoke background toward the album art's dominant colour (immersive, like the reference),
    // kept dark enough that the lyrics stay readable.
    private void ApplyKaraokeBackdrop(BitmapSource? art)
    {
        if (art is null) { KaraokeView.SetResourceReference(BackgroundProperty, "WindowBgBrush"); return; }
        try
        {
            var c = AverageColor(art);
            byte M(byte v, double f, double add) => (byte)Math.Clamp(v * f + add, 0, 255);
            var top = Color.FromRgb(M(c.R, 0.42, 26), M(c.G, 0.42, 20), M(c.B, 0.42, 30));
            var bot = Color.FromRgb(M(c.R, 0.16, 10), M(c.G, 0.16, 8), M(c.B, 0.16, 14));
            var g = new LinearGradientBrush(top, bot, new Point(0, 0), new Point(0.3, 1));
            KaraokeView.Background = g;
        }
        catch { KaraokeView.SetResourceReference(BackgroundProperty, "WindowBgBrush"); }
    }

    private void BuildKaraoke(IReadOnlyList<LrcLine>? overrideLines = null)
    {
        KaraokeLines.Children.Clear(); _kLines.Clear(); _kActiveIdx = -1;
        _kAccent = (SolidColorBrush)FindResource("AccentBrush");
        _kMuted = new SolidColorBrush(Color.FromArgb(180, 238, 238, 244)); // light translucent dim (karaoke bg is always dark/tinted)
        var lines = overrideLines ?? MusicPlayer.Lyrics;
        if (lines.Count == 0)
        {
            KaraokeLines.Children.Add(new TextBlock { Text = "Không tìm thấy lời bài hát.", Foreground = (Brush)FindResource("MutedBrush"), FontSize = 26, HorizontalAlignment = HorizontalAlignment.Center, TextWrapping = TextWrapping.Wrap });
            return;
        }
        var muted = _kMuted;
        for (int i = 0; i < lines.Count; i++)
        {
            double start = lines[i].Time.TotalSeconds;
            double end = i + 1 < lines.Count ? lines[i + 1].Time.TotalSeconds : start + 5;
            double span = Math.Max(0.1, end - start);
            var kl = new KLine { Start = start, End = end };
            var slide = new TranslateTransform(0, 26); var scale = new ScaleTransform(1, 1);
            var row = new WrapPanel
            {
                HorizontalAlignment = HorizontalAlignment.Left,
                MaxWidth = 1400,
                Margin = new Thickness(0, 22, 0, 22),
                RenderTransformOrigin = new Point(0.5, 0.5),
                Opacity = 0.42,
                RenderTransform = new TransformGroup { Children = { slide, scale } }
            };
            kl.Slide = slide; kl.Scale = scale; kl.Panel = row;
            var text = lines[i].Text ?? "";
            var wsrc = lines[i].Words;
            bool wordLevel = wsrc is { Length: > 0 };
            kl.WordSynced = wordLevel;
            int totalChars = 0; foreach (var ch in text) if (!char.IsWhiteSpace(ch)) totalChars++; if (totalChars == 0) totalChars = 1;
            int seen = 0;
            if (wordLevel)
            {
                // Exact per-word timing from the source: spread each word's letters across its real window.
                foreach (var w in wsrc!)
                {
                    if (string.IsNullOrEmpty(w.Text)) continue;
                    int wl = 0; foreach (var ch in w.Text) if (!char.IsWhiteSpace(ch)) wl++; if (wl == 0) wl = 1;
                    double wspan = Math.Max(0.05, w.EndSec - w.StartSec);
                    var wPanel = new StackPanel { Orientation = Orientation.Horizontal };
                    int ci = 0;
                    foreach (var ch in w.Text)
                    {
                        if (char.IsWhiteSpace(ch)) continue;
                        double lt = w.StartSec + (ci + 0.5) / wl * wspan; ci++;
                        var tt = new TranslateTransform(0, 0);
                        var br = new SolidColorBrush(muted.Color);
                        var tb = new TextBlock { Text = ch.ToString(), FontSize = 44, FontWeight = FontWeights.Bold, Foreground = br, Opacity = 0.6, RenderTransform = tt };
                        wPanel.Children.Add(tb);
                        kl.Letters.Add(new KLetter { Tb = tb, Tt = tt, Brush = br, Time = lt, Amt = 0 });
                    }
                    row.Children.Add(wPanel);
                    row.Children.Add(new TextBlock { Text = " ", FontSize = 44, FontWeight = FontWeights.Bold });
                }
            }
            else
            {
                // Line-level only (LRCLib): front-load letters into a realistic singing window.
                double singDur = Math.Min(span, Math.Max(0.4, totalChars * 0.11));
                foreach (var word in text.Split(' '))
                {
                    if (word.Length == 0) continue;
                    var wPanel = new StackPanel { Orientation = Orientation.Horizontal };
                    foreach (var ch in word)
                    {
                        double lt = start + (seen + 0.5) / totalChars * singDur; seen++;
                        var tt = new TranslateTransform(0, 0);
                        var br = new SolidColorBrush(muted.Color);
                        var tb = new TextBlock { Text = ch.ToString(), FontSize = 44, FontWeight = FontWeights.Bold, Foreground = br, Opacity = 0.6, RenderTransform = tt };
                        wPanel.Children.Add(tb);
                        kl.Letters.Add(new KLetter { Tb = tb, Tt = tt, Brush = br, Time = lt, Amt = 0 });
                    }
                    row.Children.Add(wPanel);
                    row.Children.Add(new TextBlock { Text = " ", FontSize = 44, FontWeight = FontWeights.Bold });
                }
            }
            KaraokeLines.Children.Add(row);
            _kLines.Add(kl);
        }
    }

    private string _kTrackKey = "";
    private void Karaoke_Tick(object? sender, EventArgs e)
    {
        if (KaraokeView.Visibility != Visibility.Visible) return;
        if (MusicPlayer.CurrentTrackKey != _kTrackKey) // song changed while karaoke open → refresh header, art and lyrics
        {
            _kTrackKey = MusicPlayer.CurrentTrackKey;
            KaraokeTitle.Text = string.IsNullOrEmpty(MusicPlayer.Title) ? "—" : MusicPlayer.Title;
            KaraokeArtist.Text = MusicPlayer.Artist;
            KaraokeArt.Source = MusicPlayer.Art;
            ApplyKaraokeBackdrop(MusicPlayer.Art);
            BuildKaraoke();
        }
        if (_kLines.Count == 0) return;
        var now = DateTime.UtcNow; _kLast = now; // run every render frame for smooth continuous motion
        double pos = MusicPlayer.Position.TotalSeconds;

        int activeIdx = -1;
        for (int i = 0; i < _kLines.Count; i++) { if (_kLines[i].Start <= pos) activeIdx = i; else break; }

        // Line-level + scroll changes only when the active line actually switches (not every frame).
        if (activeIdx != _kActiveIdx)
        {
            if (_kActiveIdx >= 0 && _kActiveIdx < _kLines.Count) SetLineState(_kLines[_kActiveIdx], false);
            if (activeIdx >= 0) SetLineState(_kLines[activeIdx], true);
            _kActiveIdx = activeIdx;
            if (activeIdx >= 0)
            {
                var ap = _kLines[activeIdx].Panel;
                ap.UpdateLayout();
                double y = ap.TransformToVisual(KaraokeLines).Transform(new Point(0, 0)).Y;
                double off = y + ap.ActualHeight / 2 - KaraokeScroll.ViewportHeight / 2;
                SmoothScroll.Of(KaraokeScroll, false).To(Math.Max(0, off), 140); // eased, not a hard jump
            }
        }

        // Letter-level: continuous highlight sweep on the active line — each letter's colour, opacity and
        // rise are interpolated by how far the playhead has passed it, so motion is smooth (not a hard snap).
        if (activeIdx >= 0)
        {
            var kl = _kLines[activeIdx];
            var ac = _kAccent!.Color; var mu = _kMuted!.Color;
            const double fade = 0.18;  // soft edge per letter (Aeri-style), not a hard snap
            double p = kl.WordSynced ? pos : pos + 0.115;  // word-level: exact (no lead); line-level: small lead
            foreach (var L in kl.Letters)
            {
                double amt = (p - L.Time) / fade;
                amt = amt <= 0 ? 0 : (amt >= 1 ? 1 : amt);
                amt = amt * amt * (3 - 2 * amt); // smoothstep → softer ease, less stiff
                if (amt == L.Amt) continue; // unchanged since last frame
                L.Amt = amt;
                L.Brush.Color = LerpColor(mu, ac, amt);
                L.Tb.Opacity = 0.5 + 0.5 * amt;
                L.Tt.Y = (1 - amt) * 6; // gentle rise into place as it lights
            }
        }
    }

    private static Color LerpColor(Color a, Color b, double t) => Color.FromArgb(
        (byte)(a.A + (b.A - a.A) * t), (byte)(a.R + (b.R - a.R) * t),
        (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));

    // Set a karaoke line's active/inactive look with motion (slide + fade + scale + glow), and reset its letters when dimming.
    private void SetLineState(KLine kl, bool active)
    {
        if (active)
        {
            Animate(kl.Panel, UIElement.OpacityProperty, 1.0, 280);
            Animate(kl.Slide, TranslateTransform.YProperty, 0.0, 340, new CubicEase { EasingMode = EasingMode.EaseOut });
            Animate(kl.Scale, ScaleTransform.ScaleXProperty, 1.0, 340, new CubicEase { EasingMode = EasingMode.EaseOut });
            Animate(kl.Scale, ScaleTransform.ScaleYProperty, 1.0, 340, new CubicEase { EasingMode = EasingMode.EaseOut });
            if (!kl.GlowOn)
            {
                kl.Panel.Effect = new System.Windows.Media.Effects.DropShadowEffect { Color = _kAccent?.Color ?? Colors.White, BlurRadius = 14, ShadowDepth = 0, Opacity = 0.75 };
                kl.GlowOn = true;
            }
        }
        else
        {
            Animate(kl.Panel, UIElement.OpacityProperty, 0.42, 320);
            Animate(kl.Slide, TranslateTransform.YProperty, -26.0, 360);
            Animate(kl.Scale, ScaleTransform.ScaleXProperty, 0.94, 360);
            Animate(kl.Scale, ScaleTransform.ScaleYProperty, 0.94, 360);
            if (kl.GlowOn) { kl.Panel.Effect = null; kl.GlowOn = false; }
            var mu = _kMuted!.Color;
            foreach (var L in kl.Letters) { L.Amt = 0; L.Brush.Color = mu; L.Tb.Opacity = 0.5; L.Tt.Y = 0; }
        }
    }
    private static void Animate(UIElement t, DependencyProperty dp, double to, int ms, IEasingFunction? ease = null)
        => t.BeginAnimation(dp, new DoubleAnimation(to, TimeSpan.FromMilliseconds(ms)) { EasingFunction = ease });
    private static void Animate(System.Windows.Media.Animation.Animatable t, DependencyProperty dp, double to, int ms, IEasingFunction? ease = null)
        => t.BeginAnimation(dp, new DoubleAnimation(to, TimeSpan.FromMilliseconds(ms)) { EasingFunction = ease });

    // ---- visualizer ----
    private bool _vizBuilt, _vizHooked;
    private readonly List<System.Windows.Shapes.Rectangle> _vizBars = new();
    private void BuildViz()
    {
        if (_vizBuilt) return;
        _vizBuilt = true;
        var accent = (Brush)Application.Current.Resources["AccentBrush"];
        for (int i = 0; i < 28; i++)
        {
            var r = new System.Windows.Shapes.Rectangle { Width = 6, Height = 56, RadiusX = 3, RadiusY = 3, Margin = new Thickness(2, 0, 2, 0), VerticalAlignment = VerticalAlignment.Bottom, Fill = accent, Opacity = 0.85, RenderTransformOrigin = new Point(0.5, 1), RenderTransform = new ScaleTransform(1, 0.28) };
            _vizBars.Add(r); VizPanel.Children.Add(r);
        }
    }
    private DateTime _lastViz;
    private void Viz_Render(object? sender, EventArgs e)
    {
        if (NowPlaying.Visibility != Visibility.Visible) return;
        if (_vizBars.Count > 0)
        {
            var now = DateTime.UtcNow;
            if ((now - _lastViz).TotalMilliseconds >= 33) // ~30fps cap to keep CPU low & motion smooth
            {
                _lastViz = now;
                var spec = MusicPlayer.GetSpectrum(_vizBars.Count);
                for (int i = 0; i < _vizBars.Count; i++)
                {
                    var st = (ScaleTransform)_vizBars[i].RenderTransform;
                    st.ScaleY = Math.Clamp(i < spec.Length ? spec[i] : 0.28, 0.28, 1.0);
                }
            }
        }
        LyricSweep(MusicPlayer.Position.TotalSeconds); // per-frame word sweep for the active line
    }

    // ---- sleep timer ----
    private void SleepBtn_Click(object sender, RoutedEventArgs e)
    {
        var cm = new ContextMenu();
        foreach (var (label, mins) in new[] { ("15 phút", 15), ("30 phút", 30), ("45 phút", 45), ("60 phút", 60), ("Tắt hẹn giờ", 0) })
        {
            int mm = mins;
            var mi = new MenuItem { Header = label };
            mi.Click += (_, _) => { MusicPlayer.SetSleepTimer(mm); SetStatus(mm > 0 ? $"Hẹn ngủ sau {mm} phút" : "Đã tắt hẹn giờ ngủ"); };
            cm.Items.Add(mi);
        }
        cm.PlacementTarget = SleepBtn; cm.IsOpen = true;
    }

    private void Norm_Chk(object sender, RoutedEventArgs e) => MusicPlayer.NormalizeEnabled = NormChk.IsChecked == true;

    private void NPSeek_Start(object sender, System.Windows.Controls.Primitives.DragStartedEventArgs e) => _npSeekDragging = true;
    private void NPSeek_Drag(object sender, System.Windows.Controls.Primitives.DragCompletedEventArgs e) { _npSeekDragging = false; MusicPlayer.Seek(NPSeek.Value); }
    private void NPShuffle_Chk(object sender, RoutedEventArgs e) => MusicPlayer.Shuffle = NPShuffle.IsChecked == true;

    private bool _npSeekDragging;
    private sealed class NPWord { public TextBlock Tb = null!; public SolidColorBrush Brush = null!; public double Start, Dur; }
    private sealed class NPLine { public WrapPanel Panel = null!; public ScaleTransform Sc = null!; public TimeSpan Time; public double Start, End; public readonly List<NPWord> Words = new(); public bool Active; public bool WordSynced; }
    private readonly List<NPLine> _lyricLines = new();

    // Pro-rate a line's words across [start,end] by character count (spaces take no time) — the same
    // approach Aeri/Better-Lyrics uses for line-synced sources, since LRC has no per-word timestamps.
    private static List<(string text, double start, double dur)> BuildWordTimes(string text, double start, double end)
    {
        var ws = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var outp = new List<(string, double, double)>();
        int total = 0; foreach (var w in ws) total += w.Length; if (total == 0) total = 1;
        // Front-load the sweep into a realistic singing window (~0.11s/char) instead of stretching it across
        // the whole gap to the next line — otherwise fast lines trail behind the singing in the silent tail.
        double span = Math.Max(0.1, end - start), acc = 0;
        double sing = Math.Min(span, Math.Max(0.4, total * 0.11));
        foreach (var w in ws)
        {
            double s = start + sing * acc / total; acc += w.Length; double e = start + sing * acc / total;
            outp.Add((w, s, Math.Max(0.05, e - s)));
        }
        return outp;
    }

    private void UpdateNowPlaying()
    {
        NPTitle.Text = string.IsNullOrEmpty(MusicPlayer.Title) ? "—" : MusicPlayer.Title;
        NPArtist.Text = MusicPlayer.Artist;
        NPArtBig.Source = MusicPlayer.Art;
        NPPlayBtn.Content = MusicPlayer.IsPlaying ? "\uE769" : "\uE768";
        NPShuffle.IsChecked = MusicPlayer.Shuffle; UpdateRepeatUI();
        var pos = MusicPlayer.Position; var dur = MusicPlayer.Duration;
        if (!_npSeekDragging) { NPSeek.Maximum = Math.Max(1, dur.TotalSeconds); NPSeek.Value = Math.Min(pos.TotalSeconds, NPSeek.Maximum); }
        NPNow.Text = FmtTs(pos);
        NPTotal.Text = dur.TotalSeconds > 0 ? FmtTs(dur) : "--:--";
        HighlightLyric(pos);
    }

    private void RenderLyrics()
    {
        NPLyrics.Children.Clear(); _lyricLines.Clear(); _lastLine = -2;
        var lines = MusicPlayer.Lyrics;
        if (lines.Count == 0)
        {
            NPLyrics.Children.Add(new TextBlock { Text = "Không tìm thấy lời bài hát.", Foreground = (Brush)Application.Current.Resources["MutedBrush"], FontSize = 14, Margin = new Thickness(0, 8, 0, 0), TextWrapping = TextWrapping.Wrap });
            return;
        }
        var mutedC = ((SolidColorBrush)Application.Current.Resources["MutedBrush"]).Color;
        for (int i = 0; i < lines.Count; i++)
        {
            var l = lines[i];
            double start = l.Time.TotalSeconds;
            double end = i + 1 < lines.Count ? lines[i + 1].Time.TotalSeconds : start + 5;
            var sc = new ScaleTransform(1, 1);
            var panel = new WrapPanel
            {
                Margin = new Thickness(0, 8, 0, 8), RenderTransformOrigin = new Point(0, 0.5), RenderTransform = sc,
                Cursor = System.Windows.Input.Cursors.Hand, Opacity = 0.82,
            };
            var np = new NPLine { Panel = panel, Sc = sc, Time = l.Time, Start = start, End = end, WordSynced = l.Words is { Length: > 0 } };
            string txt = string.IsNullOrWhiteSpace(l.Text) ? "♪" : l.Text;
            IEnumerable<(string wt, double wstart, double wdur)> wordTimes =
                l.Words is { Length: > 0 }
                    ? System.Linq.Enumerable.Select(l.Words, w => (w.Text.TrimEnd(), w.StartSec, Math.Max(0.05, w.EndSec - w.StartSec)))
                    : BuildWordTimes(txt, start, end);
            foreach (var (wt, wstart, wdur) in wordTimes)
            {
                var br = new SolidColorBrush(mutedC);
                var tb = new TextBlock { Text = wt, FontSize = 16, FontWeight = FontWeights.Normal, Foreground = br };
                panel.Children.Add(tb);
                panel.Children.Add(new TextBlock { Text = " ", FontSize = 16 });
                np.Words.Add(new NPWord { Tb = tb, Brush = br, Start = wstart, Dur = wdur });
            }
            var t = l.Time;
            panel.MouseLeftButtonUp += (_, _) => MusicPlayer.Seek(t.TotalSeconds);
            _lyricLines.Add(np);
            NPLyrics.Children.Add(panel);
        }
    }

    private int _lastLine = -2;
    private void HighlightLyric(TimeSpan pos)
    {
        if (_lyricLines.Count == 0) return;
        int idx = MusicPlayer.CurrentLineIndex(pos);
        if (idx != _lastLine)
        {
            _lastLine = idx;
            var mutedC = ((SolidColorBrush)Application.Current.Resources["MutedBrush"]).Color;
            for (int i = 0; i < _lyricLines.Count; i++)
            {
                var np = _lyricLines[i]; bool on = i == idx;
                if (on == np.Active) continue;
                np.Active = on;
                if (!on) foreach (var w in np.Words) w.Brush.Color = mutedC; // non-active lines fully dim
                np.Panel.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(on ? 1.0 : 0.82, TimeSpan.FromMilliseconds(260)));
                np.Sc.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(on ? 1.03 : 1.0, TimeSpan.FromMilliseconds(300)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
                np.Sc.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(on ? 1.03 : 1.0, TimeSpan.FromMilliseconds(300)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
            }
            if (idx >= 0 && idx < _lyricLines.Count)
            {
                var pn = _lyricLines[idx].Panel; pn.UpdateLayout();
                double off = pn.TransformToVisual(NPLyrics).Transform(new Point(0, 0)).Y - NPLyricsScroll.ViewportHeight / 2 + pn.ActualHeight / 2;
                SmoothScroll.Of(NPLyricsScroll, false).To(Math.Max(0, off), 200);
            }
        }
        LyricSweep(pos.TotalSeconds);
    }

    // Spotify-style progressive reveal on the active line: each word fades dim→accent as the playhead
    // reaches it. Aeri timing constants: ~115 ms lead, sweep over 1.6× the word duration, 10 % lead-in.
    private void LyricSweep(double pos)
    {
        if (_lastLine < 0 || _lastLine >= _lyricLines.Count) return;
        var accentC = ((SolidColorBrush)Application.Current.Resources["AccentBrush"]).Color;
        var mutedC = ((SolidColorBrush)Application.Current.Resources["MutedBrush"]).Color;
        bool ws = _lyricLines[_lastLine].WordSynced;
        double p = ws ? pos : pos + 0.115; // word-level: exact timing (no lead); line-level: small lead to feel synced
        foreach (var w in _lyricLines[_lastLine].Words)
        {
            double lead = ws ? 0 : w.Dur * 0.1;
            double amt = (p - (w.Start - lead)) / (ws ? Math.Max(0.08, w.Dur) : Math.Max(0.12, w.Dur));
            amt = amt <= 0 ? 0 : (amt >= 1 ? 1 : amt);
            amt = amt * amt * (3 - 2 * amt); // smoothstep → soft ease-in/out, not a hard linear ramp
            var c = LerpColor(mutedC, accentC, amt);
            if (w.Brush.Color != c) w.Brush.Color = c;
        }
    }

    // Animate the backdrop toward the album art's dominant colour, tinted over a theme-appropriate base.
    private static byte T(double v) => (byte)Math.Clamp((int)Math.Round(v), 0, 255);
    private void UpdateBackdrop(BitmapSource? art)
    {
        bool light = Settings.Str("theme", "dark") == "light";
        if (art is null) { ResetBackdrop(); return; }
        try
        {
            var c = AverageColor(art);
            Color c1, c2;
            if (light)
            {
                // bright base with a gentle cover tint (keeps text readable)
                c1 = Color.FromArgb(255, T(232 + c.R * 0.10), T(232 + c.G * 0.10), T(236 + c.B * 0.10));
                c2 = Color.FromArgb(255, T(214 + c.R * 0.10), T(214 + c.G * 0.10), T(220 + c.B * 0.10));
            }
            else
            {
                // subtle tint toward the cover colour over a near-black base (avoid muddy/brown)
                c1 = Color.FromArgb(255, T(c.R * 0.16 + 26), T(c.G * 0.16 + 26), T(c.B * 0.16 + 30));
                c2 = Color.FromArgb(255, T(c.R * 0.06 + 12), T(c.G * 0.06 + 12), T(c.B * 0.06 + 15));
            }
            Animate(Bs1, c1); Animate(Bs2, c2);
        }
        catch { }
    }
    private void ResetBackdrop()
    {
        bool light = Settings.Str("theme", "dark") == "light";
        Animate(Bs1, light ? Color.FromRgb(0xF2, 0xF3, 0xF6) : Color.FromRgb(0x14, 0x14, 0x14));
        Animate(Bs2, light ? Color.FromRgb(0xE6, 0xE8, 0xEC) : Color.FromRgb(0x0C, 0x0C, 0x0C));
    }
    private void Animate(GradientStop gs, Color to)
    {
        if (to == gs.Color) return;
        var a = new ColorAnimation(to, TimeSpan.FromMilliseconds(600)) { FillBehavior = FillBehavior.HoldEnd };
        gs.BeginAnimation(GradientStop.ColorProperty, a);
    }
    private static Color AverageColor(BitmapSource src)
    {
        var conv = new FormatConvertedBitmap(src, PixelFormats.Bgra32, null, 0);
        int w = conv.PixelWidth, h = conv.PixelHeight;
        int stride = w * 4; var px = new byte[stride * h];
        conv.CopyPixels(px, stride, 0);
        long r = 0, g = 0, b = 0; int n = 0;
        for (int i = 0; i < px.Length; i += 64) { b += px[i]; g += px[i + 1]; r += px[i + 2]; n++; }
        if (n == 0) return Colors.Gray;
        return Color.FromRgb((byte)(r / n), (byte)(g / n), (byte)(b / n));
    }

    // ---------------- transport ----------------
    private void MToggle(object sender, RoutedEventArgs e) => MusicPlayer.Toggle();
    private void MPrev(object sender, RoutedEventArgs e) => MusicPlayer.Prev();
    private void MNext(object sender, RoutedEventArgs e) => MusicPlayer.Next();
    private void MSeek_Start(object sender, System.Windows.Controls.Primitives.DragStartedEventArgs e) => _seekDragging = true;
    private void MSeek_Drag(object sender, System.Windows.Controls.Primitives.DragCompletedEventArgs e) { _seekDragging = false; MusicPlayer.Seek(MSeek.Value); }
    private void MRepeat_Click(object sender, RoutedEventArgs e)
    {
        MusicPlayer.Repeat = MusicPlayer.Repeat switch
        {
            MusicPlayer.RepeatMode.Off => MusicPlayer.RepeatMode.All,
            MusicPlayer.RepeatMode.All => MusicPlayer.RepeatMode.One,
            _ => MusicPlayer.RepeatMode.Off,
        };
        UpdateRepeatUI();
        SetStatus(MusicPlayer.Repeat switch { MusicPlayer.RepeatMode.All => "Lặp tất cả", MusicPlayer.RepeatMode.One => "Lặp 1 bài", _ => "Tắt lặp lại" });
    }

    // Reflect the 3-state repeat on both buttons: Off = dim repeat-all glyph, All = accent repeat-all, One = accent repeat-one.
    private void UpdateRepeatUI()
    {
        var m = MusicPlayer.Repeat;
        string glyph = m == MusicPlayer.RepeatMode.One ? "\uE8ED" : "\uE8EE";
        var fg = m == MusicPlayer.RepeatMode.Off
            ? (Brush)Application.Current.Resources["MutedBrush"]
            : (Brush)Application.Current.Resources["AccentBrush"];
        foreach (var b in new[] { MRepeat, NPRepeat })
            if (b is not null) { b.Content = glyph; b.Foreground = fg; b.ToolTip = m switch { MusicPlayer.RepeatMode.All => "Lặp: tất cả", MusicPlayer.RepeatMode.One => "Lặp: 1 bài", _ => "Lặp: tắt" }; }
    }
    private void MShuffle_Chk(object sender, RoutedEventArgs e) => MusicPlayer.Shuffle = MShuffle.IsChecked == true;

    private static string HumanSize(long b) => b switch
    {
        < 1024 => $"{b} B",
        < 1048576 => $"{b / 1024.0:F1} KB",
        < 1073741824 => $"{b / 1048576.0:F1} MB",
        _ => $"{b / 1073741824.0:F2} GB",
    };

    private void LoadShelf()
    {
        ShelfList.Items.Clear();
        foreach (var it in J("shelf.list").EnumerateArray())
        {
            long id = it.GetProperty("id").GetInt64();
            string path = it.GetProperty("path").GetString() ?? "";
            string name = it.GetProperty("name").GetString() ?? path;
            bool exists = it.GetProperty("exists").GetBoolean();
            bool isDir = it.GetProperty("isDir").GetBoolean();
            long size = it.GetProperty("size").GetInt64();

            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var tile = new Border { Width = 38, Height = 38, CornerRadius = new CornerRadius(10), VerticalAlignment = VerticalAlignment.Center, Background = Track };
            tile.Child = new TextBlock { Text = isDir ? "\uE8B7" : "\uE8A5", FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 18, Foreground = (Brush)Application.Current.Resources["AccentBrush"], HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(tile, 0); g.Children.Add(tile);
            var sp = new StackPanel { Margin = new Thickness(12, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
            sp.Children.Add(new TextBlock { Text = name, Foreground = Fg, FontWeight = FontWeights.SemiBold, FontSize = 14, TextTrimming = TextTrimming.CharacterEllipsis });
            string parent = "";
            try { parent = System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(path) ?? "") ?? ""; } catch { }
            string meta = exists ? (isDir ? "Thư mục" : HumanSize(size)) + (parent.Length > 0 ? "  ·  " + parent : "") : "Không tìm thấy file";
            var metaBlock = new TextBlock { Text = meta, Foreground = Muted, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis };
            sp.Children.Add(metaBlock);
            string grp = it.TryGetProperty("grp", out var gp) ? gp.GetString() ?? "" : "";
            var grpRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
            grpRow.Children.Add(new TextBlock { Text = "Nhóm", Foreground = Muted, FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Width = 42 });
            var grpBox = new TextBox { Text = grp, Width = 150, Style = (Style)FindResource("Input"), ToolTip = "Nhóm (Enter để lưu)" };
            var grpHost = new Grid { Width = 150 };
            grpHost.Children.Add(grpBox);
            var grpPh = new TextBlock { Text = "không có…", Foreground = Muted, FontSize = 12, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false, Visibility = string.IsNullOrEmpty(grp) ? Visibility.Visible : Visibility.Collapsed };
            grpBox.TextChanged += (_, _) => grpPh.Visibility = string.IsNullOrEmpty(grpBox.Text) ? Visibility.Visible : Visibility.Collapsed;
            grpHost.Children.Add(grpPh);
            grpRow.Children.Add(grpHost);
            long gid2 = id;
            void SaveGrp() { var g2 = grpBox.Text.Trim(); if (g2 != grp) { CoreNative.Call("shelf.setGroup", JsonSerializer.Serialize(new { id = gid2, grp = g2 })); grp = g2; } }
            grpBox.KeyDown += (_, ke) => { if (ke.Key == Key.Enter) { SaveGrp(); LoadShelf(); } };
            grpBox.LostFocus += (_, _) => SaveGrp();
            sp.Children.Add(grpRow);
            Grid.SetColumn(sp, 1);
            g.Children.Add(sp);

            var ops = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var open = IconAct("\uE8A7", exists ? "Mở" : "Không tìm thấy file", (_, _) => { try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); } catch { } });
            open.IsEnabled = exists;
            var reveal = IconAct("\uE838", "Mở trong thư mục", (_, _) => { try { Process.Start("explorer.exe", $"/select,\"{path}\""); } catch { } });
            reveal.IsEnabled = exists;
            var del = IconAct("\uE74D", "Xoá khỏi kệ (không xoá file gốc)", (_, _) => { CoreNative.Call("shelf.delete", $"{{\"id\":{id}}}"); LoadShelf(); });
            ops.Children.Add(open); ops.Children.Add(reveal); ops.Children.Add(del);
            Grid.SetColumn(ops, 2);
            g.Children.Add(ops);
            var shelfRow = RowShell(g);
            shelfRow.ToolTip = path;
            if (!exists) { shelfRow.Opacity = 0.6; tile.Child = new TextBlock { Text = "\uE783", FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 18, Foreground = Muted, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }; }
            ShelfList.Items.Add(shelfRow);
        }
        if (ShelfList.Items.Count == 0)
            ShelfList.Items.Add(new TextBlock { Text = "Kệ trống — kéo-thả file vào, hoặc bấm “Thêm file”.", Foreground = Muted });
    }

    private void AddShelfFiles(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Multiselect = true, Title = "Chọn file để đưa lên kệ" };
        if (dlg.ShowDialog() != true) return;
        foreach (var path in dlg.FileNames)
        {
            string name = Path.GetFileName(path);
            CoreNative.Call("shelf.add", JsonSerializer.Serialize(new { path, name }));
        }
        LoadShelf();
    }

    private void ClearShelf(object sender, RoutedEventArgs e) { CoreNative.Call("shelf.clear"); LoadShelf(); }

    private void ClearAllData(object sender, RoutedEventArgs e)
    {
        if (ThemedDialog.Confirm(this, "Xoá toàn bộ dữ liệu",
                "Xoá toàn bộ dữ liệu (thông báo, task, ghi chú, nhắc, clipboard, kệ)? Cài đặt được giữ lại. Không thể hoàn tác.",
                "Xoá hết", "Huỷ"))
        { CoreNative.Call("data.clear"); LoadSettings(); }
    }

    private void ResetSettings(object sender, RoutedEventArgs e)
    {
        if (ThemedDialog.Confirm(this, "Đặt lại cài đặt",
                "Đặt lại toàn bộ cài đặt (theme, accent, autostart, retention, cạnh pill…)? Dữ liệu không bị xoá.",
                "Đặt lại", "Huỷ"))
        { CoreNative.Call("settings.reset"); Theme.Apply(); LoadSettings(); }
    }

    private string? _capturingHk;

    private static string FmtCombo(string stored, uint dMods, uint dVk)
    {
        var (mods, vk) = IslandWindow.ParseHk(stored, dMods, dVk);
        var parts = new System.Collections.Generic.List<string>();
        if ((mods & 2) != 0) parts.Add("Ctrl");
        if ((mods & 1) != 0) parts.Add("Alt");
        if ((mods & 4) != 0) parts.Add("Shift");
        if ((mods & 8) != 0) parts.Add("Win");
        var key = vk >= 0x41 && vk <= 0x5A ? ((char)vk).ToString()
                : vk >= 0x30 && vk <= 0x39 ? ((char)vk).ToString()
                : KeyInterop.KeyFromVirtualKey((int)vk).ToString();
        parts.Add(key);
        return string.Join("+", parts);
    }

    private void UpdateHkLabels()
    {
        HkPaletteBtn.Content = FmtCombo(Settings.Str("hk_palette", ""), 7, 0x4B);
        HkDashboardBtn.Content = FmtCombo(Settings.Str("hk_dashboard", ""), 3, 0x44);
        HkIslandBtn.Content = FmtCombo(Settings.Str("hk_island", ""), 3, 0x49);
    }

    private void Hk_Click(object sender, RoutedEventArgs e)
    {
        _capturingHk = (string)((Button)sender).Tag;
        HkHint.Text = "Đang chờ tổ hợp phím mới… (Esc để huỷ)";
        HkHint.Visibility = Visibility.Visible;
        Focus();
    }

    private void ClearQueue_Click(object sender, RoutedEventArgs e)
    {
        if (MusicPlayer.YtResults.Count == 0) return;
        MusicPlayer.ClearQueue();
        RenderQueue();
        SetStatus("Đã xoá hàng đợi");
    }

    private void Dash_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && KaraokeView.Visibility == Visibility.Visible) { CloseKaraoke_Click(this, new RoutedEventArgs()); e.Handled = true; return; }
        if (e.Key == Key.Escape && NowPlaying.Visibility == Visibility.Visible) { CloseNowPlaying_Click(this, new RoutedEventArgs()); e.Handled = true; return; }
        if (e.Key == Key.Escape && _immersive) { ToggleImmersive(false); e.Handled = true; return; }
        // Music playback shortcuts when not capturing hotkeys and not typing into a text input.
        if (_capturingHk is null && _page == "music"
            && e.OriginalSource is not System.Windows.Controls.Primitives.TextBoxBase)
        {
            if (e.Key == Key.Space) { MusicPlayer.Toggle(); e.Handled = true; return; }
            if (e.Key == Key.Left && MusicPlayer.Duration.TotalSeconds > 0) { MusicPlayer.Seek(MusicPlayer.Position.TotalSeconds - 5); e.Handled = true; return; }
            if (e.Key == Key.Right && MusicPlayer.Duration.TotalSeconds > 0) { MusicPlayer.Seek(MusicPlayer.Position.TotalSeconds + 5); e.Handled = true; return; }
        }
        if (_capturingHk is null) return;
        if (e.Key == Key.Escape) { _capturingHk = null; HkHint.Visibility = Visibility.Collapsed; e.Handled = true; return; }
        if (e.Key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt
            or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin) { e.Handled = true; return; }

        var m = Keyboard.Modifiers;
        if (m == ModifierKeys.None) { e.Handled = true; return; } // require a modifier
        uint mods = (uint)(((m & ModifierKeys.Control) != 0 ? 2u : 0) | ((m & ModifierKeys.Alt) != 0 ? 1u : 0)
                        | ((m & ModifierKeys.Shift) != 0 ? 4u : 0) | ((m & ModifierKeys.Windows) != 0 ? 8u : 0));
        uint vk = (uint)KeyInterop.VirtualKeyFromKey(e.Key);
        Settings.Set(_capturingHk, $"{mods}|{vk}");
        _capturingHk = null;
        HkHint.Visibility = Visibility.Collapsed;
        UpdateHkLabels();
        App.Island?.LoadHotkeys();
        e.Handled = true;
    }

    private void Shelf_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void Shelf_Drop(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        foreach (var f in (string[])e.Data.GetData(DataFormats.FileDrop))
            CoreNative.Call("shelf.add", JsonSerializer.Serialize(new { path = f, name = Path.GetFileName(f) }));
        LoadShelf();
    }
    private void SetThemeDark(object sender, RoutedEventArgs e) { if (_loadingSettings) return; Settings.Set("theme", "dark"); Theme.Apply(); }

    private void SetThemeLight(object sender, RoutedEventArgs e) { if (_loadingSettings) return; Settings.Set("theme", "light"); Theme.Apply(); }
    private void ToggleAutostart(object sender, RoutedEventArgs e)
    {
        if (_loadingSettings) return;
        if (AutostartChk.IsChecked == true) { Autostart.Enable(); Settings.Set("autostart", true); }
        else { Autostart.Disable(); Settings.Set("autostart", false); }
    }

    private void NotifCapture_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingSettings) return;
        bool on = NotifCaptureChk.IsChecked == true;
        Settings.Set("notif_capture", on);
        NotifyWatcher.SetEnabled(on && ModuleManager.IsEnabled("notifications"));
    }

    private void ClipKeep_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingSettings) return;
        if (ClipKeep.SelectedItem is int k)
        {
            Settings.Set("clip_keep", k.ToString());
            CoreNative.Call("clipboard.trim", $"{{\"keep\":{k}}}");
        }
    }

    private void Vol_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loadingSettings) return;
        int v = (int)Math.Round(e.NewValue);
        if (VolumeService.SetVolume(v)) VolLabel.Text = $"{v}%";
    }

    private void Mute_Click(object sender, RoutedEventArgs e) => VolumeService.ToggleMute();

    private bool _loadingSettings;
    private void LoadSettings()
    {
        _loadingSettings = true;
        ModuleManager.Reload();
        bool light = Settings.Str("theme", "dark") == "light";
        ThemeLight.IsChecked = light; ThemeDark.IsChecked = !light;
        AutostartChk.IsChecked = Autostart.IsEnabled();
        NotifCaptureChk.IsChecked = Settings.Bool("notif_capture", true);
        UpdateYtAccountUi();
        int vol = VolumeService.GetVolume();
        if (vol >= 0) { VolSlider.Value = vol; VolLabel.Text = $"{vol}%"; } else VolLabel.Text = "n/a";

        if (ClipKeep.Items.Count == 0)
            foreach (int k in new[] { 50, 100, 200, 500 }) ClipKeep.Items.Add(k);
        int keep = int.TryParse(Settings.Str("clip_keep", "200"), out var kk) ? kk : 200;
        ClipKeep.SelectedItem = keep;

        AboutInfo.Text = "NEXORA — trình đồng hành cho Windows (WPF + Rust core). Local-first, open-source-first.\n" +
                         $"App {CoreNative.Version()} · ABI {CoreNative.AbiVersion()} · {J("modules.list").GetArrayLength()} chức năng · DB: {App.DbPath}";
        UpdateHkLabels();
        var di = J("data.info");
        DataInfo.Text = $"Dữ liệu: {di.GetProperty("notifications").GetInt64()} thông báo · " +
                        $"{di.GetProperty("tasks").GetInt64()} việc · {di.GetProperty("notes").GetInt64()} ghi chú · " +
                        $"{di.GetProperty("reminders").GetInt64()} nhắc · {di.GetProperty("clipboard").GetInt64()} clipboard · " +
                        $"{di.GetProperty("shelf").GetInt64()} kệ · {di.GetProperty("dbBytes").GetInt64() / 1024} KB DB";
        _loadingSettings = false;

        AccentRow.Children.Clear();
        string[] accents = { "#FF6A00", "#3B82F6", "#22C55E", "#A855F7", "#EF4444", "#EAB308" };
        foreach (var a in accents)
        {
            var sw = new Button
            {
                Width = 26,
                Height = 26,
                Margin = new Thickness(0, 0, 8, 0),
                Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(a)),
                BorderBrush = (Brush)Application.Current.Resources["BorderBrush"],
                BorderThickness = new Thickness(1),
                ToolTip = a,
            };
            string hex = a;
            sw.Click += (_, _) => { Settings.Set("accent", hex); Theme.Apply(); LoadSettings(); };
            AccentRow.Children.Add(sw);
        }

        ModuleList.Items.Clear();
        foreach (var m in J("modules.list").EnumerateArray())
        {
            string id = m.GetProperty("id").GetString()!;
            // Infrastructure modules are always-on and not user-facing features → hide from the
            // toggle list (a checkbox you shouldn't/can't meaningfully turn off is a fake affordance).
            if (id == "hardware-hud" || id == "core" || id == "settings") continue;
            bool en = m.GetProperty("enabled").GetBoolean();
            var row = new Border
            {
                Background = CardBg,
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12),
                Margin = new Thickness(0, 0, 0, 6),
            };
            var chk = new CheckBox
            {
                Content = m.GetProperty("name").GetString(),
                Foreground = Fg,
                IsChecked = en,
            };
            chk.Click += (_, _) => { if (_loadingSettings) return; ModuleManager.SetEnabled(id, chk.IsChecked == true); };
            row.Child = chk;
            ModuleList.Items.Add(row);
        }
    }
}
