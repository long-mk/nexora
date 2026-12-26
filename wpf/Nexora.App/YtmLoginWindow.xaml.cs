using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Threading;

namespace Nexora.App;

// The Google sign-in window: a WebView2 that opens ONLY the Google login page (never the YouTube
// Music app itself — matching Aeri). The manual cookie fallback lives in Settings, not here.
public partial class YtmLoginWindow : Window
{
    private bool _saving;
    // Safety-net poll in case the completion redirect doesn't surface a NavigationCompleted we catch.
    private readonly DispatcherTimer _poll = new() { Interval = TimeSpan.FromSeconds(3) };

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
            string udf = YtmSession.WebviewProfileDir;
            Directory.CreateDirectory(udf);
            var env = await Microsoft.Web.WebView2.Core.CoreWebView2Environment.CreateAsync(null, udf, null);
            await Web.EnsureCoreWebView2Async(env);
            Web.CoreWebView2.Settings.AreDefaultContextMenusEnabled = false;
            // Event-driven completion (like Aeri): when a top-level navigation lands on music.youtube.com,
            // the SAPISID cookie is set → grab the session immediately (no waiting on a poll tick).
            Web.CoreWebView2.NavigationCompleted += async (_, args) =>
            {
                try { if (args.IsSuccess && (Web.CoreWebView2?.Source ?? "").StartsWith("https://music.youtube.com/")) await CheckAsync(); }
                catch { }
            };
            // Start from a clean browser state so Google shows a fresh sign-in (only the in-app wv2 profile).
            try { Web.CoreWebView2.CookieManager.DeleteAllCookies(); } catch { }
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
            if (signedIn) await SaveSession(cookies); // only fires once (guarded by _saving)
            else Status.Text = "Chưa đăng nhập — hoàn tất trong trang bên dưới.";
        }
        catch { }
    }

    private async System.Threading.Tasks.Task SaveSession(
        System.Collections.Generic.IReadOnlyList<Microsoft.Web.WebView2.Core.CoreWebView2Cookie>? cookies = null)
    {
        if (_saving) return; _saving = true;
        try
        {
            cookies ??= await Web.CoreWebView2.CookieManager.GetCookiesAsync("https://music.youtube.com");
            var sb = new StringBuilder();
            foreach (var c in cookies) { if (sb.Length > 0) sb.Append("; "); sb.Append(c.Name).Append('=').Append(c.Value); }
            var sess = new YtmSession { Cookie = sb.ToString(), AuthUser = 0, PageId = null };
            if (!sess.HasAuth) { _saving = false; Status.Text = "Không tìm thấy cookie đăng nhập."; return; }
            // Capture the browser's visitorData from the VISITOR_INFO1_LIVE cookie — always present once on
            // music.youtube.com, far more reliable than scraping ytcfg before it finishes initializing.
            var vd = cookies.FirstOrDefault(c => c.Name == "VISITOR_INFO1_LIVE")?.Value;
            if (!string.IsNullOrEmpty(vd)) sess.VisitorData = vd;
            // Fetch the real Google name + avatar BEFORE publishing so SessionChanged carries identity at once.
            try { var (nm, av) = await YtmClient.GetAccountAsync(sess); if (!string.IsNullOrEmpty(av)) sess.Avatar = av; if (!string.IsNullOrEmpty(nm)) sess.Name = nm; } catch { }
            // Fallback to a ytcfg scrape only if the cookie carried no visitorData.
            if (string.IsNullOrEmpty(sess.VisitorData))
            {
                try
                {
                    string raw = await Web.CoreWebView2.ExecuteScriptAsync(
                        "(function(){try{if(window.ytcfg&&ytcfg.get){var d=ytcfg.get('VISITOR_DATA');if(d)return d;}" +
                        "if(window.INNERTUBE_CONTEXT&&window.INNERTUBE_CONTEXT.client)return window.INNERTUBE_CONTEXT.client.visitorData||'';}catch(e){}return '';})()");
                    string v = (raw ?? "").Trim().Trim('"');
                    if (!string.IsNullOrEmpty(v) && v != "null") sess.VisitorData = v;
                }
                catch { }
            }
            YtmClient.Session = sess;
            sess.Save();
            DialogResult = true;
            Close();
        }
        catch (Exception ex) { _saving = false; Status.Text = "Lỗi lưu: " + ex.Message; }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) { DialogResult = false; Close(); }
}
