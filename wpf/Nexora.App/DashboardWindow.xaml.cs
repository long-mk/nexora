using System;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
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
        PreviewKeyDown += Dash_PreviewKeyDown;
        Loaded += (_, _) => Show("overview");
    }

    private void Nav_Click(object sender, RoutedEventArgs e) => Show((string)((Button)sender).Tag);

    public void Navigate(string page) => Show(page);

    private string _page = "overview";
    private void Show(string page)
    {
        _page = page;
        HighlightNav(page);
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

    private void HighlightNav(string page)
    {
        var sel = (Brush)Application.Current.Resources["NavSelBrush"];
        foreach (var b in new[] { NavOverview, NavSystem, NavHardware, NavNotif, NavProd, NavReminders, NavClip, NavScreen, NavMusic, NavShelf, NavSettings })
            b.Background = (string)b.Tag == page ? sel : Brushes.Transparent;
    }

    private static JsonElement J(string op, string? arg = null)
    {
        string raw = CoreNative.Call(op, arg);
        return JsonDocument.Parse(raw).RootElement.Clone();
    }

    private static Border Card(string title, string value)
    {
        var sp = new StackPanel();
        sp.Children.Add(new TextBlock { Text = title.ToUpperInvariant(), Foreground = Muted, FontSize = 11, FontWeight = FontWeights.SemiBold });
        sp.Children.Add(new TextBlock { Text = value, Foreground = Fg, FontSize = 24, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 6, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis });
        var stack = new StackPanel();
        stack.Children.Add(new Border
        {
            Height = 3,
            Width = 34,
            CornerRadius = new CornerRadius(2),
            Background = (Brush)Application.Current.Resources["AccentBrush"],
            Margin = new Thickness(0, 0, 0, 12),
        });
        stack.Children.Add(sp);
        return new Border
        {
            Background = CardBg,
            BorderBrush = (Brush)Application.Current.Resources["BorderBrush"],
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(16),
            Margin = new Thickness(0, 0, 12, 12),
            MinWidth = 190,
            Child = stack,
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
            bool done = r.GetProperty("done").GetBoolean();
            long at = r.GetProperty("remindAt").GetInt64();
            var dt = DateTimeOffset.FromUnixTimeMilliseconds(at).LocalDateTime;
            var row = new Border { Background = CardBg, CornerRadius = new CornerRadius(8), Padding = new Thickness(12), Margin = new Thickness(0, 0, 0, 6) };
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var chk = new CheckBox { IsChecked = done, VerticalAlignment = VerticalAlignment.Center };
            chk.Click += (_, _) => { CoreNative.Call("reminders.complete", $"{{\"id\":{id}}}"); LoadReminders(); };
            Grid.SetColumn(chk, 0);
            g.Children.Add(chk);
            var sp = new StackPanel { Margin = new Thickness(10, 0, 0, 0) };
            sp.Children.Add(new TextBlock { Text = r.GetProperty("body").GetString(), Foreground = Fg, TextDecorations = done ? TextDecorations.Strikethrough : null });
            sp.Children.Add(new TextBlock { Text = dt.ToString("dd/MM/yyyy HH:mm"), Foreground = Muted, FontSize = 12 });
            Grid.SetColumn(sp, 1);
            g.Children.Add(sp);
            var del = new Button { Content = "Xoá", Style = (Style)FindResource("GhostBtn") };
            del.Click += (_, _) => { CoreNative.Call("reminders.delete", $"{{\"id\":{id}}}"); LoadReminders(); };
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
            var row = new Border
            {
                Background = CardBg,
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12),
                Margin = new Thickness(0, 0, 0, 8),
                Cursor = System.Windows.Input.Cursors.Hand,
                Opacity = read ? 0.55 : 1.0,
            };
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock { Text = (read ? "" : "● ") + n.GetProperty("title").GetString(), Foreground = Fg, FontWeight = FontWeights.SemiBold });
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
            long mid = id; bool mread = read;
            if (!mread) row.MouseLeftButtonUp += (_, _) => { CoreNative.Call("notifications.markRead", $"{{\"id\":{mid}}}"); LoadNotif(); };
            NotifList.Items.Add(row);
        }
        if (NotifList.Items.Count == 0)
            NotifList.Items.Add(new TextBlock { Text = "Không có thông báo nào.", Foreground = Muted, Margin = new Thickness(0, 4, 0, 0) });
    }

    private void MarkAllRead(object sender, RoutedEventArgs e) { CoreNative.Call("notifications.readAll"); LoadNotif(); }
    private void ClearNotifs(object sender, RoutedEventArgs e) { CoreNative.Call("notifications.clear"); LoadNotif(); }
    private void AddTestNotif(object sender, RoutedEventArgs e)
    {
        CoreNative.Call("notifications.add", "{\"title\":\"Xin chào\",\"body\":\"Từ Dashboard\",\"source\":\"dashboard\"}");
        LoadNotif();
    }

    private void LoadProd()
    {
        WireProd();
        UpdateProdDisplays();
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
            bool pinned = nt.GetProperty("pinned").GetBoolean();
            var row = new Border { Background = CardBg, CornerRadius = new CornerRadius(8), Padding = new Thickness(10), Margin = new Thickness(0, 0, 0, 6) };
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock { Text = (pinned ? "📌 " : "") + nt.GetProperty("body").GetString(), Foreground = Fg, TextWrapping = TextWrapping.Wrap });
            var ops = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
            var pin = new Button { Content = pinned ? "Bỏ ghim" : "Ghim", Style = (Style)FindResource("GhostBtn") };
            pin.Click += (_, _) => { CoreNative.Call("notes.pin", $"{{\"id\":{id}}}"); LoadProd(); };
            var edit = new Button { Content = "Sửa", Style = (Style)FindResource("GhostBtn"), Margin = new Thickness(6, 0, 0, 0) };
            string nbody = nt.GetProperty("body").GetString() ?? "";
            edit.Click += (_, _) => { NoteInput.Text = nbody; _editNoteId = id; NoteInput.Focus(); };
            ops.Children.Add(pin);
            ops.Children.Add(edit);
            var del = new Button { Content = "Xoá", Style = (Style)FindResource("GhostBtn"), Margin = new Thickness(6, 0, 0, 0) };
            del.Click += (_, _) => { CoreNative.Call("notes.delete", $"{{\"id\":{id}}}"); LoadProd(); };
            ops.Children.Add(del);
            sp.Children.Add(ops);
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

    private void LoadScreen()
    {
        ShotGrid.Children.Clear();
        _shotPaths.Clear();
        var shots = ScreenToolsService.List();
        foreach (var s in shots) _shotPaths.Add(s.Path);

        ShotDirInfo.Text = $"Thư mục: {ScreenToolsService.ScreenshotsDir()}   ·   {shots.Count} ảnh\n" +
                           "Click: xem (thu phóng bằng cuộn) · Chuột phải: xoá vào Thùng rác";

        if (ShotRetention.Items.Count == 0)
            foreach (var label in new[] { "Không", "7", "30", "90" }) ShotRetention.Items.Add(label);
        int days = int.TryParse(Settings.Str("screenshots_retention_days", "0"), out var dd) ? dd : 0;
        _loadingSettings = true;
        ShotRetention.SelectedIndex = days switch { 7 => 1, 30 => 2, 90 => 3, _ => 0 };
        _loadingSettings = false;

        for (int i = 0; i < shots.Count; i++)
        {
            var s = shots[i];
            int idx = i;
            var img = new Image { Width = 170, Height = 100, Stretch = Stretch.UniformToFill };
            var th = ScreenToolsService.Thumb(s.Path, 220);
            if (th != null) img.Source = th;
            var cell = new Border
            {
                Background = CardBg,
                Margin = new Thickness(0, 0, 10, 10),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(4),
                Width = 178,
                Cursor = System.Windows.Input.Cursors.Hand,
                Child = new StackPanel
                {
                    Children =
                    {
                        img,
                        new TextBlock { Text = s.Name, Foreground = Muted, FontSize = 10, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(2, 4, 2, 0) },
                    }
                }
            };
            cell.MouseLeftButtonUp += (_, _) => OpenViewer(idx);
            var cm = new ContextMenu();
            var openItem = new MenuItem { Header = "Mở xem" };
            openItem.Click += (_, _) => OpenViewer(idx);
            var delItem = new MenuItem { Header = "Xoá (Thùng rác)" };
            string pth = s.Path;
            delItem.Click += (_, _) => { if (ScreenToolsService.Recycle(pth)) LoadScreen(); };
            cm.Items.Add(openItem);
            cm.Items.Add(delItem);
            cell.ContextMenu = cm;
            ShotGrid.Children.Add(cell);
        }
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

    private void LoadMusic()
    {
        if (!_musicSubscribed) { _musicSubscribed = true; MusicPlayer.Changed += UpdateMusicUi; }
        MMusicDir.Text = MusicPlayer.DefaultDir;
        if (MusicPlayer.Playlist.Count == 0) { MusicPlayer.Scan(MusicPlayer.DefaultDir); MusicPlayer.RestoreResume(); }
        RefreshLists();
        UpdateFav();
        UpdateMusicUi();
    }

    private void RefreshLists()
    {
        MPlaylist.ItemsSource = MusicPlayer.Playlist.ConvertAll(System.IO.Path.GetFileNameWithoutExtension);
        var hist = new List<string>();
        foreach (var h in J("music.history.list").EnumerateArray()) hist.Add(h.GetString() ?? "");
        MHistory.ItemsSource = hist;
    }

    private static string FmtTs(TimeSpan t) =>
        t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes:00}:{t.Seconds:00}";

    private void UpdateMusicUi()
    {
        Dispatcher.BeginInvoke(new Action(() =>
        {
            string cur = MusicPlayer.CurrentName;
            MNowTitle.Text = string.IsNullOrEmpty(cur) ? "Chưa phát gì" : cur;
            MStatus.Text = MusicPlayer.IsPlaying ? "Đang phát" : (MusicPlayer.CurrentPath is null ? "" : "Tạm dừng");
            MPlayBtn.Content = MusicPlayer.IsPlaying ? "⏸" : "▶";
            var pos = MusicPlayer.Position; var dur = MusicPlayer.Duration;
            if (!_seekDragging)
            {
                MSeek.Maximum = Math.Max(1, dur.TotalSeconds);
                MSeek.Value = Math.Min(pos.TotalSeconds, MSeek.Maximum);
            }
            MTime.Text = $"{FmtTs(pos)} / {(dur.TotalSeconds > 0 ? FmtTs(dur) : "--:--")}";
            var np = MusicMonitor.Current;
            MSmtc.Text = np is null || string.IsNullOrEmpty(np.Title) ? "" : $"Hệ thống (SMTC): {np.Title} — {np.Artist} ({np.Status})";
        }));
    }

    private void UpdateFav()
    {
        if (MusicPlayer.CurrentPath is { } cp)
        {
            try { MFav.IsChecked = J("music.fav.is", JsonSerializer.Serialize(new { path = cp })).GetBoolean(); } catch { }
        }
        else MFav.IsChecked = false;
    }

    private void MToggle(object sender, RoutedEventArgs e) => MusicPlayer.Toggle();
    private void MPrev(object sender, RoutedEventArgs e) => MusicPlayer.Prev();
    private void MNext(object sender, RoutedEventArgs e) => MusicPlayer.Next();
    private void MStop(object sender, RoutedEventArgs e) => MusicPlayer.Stop();
    private void MSeek_Drag(object sender, System.Windows.Controls.Primitives.DragCompletedEventArgs e) => MusicPlayer.Seek(MSeek.Value);
    private void MVol_Changed(object sender, RoutedPropertyChangedEventArgs<double> e) => MusicPlayer.SetVolume(e.NewValue);
    private void MRepeat_Chk(object sender, RoutedEventArgs e) => MusicPlayer.Repeat = MRepeat.IsChecked == true;
    private void MShuffle_Chk(object sender, RoutedEventArgs e) => MusicPlayer.Shuffle = MShuffle.IsChecked == true;
    private void MFav_Click(object sender, RoutedEventArgs e)
    {
        if (MusicPlayer.CurrentPath is { } cp) { CoreNative.Call("music.fav.toggle", JsonSerializer.Serialize(new { path = cp })); UpdateFav(); }
    }
    private void MPickDir(object sender, RoutedEventArgs e)
    {
        using var dlg = new System.Windows.Forms.FolderBrowserDialog { Description = "Chọn thư mục nhạc" };
        if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
        {
            Settings.Set("music_dir", dlg.SelectedPath);
            MMusicDir.Text = dlg.SelectedPath;
            MusicPlayer.Scan(dlg.SelectedPath);
            RefreshLists();
        }
    }
    private void MScan(object sender, RoutedEventArgs e) { MusicPlayer.Scan(MusicPlayer.DefaultDir); RefreshLists(); }
    private void MPlaylist_Double(object sender, MouseButtonEventArgs e) { if (MPlaylist.SelectedIndex >= 0) MusicPlayer.PlayIndex(MPlaylist.SelectedIndex); }
    private void MHistory_Double(object sender, MouseButtonEventArgs e)
    {
        if (MHistory.SelectedItem is string name)
        {
            var full = MusicPlayer.Playlist.Find(p => System.IO.Path.GetFileNameWithoutExtension(p) == name);
            if (full is null) { MusicPlayer.Scan(MusicPlayer.DefaultDir); full = MusicPlayer.Playlist.Find(p => System.IO.Path.GetFileNameWithoutExtension(p) == name); }
            if (full is not null) MusicPlayer.PlayIndex(Math.Max(0, MusicPlayer.Playlist.IndexOf(full)));
        }
    }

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
            string grp = it.TryGetProperty("grp", out var gp) ? gp.GetString() ?? "" : "";
            var grpBox = new TextBox { Text = grp, Width = 120, Margin = new Thickness(0, 6, 0, 0), Style = (Style)FindResource("Input"), ToolTip = "Nhóm (Enter để lưu)" };
            long gid2 = id;
            void SaveGrp() { var g2 = grpBox.Text.Trim(); if (g2 != grp) { CoreNative.Call("shelf.setGroup", JsonSerializer.Serialize(new { id = gid2, grp = g2 })); grp = g2; } }
            grpBox.KeyDown += (_, ke) => { if (ke.Key == Key.Enter) { SaveGrp(); LoadShelf(); } };
            grpBox.LostFocus += (_, _) => SaveGrp();
            sp.Children.Add(grpBox);
            Grid.SetColumn(sp, 0);
            g.Children.Add(sp);

            var ops = new StackPanel { Orientation = Orientation.Horizontal };
            var open = new Button { Content = "Mở", Style = (Style)FindResource("GhostBtn"), IsEnabled = exists };
            open.Click += (_, _) => { try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); } catch { } };
            ops.Children.Add(open);
            var reveal = new Button { Content = "Thư mục", Style = (Style)FindResource("GhostBtn"), Margin = new Thickness(6, 0, 0, 0), IsEnabled = exists };
            string rpath = path;
            reveal.Click += (_, _) => { try { Process.Start("explorer.exe", $"/select,\"{rpath}\""); } catch { } };
            ops.Children.Add(reveal);
            var del = new Button { Content = "Xoá", Style = (Style)FindResource("GhostBtn"), Margin = new Thickness(6, 0, 0, 0) };
            del.Click += (_, _) => { CoreNative.Call("shelf.delete", $"{{\"id\":{id}}}"); LoadShelf(); };
            ops.Children.Add(del);
            Grid.SetColumn(ops, 1);
            g.Children.Add(ops);
            row.Child = g;
            ShelfList.Items.Add(row);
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
        var r = MessageBox.Show("Xoá toàn bộ dữ liệu (thông báo, task, ghi chú, nhắc, clipboard, kệ)? Cài đặt được giữ lại. Không thể hoàn tác.",
            "NEXORA", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (r == MessageBoxResult.Yes) { CoreNative.Call("data.clear"); LoadSettings(); }
    }

    private void ResetSettings(object sender, RoutedEventArgs e)
    {
        var r = MessageBox.Show("Đặt lại toàn bộ cài đặt (theme, accent, autostart, retention, cạnh pill…)? Dữ liệu không bị xoá.",
            "NEXORA", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (r == MessageBoxResult.Yes) { CoreNative.Call("settings.reset"); Theme.Apply(); LoadSettings(); }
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

    private void Dash_PreviewKeyDown(object sender, KeyEventArgs e)
    {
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

    private void SetThemeDark(object sender, RoutedEventArgs e) { Settings.Set("theme", "dark"); Theme.Apply(); Show(_page); }
    private void SetThemeLight(object sender, RoutedEventArgs e) { Settings.Set("theme", "light"); Theme.Apply(); Show(_page); }
    private void ToggleAutostart(object sender, RoutedEventArgs e)
    {
        if (AutostartChk.IsChecked == true) { Autostart.Enable(); Settings.Set("autostart", true); }
        else { Autostart.Disable(); Settings.Set("autostart", false); }
    }

    private void NotifCapture_Changed(object sender, RoutedEventArgs e)
    {
        bool on = NotifCaptureChk.IsChecked == true;
        Settings.Set("notif_capture", on);
        NotifyWatcher.SetEnabled(on);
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
        AutostartChk.IsChecked = Autostart.IsEnabled();
        NotifCaptureChk.IsChecked = Settings.Bool("notif_capture", false);
        int vol = VolumeService.GetVolume();
        if (vol >= 0) { VolSlider.Value = vol; VolLabel.Text = $"{vol}%"; } else VolLabel.Text = "n/a";

        if (ClipKeep.Items.Count == 0)
            foreach (int k in new[] { 50, 100, 200, 500 }) ClipKeep.Items.Add(k);
        int keep = int.TryParse(Settings.Str("clip_keep", "200"), out var kk) ? kk : 200;
        ClipKeep.SelectedItem = keep;

        AboutInfo.Text = $"NEXORA (WPF) · app {CoreNative.Version()} · ABI {CoreNative.AbiVersion()} · " +
                         $"{J("modules.list").GetArrayLength()} modules\nDB: {App.DbPath}";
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
