using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;

namespace Nexora.App;

/// A YouTube Music track surfaced by search / browse.
public sealed record YtmSong(string VideoId, string Title, string Artist, string Album, string Duration, string ThumbUrl);

/// A named row of tracks from the Home feed.
public sealed record YtmShelf(string Title, List<YtmSong> Songs);

/// A Home mood chip (title + browse params to re-filter the feed).
public sealed record YtmChip(string Title, string Params);

/// A playlist / album / radio card from the Home feed.
public sealed record YtmPlaylist(string Title, string Subtitle, string BrowseId, string Params, string ThumbUrl);

/// Parsed Home: chips + song shelves + playlist cards.
public sealed record YtmHome(List<YtmChip> Chips, List<YtmShelf> Shelves, List<YtmPlaylist> Playlists);

/// A single clickable tile in a home row: plays a video directly, or opens a playlist/album/artist by browseId.
public sealed record YtmCard(string Title, string Subtitle, string VideoId, string BrowseId, string Params, string ThumbUrl);
/// A titled, horizontally-scrollable row of cards (mirrors a YouTube Music home shelf).
public sealed record YtmRow(string Title, List<YtmCard> Cards, string Token = "");
/// Ordered home feed: mood chips + shelves rendered as rows. MoreToken = page-level continuation for "Xem thêm".
public sealed record YtmHome3(List<YtmChip> Chips, List<YtmRow> Rows, string MoreToken = "");

/// Minimal YouTube Music client: search + plain audio-stream resolution + artwork.
/// Behaviour mirrors the public InnerTube API (as documented/observed); no GPL code copied.
/// The VISIONOS player client returns unciphered stream URLs that need no signature or PO token,
/// so we pick the AAC (itag 140) stream, which WPF's MediaPlayer plays directly over HTTP.
public static class YtmClient
{
    // Fallback WEB_REMIX client version, used only if the live fetch at startup hasn't completed/failed.
    // At startup we fetch the real INNERTUBE_CONTEXT_CLIENT_VERSION from music.youtube.com so the app sits in
    // the SAME personalization bucket as the web (a stale pin yields a different, sparser feed).
    private const string WebRemixVersion = "1.20260707.12.00";
    private static string _liveVersion = "";
    /// The version actually sent on WEB_REMIX requests: the live-fetched one if available, else the pinned fallback.
    public static string ClientVersion => !string.IsNullOrEmpty(_liveVersion) ? _liveVersion : WebRemixVersion;

