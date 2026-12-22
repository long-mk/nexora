using System;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace Nexora.App;

public partial class DashboardWindow : Window
{
    private static Brush Fg => (Brush)Application.Current.Resources["FgBrush"];
    private static Brush Muted => (Brush)Application.Current.Resources["MutedBrush"];
    private static Brush CardBg => (Brush)Application.Current.Resources["CardBrush"];

    public DashboardWindow()
    {
        InitializeComponent();
        for (int h = 0; h < 24; h++) ReminderTime.Items.Add($"{h:00}:00");
        ReminderTime.SelectedIndex = Math.Min(23, DateTime.Now.Hour + 1);
        ReminderDate.SelectedDate = DateTime.Today;
        Loaded += (_, _) => Show("overview");
    }

    private void Nav_Click(object sender, RoutedEventArgs e) => Show((string)((Button)sender).Tag);

    public void Navigate(string page) => Show(page);

    private string _page = "overview";
    private void Show(string page)
    {
        _page = page;
        PageOverview.Visibility = On(page, "overview");
        PageSystem.Visibility = On(page, "system");
        PageHardware.Visibility = On(page, "hardware");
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
            case "hardware": LoadHardware(); break;
            case "notif": LoadNotif(); break;
            case "prod": LoadProd(); break;
            case "reminders": LoadReminders(); break;
            case "clip": LoadClip(); break;
            case "screen": LoadScreen(); break;
            case "music": LoadMusic(); break;
            case "shelf": LoadShelf(); break;
            case "settings": LoadSettings(); break;
        }
    }

    private static Visibility On(string cur, string page) => cur == page ? Visibility.Visible : Visibility.Collapsed;

    private static JsonElement J(string op, string? arg = null)
    {
        string raw = CoreNative.Call(op, arg);
        return JsonDocument.Parse(raw).RootElement.Clone();
    }

    private static Border Card(string title, string value)
    {
        var sp = new StackPanel();
        sp.Children.Add(new TextBlock { Text = title, Foreground = Muted, FontSize = 12 });
        sp.Children.Add(new TextBlock { Text = value, Foreground = Fg, FontSize = 20, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 4, 0, 0) });
        return new Border
        {
            Background = CardBg,
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(14),
            Margin = new Thickness(0, 0, 12, 12),
            MinWidth = 180,
            Child = sp,
        };
    }

    private static string FmtUptime(ulong secs)
    {
        var ts = TimeSpan.FromSeconds(secs);
        return ts.TotalDays >= 1 ? $"{(int)ts.TotalDays}d {ts.Hours}h" : $"{ts.Hours}h {ts.Minutes}m";
    }

    private void LoadOverview()
    {
        OverviewInfo.Text = $"Core {CoreNative.Version()} · ABI {CoreNative.AbiVersion()} · DB {App.DbPath}";
        OverviewCards.Children.Clear();
        if (CoreNative.TryGetMetrics(out var m))
        {
            OverviewCards.Children.Add(Card("CPU", $"{m.Cpu:F0}%"));
            OverviewCards.Children.Add(Card("RAM", $"{m.MemUsed / 1073741824.0:F1}/{m.MemTotal / 1073741824.0:F0} GB"));
            OverviewCards.Children.Add(Card("Battery", m.HasBattery == 1 ? $"{m.BatteryPercent}%" : "—"));
            var n = J("notifications.unread");
            OverviewCards.Children.Add(Card("Chưa đọc", n.ToString()));
        }
    }

    private void LoadSystem()
    {
        SystemCards.Children.Clear();
        if (CoreNative.TryGetMetrics(out var m))
        {
            SystemCards.Children.Add(Card("CPU", $"{m.Cpu:F0}%"));
            SystemCards.Children.Add(Card("RAM", $"{m.MemUsed / 1073741824.0:F1} / {m.MemTotal / 1073741824.0:F1} GB"));
            SystemCards.Children.Add(Card("Battery", m.HasBattery == 1 ? $"{m.BatteryPercent}% {(m.Charging == 1 ? "⚡" : "")}" : "Không có pin"));
            SystemCards.Children.Add(Card("Uptime", FmtUptime(m.UptimeSecs)));
        }
        else SystemCards.Children.Add(Card("System", "unavailable"));
    }

    private void RefreshSystem(object sender, RoutedEventArgs e) => LoadSystem();

    private void LoadHardware()
    {
        HwCards.Children.Clear();
        DiskList.Items.Clear();
        var h = J("hardware.info");
        double freqGhz = h.GetProperty("cpuFreqMhz").GetInt64() / 1000.0;
        long memT = h.GetProperty("memTotal").GetInt64();
        long memU = h.GetProperty("memUsed").GetInt64();
        HwCards.Children.Add(Card("CPU", h.GetProperty("cpuBrand").GetString() ?? "—"));
        HwCards.Children.Add(Card("Lõi", $"{h.GetProperty("physicalCores").GetInt32()} vật lý / {h.GetProperty("logicalCores").GetInt32()} logic"));
        HwCards.Children.Add(Card("Xung nhịp", freqGhz > 0 ? $"{freqGhz:F2} GHz" : "không đọc được"));
        HwCards.Children.Add(Card("Kiến trúc", h.GetProperty("cpuArch").GetString() ?? "—"));
        HwCards.Children.Add(Card("Hệ điều hành", $"{h.GetProperty("osName").GetString()} {h.GetProperty("osVersion").GetString()}"));
        HwCards.Children.Add(Card("Máy", h.GetProperty("hostname").GetString() ?? "—"));
        HwCards.Children.Add(Card("RAM", $"{memU / 1073741824.0:F1} / {memT / 1073741824.0:F0} GB"));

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

    private void RefreshHardware(object sender, RoutedEventArgs e) => LoadHardware();

    private void LoadReminders()
    {
        ReminderList.Items.Clear();
        foreach (var r in J("reminders.list").EnumerateArray())
        {
            long id = r.GetProperty("id").GetInt64();
            long at = r.GetProperty("remindAt").GetInt64();
            var dt = DateTimeOffset.FromUnixTimeMilliseconds(at).LocalDateTime;
            var row = new Border { Background = CardBg, CornerRadius = new CornerRadius(8), Padding = new Thickness(12), Margin = new Thickness(0, 0, 0, 6) };
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock { Text = r.GetProperty("body").GetString(), Foreground = Fg });
            sp.Children.Add(new TextBlock { Text = dt.ToString("dd/MM/yyyy HH:mm"), Foreground = Muted, FontSize = 12 });
            Grid.SetColumn(sp, 0);
            g.Children.Add(sp);
            var del = new Button { Content = "Xoá", Style = (Style)FindResource("GhostBtn") };
            del.Click += (_, _) => { CoreNative.Call("reminders.delete", $"{{\"id\":{id}}}"); LoadReminders(); };
            Grid.SetColumn(del, 1);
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
        LoadReminders();
    }

    private void LoadNotif()
    {
        NotifList.Items.Clear();
        foreach (var n in J("notifications.list", "{\"includeDismissed\":false}").EnumerateArray())
        {
            var row = new Border
            {
                Background = CardBg,
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12),
                Margin = new Thickness(0, 0, 0, 8),
            };
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock { Text = n.GetProperty("title").GetString(), Foreground = Fg, FontWeight = FontWeights.SemiBold });
            if (n.TryGetProperty("body", out var body) && body.ValueKind == JsonValueKind.String)
                sp.Children.Add(new TextBlock { Text = body.GetString(), Foreground = Muted, FontSize = 12 });
            Grid.SetColumn(sp, 0);
            g.Children.Add(sp);
            long id = n.GetProperty("id").GetInt64();
            var del = new Button { Content = "Bỏ qua", Style = (Style)FindResource("GhostBtn") };
            del.Click += (_, _) => { CoreNative.Call("notifications.dismiss", $"{{\"id\":{id}}}"); LoadNotif(); };
            Grid.SetColumn(del, 1);
            g.Children.Add(del);
            row.Child = g;
            NotifList.Items.Add(row);
        }
    }

    private void MarkAllRead(object sender, RoutedEventArgs e) { CoreNative.Call("notifications.readAll"); LoadNotif(); }
    private void AddTestNotif(object sender, RoutedEventArgs e)
    {
        CoreNative.Call("notifications.add", "{\"title\":\"Xin chào\",\"body\":\"Từ Dashboard\",\"source\":\"dashboard\"}");
        LoadNotif();
    }

    private void LoadProd()
    {
        TaskList.Items.Clear();
        foreach (var t in J("tasks.list").EnumerateArray())
        {
            long id = t.GetProperty("id").GetInt64();
            bool done = t.GetProperty("done").GetBoolean();
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
            var chk = new CheckBox { Content = t.GetProperty("title").GetString(), Foreground = Fg, IsChecked = done, VerticalAlignment = VerticalAlignment.Center };
            chk.Click += (_, _) => { CoreNative.Call("tasks.toggle", $"{{\"id\":{id}}}"); LoadProd(); };
            var del = new Button { Content = "✕", Style = (Style)FindResource("GhostBtn"), Margin = new Thickness(8, 0, 0, 0) };
            del.Click += (_, _) => { CoreNative.Call("tasks.delete", $"{{\"id\":{id}}}"); LoadProd(); };
            row.Children.Add(chk);
            row.Children.Add(del);
            TaskList.Items.Add(row);
        }

        NoteList.Items.Clear();
        foreach (var nt in J("notes.list").EnumerateArray())
        {
            long id = nt.GetProperty("id").GetInt64();
            var row = new Border
            {
                Background = CardBg,
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(10),
                Margin = new Thickness(0, 0, 0, 6),
            };
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock { Text = nt.GetProperty("body").GetString(), Foreground = Fg, TextWrapping = TextWrapping.Wrap });
            var del = new Button { Content = "Xoá", Style = (Style)FindResource("GhostBtn"), Margin = new Thickness(0, 6, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
            del.Click += (_, _) => { CoreNative.Call("notes.delete", $"{{\"id\":{id}}}"); LoadProd(); };
            sp.Children.Add(del);
            row.Child = sp;
            NoteList.Items.Add(row);
        }
    }

    private void AddTask(object sender, RoutedEventArgs e)
    {
        string t = TaskInput.Text.Trim();
        if (t.Length == 0) return;
        CoreNative.Call("tasks.add", JsonSerializer.Serialize(new { title = t }));
        TaskInput.Text = "";
        LoadProd();
    }

    private void AddNote(object sender, RoutedEventArgs e)
    {
        string t = NoteInput.Text.Trim();
        if (t.Length == 0) return;
        CoreNative.Call("notes.add", JsonSerializer.Serialize(new { body = t }));
        NoteInput.Text = "";
        LoadProd();
    }

    private void LoadClip()
    {
        ClipList.Items.Clear();
        string q = ClipSearch.Text.Trim();
        var arg = JsonSerializer.Serialize(new { query = q });
        foreach (var c in J("clipboard.list", arg).EnumerateArray())
        {
            long id = c.GetProperty("id").GetInt64();
            string content = c.GetProperty("content").GetString() ?? "";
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
            var txt = new TextBlock
            {
                Text = (pinned ? "📌 " : "") + (content.Length > 160 ? content[..160] + "…" : content),
                Foreground = Fg,
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(txt, 0);
            g.Children.Add(txt);
            var ops = new StackPanel { Orientation = Orientation.Horizontal };
            ops.Children.Add(ClipBtn("Sao chép", () => { try { Clipboard.SetText(content); } catch { } }));
            ops.Children.Add(ClipBtn(pinned ? "Bỏ ghim" : "Ghim", () => { CoreNative.Call("clipboard.pin", $"{{\"id\":{id}}}"); LoadClip(); }));
            ops.Children.Add(ClipBtn("Xoá", () => { CoreNative.Call("clipboard.delete", $"{{\"id\":{id}}}"); LoadClip(); }));
            Grid.SetColumn(ops, 1);
            g.Children.Add(ops);
            row.Child = g;
            ClipList.Items.Add(row);
        }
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

    private void LoadScreen()
    {
        ShotList.Items.Clear();
        int n = 0;
        foreach (var s in J("screenshots.list").EnumerateArray())
        {
            long id = s.GetProperty("id").GetInt64();
            string path = s.GetProperty("path").GetString() ?? "";
            long at = s.GetProperty("createdAt").GetInt64();
            var dt = DateTimeOffset.FromUnixTimeMilliseconds(at).LocalDateTime;
            var row = new Border { Background = CardBg, CornerRadius = new CornerRadius(8), Padding = new Thickness(10), Margin = new Thickness(0, 0, 0, 6) };
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var txt = new TextBlock { Text = $"{dt:dd/MM HH:mm:ss}  ·  {Path.GetFileName(path)}", Foreground = Fg, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(txt, 0);
            g.Children.Add(txt);
            var ops = new StackPanel { Orientation = Orientation.Horizontal };
            ops.Children.Add(ClipBtn("Mở", () => { try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); } catch { } }));
            ops.Children.Add(ClipBtn("Xoá", () => { try { if (File.Exists(path)) File.Delete(path); } catch { } CoreNative.Call("screenshots.delete", $"{{\"id\":{id}}}"); LoadScreen(); }));
            Grid.SetColumn(ops, 1);
            g.Children.Add(ops);
            row.Child = g;
            ShotList.Items.Add(row);
            n++;
        }
        ShotHint.Text = n == 0 ? "Chưa có ảnh chụp. Bấm “Chụp màn hình”." : $"{n} ảnh · lưu tại {ScreenCapture.Dir}";
    }

    private void CaptureScreen(object sender, RoutedEventArgs e) { ScreenCapture.CapturePrimary(); LoadScreen(); }
    private void OpenShotFolder(object sender, RoutedEventArgs e)
    {
        try { Directory.CreateDirectory(ScreenCapture.Dir); Process.Start(new ProcessStartInfo(ScreenCapture.Dir) { UseShellExecute = true }); } catch { }
    }
    private void ClearShots(object sender, RoutedEventArgs e)
    {
        foreach (var s in J("screenshots.list").EnumerateArray())
        {
            string p = s.GetProperty("path").GetString() ?? "";
            try { if (File.Exists(p)) File.Delete(p); } catch { }
        }
        CoreNative.Call("screenshots.clear");
        LoadScreen();
    }

    private void LoadMusic()
    {
        var np = MusicMonitor.Current;
        if (np is null || string.IsNullOrEmpty(np.Title))
        {
            MusicStatus.Text = "Không có phương tiện đang phát";
            MusicTitle.Text = "—";
            MusicArtist.Text = "";
            MusicAlbum.Text = "";
            MusicSource.Text = "Nguồn: hệ thống (SMTC)";
            return;
        }
        MusicStatus.Text = np.Status;
        MusicTitle.Text = np.Title;
        MusicArtist.Text = np.Artist;
        MusicAlbum.Text = np.Album;
        MusicSource.Text = "Nguồn: " + np.Source;
    }

    private void RefreshMusic(object sender, RoutedEventArgs e) => LoadMusic();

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

            var row = new Border { Background = CardBg, CornerRadius = new CornerRadius(8), Padding = new Thickness(12), Margin = new Thickness(0, 0, 0, 6) };
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock { Text = (isDir ? "📁 " : "📄 ") + name, Foreground = Fg, FontWeight = FontWeights.SemiBold });
            string meta = exists ? (isDir ? "Thư mục" : HumanSize(size)) : "⚠ không tìm thấy file";
            sp.Children.Add(new TextBlock { Text = meta + "  ·  " + path, Foreground = Muted, FontSize = 12, TextWrapping = TextWrapping.Wrap });
            Grid.SetColumn(sp, 0);
            g.Children.Add(sp);

            var ops = new StackPanel { Orientation = Orientation.Horizontal };
            var open = new Button { Content = "Mở", Style = (Style)FindResource("GhostBtn"), IsEnabled = exists };
            open.Click += (_, _) => { try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); } catch { } };
            ops.Children.Add(open);
            var del = new Button { Content = "Xoá", Style = (Style)FindResource("GhostBtn"), Margin = new Thickness(6, 0, 0, 0) };
            del.Click += (_, _) => { CoreNative.Call("shelf.delete", $"{{\"id\":{id}}}"); LoadShelf(); };
            ops.Children.Add(del);
            Grid.SetColumn(ops, 1);
            g.Children.Add(ops);
            row.Child = g;
            ShelfList.Items.Add(row);
        }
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

    private void SetThemeDark(object sender, RoutedEventArgs e) { Settings.Set("theme", "dark"); Theme.Apply(); Show(_page); }
    private void SetThemeLight(object sender, RoutedEventArgs e) { Settings.Set("theme", "light"); Theme.Apply(); Show(_page); }
    private void ToggleAutostart(object sender, RoutedEventArgs e)
    {
        if (AutostartChk.IsChecked == true) { Autostart.Enable(); Settings.Set("autostart", true); }
        else { Autostart.Disable(); Settings.Set("autostart", false); }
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

    private bool _loadingSettings;
    private void LoadSettings()
    {
        _loadingSettings = true;
        AutostartChk.IsChecked = Autostart.IsEnabled();

        if (ClipKeep.Items.Count == 0)
            foreach (int k in new[] { 50, 100, 200, 500 }) ClipKeep.Items.Add(k);
        int keep = int.TryParse(Settings.Str("clip_keep", "200"), out var kk) ? kk : 200;
        ClipKeep.SelectedItem = keep;

        AboutInfo.Text = $"NEXORA (WPF) · app {CoreNative.Version()} · ABI {CoreNative.AbiVersion()} · " +
                         $"{J("modules.list").GetArrayLength()} modules\nDB: {App.DbPath}";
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
            chk.Click += (_, _) => CoreNative.Call("modules.set", JsonSerializer.Serialize(new { id, enabled = chk.IsChecked == true }));
            row.Child = chk;
            ModuleList.Items.Add(row);
        }
    }
}
