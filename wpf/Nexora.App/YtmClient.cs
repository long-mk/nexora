using System;
using System.Collections.Generic;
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

/// Minimal YouTube Music client: search + plain audio-stream resolution + artwork.
/// Behaviour mirrors the public InnerTube API (as documented/observed); no GPL code copied.
/// The VISIONOS player client returns unciphered stream URLs that need no signature or PO token,
/// so we pick the AAC (itag 140) stream, which WPF's MediaPlayer plays directly over HTTP.
public static class YtmClient
{
    private const string WebRemixVersion = "1.20240101.00.00";
    private const string VisionOsUA = "Mozilla/5.0 (Macintosh; Intel Mac OS X 15_7_3) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/26.0 Safari/605.1.15";
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };
    private static readonly Regex TimeRx = new(@"^\d{1,2}(:\d{2}){1,2}$", RegexOptions.Compiled);

    /// Signed-in session for personal endpoints (liked/history/library); null when signed out.
    public static YtmSession? Session;

    public static async Task<List<YtmSong>> SearchAsync(string query, CancellationToken ct = default)
    {
        var body = new Dictionary<string, object>
        {
            ["context"] = new Dictionary<string, object>
            {
                ["client"] = new Dictionary<string, object>
                {
                    ["clientName"] = "WEB_REMIX", ["clientVersion"] = WebRemixVersion, ["hl"] = "en", ["gl"] = "US",
                },
            },
            ["query"] = query,
        };
        using var req = Build("https://music.youtube.com/youtubei/v1/search?prettyPrint=false", body,
            ("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64)"));
        using var resp = await Http.SendAsync(req, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));

        var items = new List<YtmSong>();
        foreach (var el in FindAll(doc.RootElement, "musicResponsiveListItemRenderer"))
        {
            var song = ParseItem(el);
            if (song is not null) items.Add(song);
            if (items.Count >= 25) break;
        }
        return items;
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
            songs.Add(new YtmSong(vid, title, artist, "", dur, thumb));
            if (songs.Count >= 50) break;
        }
        return songs;
    }

    private static Dictionary<string, object> WebRemixContext() => new()
    {
        ["client"] = new Dictionary<string, object>
        {
            ["clientName"] = "WEB_REMIX", ["clientVersion"] = WebRemixVersion, ["hl"] = "en", ["gl"] = "US",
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
        return new YtmSong(videoId, title, artist, album, duration, thumb);
    }

    /// Resolve a playable AAC (itag 140) stream URL via the VISIONOS player client.
    public static async Task<string?> GetAudioUrlAsync(string videoId, CancellationToken ct = default)
    {
        var body = new Dictionary<string, object>
        {
            ["context"] = new Dictionary<string, object>
            {
                ["client"] = new Dictionary<string, object>
                {
                    ["clientName"] = "VISIONOS", ["clientVersion"] = "1.02", ["deviceMake"] = "Apple",
                    ["deviceModel"] = "RealityDevice17,1", ["osName"] = "visionOS", ["osVersion"] = "26.5.23O471",
                    ["hl"] = "en", ["gl"] = "US",
                },
            },
            ["videoId"] = videoId, ["contentCheckOk"] = true, ["racyCheckOk"] = true,
        };
        using var req = Build("https://www.youtube.com/youtubei/v1/player?prettyPrint=false", body,
            ("User-Agent", VisionOsUA), ("X-YouTube-Client-Name", "101"), ("X-YouTube-Client-Version", "1.02"));
        using var resp = await Http.SendAsync(req, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
        var root = doc.RootElement;
        if (!root.TryGetProperty("streamingData", out var sd) || !sd.TryGetProperty("adaptiveFormats", out var af)) return null;

        // Prefer AAC-LC (140), then HE-AAC (139) — both mp4a that MediaPlayer decodes.
        foreach (uint want in new uint[] { 140, 139 })
            foreach (var f in af.EnumerateArray())
                if (f.TryGetProperty("itag", out var it) && it.TryGetUInt32(out var v) && v == want
                    && f.TryGetProperty("url", out var url) && url.ValueKind == JsonValueKind.String)
                    return url.GetString();
        return null;
    }

    /// Download album art into a frozen BitmapSource (usable across threads). Null on failure.
    public static async Task<BitmapSource?> GetArtAsync(string url, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(url)) return null;
        try
        {
            using var resp = await Http.GetAsync(url, ct).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();
            var bytes = await resp.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
            return await Task.Run(() =>
            {
                var img = new BitmapImage();
                img.BeginInit();
                img.CacheOption = BitmapCacheOption.OnLoad;
                img.StreamSource = new System.IO.MemoryStream(bytes);
                img.EndInit();
                img.Freeze();
                return (BitmapSource)img;
            }, ct).ConfigureAwait(false);
        }
        catch { return null; }
    }

    private static HttpRequestMessage Build(string url, object body, params (string, string)[] headers)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"),
        };
        foreach (var (k, v) in headers) req.Headers.TryAddWithoutValidation(k, v);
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
