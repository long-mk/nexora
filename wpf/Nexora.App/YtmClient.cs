using System;
using System.Collections.Generic;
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
/// Ordered home feed: mood chips + shelves rendered as rows.
public sealed record YtmHome3(List<YtmChip> Chips, List<YtmRow> Rows);

/// Minimal YouTube Music client: search + plain audio-stream resolution + artwork.
/// Behaviour mirrors the public InnerTube API (as documented/observed); no GPL code copied.
/// The VISIONOS player client returns unciphered stream URLs that need no signature or PO token,
/// so we pick the AAC (itag 140) stream, which WPF's MediaPlayer plays directly over HTTP.
public static class YtmClient
{
    private const string WebRemixVersion = "1.20260707.12.00";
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
            ["context"] = new Dictionary<string, object>
            {
                ["client"] = new Dictionary<string, object>
                {
                    ["clientName"] = "WEB_REMIX", ["clientVersion"] = WebRemixVersion, ["hl"] = "vi", ["gl"] = "VN",
                },
            },
            ["query"] = query,
        };
        using var req = Build("https://music.youtube.com/youtubei/v1/search?prettyPrint=false", body,
            ("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64)"));
        using var resp = await Http.SendAsync(req, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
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
                if (!seen.Add(sh.ToString())) continue; // dedupe overlapping walks
                string title = Run0(sh, "title");
                if (string.IsNullOrEmpty(title))
                    title = SimpleText(Run0Parent(sh, "header"));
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
                if (!seen.Add(sh.ToString())) continue;
                string title = Run0(sh, "title");
                if (string.IsNullOrEmpty(title)) title = SimpleText(Run0Parent(sh, "header"));
                var songs = new List<YtmSong>();
                foreach (var it in FindAll(sh, "musicResponsiveListItemRenderer")) { var s = ParseItem(it); if (s is not null) songs.Add(s); }
                if (songs.Count > 0) shelves.Add(new YtmShelf(title, songs));
            }

        var playlists = new List<YtmPlaylist>();
        var seenPl = new HashSet<string>();
        foreach (var it in FindAll(root, "musicTwoRowItemRenderer"))
        {
            if (!seenPl.Add(it.ToString())) continue;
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
        var seenShelf = new HashSet<string>();

        void Collect(JsonElement root)
        {
            foreach (var c in FindAll(root, "chipCloudChipRenderer"))
            {
                string t = Run0(c, "text");
                string p = "";
                if (c.TryGetProperty("navigationEndpoint", out var ep) && ep.TryGetProperty("browseEndpoint", out var be)
                    && be.TryGetProperty("params", out var pp) && pp.ValueKind == JsonValueKind.String) p = pp.GetString() ?? "";
                if (!string.IsNullOrEmpty(t)) chips.Add(new YtmChip(t, p));
            }
            foreach (var key in new[] { "musicShelfRenderer", "musicCarouselShelfRenderer", "musicImmersiveCarouselShelfRenderer", "musicResponsiveGridRenderer", "MtwoRowGridRenderer" })
            {
                foreach (var sh in FindAll(root, key))
                {
                    if (rows.Count >= 16) return;
                    if (!seenShelf.Add(sh.ToString())) continue;
                    string title = ShelfTitle(sh);
                    var cards = ParseCards(sh, new HashSet<string>());
                    if (cards.Count > 0) rows.Add(new YtmRow(string.IsNullOrWhiteSpace(title) ? "Gợi ý cho bạn" : title, cards.Take(24).ToList(), ContinuationToken(sh)));
                }
            }
        }

        var body = new Dictionary<string, object> { ["context"] = WebRemixContext(), ["browseId"] = "FEmusic_home" };
        if (!string.IsNullOrEmpty(homeParams)) body["params"] = homeParams;
        string? cont = null;
        using (var req = Build(BrowseUrl, body, ("User-Agent", ChromeUA)))
        {
            if (Session is { HasAuth: true }) Session.Apply(req);
            using var resp = await Http.SendAsync(req, ct).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            Collect(doc.RootElement);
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
                using var creq = Build(BrowseUrl, cbody, ("User-Agent", ChromeUA));
                if (Session is { HasAuth: true }) Session.Apply(creq);
                using var cresp = await Http.SendAsync(creq, ct).ConfigureAwait(false);
                if (!cresp.IsSuccessStatusCode) break;
                using var cdoc = JsonDocument.Parse(await cresp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
                int before = rows.Count;
                Collect(cdoc.RootElement);
                cont = HomeContinuationToken(cdoc.RootElement);
                if (rows.Count == before) break; // no progress → stop
            }
            catch { break; }
        }

        return new YtmHome3(chips, rows);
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
        return null;
    }

    private static string? CirToken(JsonElement cir)
    {
        if (cir.TryGetProperty("continuationEndpoint", out var ep) && ep.TryGetProperty("continuationCommand", out var cc)
            && cc.TryGetProperty("token", out var tk) && tk.ValueKind == JsonValueKind.String) return tk.GetString();
        if (cir.TryGetProperty("continuationCommand", out var cc2) && cc2.TryGetProperty("token", out var tk2) && tk2.ValueKind == JsonValueKind.String) return tk2.GetString();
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
                    if (!seen.Add(sh.ToString())) continue;
                    string title = ShelfTitle(sh);
                    if (string.IsNullOrWhiteSpace(title)) title = fallbackTitle;
                    var cards = ParseCards(sh, new HashSet<string>());
                    if (cards.Count >= 2) result.Add(new YtmRow(title, cards.Take(24).ToList(), ContinuationToken(sh)));
                }
            // Fallback: if the feed has no titled shelves but has loose cards, emit one row so it isn't empty.
            if (result.Count == 0)
            {
                var loose = ParseCards(root, new HashSet<string>());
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
            if (!seen.Add(tr.ToString())) continue;
            var c = CardFromTwoRow(tr);
            if (c is not null) cards.Add(c);
        }
        foreach (var rl in FindAll(scope, "musicResponsiveListItemRenderer"))
        {
            if (!seen.Add(rl.ToString())) continue;
            var s = ParseItem(rl);
            if (s is not null && !string.IsNullOrEmpty(s.VideoId))
            {
                var th = string.IsNullOrEmpty(s.ThumbUrl) ? FirstThumb(rl) : s.ThumbUrl;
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
        using var req = Build("https://music.youtube.com/youtubei/v1/browse?prettyPrint=false", body,
            ("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64)"));
        if (Session is { HasAuth: true }) Session.Apply(req);
        using var resp = await Http.SendAsync(req, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
        var root = doc.RootElement;
        var cards = new List<YtmCard>();
        foreach (var muti in FindAll(root, "muteableMusicTwoRowItemRenderer"))
        {
            var c = CardFromTwoRow(muti);
            if (c is not null) cards.Add(c);
        }
        if (cards.Count == 0) cards = ParseCards(root, new HashSet<string>());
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
        }
        if (string.IsNullOrEmpty(vid) && string.IsNullOrEmpty(bid)) return null;
        return new YtmCard(title, sub, vid, bid, prm, UpgradeThumb(FirstThumb(it), vid));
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
        using var req = Build("https://music.youtube.com/youtubei/v1/browse?prettyPrint=false", body,
            ("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64)"));
        if (Session is { HasAuth: true }) Session.Apply(req);
        using var resp = await Http.SendAsync(req, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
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

    /// Radio / autoplay queue seeded from a song (playlistId RDAMVM<id>). Works without sign-in.
    public static async Task<List<YtmSong>> RadioAsync(string videoId, CancellationToken ct = default)
    {
        var body = new Dictionary<string, object>
        {
            ["context"] = WebRemixContext(),
            ["playlistId"] = "RDAMVM" + videoId,
            ["params"] = "wAEB8gECeAE%3D",
            ["enablePersistentPlaylistPanel"] = true,
            ["isAudioOnly"] = true,
            ["tunerSettingValue"] = "AUTOMIX_SETTING_NORMAL",
        };
        using var req = Build("https://music.youtube.com/youtubei/v1/next?prettyPrint=false", body,
            ("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64)"));
        using var resp = await Http.SendAsync(req, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));

        var songs = new List<YtmSong>();
        foreach (var p in FindAll(doc.RootElement, "playlistPanelVideoRenderer"))
        {
            string vid = FirstString(p, "videoId");
            if (vid.Length != 11) continue;
            string title = Run0(p, "title");
            string artist = Run0(p, "longBylineText");
            string dur = Run0(p, "lengthText");
            string thumb = "";
            foreach (var th in FindAll(p, "thumbnails"))
                foreach (var s in th.EnumerateArray())
                    if (s.TryGetProperty("url", out var u) && u.ValueKind == JsonValueKind.String) { thumb = u.GetString()!; break; }
            songs.Add(new YtmSong(vid, title, artist, "", dur, UpgradeThumb(thumb, vid)));
            if (songs.Count >= 50) break;
        }
        return songs;
    }

    private static Dictionary<string, object> WebRemixContext() => new()
    {
        ["client"] = new Dictionary<string, object>
        {
            ["clientName"] = "WEB_REMIX", ["clientVersion"] = WebRemixVersion, ["hl"] = "vi", ["gl"] = "VN",
        },
    };

    /// The first runs[0].text under a property (e.g. a renderer's "title").
    private static string Run0(JsonElement el, string prop)
    {
        if (el.TryGetProperty(prop, out var p) && p.TryGetProperty("runs", out var runs) && runs.ValueKind == JsonValueKind.Array)
            foreach (var r in runs.EnumerateArray())
                if (r.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String) return t.GetString() ?? "";
        return "";
    }

    private static YtmSong? ParseItem(JsonElement item)
    {
        string videoId = FirstString(item, "videoId");

        var texts = new List<string>();
        foreach (var r in FindAll(item, "runs"))
            foreach (var run in r.EnumerateArray())
                if (run.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String)
                {
                    var s = t.GetString()!;
                    if (!string.IsNullOrWhiteSpace(s)) texts.Add(s.Trim());
                }

        string title = texts.Count > 0 ? texts[0] : "";
        string duration = "";
        var rest = new List<string>();
        for (int i = 1; i < texts.Count; i++)
        {
            if (string.IsNullOrEmpty(duration) && TimeRx.IsMatch(texts[i])) { duration = texts[i]; continue; }
            rest.Add(texts[i]);
        }
        string artist = rest.Count > 0 ? rest[0] : "";
        string album = rest.Count > 1 ? rest[1] : "";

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
            && v.ValueKind == JsonValueKind.String) { var s = v.GetString(); if (!string.IsNullOrEmpty(s)) VisitorData = s!; }
    }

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
        var client = new Dictionary<string, object>
        {
            ["clientName"] = "VISIONOS", ["clientVersion"] = "1.02", ["deviceMake"] = "Apple",
            ["deviceModel"] = "RealityDevice17,1", ["userAgent"] = VisionOsUA, ["osName"] = "visionOS",
            ["osVersion"] = "26.5.23O471", ["hl"] = "en", ["gl"] = "US",
        };
        if (!string.IsNullOrEmpty(VisitorData)) client["visitorData"] = VisitorData;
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
        if (!string.IsNullOrEmpty(VisitorData)) headers.Add(("X-Goog-Visitor-Id", VisitorData));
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

    /// Download the full audio stream bytes (googlevideo needs a Range header). Used to feed the native Rust engine.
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

    /// Download album art into a frozen BitmapSource (usable across threads). Null on failure.
    /// Bounded concurrency + small cache so fast scrolling doesn't saturate the network or stutter.
    private static readonly System.Threading.SemaphoreSlim ArtGate = new(4, 4);
    // Bounded FIFO art cache so long sessions don't grow RAM without limit (each bitmap ~176px).
    private const int ArtCacheCap = 400;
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
                img.DecodePixelWidth = 176;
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
            req.Headers.TryAddWithoutValidation("X-YouTube-Client-Version", WebRemixVersion);
            req.Headers.TryAddWithoutValidation("Origin", "https://music.youtube.com");
            req.Headers.TryAddWithoutValidation("X-Origin", "https://music.youtube.com");
            req.Headers.TryAddWithoutValidation("Referer", "https://music.youtube.com/");
        }
        return req;
    }

    /// Liked songs (auth). Returns empty when signed out.
    public static Task<List<YtmSong>> LikedAsync(CancellationToken ct = default) => BrowseSongsAsync("FEmusic_liked_videos", ct);

    /// Listening history (auth). Returns empty when signed out.
    public static Task<List<YtmSong>> HistoryAsync(CancellationToken ct = default) => BrowseSongsAsync("FEmusic_history", ct);

    private static async Task<List<YtmSong>> BrowseSongsAsync(string browseId, CancellationToken ct)
    {
        var body = new Dictionary<string, object> { ["context"] = WebRemixContext(), ["browseId"] = browseId };
        using var req = Build("https://music.youtube.com/youtubei/v1/browse?prettyPrint=false", body,
            ("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64)"));
        if (Session is { HasAuth: true }) Session.Apply(req);
        using var resp = await Http.SendAsync(req, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
        var songs = new List<YtmSong>();
        foreach (var it in FindAll(doc.RootElement, "musicResponsiveListItemRenderer"))
        {
            var s = ParseItem(it);
            if (s is not null) songs.Add(s);
        }
        return songs;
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
}
