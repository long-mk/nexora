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
            // Grab the real Google account avatar from the authenticated page (best-effort; falls back to the default glyph).
            try
            {
                string js = "(function(){var s=['#avatar img','yt-img-shadow#avatar img','.yt-spec-avatar-shape img','img.js-slate-image','[aria-label*=Account i] img'];for(var i=0;i<s.length;i++){var e=document.querySelector(s[i]);if(e&&e.src&&/googleusercontent/.test(e.src))return e.src;}var a=[].slice.call(document.querySelectorAll('img')).map(function(x){return x.src;}).filter(function(x){return x&&x.indexOf('googleusercontent')>=0&&x.indexOf('-c-')>=0;});return a.length?a[0]:'';})()";
                var raw = await Web.CoreWebView2.ExecuteScriptAsync(js);
                if (!string.IsNullOrEmpty(raw) && raw != "\"\"")
                {
                    string url = raw.Trim('"').Replace("\\u003d", "=").Replace("\\/", "/");
                    if (url.StartsWith("http")) sess.Avatar = url;
                }
            }
            catch { }
            YtmClient.Session = sess;
            sess.Save();
            DialogResult = true;
            Close();
        }
        catch (Exception ex) { _saving = false; Status.Text = "Lỗi lưu: " + ex.Message; }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) { DialogResult = false; Close(); }
}
