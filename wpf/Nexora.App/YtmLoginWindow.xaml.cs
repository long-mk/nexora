using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Threading;

namespace Nexora.App;

public partial class YtmLoginWindow : Window
{
    private readonly DispatcherTimer _poll = new() { Interval = TimeSpan.FromSeconds(2) };

    public YtmLoginWindow()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Closed += (_, _) => _poll.Stop();
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            string udf = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NexoraWpf", "wv2");
            Directory.CreateDirectory(udf);
            var env = await Microsoft.Web.WebView2.Core.CoreWebView2Environment.CreateAsync(null, udf, null);
            await Web.EnsureCoreWebView2Async(env);
            Web.CoreWebView2.Settings.AreDefaultContextMenusEnabled = false;
            // Open the Google sign-in page directly (not the whole YouTube Music site), like Aeri.
            Web.CoreWebView2.Navigate("https://accounts.google.com/ServiceLogin?service=youtube&uilel=0&continue=https%3A%2F%2Fmusic.youtube.com%2F&hl=vi");

            _poll.Tick += async (_, _) => await CheckAsync();
            _poll.Start();
            Status.Text = "Đang tải…";
        }
        catch (Exception ex) { Status.Text = "Lỗi WebView2: " + ex.Message; }
    }

    private async System.Threading.Tasks.Task CheckAsync()
    {
        try
        {
            var cookies = await Web.CoreWebView2.CookieManager.GetCookiesAsync("https://music.youtube.com");
            bool signedIn = cookies.Any(c => c.Name == "SAPISID" && !string.IsNullOrWhiteSpace(c.Value));
            if (signedIn)
            {
                // Login succeeded — grab the session and close immediately so the full YouTube Music site never lingers.
                try { await Web.CoreWebView2.ExecuteScriptAsync("window.stop();"); } catch { }
                await SaveSession();
            }
            else Status.Text = "Chưa đăng nhập — hoàn tất trong trang bên dưới.";
        }
        catch { }
    }

    private async void Save_Click(object sender, RoutedEventArgs e) => await SaveSession();

    private bool _saving;
    private async System.Threading.Tasks.Task SaveSession()
    {
        if (_saving) return; _saving = true;
        try
        {
            var cookies = await Web.CoreWebView2.CookieManager.GetCookiesAsync("https://music.youtube.com");
            var sb = new StringBuilder();
            foreach (var c in cookies) { if (sb.Length > 0) sb.Append("; "); sb.Append(c.Name).Append('=').Append(c.Value); }
            var sess = new YtmSession { Cookie = sb.ToString(), AuthUser = 0, PageId = null };
            if (!sess.HasAuth) { _saving = false; Status.Text = "Không tìm thấy cookie đăng nhập."; return; }
            // Fetch the real Google name + avatar via the account API BEFORE publishing the session,
            // so SessionChanged fires with the identity already populated (pill + dashboard refresh at once).
            try { var (nm, av) = await YtmClient.GetAccountAsync(sess); if (!string.IsNullOrEmpty(av)) sess.Avatar = av; if (!string.IsNullOrEmpty(nm)) sess.Name = nm; } catch { }
            YtmClient.Session = sess;
            sess.Save();
            DialogResult = true;
            Close();
        }
        catch (Exception ex) { _saving = false; Status.Text = "Lỗi lưu: " + ex.Message; }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) { DialogResult = false; Close(); }
}
