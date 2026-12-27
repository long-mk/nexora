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
            if (Web.CoreWebView2 is null) return;
            var cookies = await Web.CoreWebView2.CookieManager.GetCookiesAsync("https://music.youtube.com");
            bool signedIn = cookies.Any(c => (c.Name == "SAPISID" || c.Name == "__Secure-1PAPISID") && !string.IsNullOrWhiteSpace(c.Value));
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
            // Merge cookies from music.youtube.com AND www.youtube.com (dedup by name, music wins) — the auth
            // cookies and VISITOR_INFO1_LIVE live on .youtube.com; some only surface on the www scope.
            var merged = new System.Collections.Generic.Dictionary<string, string>();
            void Add(System.Collections.Generic.IReadOnlyList<Microsoft.Web.WebView2.Core.CoreWebView2Cookie>? cs)
            {
                if (cs is null) return;
                foreach (var c in cs) if (!string.IsNullOrWhiteSpace(c.Value) && !merged.ContainsKey(c.Name)) merged[c.Name] = c.Value;
            }
            Add(cookies ?? await Web.CoreWebView2.CookieManager.GetCookiesAsync("https://music.youtube.com"));
            try { Add(await Web.CoreWebView2.CookieManager.GetCookiesAsync("https://www.youtube.com")); } catch { }

            var sb = new StringBuilder();
            foreach (var kv in merged) { if (sb.Length > 0) sb.Append("; "); sb.Append(kv.Key).Append('=').Append(kv.Value); }
            var sess = new YtmSession { Cookie = sb.ToString(), AuthUser = 0, PageId = null };
            if (!sess.HasAuth) { _saving = false; Status.Text = "Không tìm thấy cookie đăng nhập."; return; }

            // Poll for the browser's visitorData (VISITOR_INFO1_LIVE cookie, else ytcfg) — it's set a moment
            // after landing, so retry briefly before closing; without it the app falls back to its own bucket.
            sess.VisitorData = await CaptureVisitorAsync(merged);
            AppLog.Log($"login(webview): visitorData len={sess.VisitorData.Length}; cookieNames=[{string.Join(",", merged.Keys)}]");
            if (string.IsNullOrEmpty(sess.VisitorData)) AppLog.Log("login(webview): VISITOR_INFO1_LIVE absent + ytcfg empty");

            // Fetch the real Google name + avatar BEFORE publishing so SessionChanged carries identity at once.
            try { var (nm, av) = await YtmClient.GetAccountAsync(sess); if (!string.IsNullOrEmpty(av)) sess.Avatar = av; if (!string.IsNullOrEmpty(nm)) sess.Name = nm; } catch { }
            YtmClient.Session = sess;
            sess.Save();
            DialogResult = true;
            Close();
        }
        catch (Exception ex) { _saving = false; Status.Text = "Lỗi lưu: " + ex.Message; }
    }

    // The browser's API visitorData is the LONG ytcfg VISITOR_DATA (what it puts in context.client.visitorData),
    // not the short 11-char VISITOR_INFO1_LIVE cookie. Try ytcfg first; fall back to the cookie. Retry a few times.
    private async System.Threading.Tasks.Task<string> CaptureVisitorAsync(System.Collections.Generic.Dictionary<string, string> cookies)
    {
        for (int attempt = 0; attempt < 6; attempt++)
        {
            // 1) ytcfg VISITOR_DATA (long form) — matches what the web sends in the InnerTube context.
            try
            {
                string raw = await Web.CoreWebView2.ExecuteScriptAsync(
                    "(function(){try{if(window.ytcfg&&ytcfg.get){var d=ytcfg.get('VISITOR_DATA');if(d)return d;}" +
                    "if(window.INNERTUBE_CONTEXT&&window.INNERTUBE_CONTEXT.client)return window.INNERTUBE_CONTEXT.client.visitorData||'';}catch(e){}return '';})()");
                string v = (raw ?? "").Trim().Trim('"');
                if (!string.IsNullOrEmpty(v) && v != "null" && v.Length > 20) return v; // long form
            }
            catch { }
            // 2) cookie (short form) as fallback.
            if (cookies.TryGetValue("VISITOR_INFO1_LIVE", out var cv) && !string.IsNullOrEmpty(cv)) return cv;
            try
            {
                var cs = await Web.CoreWebView2.CookieManager.GetCookiesAsync("https://www.youtube.com");
                var v = cs.FirstOrDefault(c => c.Name == "VISITOR_INFO1_LIVE")?.Value;
                if (!string.IsNullOrEmpty(v)) return v;
            }
            catch { }
            await System.Threading.Tasks.Task.Delay(600);
        }
        // last resort: short cookie if we never got the long form
        return cookies.TryGetValue("VISITOR_INFO1_LIVE", out var last) ? last : "";
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) { DialogResult = false; Close(); }
}
