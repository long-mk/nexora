using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Nexora.App;

/// One synced lyric line (LRCLib LRC format is line-level, not word-level).
public readonly record struct LrcLine(TimeSpan Time, string Text);

/// Fetches synced lyrics from LRCLib (public, no key) — behaviour re-implemented in C#, not copied (Aeri is GPL).
/// Tries the exact /get match (title+artist+duration), then falls back to /search.
public static class LrcClient
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };

    public static async Task<List<LrcLine>?> GetAsync(string title, string artist, double durationSec, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(title)) return null;
        try
        {
            int dur = durationSec > 1 ? (int)Math.Round(durationSec) : 0;
            var q = "track_name=" + Uri.EscapeDataString(title) + "&artist_name=" + Uri.EscapeDataString(artist ?? "");
            if (dur > 0) q += "&duration_seconds=" + dur;
            var json = await FetchAsync("https://lrclib.net/api/get?" + q, ct);
            if (json is not null)
            {
                using var d = JsonDocument.Parse(json);
                var parsed = Parse(GetStr(d.RootElement, "syncedLyrics") ?? GetStr(d.RootElement, "plainLyrics"));
                if (parsed is not null) return parsed;
            }
            // fallback: search by name/artist
            var sj = await FetchAsync("https://lrclib.net/api/search?track_name=" + Uri.EscapeDataString(title) + "&artist_name=" + Uri.EscapeDataString(artist ?? ""), ct);
            if (sj is not null)
            {
                using var d = JsonDocument.Parse(sj);
                if (d.RootElement.ValueKind == JsonValueKind.Array && d.RootElement.GetArrayLength() > 0)
                {
                    var first = d.RootElement[0];
                    return Parse(GetStr(first, "syncedLyrics") ?? GetStr(first, "plainLyrics"));
                }
            }
        }
        catch (OperationCanceledException) { }
        catch { /* network/parse → no lyrics */ }
        return null;
    }

    private static async Task<string?> FetchAsync(string url, CancellationToken ct)
    {
        using var msg = new HttpRequestMessage(HttpMethod.Get, url);
        msg.Headers.TryAddWithoutValidation("User-Agent", "NEXORA/1.0");
        using var resp = await Http.SendAsync(msg, ct);
        if (!resp.IsSuccessStatusCode) return null;
        return await resp.Content.ReadAsStringAsync(ct);
    }

    private static string? GetStr(JsonElement e, string prop)
        => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static List<LrcLine>? Parse(string? lrc)
    {
        if (string.IsNullOrWhiteSpace(lrc)) return null;
        var list = new List<LrcLine>();
        foreach (var raw in lrc.Split('\n'))
        {
            var line = raw.Trim();
            int rb = line.IndexOf(']');
            if (!line.StartsWith("[") || rb <= 0) continue;
            if (!TryLrcTime(line.Substring(1, rb - 1), out var ts)) continue;
            var text = line.Substring(rb + 1).Trim();
            list.Add(new LrcLine(ts, text));
        }
        return list.Count > 0 ? list : null;
    }

    // tag = "mm:ss.xx" (may have multiple brackets chained; we take the first).
    private static bool TryLrcTime(string tag, out TimeSpan ts)
    {
        ts = TimeSpan.Zero;
        int open = tag.IndexOf('[');
        if (open >= 0) tag = tag.Substring(open + 1);
        int close = tag.IndexOf(']');
        if (close >= 0) tag = tag.Substring(0, close);
        var parts = tag.Split(':');
        if (parts.Length != 2) return false;
        if (!int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int min)) return false;
        var rest = parts[1];
        int dot = rest.IndexOfAny(new[] { '.', ',' });
        string secStr = dot < 0 ? rest : rest.Substring(0, dot);
        string frac = dot < 0 ? "" : rest.Substring(dot + 1);
        if (!int.TryParse(secStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out int sec)) return false;
        double ms = 0;
        if (frac.Length > 0 && double.TryParse("0." + frac, NumberStyles.Float, CultureInfo.InvariantCulture, out double f)) ms = f * 1000;
        ts = TimeSpan.FromMinutes(min) + TimeSpan.FromSeconds(sec) + TimeSpan.FromMilliseconds(ms);
        return true;
    }
}