    /// Fetch the live INNERTUBE_CONTEXT_CLIENT_VERSION from the music.youtube.com page and cache it.
    /// Called at startup (fire-and-forget) and persisted so a cold start already has the right bucket.
    public static async Task RefreshClientVersionAsync(CancellationToken ct = default)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, "https://music.youtube.com/");
            req.Headers.TryAddWithoutValidation("User-Agent", ChromeUA);
            req.Headers.TryAddWithoutValidation("Accept-Language", "vi-VN,vi;q=0.9,en;q=0.8");
            using var resp = await Http.SendAsync(req, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return;
            var html = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            var m = Regex.Match(html, "INNERTUBE_CONTEXT_CLIENT_VERSION\":\"([^\"]+)\"");
            if (m.Success) { var v = m.Groups[1].Value; if (v.Length > 0 && v != _liveVersion) { _liveVersion = v; try { Settings.Set("ytm_clientver", v); } catch { } } }
            var vd = Regex.Match(html, "visitorData\":\"([^\"]+)\"");
            if (vd.Success && string.IsNullOrEmpty(VisitorData)) RestoreVisitor(vd.Groups[1].Value);
        }
        catch { /* keep the pinned fallback */ }
    }

    /// Seed the cached live version from disk at startup (before the first home/search request).
    public static void RestoreClientVersion(string? s) { if (!string.IsNullOrEmpty(s) && string.IsNullOrEmpty(_liveVersion)) _liveVersion = s!; }
    private const string ChromeUA = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/140.0.0.0 Safari/537.36";
    private const string VisionOsUA = "Mozilla/5.0 (Macintosh; Intel Mac OS X 15_7_3) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/26.0 Safari/605.1.15";
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };
    private static readonly Regex TimeRx = new(@"^\d{1,2}(:\d{2}){1,2}$", RegexOptions.Compiled);

    /// Parse a YouTube duration string ("3:16", "1:02:45") to seconds; 0 if unknown.
    public static double ParseDuration(string? d)
    {
        if (string.IsNullOrWhiteSpace(d)) return 0;
        int s = 0;
        foreach (var p in d!.Split(':')) if (int.TryParse(p.Trim(), out int v)) s = s * 60 + v;
        return s;
    }

    /// Signed-in session for personal endpoints (liked/history/library); null when signed out.
    /// Setting it raises <see cref="SessionChanged"/> so the pill and dashboard refresh their login UI at once.
    private static YtmSession? _session;
    public static YtmSession? Session
    {
        get => _session;
        set { if (!ReferenceEquals(_session, value)) { _session = value; SessionChanged?.Invoke(); } }
    }
    /// Raised on the mutating thread whenever the sign-in session changes (login / logout).
    public static event Action? SessionChanged;

    public static async Task<List<YtmSong>> SearchAsync(string query, CancellationToken ct = default)
    {
        var body = new Dictionary<string, object>
        {
            ["context"] = WebRemixContext(),
            ["query"] = query,
        };
        // useSession:true → search is now authenticated + personalized like the web (and suggestions already were).
        using var doc = await PostJsonAsync("https://music.youtube.com/youtubei/v1/search?prettyPrint=false", body, true, ct,
            ("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64)")).ConfigureAwait(false);
        CaptureVisitor(doc.RootElement);

        var items = new List<YtmSong>();
        foreach (var el in FindAll(doc.RootElement, "musicResponsiveListItemRenderer"))
        {
            var song = ParseItem(el);
            if (song is not null) items.Add(song);
            if (items.Count >= 25) break;
        }
        return items;
    }

    /// Search autocomplete (YouTube's music/get_search_suggestions, as Aeri uses): query
    /// suggestions + a few matching song/artist/album hits for the given input.
    public static async Task<(List<string> Queries, List<YtmSong> Songs)> SearchSuggestionsAsync(string input, CancellationToken ct = default)
    {
        var queries = new List<string>(); var songs = new List<YtmSong>();
        if (string.IsNullOrWhiteSpace(input)) return (queries, songs);
        var body = new Dictionary<string, object> { ["context"] = WebRemixContext(), ["input"] = input };
        using var req = Build("https://music.youtube.com/youtubei/v1/music/get_search_suggestions?prettyPrint=false", body,
            ("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64)"));
        if (Session is { HasAuth: true }) Session.Apply(req);
        try
        {
        using var resp = await Http.SendAsync(req, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
        var root = doc.RootElement;

            var seenQ = new HashSet<string>();
            foreach (var key in new[] { "searchSuggestionRenderer", "historySuggestionRenderer" })
                foreach (var r in FindAll(root, key))
                {
                    if (r.TryGetProperty("suggestion", out var sug) && sug.TryGetProperty("runs", out var runs))
                    {
                        var text = ConcatRuns(runs);
                        if (!string.IsNullOrWhiteSpace(text) && seenQ.Add(text)) queries.Add(text);
                    }
                }
            var seenS = new HashSet<string>();
            foreach (var it in FindAll(root, "musicResponsiveListItemRenderer"))
            {
                var s = ParseItem(it);
                if (s is not null && !string.IsNullOrEmpty(s.Title) && seenS.Add(s.Title + "|" + s.Artist)) songs.Add(s);
                if (songs.Count >= 6) break;
            }
        }
        catch { /* network/cancel → empty */ }
        return (queries, songs);
    }

    // Signed-in Google account name + avatar, via YouTube's account_menu (stable, unlike scraping the page DOM).
    public static async Task<(string Name, string Avatar)> GetAccountAsync(YtmSession? s = null, CancellationToken ct = default)
    {
        s ??= Session;
        if (s is not { HasAuth: true }) return ("", "");
        var sess = s;
        var ctx = new Dictionary<string, object>
        {
            ["context"] = new Dictionary<string, object>
            {
                ["client"] = new Dictionary<string, object> { ["clientName"] = "WEB", ["clientVersion"] = "2.20250101.00.00" },
                ["userAgent"] = "Mozilla/5.0 (Windows NT 10.0; Win64; x64)", ["gl"] = "VN", ["hl"] = "vi",
            },
            ["allowFeatureSuggestions"] = false,
        };
        using var req = new HttpRequestMessage(HttpMethod.Post, "https://www.youtube.com/youtubei/v1/account/account_menu?prettyPrint=false")
        {
            Content = new StringContent(JsonSerializer.Serialize(ctx), Encoding.UTF8, "application/json"),
        };
        req.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64)");
        req.Headers.TryAddWithoutValidation("Origin", "https://www.youtube.com");
        req.Headers.TryAddWithoutValidation("Referer", "https://www.youtube.com/");
        req.Headers.TryAddWithoutValidation("Cookie", sess.Cookie);
        req.Headers.TryAddWithoutValidation("Authorization", sess.Authorization("https://www.youtube.com"));
        req.Headers.TryAddWithoutValidation("X-Goog-AuthUser", sess.AuthUser.ToString());
        try
        {
            using var resp = await Http.SendAsync(req, ct).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            string name = "", avatar = "";
            foreach (var an in FindAll(doc.RootElement, "accountName"))
                if (an.TryGetProperty("simpleText", out var st) && st.ValueKind == JsonValueKind.String) { name = st.GetString() ?? ""; break; }
            foreach (var ap in FindAll(doc.RootElement, "accountPhoto"))
                if (ap.TryGetProperty("thumbnails", out var th) && th.ValueKind == JsonValueKind.Array
                    && th.GetArrayLength() > 0 && th[0].TryGetProperty("url", out var u)) { avatar = u.GetString() ?? ""; break; }
            return (name, avatar);
        }
        catch { return ("", ""); }
    }

    private static string ConcatRuns(JsonElement runs)
    {
        var sb = new StringBuilder();
        if (runs.ValueKind == JsonValueKind.Array)
            foreach (var r in runs.EnumerateArray())
                if (r.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String) sb.Append(t.GetString());
        return sb.ToString().Trim();
    }

    /// Home feed rows (browseId FEmusic_home). Works without sign-in (default/popular feed).
    public static async Task<List<YtmShelf>> BrowseHomeAsync(CancellationToken ct = default)
    {
        var body = new Dictionary<string, object>
        {
            ["context"] = WebRemixContext(),
            ["browseId"] = "FEmusic_home",
        };
        using var req = Build("https://music.youtube.com/youtubei/v1/browse?prettyPrint=false", body,
            ("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64)"));
        using var resp = await Http.SendAsync(req, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));

        var shelves = new List<YtmShelf>();
        var seen = new HashSet<string>();
        foreach (var rendererKey in new[] { "musicShelfRenderer", "musicCarouselShelfRenderer" })
            foreach (var sh in FindAll(doc.RootElement, rendererKey))
            {
                string title = Run0(sh, "title");
                if (string.IsNullOrEmpty(title))
                    title = SimpleText(Run0Parent(sh, "header"));
                if (!seen.Add(ShelfKey(sh, title))) continue; // dedupe overlapping walks
                var songs = new List<YtmSong>();
                foreach (var it in FindAll(sh, "musicResponsiveListItemRenderer"))
                {
                    var s = ParseItem(it);
                    if (s is not null) songs.Add(s);
                }
                if (songs.Count > 0) shelves.Add(new YtmShelf(title, songs));
                if (shelves.Count >= 12) break;
            }
        return shelves;
    }

    /// Rich home: mood chips + song shelves + playlist/album cards (for an Aeri-style layout).
    public static async Task<YtmHome> HomeAsync(string? homeParams = null, CancellationToken ct = default)
    {
        var body = new Dictionary<string, object> { ["context"] = WebRemixContext(), ["browseId"] = "FEmusic_home" };
        if (!string.IsNullOrEmpty(homeParams)) body["params"] = homeParams;
        using var req = Build("https://music.youtube.com/youtubei/v1/browse?prettyPrint=false", body,
            ("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64)"));
        if (Session is { HasAuth: true }) Session.Apply(req);
        using var resp = await Http.SendAsync(req, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
        var root = doc.RootElement;

        var chips = new List<YtmChip>();
        foreach (var c in FindAll(root, "chipCloudChipRenderer"))
        {
            string t = Run0(c, "text");
            string p = "";
            if (c.TryGetProperty("navigationEndpoint", out var ep) && ep.TryGetProperty("browseEndpoint", out var be)
                && be.TryGetProperty("params", out var pp) && pp.ValueKind == JsonValueKind.String) p = pp.GetString() ?? "";
            if (!string.IsNullOrEmpty(t)) chips.Add(new YtmChip(t, p));
        }

        var shelves = new List<YtmShelf>();
        var seen = new HashSet<string>();
        foreach (var key in new[] { "musicShelfRenderer", "musicCarouselShelfRenderer" })
            foreach (var sh in FindAll(root, key))
            {
                string title = Run0(sh, "title");
                if (string.IsNullOrEmpty(title)) title = SimpleText(Run0Parent(sh, "header"));
                if (!seen.Add(ShelfKey(sh, title))) continue;
                var songs = new List<YtmSong>();
                foreach (var it in FindAll(sh, "musicResponsiveListItemRenderer")) { var s = ParseItem(it); if (s is not null) songs.Add(s); }
                if (songs.Count > 0) shelves.Add(new YtmShelf(title, songs));
            }

        var playlists = new List<YtmPlaylist>();
        var seenPl = new HashSet<string>();
        foreach (var it in FindAll(root, "musicTwoRowItemRenderer"))
        {
            if (!seenPl.Add(ItemKey(it))) continue;
            string title = Run0(it, "title");
            string sub = Run0(it, "subtitle");
            if (string.IsNullOrEmpty(title)) continue;
            string browseId = "", params2 = "", thumb = "";
            if (it.TryGetProperty("navigationEndpoint", out var ep) && ep.TryGetProperty("browseEndpoint", out var be))
            {
                if (be.TryGetProperty("browseId", out var bi) && bi.ValueKind == JsonValueKind.String) browseId = bi.GetString() ?? "";
                if (be.TryGetProperty("params", out var pm) && pm.ValueKind == JsonValueKind.String) params2 = pm.GetString() ?? "";
            }
            foreach (var th in FindAll(it, "thumbnails"))
                foreach (var s in th.EnumerateArray())
                    if (s.TryGetProperty("url", out var u) && u.ValueKind == JsonValueKind.String) { thumb = u.GetString()!; break; }
            if (!string.IsNullOrEmpty(browseId))
                playlists.Add(new YtmPlaylist(title, sub, browseId, params2, UpgradeThumb(thumb, "")));
        }
        return new YtmHome(chips, shelves, playlists);
    }

    /// Ordered home feed as titled rows of cards (songs + album/playlist/artist/video tiles) — web-style.
    public static async Task<YtmHome3> HomeRowsAsync(string? homeParams = null, CancellationToken ct = default)
    {
        const string BrowseUrl = "https://music.youtube.com/youtubei/v1/browse?prettyPrint=false";
        var chips = new List<YtmChip>();
        var rows = new List<YtmRow>();

        void CollectChips(JsonElement root)
        {
            foreach (var c in FindAll(root, "chipCloudChipRenderer"))
            {
                string t = Run0(c, "text");
                string p = "";
                if (c.TryGetProperty("navigationEndpoint", out var ep) && ep.TryGetProperty("browseEndpoint", out var be)
                    && be.TryGetProperty("params", out var pp) && pp.ValueKind == JsonValueKind.String) p = pp.GetString() ?? "";
                if (!string.IsNullOrEmpty(t)) chips.Add(new YtmChip(t, p));
            }
        }

        var body = new Dictionary<string, object> { ["context"] = WebRemixContext(), ["browseId"] = "FEmusic_home" };
        if (!string.IsNullOrEmpty(homeParams)) body["params"] = homeParams;
        var seenShelf = new HashSet<string>();
        string? cont = null;
        using (var doc = await PostJsonAsync(BrowseUrl, body, true, ct, ("User-Agent", ChromeUA)).ConfigureAwait(false))
        {
            CollectChips(doc.RootElement);
            CollectRows(doc.RootElement, rows, seenShelf);
            CaptureVisitor(doc.RootElement);
            cont = HomeContinuationToken(doc.RootElement);
        }

        // The personalized home spans multiple continuation pages (Aeri's home_more). Follow the PAGE-level
        // continuation to gather the full feed instead of just the first 2 shelves.
        int rounds = 0;
        while (!string.IsNullOrEmpty(cont) && rows.Count < 12 && rounds < 5 && !ct.IsCancellationRequested)
        {
            rounds++;
            var cbody = new Dictionary<string, object> { ["context"] = WebRemixContext(), ["continuation"] = cont! };
            try
            {
                using var cdoc = await PostJsonAsync(BrowseUrl, cbody, true, ct, ("User-Agent", ChromeUA)).ConfigureAwait(false);
                int before = rows.Count;
                CollectRows(cdoc.RootElement, rows, seenShelf);
                cont = HomeContinuationToken(cdoc.RootElement);
                if (rows.Count == before) break; // no progress → stop
            }
            catch { break; }
        }

        return new YtmHome3(chips, rows, cont ?? "");
    }

    // Fetch the next page(s) of the home feed via the page-level continuation ("Xem thêm"). Returns new rows + next token.
    public static async Task<(List<YtmRow> Rows, string Next)> HomeMoreAsync(string token, CancellationToken ct = default)
    {
        const string BrowseUrl = "https://music.youtube.com/youtubei/v1/browse?prettyPrint=false";
        var rows = new List<YtmRow>();
        if (string.IsNullOrEmpty(token)) return (rows, "");
        var seen = new HashSet<string>();
        string next = token;
        int rounds = 0;
        while (!string.IsNullOrEmpty(next) && rows.Count < 8 && rounds++ < 3 && !ct.IsCancellationRequested)
        {
            var body = new Dictionary<string, object> { ["context"] = WebRemixContext(), ["continuation"] = next };
            try
            {
                using var doc = await PostJsonAsync(BrowseUrl, body, true, ct, ("User-Agent", ChromeUA)).ConfigureAwait(false);
                int before = rows.Count;
                CollectRows(doc.RootElement, rows, seen);
                next = HomeContinuationToken(doc.RootElement) ?? "";
                if (rows.Count == before) break;
            }
            catch { break; }
        }
        return (rows, next);
    }

    // Flatten a browse/home response's shelves into titled card rows (shared by Home + Artist pages).
    private static void CollectRows(JsonElement root, List<YtmRow> rows, HashSet<string> seenShelf)
    {
        foreach (var key in new[] { "musicShelfRenderer", "musicCarouselShelfRenderer", "musicImmersiveCarouselShelfRenderer", "musicResponsiveGridRenderer", "MtwoRowGridRenderer" })
        {
            foreach (var sh in FindAll(root, key))
            {
                if (rows.Count >= 16) return;
                string title = ShelfTitle(sh);
                if (!seenShelf.Add(ShelfKey(sh, title))) continue;
                var cards = ParseCards(sh, new HashSet<string>());
                if (cards.Count > 0) rows.Add(new YtmRow(string.IsNullOrWhiteSpace(title) ? "Gợi ý cho bạn" : title, cards.Take(24).ToList(), ContinuationToken(sh)));
            }
        }
    }

    // The page-level continuation token that loads the NEXT shelves of the home feed.
    private static string? HomeContinuationToken(JsonElement root)
    {
        if (root.TryGetProperty("contents", out var cont) && cont.TryGetProperty("singleColumnBrowseResultsRenderer", out var sc)
            && sc.TryGetProperty("tabs", out var tabs) && tabs.ValueKind == JsonValueKind.Array)
            foreach (var tab in tabs.EnumerateArray())
                if (tab.TryGetProperty("tabRenderer", out var tr) && tr.TryGetProperty("content", out var tc)
                    && tc.TryGetProperty("sectionListRenderer", out var slr) && slr.TryGetProperty("contents", out var slc) && slc.ValueKind == JsonValueKind.Array)
                    foreach (var item in slc.EnumerateArray())
                        if (item.TryGetProperty("continuationItemRenderer", out var cir)) { var t = CirToken(cir); if (t != null) return t; }

        if (root.TryGetProperty("continuationContents", out var cc) && cc.TryGetProperty("sectionListContinuation", out var slc2))
        {
            if (slc2.TryGetProperty("continuations", out var conts) && conts.ValueKind == JsonValueKind.Array)
                foreach (var c in conts.EnumerateArray())
                    if (c.TryGetProperty("nextContinuationData", out var ncd) && ncd.TryGetProperty("continuation", out var cn) && cn.ValueKind == JsonValueKind.String) return cn.GetString();
            if (slc2.TryGetProperty("contents", out var arr2) && arr2.ValueKind == JsonValueKind.Array)
                foreach (var item in arr2.EnumerateArray())
                    if (item.TryGetProperty("continuationItemRenderer", out var cir)) { var t = CirToken(cir); if (t != null) return t; }
        }

        // Fallback: home/many feeds put the page token under nextContinuationData.continuation (not continuationCommand.token).
        foreach (var ncd2 in FindAll(root, "nextContinuationData"))
            if (ncd2.TryGetProperty("continuation", out var c2) && c2.ValueKind == JsonValueKind.String) return c2.GetString();
        return null;
    }

    private static string? CirToken(JsonElement cir)
    {
        if (cir.TryGetProperty("continuationEndpoint", out var ep) && ep.TryGetProperty("continuationCommand", out var cc)
            && cc.TryGetProperty("token", out var tk) && tk.ValueKind == JsonValueKind.String) return tk.GetString();
        if (cir.TryGetProperty("continuationCommand", out var cc2) && cc2.TryGetProperty("token", out var tk2) && tk2.ValueKind == JsonValueKind.String) return tk2.GetString();
        if (cir.TryGetProperty("continuationEndpoint", out var ep2) && ep2.TryGetProperty("nextContinuationData", out var n1) && n1.TryGetProperty("continuation", out var c1) && c1.ValueKind == JsonValueKind.String) return c1.GetString();
        if (cir.TryGetProperty("nextContinuationData", out var n2) && n2.TryGetProperty("continuation", out var c3) && c3.ValueKind == JsonValueKind.String) return c3.GetString();
        return null;
    }

    // Extra feeds for a fuller guest home, fetched in parallel (so the page paints from HomeRowsAsync first).
    public static async Task<List<YtmRow>> HomeExtrasAsync(CancellationToken ct = default)
    {
        var taskList = new List<Task<List<YtmRow>>>
        {
            BrowseRowsAsync("FEmusic_new_releases", "Album mới phát hành", 6, ct),
            BrowseRowsAsync("FEmusic_charts", "Xếp hạng", 6, ct),
            BrowseRowsAsync("FEmusic_explore", "Khám phá", 6, ct),
        };
        // Account-specific shelves → more genuine personalisation when signed in.
        if (Session is { HasAuth: true })
        {
            taskList.Add(BrowseRowsAsync("FEmusic_liked_videos", "Nhạc đã thích", 2, ct));
            taskList.Add(BrowseRowsAsync("FEmusic_history", "Nghe gần đây", 2, ct));
        }
        var tasks = taskList.ToArray();
        var done = await Task.WhenAll(tasks).ConfigureAwait(false);
        var list = new List<YtmRow>();
        foreach (var group in done) foreach (var r in group) if (r.Cards.Count > 0) list.Add(r);
        return list;
    }

    // Shelf title lives at sh.title OR sh.header.<anyRenderer>.title (runs or simpleText).
    private static string ShelfTitle(JsonElement sh)
    {
        string t = Run0(sh, "title");
        if (!string.IsNullOrEmpty(t)) return t;
        if (sh.TryGetProperty("header", out var h) && h.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in h.EnumerateObject())
            {
                var v = prop.Value;
                if (v.ValueKind != JsonValueKind.Object || !v.TryGetProperty("title", out var tt)) continue;
                if (tt.TryGetProperty("simpleText", out var st) && st.ValueKind == JsonValueKind.String) return st.GetString() ?? "";
                if (tt.TryGetProperty("runs", out var runs) && runs.ValueKind == JsonValueKind.Array)
                    foreach (var r in runs.EnumerateArray())
                        if (r.TryGetProperty("text", out var x) && x.ValueKind == JsonValueKind.String) return x.GetString() ?? "";
            }
        }
        return "";
    }

    // A whole browse page (new releases / charts) flattened into one titled card row.
    // Fetch a browse feed and split it into SEPARATE titled rows (one per shelf/carousel), like the home feed —
    // so rich feeds (charts = Vietnam/Global/…, new releases = many carousels) contribute many shelves instead of
    // being collapsed into a single row. Returns real content only (empty shelves dropped → no fake rows).
    public static async Task<List<YtmRow>> BrowseRowsAsync(string browseId, string fallbackTitle, int maxRows = 8, CancellationToken ct = default)
    {
        var result = new List<YtmRow>();
        var body = new Dictionary<string, object> { ["context"] = WebRemixContext(), ["browseId"] = browseId };
        try
        {
            using var req = Build("https://music.youtube.com/youtubei/v1/browse?prettyPrint=false", body, ("User-Agent", ChromeUA));
            if (Session is { HasAuth: true }) Session.Apply(req);
            using var resp = await Http.SendAsync(req, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return result;
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            var root = doc.RootElement;
            CaptureVisitor(root);
            var seen = new HashSet<string>();
            foreach (var key in new[] { "musicShelfRenderer", "musicCarouselShelfRenderer", "musicImmersiveCarouselShelfRenderer", "musicResponsiveGridRenderer", "MtwoRowGridRenderer" })
                foreach (var sh in FindAll(root, key))
                {
                    if (result.Count >= maxRows) return result;
                    string title = ShelfTitle(sh);
                    if (string.IsNullOrWhiteSpace(title)) title = fallbackTitle;
                    if (!seen.Add(ShelfKey(sh, title))) continue;
                    var cards = ParseCards(sh, new HashSet<string>());
                    if (browseId == "FEmusic_liked_videos") FilterLikedCardDeltas(cards);
                    if (cards.Count >= 2) result.Add(new YtmRow(title, cards.Take(24).ToList(), ContinuationToken(sh)));
                }
            // Fallback: if the feed has no titled shelves but has loose cards, emit one row so it isn't empty.
            if (result.Count == 0)
            {
                var loose = ParseCards(root, new HashSet<string>());
                if (browseId == "FEmusic_liked_videos") FilterLikedCardDeltas(loose);
                if (loose.Count > 0) result.Add(new YtmRow(fallbackTitle, loose.Take(24).ToList(), ""));
            }
        }
        catch { }
        return result;
    }

    // Cards (songs + two-row tiles) found within a scope, de-duplicated.
    private static List<YtmCard> ParseCards(JsonElement scope, HashSet<string> seen)
    {
        var cards = new List<YtmCard>();
        foreach (var tr in FindAll(scope, "musicTwoRowItemRenderer"))
        {
            if (!seen.Add(ItemKey(tr))) continue;
            var c = CardFromTwoRow(tr);
            if (c is not null) cards.Add(c);
        }
        foreach (var rl in FindAll(scope, "musicResponsiveListItemRenderer"))
        {
            if (!seen.Add(ItemKey(rl))) continue;
            var s = ParseItem(rl);
            if (s is not null && !string.IsNullOrEmpty(s.VideoId))
            {
                var th = string.IsNullOrEmpty(s.ThumbUrl) ? BestThumb(rl) : s.ThumbUrl;
                cards.Add(new YtmCard(s.Title, s.Artist, s.VideoId, "", "", UpgradeThumb(th, s.VideoId)));
            }
        }
        return cards;
    }

    private static string ContinuationToken(JsonElement shelf)
    {
        foreach (var ci in FindAll(shelf, "continuationItemRenderer"))
        {
            foreach (var tok in FindAll(ci, "token"))
                if (tok.ValueKind == JsonValueKind.String) return tok.GetString() ?? "";
        }
        return "";
    }

    /// Fetch the next page of a shelf via its continuation token → more cards + next token.
    public static async Task<(List<YtmCard> Cards, string Next)> ContinuationAsync(string token, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(token)) return (new List<YtmCard>(), "");
        var body = new Dictionary<string, object> { ["context"] = WebRemixContext(), ["continuation"] = token };
        using var doc = await PostJsonAsync("https://music.youtube.com/youtubei/v1/browse?prettyPrint=false", body, true, ct,
            ("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64)")).ConfigureAwait(false);
        var root = doc.RootElement;
        var cards = new List<YtmCard>();
        var seen = new HashSet<string>();
        foreach (var muti in FindAll(root, "muteableMusicTwoRowItemRenderer"))
        {
            if (!seen.Add(ItemKey(muti))) continue;
            var c = CardFromTwoRow(muti);
            if (c is not null) cards.Add(c);
        }
        if (cards.Count == 0) cards = ParseCards(root, seen);
        return (cards, ContinuationToken(root));
    }

    private static YtmCard? CardFromTwoRow(JsonElement it)
    {
        string title = Run0(it, "title");
        if (string.IsNullOrEmpty(title)) return null;
        string sub = Run0(it, "subtitle");
        string vid = "", bid = "", prm = "";
        if (it.TryGetProperty("navigationEndpoint", out var ep) && ep.ValueKind == JsonValueKind.Object)
        {
            if (ep.TryGetProperty("watchEndpoint", out var we) && we.ValueKind == JsonValueKind.Object && we.TryGetProperty("videoId", out var v) && v.ValueKind == JsonValueKind.String) vid = v.GetString() ?? "";
            if (ep.TryGetProperty("browseEndpoint", out var be) && be.ValueKind == JsonValueKind.Object)
            {
                if (be.TryGetProperty("browseId", out var b) && b.ValueKind == JsonValueKind.String) bid = b.GetString() ?? "";
                if (be.TryGetProperty("params", out var p) && p.ValueKind == JsonValueKind.String) prm = p.GetString() ?? "";
            }
            if (string.IsNullOrEmpty(bid) && ep.TryGetProperty("watchPlaylistEndpoint", out var wpe) && wpe.ValueKind == JsonValueKind.Object
                && wpe.TryGetProperty("playlistId", out var pid) && pid.ValueKind == JsonValueKind.String)
            {
                var plid = pid.GetString() ?? "";
                if (!string.IsNullOrEmpty(plid)) bid = NormalizePlaylistBrowseId(plid);
            }
        }
        // Never treat an album/artist/playlist tile as a playable single song.
        if (!string.IsNullOrEmpty(bid)) vid = "";
        if (string.IsNullOrEmpty(vid) && string.IsNullOrEmpty(bid)) return null;
        return new YtmCard(title, sub, vid, bid, prm, UpgradeThumb(BestThumb(it), vid));
    }

    private static string NormalizePlaylistBrowseId(string id)
    {
        if (string.IsNullOrEmpty(id)) return id;
        if (id.StartsWith("VL") || id.StartsWith("UC") || id.StartsWith("MPRE") || id.StartsWith("FE")) return id;
        return "VL" + id;
    }

    private static string FirstThumb(JsonElement el)
    {
        // thumbnail can be an object OR an array; just take the first http url under the item.
        foreach (var u in FindAll(el, "url"))
            if (u.ValueKind == JsonValueKind.String) { var s = u.GetString() ?? ""; if (s.StartsWith("http")) return s; }
        return "";
    }

    /// Songs inside a playlist / album / mix (browseId + params).
    public static async Task<List<YtmSong>> PlaylistSongsAsync(string browseId, string? prms = null, CancellationToken ct = default)
    {
        var body = new Dictionary<string, object> { ["context"] = WebRemixContext(), ["browseId"] = browseId };
        if (!string.IsNullOrEmpty(prms)) body["params"] = prms;
        using var doc = await PostJsonAsync("https://music.youtube.com/youtubei/v1/browse?prettyPrint=false", body, true, ct,
            ("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64)")).ConfigureAwait(false);
        CaptureVisitor(doc.RootElement);
        var songs = new List<YtmSong>();
        foreach (var it in FindAll(doc.RootElement, "musicResponsiveListItemRenderer")) { var s = ParseItem(it); if (s is not null) songs.Add(s); }
        return songs;
    }

    // header → musicCarouselHeaderRenderer → title → simpleText
    private static string SimpleText(JsonElement header)
    {
        if (header.ValueKind != JsonValueKind.Object) return "";
        if (header.TryGetProperty("musicCarouselHeaderRenderer", out var h)
            && h.TryGetProperty("title", out var t))
        {
            if (t.TryGetProperty("simpleText", out var st) && st.ValueKind == JsonValueKind.String) return st.GetString() ?? "";
            if (t.TryGetProperty("runs", out var runs) && runs.ValueKind == JsonValueKind.Array)
                foreach (var r in runs.EnumerateArray())
                    if (r.TryGetProperty("text", out var x) && x.ValueKind == JsonValueKind.String) return x.GetString() ?? "";
        }
        return "";
    }
    private static JsonElement Run0Parent(JsonElement el, string prop)
        => el.TryGetProperty(prop, out var v) ? v : default;

    private static Dictionary<string, object> WebRemixContext()
    {
        var client = new Dictionary<string, object>
        {
            ["clientName"] = "WEB_REMIX", ["clientVersion"] = ClientVersion, ["hl"] = "vi", ["gl"] = "VN",
        };
        // Sending a stable visitorData (the signed-in browser's when available, else the app's captured one)
        // is what makes the home/search feed land in the SAME personalization bucket across restarts and match
        // the web. Without it every request gets a fresh guest bucket → shelves vary "sometimes more, sometimes less".
        var v = EffectiveVisitor();
        if (!string.IsNullOrEmpty(v)) client["visitorData"] = v;
        return new Dictionary<string, object> { ["client"] = client };
    }

    /// The visitorData to send on WEB_REMIX requests: prefer the signed-in browser's captured one (closest to web),
    /// otherwise the app's own persisted/captured visitor.
    private static string EffectiveVisitor()
    {
        if (Session is { HasAuth: true } s && !string.IsNullOrEmpty(s.VisitorData)) return s.VisitorData;
        return VisitorData;
    }

    // Fast, low-allocation dedupe keys (avoids calling el.ToString() on huge JSON renderer subtrees).
    private static string ShelfKey(JsonElement sh, string fallbackTitle)
    {
        string title = ShelfTitle(sh);
        if (string.IsNullOrEmpty(title)) title = fallbackTitle;
        string firstId = FirstString(sh, "videoId");
        if (string.IsNullOrEmpty(firstId)) firstId = FirstString(sh, "browseId");
        return title + "|" + firstId;
    }
    private static string ItemKey(JsonElement el)
    {
        // Prefer top-level navigationEndpoint so artist/album/playlist rows with nested menu videoIds
        // never collide with each other or with songs.
        if (el.TryGetProperty("navigationEndpoint", out var ep) && ep.ValueKind == JsonValueKind.Object)
        {
            if (ep.TryGetProperty("browseEndpoint", out var be) && be.ValueKind == JsonValueKind.Object
                && be.TryGetProperty("browseId", out var b) && b.ValueKind == JsonValueKind.String)
            { var bid = b.GetString(); if (!string.IsNullOrEmpty(bid)) return "b:" + bid; }
            if (ep.TryGetProperty("watchEndpoint", out var we) && we.ValueKind == JsonValueKind.Object
                && we.TryGetProperty("videoId", out var v) && v.ValueKind == JsonValueKind.String)
            { var vid = v.GetString(); if (!string.IsNullOrEmpty(vid)) return "v:" + vid; }
            if (ep.TryGetProperty("watchPlaylistEndpoint", out var wpe) && wpe.ValueKind == JsonValueKind.Object
                && wpe.TryGetProperty("playlistId", out var p) && p.ValueKind == JsonValueKind.String)
            { var plid = p.GetString(); if (!string.IsNullOrEmpty(plid)) return "p:" + plid; }
        }
        if (el.TryGetProperty("playlistItemData", out var pid) && pid.ValueKind == JsonValueKind.Object
            && pid.TryGetProperty("videoId", out var pv) && pv.ValueKind == JsonValueKind.String)
        { var vid2 = pv.GetString(); if (!string.IsNullOrEmpty(vid2)) return "v:" + vid2; }
        string fallbackVid = FirstString(el, "videoId");
        if (!string.IsNullOrEmpty(fallbackVid)) return "v:" + fallbackVid;
        string fallbackBid = FirstString(el, "browseId");
        if (!string.IsNullOrEmpty(fallbackBid)) return "b:" + fallbackBid;
        return "t:" + Run0(el, "title");
    }

    /// The first runs[0].text under a property (e.g. a renderer's "title").
    private static string Run0(JsonElement el, string prop)
    {
        if (el.TryGetProperty(prop, out var p) && p.TryGetProperty("runs", out var runs) && runs.ValueKind == JsonValueKind.Array)
            foreach (var r in runs.EnumerateArray())
                if (r.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String) return t.GetString() ?? "";
        return "";
    }

    // WEB_REMIX search song rows insert a type badge ("Bài hát"/"Video"/…) as a run before the artist;
    // skip these so the artist/album fields aren't polluted (verified via harness: artist came back "Bài hát").
    private static readonly HashSet<string> TypeLabels = new(StringComparer.OrdinalIgnoreCase)
    {
        "Bài hát","Video","Album","Nghệ sĩ","Danh sách phát","Đơn","EP","Trạm phát sóng","Podcast","Tập",
        "Song","Artist","Playlist","Single","Radio","Podcast episode","Episode",
    };

    private static YtmSong? ParseItem(JsonElement item)
    {
        // Reject non-song rows (artist/album/playlist/etc.) whose top-level navigationEndpoint is a browseEndpoint.
        if (item.TryGetProperty("navigationEndpoint", out var topEp) && topEp.ValueKind == JsonValueKind.Object
            && topEp.TryGetProperty("browseEndpoint", out var topBe) && topBe.ValueKind == JsonValueKind.Object
            && topBe.TryGetProperty("browseId", out var topBid) && topBid.ValueKind == JsonValueKind.String)
        {
            var bid = topBid.GetString() ?? "";
            if (!string.IsNullOrEmpty(bid)) return null;
        }

        // Resolve videoId strictly from song-level fields (never from nested menu/radio buttons).
        string videoId = "";
        if (item.TryGetProperty("playlistItemData", out var pidObj) && pidObj.ValueKind == JsonValueKind.Object
            && pidObj.TryGetProperty("videoId", out var pidVal) && pidVal.ValueKind == JsonValueKind.String)
            videoId = pidVal.GetString() ?? "";
        if (string.IsNullOrEmpty(videoId) && item.TryGetProperty("navigationEndpoint", out var ep2) && ep2.ValueKind == JsonValueKind.Object
            && ep2.TryGetProperty("watchEndpoint", out var we2) && we2.ValueKind == JsonValueKind.Object
            && we2.TryGetProperty("videoId", out var weVal) && weVal.ValueKind == JsonValueKind.String)
            videoId = weVal.GetString() ?? "";
        if (string.IsNullOrEmpty(videoId) && item.TryGetProperty("flexColumns", out var fcCheck) && fcCheck.ValueKind == JsonValueKind.Array && fcCheck.GetArrayLength() > 0)
        {
            var c0 = fcCheck[0];
            if (c0.TryGetProperty("musicResponsiveListItemFlexColumnRenderer", out var fc0)
                && fc0.TryGetProperty("text", out var tx0) && tx0.TryGetProperty("runs", out var rr0) && rr0.ValueKind == JsonValueKind.Array)
            {
                foreach (var run in rr0.EnumerateArray())
                    if (run.TryGetProperty("navigationEndpoint", out var rep) && rep.ValueKind == JsonValueKind.Object
                        && rep.TryGetProperty("watchEndpoint", out var rwe) && rwe.ValueKind == JsonValueKind.Object
                        && rwe.TryGetProperty("videoId", out var rvid) && rvid.ValueKind == JsonValueKind.String)
                    { videoId = rvid.GetString() ?? ""; break; }
            }
        }
        // Only accept real 11-char YouTube videoIds.
        if (videoId.Length != 11) return null;

        // WEB_REMIX song rows lay out as flexColumns: [0]=title, [1]="artist • album • duration", [2]=play count.
        // Parse by column (ignore the play-count column) so artist/album aren't polluted by badges or counts.
        var cols = new List<List<string>>();
        if (item.TryGetProperty("flexColumns", out var fcs) && fcs.ValueKind == JsonValueKind.Array)
        {
            foreach (var col in fcs.EnumerateArray())
            {
                var runs = new List<string>();
                if (col.TryGetProperty("musicResponsiveListItemFlexColumnRenderer", out var fc)
                    && fc.TryGetProperty("text", out var tx) && tx.TryGetProperty("runs", out var rr) && rr.ValueKind == JsonValueKind.Array)
                    foreach (var run in rr.EnumerateArray())
                        if (run.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String)
                            runs.Add(t.GetString()!.Trim());
                cols.Add(runs);
            }
        }

        string title = cols.Count > 0 ? string.Concat(cols[0]) : "";
        string artist = "", album = "", duration = "";
        if (cols.Count > 1)
        {
            var segs = new List<string>();
            foreach (var s in cols[1])
            {
                if (s.Length == 0 || s.All(c => "•· ".Contains(c))) continue; // separators
                if (TypeLabels.Contains(s)) continue;                          // "Bài hát" etc. badges
                if (string.IsNullOrEmpty(duration) && TimeRx.IsMatch(s)) { duration = s; continue; }
                segs.Add(s);
            }
            if (segs.Count > 0) artist = segs[0];
            if (segs.Count > 1) album = segs[1];
        }
        else
        {
            // Fallback for rows without flexColumns (kept simple; still skip badges/separators).
            var texts = new List<string>();
            foreach (var r in FindAll(item, "runs"))
                foreach (var run in r.EnumerateArray())
                    if (run.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String)
                    { var s = t.GetString()!.Trim(); if (!string.IsNullOrWhiteSpace(s)) texts.Add(s); }
            if (texts.Count > 0) title = texts[0];
            for (int i = 1; i < texts.Count; i++)
            {
                if (string.IsNullOrEmpty(duration) && TimeRx.IsMatch(texts[i])) { duration = texts[i]; continue; }
                if (TypeLabels.Contains(texts[i]) || texts[i].All(c => "•·-–— ".Contains(c))) continue;
                if (string.IsNullOrEmpty(artist)) artist = texts[i]; else if (string.IsNullOrEmpty(album)) album = texts[i];
            }
        }

        // Album/playlist tracklist rows put the duration in a fixedColumn, not the byline runs.
        if (string.IsNullOrEmpty(duration) && item.TryGetProperty("fixedColumns", out var fcs2) && fcs2.ValueKind == JsonValueKind.Array)
            foreach (var fc in fcs2.EnumerateArray())
                foreach (var r in FindAll(fc, "runs"))
                    foreach (var run in r.EnumerateArray())
                        if (run.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String)
                        { var s = t.GetString()!.Trim(); if (TimeRx.IsMatch(s)) { duration = s; break; } }

        string thumb = "";
        foreach (var key in new[] { "thumbnails", "sources" })
        {
            if (!string.IsNullOrEmpty(thumb)) break;
            foreach (var srcs in FindAll(item, key))
                foreach (var s in srcs.EnumerateArray())
                    if (s.TryGetProperty("url", out var u) && u.ValueKind == JsonValueKind.String)
                    { thumb = u.GetString()!; break; }
        }

        if (string.IsNullOrEmpty(title)) return null;
        return new YtmSong(videoId, title, artist, album, duration, UpgradeThumb(thumb, videoId));
    }

    /// Prefer a sharp square cover: i.ytimg song thumbs → hqdefault; googleusercontent → normalize size to =s400.
    private static string UpgradeThumb(string url, string videoId)
    {
        if (videoId.Length == 11 && url.Contains("i.ytimg.com/vi/")) return "https://i.ytimg.com/vi/" + videoId + "/hqdefault.jpg";
        if (url.Contains("yt3.googleusercontent.com"))
        {
            int eq = url.LastIndexOf('=');
            if (eq > 0) url = url.Substring(0, eq); // strip the existing size param (e.g. =w60-h60-l90-rj)
            return url + "=s400";
        }
        return url;
    }

    /// Cached InnerTube visitorData (from any response's responseContext). Required on the player request —
    /// without it YouTube returns "Sign in to confirm you're not a bot" (LOGIN_REQUIRED). Matches Aeri.
    public static string VisitorData { get; private set; } = "";
    private static void CaptureVisitor(JsonElement root)
    {
        if (root.TryGetProperty("responseContext", out var rc) && rc.TryGetProperty("visitorData", out var v)
            && v.ValueKind == JsonValueKind.String)
        {
            var s = v.GetString();
            // Persist so a COLD start already has a valid visitorData → the first home load is fully
            // personalized (otherwise the very first request after restart has none → fewer shelves).
            if (!string.IsNullOrEmpty(s) && s != VisitorData) { VisitorData = s!; try { Settings.Set("ytm_visitor", s!); } catch { } }
        }
    }

    /// Seed the cached visitorData from disk at startup (before the first home/player request).
    public static void RestoreVisitor(string? s) { if (!string.IsNullOrEmpty(s) && string.IsNullOrEmpty(VisitorData)) VisitorData = s!; }


    /// Resolve a playable AAC (itag 140) stream URL via the VISIONOS player client (Aeri's primary path:
    /// plain, un-ciphered URLs, streamed directly — no PO token, no file). Self-heals visitorData so
    /// playback is reliable (not "sometimes silent"): if the first call lacks a valid visitorData, the
    /// response still returns one in responseContext, so we retry once with it.
    public static async Task<string?> GetAudioUrlAsync(string videoId, CancellationToken ct = default)
    {
        string? before = VisitorData;
        var url = await TryPlayerUrl(videoId, ct).ConfigureAwait(false);
        if (url != null) return url;
        if (!string.IsNullOrEmpty(VisitorData) && VisitorData != before)
            url = await TryPlayerUrl(videoId, ct).ConfigureAwait(false);
        return url;
    }

    private static async Task<string?> TryPlayerUrl(string videoId, CancellationToken ct)
    {
        var vis = EffectiveVisitor();
        var client = new Dictionary<string, object>
        {
            ["clientName"] = "VISIONOS", ["clientVersion"] = "1.02", ["deviceMake"] = "Apple",
            ["deviceModel"] = "RealityDevice17,1", ["userAgent"] = VisionOsUA, ["osName"] = "visionOS",
            ["osVersion"] = "26.5.23O471", ["hl"] = "en", ["gl"] = "US",
        };
        if (!string.IsNullOrEmpty(vis)) client["visitorData"] = vis;
        var body = new Dictionary<string, object>
        {
            ["context"] = new Dictionary<string, object> { ["client"] = client },
            ["videoId"] = videoId, ["contentCheckOk"] = true, ["racyCheckOk"] = true,
        };
        var headers = new List<(string, string)>
        {
            ("User-Agent", VisionOsUA), ("X-YouTube-Client-Name", "101"), ("X-YouTube-Client-Version", "1.02"),
            ("Origin", "https://www.youtube.com"),
        };
        if (!string.IsNullOrEmpty(vis)) headers.Add(("X-Goog-Visitor-Id", vis));
        try
        {
            using var req = Build("https://www.youtube.com/youtubei/v1/player?prettyPrint=false", body, headers.ToArray());
            if (Session is { HasAuth: true }) Session.Apply(req);
            using var resp = await Http.SendAsync(req, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            var root = doc.RootElement;
            CaptureVisitor(root); // responseContext.visitorData is present even on LOGIN_REQUIRED → enables retry
            if (!root.TryGetProperty("streamingData", out var sd) || !sd.TryGetProperty("adaptiveFormats", out var af)) return null;

            foreach (uint want in new uint[] { 140, 139 })
                foreach (var f in af.EnumerateArray())
                    if (f.TryGetProperty("itag", out var it) && it.TryGetUInt32(out var v) && v == want
                        && f.TryGetProperty("url", out var url) && url.ValueKind == JsonValueKind.String)
                        return url.GetString();
            return null;
        }
        catch { return null; }
    }

    /// Download the full audio stream bytes (googlevideo needs a Range header). Used by the MediaFoundation fallback.
    public static async Task<byte[]?> GetStreamBytesAsync(string url, CancellationToken ct = default)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.TryAddWithoutValidation("User-Agent", VisionOsUA);
            req.Headers.TryAddWithoutValidation("Range", "bytes=0-1000000000");
            using var resp = await Http.SendAsync(req, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;
            var bytes = await resp.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
            return bytes.Length > 1024 ? bytes : null;
        }
        catch { return null; }
    }

    /// Stream an audio URL directly to a local file (no huge byte[] allocation, cancellable).
    /// Returns true if more than 1 KB was written.
    public static async Task<bool> DownloadStreamToFileAsync(string url, string destPath, CancellationToken ct = default)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.TryAddWithoutValidation("User-Agent", VisionOsUA);
            req.Headers.TryAddWithoutValidation("Range", "bytes=0-1000000000");
            using var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return false;
            await using var src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            await using var dst = new FileStream(destPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);
            await src.CopyToAsync(dst, 81920, ct).ConfigureAwait(false);
            await dst.FlushAsync(ct).ConfigureAwait(false);
            return dst.Length > 1024;
        }
        catch
        {
            try { if (File.Exists(destPath)) File.Delete(destPath); } catch { }
            return false;
        }
    }

    /// Download album art into a frozen BitmapSource (usable across threads). Null on failure.
    /// Bounded concurrency + small cache so fast scrolling doesn't saturate the network or stutter.
    private static readonly System.Threading.SemaphoreSlim ArtGate = new(4, 4);
    // Bounded FIFO art cache so long sessions don't grow RAM without limit (each bitmap ~176px).
    private const int ArtCacheCap = 200;
    private static readonly System.Collections.Generic.Dictionary<string, BitmapSource?> ArtCache = new();
    private static readonly System.Collections.Generic.Queue<string> ArtOrder = new();
    private static readonly object ArtLock = new();
    private static void ArtCachePut(string key, BitmapSource? bmp)
    {
        lock (ArtLock)
        {
            if (!ArtCache.ContainsKey(key)) ArtOrder.Enqueue(key);
            ArtCache[key] = bmp;
            while (ArtOrder.Count > ArtCacheCap) { var old = ArtOrder.Dequeue(); ArtCache.Remove(old); }
        }
    }
    private static bool ArtCacheGet(string key, out BitmapSource? bmp) { lock (ArtLock) return ArtCache.TryGetValue(key, out bmp); }
    public static async Task<BitmapSource?> GetArtAsync(string url, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(url)) return null;
        if (ArtCacheGet(url, out var cached)) return cached;
        await ArtGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (ArtCacheGet(url, out cached)) return cached; // another task filled it while we waited
            using var resp = await Http.GetAsync(url, ct).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();
            var bytes = await resp.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
            var bmp = await Task.Run(() =>
            {
                var img = new BitmapImage();
                img.BeginInit();
                img.DecodePixelWidth = 150; // cards display ~164px; 150 is visually identical but ~27% less RAM per cached bitmap
                img.CacheOption = BitmapCacheOption.OnLoad;
                img.StreamSource = new System.IO.MemoryStream(bytes);
                img.EndInit();
                img.Freeze();
                return (BitmapSource)img;
            }, ct).ConfigureAwait(false);
            ArtCachePut(url, bmp);
            return bmp;
        }
        catch { return null; }
        finally { ArtGate.Release(); }
    }

    private static HttpRequestMessage Build(string url, object body, params (string, string)[] headers)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"),
        };
        bool customClient = headers.Any(h => h.Item1.Equals("X-YouTube-Client-Name", StringComparison.OrdinalIgnoreCase));
        foreach (var (k, v) in headers) req.Headers.TryAddWithoutValidation(k, v);
        // WEB_REMIX InnerTube calls to music.youtube.com need the web origin + client headers and a real browser UA,
        // otherwise Google treats them as a generic client and returns the sparse guest feed (no personalization).
        if (!customClient && url.Contains("music.youtube.com"))
        {
            req.Headers.Remove("User-Agent");
            req.Headers.TryAddWithoutValidation("User-Agent", ChromeUA);
            req.Headers.TryAddWithoutValidation("X-YouTube-Client-Name", "67");
            req.Headers.TryAddWithoutValidation("X-YouTube-Client-Version", ClientVersion);
            req.Headers.TryAddWithoutValidation("Origin", "https://music.youtube.com");
            req.Headers.TryAddWithoutValidation("X-Origin", "https://music.youtube.com");
            req.Headers.TryAddWithoutValidation("Referer", "https://music.youtube.com/");
            var v = EffectiveVisitor();
            if (!string.IsNullOrEmpty(v)) req.Headers.TryAddWithoutValidation("X-Goog-Visitor-Id", v);
            // Accept YouTube's cookie-consent (SOCS) so anonymous requests return the real feed, not a consent stub.
            // Matches Aeri (ytmapi.rs CONSENT). When signed-in, YtmSession.Apply merges this into the auth cookie.
            if (!req.Headers.Contains("Cookie")) req.Headers.TryAddWithoutValidation("Cookie", ConsentCookie);
        }
        return req;
    }

    /// YouTube's cookie-consent acceptance value — prevents the consent interstitial from blanking the guest feed.
    public const string ConsentCookie = "SOCS=CAISAiAD";

    // A browse/search POST that survives transient throttling (HTTP 429 / 5xx / network blip) with bounded
    // backoff instead of throwing on the first hiccup — so the feed is reliably full rather than "sometimes empty".
    private static async Task<JsonDocument> PostJsonAsync(string url, object body, bool useSession,
        CancellationToken ct, params (string, string)[] headers)
    {
        const int attempts = 3;
        Exception last = null;
        for (int i = 0; i < attempts; i++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                using var req = Build(url, body, headers);
                if (useSession && Session is { HasAuth: true }) Session.Apply(req);
                using var resp = await Http.SendAsync(req, ct).ConfigureAwait(false);
                int code = (int)resp.StatusCode;
                if (code == 429 || code >= 500) { last = new HttpRequestException($"HTTP {code}"); await Backoff(i, ct); continue; }
                resp.EnsureSuccessStatusCode();
                return JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex) { last = ex; await Backoff(i, ct); }
        }
        AppLog.Error("PostJsonAsync " + url.Split('?')[0], last);
        throw last ?? new HttpRequestException("request failed");
    }
    private static async Task Backoff(int attempt, CancellationToken ct)
    {
        try { await Task.Delay(350 * (attempt + 1), ct).ConfigureAwait(false); } catch { }
    }

    // Local like/unlike DELTAS the user made, persisted to disk. The like/unlike API DOES apply server-side
    // (verified via `next` likeStatus), but the aggregated "Yêu thích" browse list (FEmusic_liked_videos) is
    // cached/eventually-consistent, so an item can linger there for a while after an unlike. We honour the
    // user's action durably (across restarts) until the server list catches up: hide un-liked, show liked.
    // Thread-safety lock protecting _liked, _pendingLike, _pendingUnlike, _deltasLoaded.
    private static readonly object _likeLock = new();
    private static readonly HashSet<string> _pendingUnlike = new();
    private static readonly HashSet<string> _pendingLike = new();
    private static bool _deltasLoaded;
    private static string DeltaPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NexoraWpf", "ytm_like_deltas.json");

    private static void EnsureDeltasLoaded()
    {
        lock (_likeLock)
        {
            if (_deltasLoaded) return;
            _deltasLoaded = true;
            try
            {
                if (!File.Exists(DeltaPath)) return;
                using var d = JsonDocument.Parse(File.ReadAllText(DeltaPath));
                if (d.RootElement.TryGetProperty("unliked", out var u) && u.ValueKind == JsonValueKind.Array)
                    foreach (var e in u.EnumerateArray()) { var s = e.GetString(); if (!string.IsNullOrEmpty(s)) _pendingUnlike.Add(s!); }
                if (d.RootElement.TryGetProperty("liked", out var l) && l.ValueKind == JsonValueKind.Array)
                    foreach (var e in l.EnumerateArray()) { var s = e.GetString(); if (!string.IsNullOrEmpty(s)) _pendingLike.Add(s!); }
            }
            catch { }
        }
    }

    private static void SaveDeltasLocked()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(DeltaPath)!);
            var obj = new Dictionary<string, object> { ["unliked"] = _pendingUnlike.ToArray(), ["liked"] = _pendingLike.ToArray() };
            File.WriteAllText(DeltaPath, JsonSerializer.Serialize(obj));
        }
        catch { }
    }

    /// Clear cached liked-set and persisted like/unlike deltas (called on logout / account switch).
    public static void ClearAccountState()
    {
        lock (_likeLock)
        {
            _liked.Clear();
            _pendingLike.Clear();
            _pendingUnlike.Clear();
            _deltasLoaded = false;
            try { if (File.Exists(DeltaPath)) File.Delete(DeltaPath); } catch { }
        }
    }

    private static void FilterLikedCardDeltas(List<YtmCard> cards)
    {
        EnsureDeltasLoaded();
        lock (_likeLock)
            cards.RemoveAll(c => !string.IsNullOrEmpty(c.VideoId) && _pendingUnlike.Contains(c.VideoId));
    }

    /// Liked songs (auth). Returns empty when signed out.
    public static async Task<List<YtmSong>> LikedAsync(CancellationToken ct = default)
    {
        EnsureDeltasLoaded();
        var list = await BrowseSongsAsync("FEmusic_liked_videos", ct).ConfigureAwait(false);
        var serverIds = new HashSet<string>();
        foreach (var s in list) if (!string.IsNullOrEmpty(s.VideoId)) serverIds.Add(s.VideoId);
        // Reconcile persisted deltas against the server response so they self-heal once YouTube catches up:
        // - unliked id no longer on server → drop from _pendingUnlike
        // - liked id now on server → drop from _pendingLike
        lock (_likeLock)
        {
            bool changed = false;
            changed |= _pendingUnlike.RemoveWhere(id => !serverIds.Contains(id)) > 0;
            changed |= _pendingLike.RemoveWhere(id => serverIds.Contains(id)) > 0;
            if (changed) SaveDeltasLocked();
            // Drop the non-song control row ("Phát ngẫu nhiên tất cả") which has no videoId,
            // plus any videos the user un-liked that the cached server list still shows.
            list.RemoveAll(s => string.IsNullOrEmpty(s.VideoId) || _pendingUnlike.Contains(s.VideoId));
        }
        return list;
    }

    /// Listening history (auth). Returns empty when signed out.
    public static Task<List<YtmSong>> HistoryAsync(CancellationToken ct = default) => BrowseSongsAsync("FEmusic_history", ct);

    private static async Task<List<YtmSong>> BrowseSongsAsync(string browseId, CancellationToken ct)
    {
        var body = new Dictionary<string, object> { ["context"] = WebRemixContext(), ["browseId"] = browseId };
        using var doc = await PostJsonAsync("https://music.youtube.com/youtubei/v1/browse?prettyPrint=false", body, true, ct,
            ("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64)")).ConfigureAwait(false);
        CaptureVisitor(doc.RootElement);
        var songs = new List<YtmSong>();
        foreach (var it in FindAll(doc.RootElement, "musicResponsiveListItemRenderer"))
        {
            var s = ParseItem(it);
            if (s is not null && !string.IsNullOrEmpty(s.VideoId)) songs.Add(s);
        }
        return songs;
    }

    // ---- Phase 2: like / unlike (YouTube Music like button: like/like + like/removelike) ----
    private static readonly HashSet<string> _liked = new();

    public static bool IsKnownLiked(string? videoId)
    {
        if (string.IsNullOrEmpty(videoId)) return false;
        lock (_likeLock) return _liked.Contains(videoId!);
    }
    public static void MarkLiked(string videoId, bool liked)
    {
        lock (_likeLock) { if (liked) _liked.Add(videoId); else _liked.Remove(videoId); }
    }

    /// Load the account's liked videoIds into the cache (source of truth for the heart button).
    public static async Task LoadLikedSetAsync(CancellationToken ct = default)
    {
        if (Session is not { HasAuth: true }) return;
        try
        {
            EnsureDeltasLoaded();
            var songs = await LikedAsync(ct).ConfigureAwait(false);
            lock (_likeLock)
            {
                _liked.Clear();
                foreach (var s in songs) if (!string.IsNullOrEmpty(s.VideoId)) _liked.Add(s.VideoId);
                // Apply persisted deltas on top of the (possibly stale) cached browse list so the heart is right
                // across restarts: liked-but-not-yet-in-browse shows liked; un-liked-but-still-in-browse shows un-liked.
                foreach (var v in _pendingLike) _liked.Add(v);
                foreach (var v in _pendingUnlike) _liked.Remove(v);
            }
        }
        catch { /* keep whatever we had */ }
    }

    /// Like or unlike a song (auth). YouTube Music's like button uses like/like + like/removelike
    /// with {target:{videoId}} — NOT browse/edit_playlist on "LM" (that 400s for a single like; verified live).
    public static async Task<bool> SetLikedAsync(string videoId, bool liked, CancellationToken ct = default)
    {
        if (Session is not { HasAuth: true } || string.IsNullOrEmpty(videoId)) return false;
        var endpoint = liked ? "like/like" : "like/removelike";
        var body = new Dictionary<string, object>
        {
            ["context"] = WebRemixContext(),
            ["target"] = new Dictionary<string, object> { ["videoId"] = videoId },
        };
        try
        {
            using var doc = await PostJsonAsync($"https://music.youtube.com/youtubei/v1/{endpoint}?prettyPrint=false", body, true, ct, ("User-Agent", ChromeUA)).ConfigureAwait(false);
            // Aeri (write()): only treat as applied when YouTube confirms status SUCCEEDED; a bare 200 can be a silent reject.
            var root = doc.RootElement;
            bool confirmed = !root.TryGetProperty("status", out var st) || st.ValueKind != JsonValueKind.String || (st.GetString() ?? "").Contains("SUCCEEDED");
            if (!confirmed) return false;
            EnsureDeltasLoaded();
            lock (_likeLock)
            {
                if (liked) { _liked.Add(videoId); _pendingUnlike.Remove(videoId); _pendingLike.Add(videoId); }
                else { _liked.Remove(videoId); _pendingLike.Remove(videoId); _pendingUnlike.Add(videoId); }
                SaveDeltasLocked();
            }
            return true;
        }
        catch { return false; }
    }

    /// Authoritative like state for one video via the `next` endpoint's likeStatus (Aeri's song_rating),
    /// which is real-time and NOT subject to the FEmusic_liked_videos browse-list cache lag.
    /// Returns true=liked, false=not, null=unknown/not-signed-in (caller keeps optimistic value).
    public static async Task<bool?> GetLikeStatusAsync(string videoId, CancellationToken ct = default)
    {
        if (Session is not { HasAuth: true } || string.IsNullOrEmpty(videoId)) return null;
        var body = new Dictionary<string, object> { ["context"] = WebRemixContext(), ["videoId"] = videoId, ["isAudioOnly"] = true };
        try
        {
            using var doc = await PostJsonAsync("https://music.youtube.com/youtubei/v1/next?prettyPrint=false", body, true, ct, ("User-Agent", ChromeUA)).ConfigureAwait(false);
            var r = doc.RootElement;
            bool? status = null;
            if (r.TryGetProperty("frameworkUpdates", out var fu) && fu.TryGetProperty("entityBatchUpdate", out var eb) && eb.TryGetProperty("mutations", out var muts))
                foreach (var mm in muts.EnumerateArray())
                    if (mm.TryGetProperty("payload", out var p) && p.TryGetProperty("likeStatusEntity", out var e)
                        && e.TryGetProperty("likeStatus", out var ls) && ls.ValueKind == JsonValueKind.String)
                    { status = ls.GetString() == "LIKE"; break; }
            if (status is null && r.TryGetProperty("playerOverlays", out var po))
                foreach (var el in Descendants(po))
                    if (el.ValueKind == JsonValueKind.String) { var s = el.GetString(); if (s is "LIKE" or "DISLIKE" or "INDIFFERENT") { status = s == "LIKE"; break; } }
            if (status.HasValue)
            {
                EnsureDeltasLoaded();
                lock (_likeLock)
                {
                    // `next` likeStatus is authoritative/real-time → reconcile local cache + deltas with web state.
                    if (status.Value)
                    {
                        _liked.Add(videoId);
                        if (_pendingUnlike.Remove(videoId)) SaveDeltasLocked();
                    }
                    else
                    {
                        _liked.Remove(videoId);
                        if (_pendingLike.Remove(videoId)) SaveDeltasLocked();
                    }
                }
            }
            return status;
        }
        catch { return null; }
    }

    private static IEnumerable<JsonElement> Descendants(JsonElement e)
    {
        yield return e;
        if (e.ValueKind == JsonValueKind.Object) foreach (var p in e.EnumerateObject()) foreach (var x in Descendants(p.Value)) yield return x;
        else if (e.ValueKind == JsonValueKind.Array) foreach (var it in e.EnumerateArray()) foreach (var x in Descendants(it)) yield return x;
    }
    public static async Task<List<YtmCard>> BrowseCardsAsync(string browseId, CancellationToken ct = default)
    {
        var body = new Dictionary<string, object> { ["context"] = WebRemixContext(), ["browseId"] = browseId };
        try
        {
            using var doc = await PostJsonAsync("https://music.youtube.com/youtubei/v1/browse?prettyPrint=false", body, true, ct, ("User-Agent", ChromeUA)).ConfigureAwait(false);
            CaptureVisitor(doc.RootElement);
            return ParseCards(doc.RootElement, new HashSet<string>());
        }
        catch { return new List<YtmCard>(); }
    }

    // ---- Phase 2: artist / album detail pages ----
    public sealed record YtmArtist(string Name, string Subtitle, string ThumbUrl, List<YtmRow> Rows);
    public sealed record YtmAlbum(string Title, string Artist, string ThumbUrl, List<YtmSong> Songs);

    private static string HeaderTitle(JsonElement h)
    {
        string t = Run0(h, "title");
        if (!string.IsNullOrEmpty(t)) return t;
        if (h.TryGetProperty("title", out var tt) && tt.ValueKind == JsonValueKind.Object && tt.TryGetProperty("simpleText", out var st) && st.ValueKind == JsonValueKind.String) return st.GetString() ?? "";
        return "";
    }

    private static string BestThumb(JsonElement el)
    {
        // Prefer the last (highest-res) thumbnail url from musicThumbnailRenderer / thumbnails arrays.
        string best = "";
        foreach (var arr in FindAll(el, "thumbnails"))
        {
            if (arr.ValueKind != JsonValueKind.Array) continue;
            foreach (var item in arr.EnumerateArray())
                if (item.TryGetProperty("url", out var u) && u.ValueKind == JsonValueKind.String)
                {
                    var s = u.GetString() ?? "";
                    if (s.StartsWith("http")) best = s;
                }
            if (!string.IsNullOrEmpty(best)) return best;
        }
        return FirstThumb(el);
    }

    public static async Task<YtmArtist?> ArtistPageAsync(string browseId, CancellationToken ct = default)
    {
        var body = new Dictionary<string, object> { ["context"] = WebRemixContext(), ["browseId"] = browseId };
        try
        {
            using var doc = await PostJsonAsync("https://music.youtube.com/youtubei/v1/browse?prettyPrint=false", body, true, ct, ("User-Agent", ChromeUA)).ConfigureAwait(false);
            var root = doc.RootElement;
            CaptureVisitor(root);
            string name = "", sub = "", thumb = "";
            foreach (var hk in new[] { "musicImmersiveHeaderRenderer", "musicVisualHeaderRenderer", "musicResponsiveHeaderRenderer" })
                foreach (var h in FindAll(root, hk))
                {
                    if (string.IsNullOrEmpty(name)) name = HeaderTitle(h);
                    if (string.IsNullOrEmpty(sub)) sub = SecondRun(h, "subtitle");
                    if (string.IsNullOrEmpty(thumb)) thumb = BestThumb(h);
                    if (!string.IsNullOrEmpty(name) && !string.IsNullOrEmpty(thumb)) break;
                }
            var rows = new List<YtmRow>();
            CollectRows(root, rows, new HashSet<string>());
            if (string.IsNullOrEmpty(name) && rows.Count == 0) return null;
            return new YtmArtist(name, sub, UpgradeThumb(thumb, ""), rows);
        }
        catch { return null; }
    }

    public static async Task<YtmAlbum?> AlbumPageAsync(string browseId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(browseId)) return null;
        // YouTube Music requires the "VL" prefix for playlist browseIds (PL..., OLAK..., RDCLAK..., etc.).
        var candidates = new List<string>();
        if (browseId.StartsWith("VL") || browseId.StartsWith("MPRE") || browseId.StartsWith("FE"))
        {
            candidates.Add(browseId);
        }
        else
        {
            candidates.Add("VL" + browseId);
            candidates.Add(browseId);
        }

        foreach (var bid in candidates)
        {
            var body = new Dictionary<string, object> { ["context"] = WebRemixContext(), ["browseId"] = bid };
            try
            {
                using var doc = await PostJsonAsync("https://music.youtube.com/youtubei/v1/browse?prettyPrint=false", body, true, ct, ("User-Agent", ChromeUA)).ConfigureAwait(false);
                var root = doc.RootElement;
                CaptureVisitor(root);
                string title = "", artist = "", thumb = "";
                foreach (var hk in new[] { "musicResponsiveHeaderRenderer", "musicDetailHeaderRenderer", "musicEditablePlaylistDetailHeaderRenderer", "musicItemHeaderRenderer" })
                    foreach (var h in FindAll(root, hk))
                    {
                        if (string.IsNullOrEmpty(title)) title = HeaderTitle(h);
                        if (string.IsNullOrEmpty(artist)) artist = FirstSubRun(h, "subtitle");
                        if (string.IsNullOrEmpty(thumb)) thumb = BestThumb(h);
                        if (!string.IsNullOrEmpty(title) && !string.IsNullOrEmpty(thumb)) break;
                    }
                var songs = new List<YtmSong>();
                var seen = new HashSet<string>();
                foreach (var it in FindAll(root, "musicResponsiveListItemRenderer"))
                {
                    var s = ParseItem(it);
                    if (s is not null && s.VideoId.Length == 11 && seen.Add(s.VideoId)) songs.Add(s);
                }
                // Fallback for playlists that embed tracks as musicTwoRowItemRenderer.
                if (songs.Count == 0)
                {
                    foreach (var tr in FindAll(root, "musicTwoRowItemRenderer"))
                    {
                        var c = CardFromTwoRow(tr);
                        if (c is not null && c.VideoId.Length == 11 && seen.Add(c.VideoId))
                            songs.Add(new YtmSong(c.VideoId, c.Title, c.Subtitle, title, "", c.ThumbUrl));
                    }
                }
                // Album header subtitle is usually just "type • year" (no artist) → the first track's artist is the reliable source.
                if (string.IsNullOrEmpty(artist) && songs.Count > 0 && !string.IsNullOrEmpty(songs[0].Artist)) artist = songs[0].Artist;
                if (songs.Count > 0) return new YtmAlbum(title, artist, UpgradeThumb(thumb, ""), songs);
            }
            catch { }
        }

        // Last-resort fallback for Radio / Mix / Playlist IDs that only resolve via the `next` endpoint.
        string plId = browseId.StartsWith("VL") ? browseId.Substring(2) : browseId;
        try
        {
            var nbody = new Dictionary<string, object> { ["context"] = WebRemixContext(), ["playlistId"] = plId, ["isAudioOnly"] = true };
            using var ndoc = await PostJsonAsync("https://music.youtube.com/youtubei/v1/next?prettyPrint=false", nbody, true, ct, ("User-Agent", ChromeUA)).ConfigureAwait(false);
            var songs = new List<YtmSong>();
            var seen = new HashSet<string>();
            foreach (var pvr in FindAll(ndoc.RootElement, "playlistPanelVideoRenderer"))
            {
                string vid = pvr.TryGetProperty("videoId", out var vp) && vp.ValueKind == JsonValueKind.String ? (vp.GetString() ?? "") : "";
                if (vid.Length != 11 || !seen.Add(vid)) continue;
                string t = Run0(pvr, "title");
                string a = Run0(pvr, "shortBylineText");
                if (string.IsNullOrEmpty(a)) a = Run0(pvr, "longBylineText");
                string dur = Run0(pvr, "lengthText");
                string th = BestThumb(pvr);
                if (!string.IsNullOrEmpty(t)) songs.Add(new YtmSong(vid, t, a, "", dur, UpgradeThumb(th, vid)));
            }
            if (songs.Count > 0) return new YtmAlbum("", songs[0].Artist, songs[0].ThumbUrl, songs);
        }
        catch { }

        AppLog.Log($"AlbumPageAsync empty for browseId='{browseId}'");
        return null;
    }

    // subtitle can be a single runs list or a list of run-groups; take the 2nd text run (artist/year).
    // subtitle runs list → the 2nd meaningful text (used for artist-page subtitle).
    private static string SecondRun(JsonElement el, string prop)
    {
        var texts = SubRuns(el, prop);
        return texts.Count > 1 ? texts[1] : "";
    }
    // subtitle runs list → the 1st meaningful text (album artist is the first segment, before year/count).
    private static string FirstSubRun(JsonElement el, string prop)
    {
        var texts = SubRuns(el, prop);
        return texts.Count > 0 ? texts[0] : "";
    }
    private static List<string> SubRuns(JsonElement el, string prop)
    {
        var texts = new List<string>();
        if (!el.TryGetProperty(prop, out var p)) return texts;
        if (p.ValueKind == JsonValueKind.Object && p.TryGetProperty("runs", out var runs) && runs.ValueKind == JsonValueKind.Array)
            foreach (var r in runs.EnumerateArray())
                if (r.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String) { var s = t.GetString()!.Trim(); if (s.Length > 0 && s != "•" && !TypeLabels.Contains(s)) texts.Add(s); }
        return texts;
    }

    // ---- Phase 3: filtered search (Aeri Filter::params) + save queue as playlist ----

    /// InnerTube search `params` per result type (verbatim from Aeri ytm.rs Filter::params).
    public static class SearchFilters
    {
        public const string Songs = "EgWKAQIIAWoQEAMQBBAJEAoQBRAREBAQFQ%3D%3D";
        public const string Albums = "EgWKAQIYAWoQEAMQBBAJEAoQBRAREBAQFQ%3D%3D";
        public const string Artists = "EgWKAQIgAWoQEAMQBBAJEAoQBRAREBAQFQ%3D%3D";
        public const string Playlists = "EgeKAQQoADgBahIQAxAEEAkQDhAKEAUQERAQEBU%3D";
    }

    /// Search returning mixed cards (songs play via VideoId; albums/artists/playlists open by BrowseId).
    /// `filterParams` is one of <see cref="SearchFilters"/> (or null for the default/top-result search).
    public static async Task<List<YtmCard>> SearchCardsAsync(string query, string? filterParams, CancellationToken ct = default)
    {
        var body = new Dictionary<string, object> { ["context"] = WebRemixContext(), ["query"] = query };
        if (!string.IsNullOrEmpty(filterParams)) body["params"] = filterParams!;
        try
        {
            using var doc = await PostJsonAsync("https://music.youtube.com/youtubei/v1/search?prettyPrint=false", body, true, ct,
                ("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64)")).ConfigureAwait(false);
            CaptureVisitor(doc.RootElement);
            return ParseSearchCards(doc.RootElement);
        }
        catch { return new List<YtmCard>(); }
    }

    // Search rows are musicResponsiveListItemRenderer whose TOP-LEVEL navigationEndpoint is either a
    // watchEndpoint (song → videoId) or a browseEndpoint (album/artist/playlist → browseId). Also pick up
    // two-row tiles. Returns cards OpenCard can act on.
    private static List<YtmCard> ParseSearchCards(JsonElement root)
    {
        var cards = new List<YtmCard>();
        var seen = new HashSet<string>();

        // 1) Top result card (e.g. searching an artist name puts musicCardShelfRenderer first).
        foreach (var mcs in FindAll(root, "musicCardShelfRenderer"))
        {
            string title = Run0(mcs, "title");
            string sub = Run0(mcs, "subtitle");
            string vid = "", bid = "", prm = "";
            if (mcs.TryGetProperty("title", out var tt) && tt.TryGetProperty("runs", out var runs) && runs.ValueKind == JsonValueKind.Array)
            {
                foreach (var r in runs.EnumerateArray())
                {
                    if (!r.TryGetProperty("navigationEndpoint", out var rep) || rep.ValueKind != JsonValueKind.Object) continue;
                    if (rep.TryGetProperty("browseEndpoint", out var rbe) && rbe.ValueKind == JsonValueKind.Object)
                    {
                        if (rbe.TryGetProperty("browseId", out var b) && b.ValueKind == JsonValueKind.String) bid = b.GetString() ?? "";
                        if (rbe.TryGetProperty("params", out var p) && p.ValueKind == JsonValueKind.String) prm = p.GetString() ?? "";
                        break;
                    }
                    if (rep.TryGetProperty("watchEndpoint", out var rwe) && rwe.ValueKind == JsonValueKind.Object
                        && rwe.TryGetProperty("videoId", out var v) && v.ValueKind == JsonValueKind.String)
                    { vid = v.GetString() ?? ""; break; }
                }
            }
            if (!string.IsNullOrEmpty(title) && (!string.IsNullOrEmpty(vid) || !string.IsNullOrEmpty(bid)))
            {
                string key = !string.IsNullOrEmpty(bid) ? "b:" + bid : "v:" + vid;
                if (seen.Add(key))
                    cards.Add(new YtmCard(title, sub, bid.StartsWith("UC") ? "" : vid, bid, prm, UpgradeThumb(BestThumb(mcs), vid)));
            }
        }

        // 2) Standard search rows: trust top-level navigationEndpoint (browseId for artist/album/playlist,
        //    watchEndpoint/playlistItemData for songs). Never treat an artist ("UC...") as a playable song.
        foreach (var el in FindAll(root, "musicResponsiveListItemRenderer"))
        {
            if (!seen.Add(ItemKey(el))) continue;
            string vid = "", bid = "", prm = "";
            if (el.TryGetProperty("navigationEndpoint", out var ep) && ep.ValueKind == JsonValueKind.Object)
            {
                if (ep.TryGetProperty("watchEndpoint", out var we) && we.ValueKind == JsonValueKind.Object
                    && we.TryGetProperty("videoId", out var v) && v.ValueKind == JsonValueKind.String) vid = v.GetString() ?? "";
                if (ep.TryGetProperty("browseEndpoint", out var be) && be.ValueKind == JsonValueKind.Object)
                {
                    if (be.TryGetProperty("browseId", out var b) && b.ValueKind == JsonValueKind.String) bid = b.GetString() ?? "";
                    if (be.TryGetProperty("params", out var p) && p.ValueKind == JsonValueKind.String) prm = p.GetString() ?? "";
                }
            }
            // Playlist/album/artist rows may carry browseId on top-level navigationEndpoint or inside a play/watchPlaylist overlay.
            if (string.IsNullOrEmpty(vid) && string.IsNullOrEmpty(bid))
            {
                foreach (var wpe in FindAll(el, "watchPlaylistEndpoint"))
                    if (wpe.TryGetProperty("playlistId", out var wpl) && wpl.ValueKind == JsonValueKind.String)
                    {
                        var pl = wpl.GetString() ?? "";
                        if (!string.IsNullOrEmpty(pl)) { bid = NormalizePlaylistBrowseId(pl); break; }
                    }
            }
            // Artist/album/playlist rows have browseId; don't let nested menu videoIds turn them into songs.
            if (!string.IsNullOrEmpty(bid)) vid = "";
            // Song rows carry the id in playlistItemData.videoId (their navigationEndpoint is often empty).
            if (string.IsNullOrEmpty(vid) && string.IsNullOrEmpty(bid)
                && el.TryGetProperty("playlistItemData", out var pid) && pid.ValueKind == JsonValueKind.Object
                && pid.TryGetProperty("videoId", out var pv) && pv.ValueKind == JsonValueKind.String) vid = pv.GetString() ?? "";
            if (!string.IsNullOrEmpty(vid) && vid.Length != 11) vid = "";
            var texts = new List<string>();
            foreach (var r in FindAll(el, "runs"))
                foreach (var rr in r.EnumerateArray())
                    if (rr.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String) { var s = t.GetString()!.Trim(); if (!string.IsNullOrEmpty(s) && s != "•") texts.Add(s); }
            string title = texts.Count > 0 ? texts[0] : "";
            string sub = texts.Count > 1 ? string.Join(" · ", texts.GetRange(1, Math.Min(2, texts.Count - 1))) : "";
            if (string.IsNullOrEmpty(title) || (string.IsNullOrEmpty(vid) && string.IsNullOrEmpty(bid))) continue;
            cards.Add(new YtmCard(title, sub, vid, bid, prm, UpgradeThumb(BestThumb(el), vid)));
            if (cards.Count >= 30) break;
        }
        foreach (var tr in FindAll(root, "musicTwoRowItemRenderer"))
        {
            if (!seen.Add(ItemKey(tr))) continue;
            var c = CardFromTwoRow(tr);
            if (c is not null && cards.Count < 30) cards.Add(c);
        }
        return cards;
    }

    /// Create a private playlist from the given videoIds (Aeri: playlist/create). Returns (ok, playlistId, error).
    public static async Task<(bool ok, string id, string error)> CreatePlaylistAsync(string title, List<string> videoIds, CancellationToken ct = default)
    {
        if (Session is not { HasAuth: true }) return (false, "", "Cần đăng nhập Google");
        if (videoIds.Count == 0) return (false, "", "Hàng đợi trống");
        var body = new Dictionary<string, object>
        {
            ["context"] = WebRemixContext(),
            ["title"] = title,
            ["description"] = "",
            ["privacyStatus"] = "PRIVATE",
            ["videoIds"] = videoIds,
        };
        try
        {
            using var doc = await PostJsonAsync("https://music.youtube.com/youtubei/v1/playlist/create?prettyPrint=false", body, true, ct, ("User-Agent", ChromeUA)).ConfigureAwait(false);
            // Read the TOP-LEVEL playlistId (a deep FirstString can hit an unrelated nested field).
            string pid = "";
            if (doc.RootElement.TryGetProperty("playlistId", out var pl) && pl.ValueKind == JsonValueKind.String) pid = pl.GetString() ?? "";
            if (string.IsNullOrEmpty(pid)) pid = FirstString(doc.RootElement, "playlistId");
            return string.IsNullOrEmpty(pid) ? (false, "", "YouTube không tạo playlist") : (true, pid, "");
        }
        catch (Exception ex) { return (false, "", "Lỗi: " + ex.Message); }
    }

    // --- small recursive JSON helpers ---
    private static IEnumerable<JsonElement> FindAll(JsonElement el, string prop)
    {
        switch (el.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var p in el.EnumerateObject())
                {
                    if (p.Name == prop) yield return p.Value;
                    foreach (var d in FindAll(p.Value, prop)) yield return d;
                }
                break;
            case JsonValueKind.Array:
                foreach (var i in el.EnumerateArray())
                    foreach (var d in FindAll(i, prop)) yield return d;
                break;
        }
    }

    private static string FirstString(JsonElement el, string prop)
    {
        foreach (var found in FindAll(el, prop))
            if (found.ValueKind == JsonValueKind.String) return found.GetString() ?? "";
        return "";
    }

    // ---- manual cookie sign-in (Settings fallback, when the embedded webview is blocked) ----

    /// Build a signed-in session from a Cookie header pasted from the browser's DevTools.
    /// Returns null when the header has no SAPISID (i.e. not actually signed in). Extracts visitorData
    /// from VISITOR_INFO1_LIVE. Port of Aeri's normalize_cookie_header + the cookie path in account.rs.
    public static YtmSession? SessionFromCookieHeader(string raw)
    {
        var header = NormalizeCookieHeader(raw);
        if (!header.Contains("SAPISID=") && !header.Contains("__Secure-1PAPISID=")) return null;
        var sess = new YtmSession { Cookie = header, AuthUser = 0, PageId = null };
        if (!sess.HasAuth) return null;
        var m = Regex.Match(header, @"(?:^|;\s*)VISITOR_INFO1_LIVE=([^;]+)");
        if (m.Success) sess.VisitorData = m.Groups[1].Value;
        AppLog.Log($"login(cookie-paste): SAPISID ok, VISITOR_INFO1_LIVE={(m.Success ? "found len=" + m.Groups[1].Value.Length : "MISSING")}");
        return sess;
    }

    /// Drop an optional "Cookie:" prefix and outer quotes, and rejoin a DevTools header pasted across several
    /// lines (line breaks become spaces): put "; " back where a new `name=` cookie starts, keep spaces inside a
    /// value otherwise. Mirrors Aeri's normalize_cookie_header.
    public static string NormalizeCookieHeader(string raw)
    {
        var s = Unquote((raw ?? "").Trim());
        int colon = s.IndexOf(':');
        if (colon > 0 && string.Equals(s.Substring(0, colon).Trim(), "cookie", StringComparison.OrdinalIgnoreCase))
            s = Unquote(s.Substring(colon + 1).Trim());
        var sb = new StringBuilder();
        foreach (var part in s.Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = part.IndexOf('=');
            bool newCookie = eq > 0 && part.Substring(0, eq).All(ch => (ch >= 'a' && ch <= 'z') || (ch >= 'A' && ch <= 'Z') || (ch >= '0' && ch <= '9') || ch == '_' || ch == '-' || ch == '.');
            if (newCookie && sb.Length > 0 && sb[sb.Length - 1] != ';') sb.Append(';');
            if (sb.Length > 0 && sb[sb.Length - 1] == ';') sb.Append(' ');
            sb.Append(part);
        }
        return sb.ToString();
    }
    private static string Unquote(string s)
    {
        if (s.Length >= 2 && s[0] == '"' && s[s.Length - 1] == '"') return s.Substring(1, s.Length - 2).Trim();
        return s;
    }
}
