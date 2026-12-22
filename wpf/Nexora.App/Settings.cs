using System.Text.Json;

namespace Nexora.App;

/// Thin typed wrapper over the core's settings.get / settings.set JSON RPC.
public static class Settings
{
    private static JsonElement All()
    {
        using var doc = JsonDocument.Parse(CoreNative.Call("settings.get"));
        return doc.RootElement.Clone();
    }

    public static string Str(string key, string def = "")
    {
        var e = All();
        return e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : def;
    }

    public static bool Bool(string key, bool def = false)
    {
        var e = All();
        if (e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String)
        {
            var s = v.GetString();
            return s == "1" || s == "true";
        }
        return def;
    }

    public static void Set(string key, string value) =>
        CoreNative.Call("settings.set", JsonSerializer.Serialize(new { key, value }));

    public static void Set(string key, bool value) => Set(key, value ? "1" : "0");
}
