using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace Nexora.App;

/// A signed-in YouTube Music web session: the browser cookies plus the account index, used to
/// build the SAPISIDHASH Authorization header the web clients send. Persisted DPAPI-encrypted
/// (per Windows user) so the token never sits in plaintext on disk.
public sealed class YtmSession
{
    public string Cookie { get; set; } = "";
    public int AuthUser { get; set; }
    public string? PageId { get; set; }
    public string Avatar { get; set; } = "";
    public string Name { get; set; } = "";
    /// The browser's InnerTube visitorData captured at login — reusing it makes the app's personalized
    /// home/mixes match the web far closer than the app's own (guest-bucket) visitorData.
    public string VisitorData { get; set; } = "";

    private const string Origin = "https://music.youtube.com";

    public bool HasAuth =>
        Val("SAPISID").Length > 0 || Val("__Secure-1PAPISID").Length > 0;

    private string Val(string name)
    {
        foreach (var part in Cookie.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var kv = part.Trim();
            int eq = kv.IndexOf('=');
            if (eq <= 0) continue;
            if (string.Equals(kv[..eq], name, StringComparison.Ordinal)) return kv[(eq + 1)..];
        }
        return "";
    }

    /// The Authorization header value, exactly as web clients build it.
    public string Authorization() => Authorization(Origin);

    /// Same, but for a request sent to a different origin (e.g. www.youtube.com account_menu needs the www origin).
    public string Authorization(string origin)
    {
        long ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var parts = new List<string>();
        foreach (var (scheme, cookie) in new[] { ("SAPISIDHASH", "SAPISID"), ("SAPISID1PHASH", "__Secure-1PAPISID"), ("SAPISID3PHASH", "__Secure-3PAPISID") })
        {
            var sid = Val(cookie);
            if (sid.Length == 0) continue;
            var hash = SHA1.HashData(Encoding.UTF8.GetBytes($"{ts} {sid} {origin}"));
            var sb = new StringBuilder(hash.Length * 2);
            foreach (var b in hash) sb.Append(b.ToString("x2"));
            parts.Add($"{scheme} {ts}_{sb}");
        }
        return string.Join(" ", parts);
    }

    public void Apply(HttpRequestMessage req)
    {
        // Merge the consent cookie in (Build may already have set it for guest requests); keep the auth cookie authoritative.
        var cookie = Cookie;
        if (!cookie.Contains("SOCS=", System.StringComparison.Ordinal)) cookie = cookie + "; " + YtmClient.ConsentCookie;
        req.Headers.Remove("Cookie");
        req.Headers.TryAddWithoutValidation("Cookie", cookie);
        if (HasAuth)
        {
            req.Headers.TryAddWithoutValidation("Authorization", Authorization());
            req.Headers.TryAddWithoutValidation("X-Goog-AuthUser", AuthUser.ToString());
            if (!string.IsNullOrEmpty(PageId)) req.Headers.TryAddWithoutValidation("X-Goog-PageId", PageId);
        }
    }

    // --- DPAPI persistence (crypt32) ---
    private static string StorePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NexoraWpf", "ytm_session.dat");

    /// The WebView2 user-data folder used only by the Google sign-in window. Centralized so logout can purge it.
    public static string WebviewProfileDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NexoraWpf", "wv2");

    public void Save()
    {
        try
        {
            var json = System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, object>
            {
                ["cookie"] = Cookie, ["authUser"] = AuthUser, ["pageId"] = PageId ?? "", ["avatar"] = Avatar, ["name"] = Name, ["visitorData"] = VisitorData,
            });
            var enc = Protect(Encoding.UTF8.GetBytes(json));
            Directory.CreateDirectory(Path.GetDirectoryName(StorePath)!);
            File.WriteAllBytes(StorePath, enc);
        }
        catch { }
    }

    public static YtmSession? Load()
    {
        try
        {
            if (!File.Exists(StorePath)) return null;
            var json = Encoding.UTF8.GetString(Unprotect(File.ReadAllBytes(StorePath)));
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            var r = doc.RootElement;
            return new YtmSession
            {
                Cookie = r.TryGetProperty("cookie", out var ck) ? (ck.GetString() ?? "") : "",
                AuthUser = r.TryGetProperty("authUser", out var au) && au.TryGetInt32(out var auv) ? auv : 0,
                PageId = r.TryGetProperty("pageId", out var pid) && pid.ValueKind == System.Text.Json.JsonValueKind.String ? pid.GetString() : null,
                Avatar = r.TryGetProperty("avatar", out var av) ? (av.GetString() ?? "") : "",
                Name = r.TryGetProperty("name", out var nm) ? (nm.GetString() ?? "") : "",
                VisitorData = r.TryGetProperty("visitorData", out var vd) ? (vd.GetString() ?? "") : "",
            };
        }
        catch { return null; }
    }

    public void Clear()
    {
        try { if (File.Exists(StorePath)) File.Delete(StorePath); } catch { }
        // Aeri: delete the sign-in webview profile so the next login starts fresh (no stale Google state).
        try { if (Directory.Exists(WebviewProfileDir)) Directory.Delete(WebviewProfileDir, true); } catch { }
        Cookie = "";
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DATA_BLOB { public int cbData; public IntPtr pbData; }

    [DllImport("crypt32.dll", SetLastError = true)]
    private static extern bool CryptProtectData(ref DATA_BLOB pIn, string d, IntPtr e, IntPtr r, IntPtr p, int f, out DATA_BLOB pOut);
    [DllImport("crypt32.dll", SetLastError = true)]
    private static extern bool CryptUnprotectData(ref DATA_BLOB pIn, out string? d, IntPtr e, IntPtr r, IntPtr p, int f, out DATA_BLOB pOut);
    [DllImport("kernel32.dll")] private static extern void LocalFree(IntPtr h);

    private static byte[] Protect(byte[] data)
    {
        var inBlob = new DATA_BLOB { cbData = data.Length, pbData = Marshal.AllocHGlobal(data.Length) };
        Marshal.Copy(data, 0, inBlob.pbData, data.Length);
        try
        {
            if (!CryptProtectData(ref inBlob, "NEXORA", IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 0, out var outBlob))
                throw new InvalidOperationException("CryptProtectData failed");
            var res = new byte[outBlob.cbData];
            Marshal.Copy(outBlob.pbData, res, 0, outBlob.cbData);
            LocalFree(outBlob.pbData);
            return res;
        }
        finally { Marshal.FreeHGlobal(inBlob.pbData); }
    }

    private static byte[] Unprotect(byte[] data)
    {
        var inBlob = new DATA_BLOB { cbData = data.Length, pbData = Marshal.AllocHGlobal(data.Length) };
        Marshal.Copy(data, 0, inBlob.pbData, data.Length);
        try
        {
            if (!CryptUnprotectData(ref inBlob, out _, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 0, out var outBlob))
                throw new InvalidOperationException("CryptUnprotectData failed");
            var res = new byte[outBlob.cbData];
            Marshal.Copy(outBlob.pbData, res, 0, outBlob.cbData);
            LocalFree(outBlob.pbData);
            return res;
        }
        finally { Marshal.FreeHGlobal(inBlob.pbData); }
    }
}
