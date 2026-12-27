using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Nexora.App;

/// <summary>
/// Word-level ("richsync") lyrics via the Better Lyrics proxy that Aeri also uses. Returns per-word
/// timings so the karaoke sweep can match the singing exactly — LRCLib only has line-level timing.
/// The proxy needs no token. Falls back to nothing on any failure so the caller can use LRCLib.
/// </summary>
public static class BetterLyricsClient
{
    private const string Url = "https://ytm-rs-lyrics.grapedjuice.workers.dev/v2/lyrics";
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };

    public static async Task<List<LrcLine>?> GetAsync(string videoId, string title, string artist, double durationSec, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(videoId)) return null;
        try
        {
            var form = new List<KeyValuePair<string, string>>
            {
                new("videoId", videoId),
                new("song", title ?? ""),
                new("artist", artist ?? ""),
                new("duration", ((int)Math.Round(durationSec)).ToString(CultureInfo.InvariantCulture)),
                new("alwaysFetchMetadata", "false"),
            };
            using var msg = new HttpRequestMessage(HttpMethod.Post, Url) { Content = new FormUrlEncodedContent(form) };
            msg.Headers.TryAddWithoutValidation("User-Agent", "NEXORA/1.0");
            using var resp = await Http.SendAsync(msg, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;
            var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            return ParseSse(body);
        }
        catch { return null; }
    }

    // SSE stream: "event: provider" blocks with "data: {json}". Return the first provider whose
    // lyrics is word-level TTML (<span begin end> per word).
    private static List<LrcLine>? ParseSse(string body)
    {
        foreach (Match m in Regex.Matches(body, @"data:\s*(\{.*?\})\s*(?:\r?\n|$)", RegexOptions.Singleline))
        {
            string? lyrics = null;
            try
            {
                using var d = JsonDocument.Parse(m.Groups[1].Value);
                if (!d.RootElement.TryGetProperty("results", out var r)) continue;
                if (r.TryGetProperty("lyrics", out var ly) && ly.ValueKind == JsonValueKind.String) lyrics = ly.GetString();
            }
            catch { continue; }
            if (string.IsNullOrEmpty(lyrics)) continue;
            var lines = ParseTtml(lyrics!);
            if (lines is { Count: > 0 }) return lines;
        }
        return null;
    }

    private static readonly Regex PRe = new(@"<p\b([^>]*)>(.*?)</p>", RegexOptions.Singleline | RegexOptions.IgnoreCase);
    private static readonly Regex SpanRe = new(@"<span\b[^>]*?\bbegin=""([^""]+)""[^>]*?\bend=""([^""]+)""[^>]*?>(.*?)</span>", RegexOptions.Singleline | RegexOptions.IgnoreCase);
    private static readonly Regex BeginRe = new(@"\bbegin=""([^""]+)""", RegexOptions.IgnoreCase);
    private static readonly Regex EndRe = new(@"\bend=""([^""]+)""", RegexOptions.IgnoreCase);

    private static List<LrcLine>? ParseTtml(string ttml)
    {
        var result = new List<LrcLine>();
        foreach (Match p in PRe.Matches(ttml))
        {
            string attrs = p.Groups[1].Value, inner = p.Groups[2].Value;
            var words = new List<LyricWord>();
            foreach (Match sp in SpanRe.Matches(inner))
            {
                double s = Sec(sp.Groups[1].Value), e = Sec(sp.Groups[2].Value);
                string w = Decode(sp.Groups[3].Value);
                if (string.IsNullOrEmpty(w)) continue;
                words.Add(new LyricWord(w, s, e));
            }
            if (words.Count == 0) continue;
            var bm = BeginRe.Match(attrs); var em = EndRe.Match(attrs);
            double ls = bm.Success ? Sec(bm.Groups[1].Value) : words[0].StartSec;
            double le = em.Success ? Sec(em.Groups[1].Value) : words[words.Count - 1].EndSec;
            var sb = new System.Text.StringBuilder();
            foreach (var w in words)
            {
                // Some providers (Vietnamese TTML) put the space OUTSIDE each <span>, so join with a
                // space when neither side already carries one; others include a trailing space in the word.
                if (sb.Length > 0 && sb[sb.Length - 1] != ' ' && !w.Text.StartsWith(" ")) sb.Append(' ');
                sb.Append(w.Text);
            }
            result.Add(new LrcLine(TimeSpan.FromSeconds(ls), sb.ToString().Trim(), words.ToArray()));
        }
        return result.Count > 0 ? result : null;
    }

    // TTML time values come in several shapes: "19.573" (seconds), "0:24.855" (M:SS.mmm),
    // "1:02:03.5" (H:MM:SS.mmm). Parse all of them; a leading numeric per colon-separated unit.
    private static double Sec(string v)
    {
        if (string.IsNullOrWhiteSpace(v)) return 0;
        v = v.Trim();
        var parts = v.Split(':');
        double total = 0;
        foreach (var raw in parts)
        {
            // tolerate a trailing frame/offset marker (e.g. "03.5t120") by taking the leading number
            int end = 0;
            while (end < raw.Length && (char.IsDigit(raw[end]) || raw[end] == '.' || raw[end] == '-')) end++;
            if (end == 0 || !double.TryParse(raw.Substring(0, end), NumberStyles.Float, CultureInfo.InvariantCulture, out double x)) return 0;
            total = total * 60 + x;
        }
        return total;
    }

    private static string Decode(string s) => s
        .Replace("&lt;", "<").Replace("&gt;", ">").Replace("&quot;", "\"").Replace("&#39;", "'").Replace("&apos;", "'")
        .Replace("&amp;", "&");
}
