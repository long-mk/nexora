using System.Windows;
using System.Windows.Media;

namespace Nexora.App;

/// Applies the persisted theme (dark/light) and accent colour by overriding the
/// application-level brush resources that every style/window references via DynamicResource.
public static class Theme
{
    public static void Apply()
    {
        bool light = Settings.Str("theme", "dark") == "light";
        string accent = Settings.Str("accent", "#FF6A00");
        var R = Application.Current.Resources;

        if (light)
        {
            Set(R, "BgBrush", "#FFF3F4F6");
            Set(R, "PanelBrush", "#FFFFFFFF");
            Set(R, "CardBrush", "#FFEAECEF");
            Set(R, "FgBrush", "#FF15171A");
            Set(R, "MutedBrush", "#FF5B6168");
            Set(R, "BorderBrush", "#22000000");
            Set(R, "PillBrush", "#F2FFFFFF");
        }
        else
        {
            Set(R, "BgBrush", "#FF101114");
            Set(R, "PanelBrush", "#FF17181C");
            Set(R, "CardBrush", "#FF191B20");
            Set(R, "FgBrush", "#FFF2F3F5");
            Set(R, "MutedBrush", "#FF9AA0A6");
            Set(R, "BorderBrush", "#33FFFFFF");
            Set(R, "PillBrush", "#F20C0D10");
        }
        Set(R, "AccentBrush", accent);
        // Nav-selected = accent at ~20% alpha.
        try
        {
            var a = (Color)ColorConverter.ConvertFromString(accent);
            R["NavSelBrush"] = new SolidColorBrush(Color.FromArgb(0x33, a.R, a.G, a.B));
        }
        catch { }
    }

    private static void Set(ResourceDictionary R, string key, string hex)
    {
        try { R[key] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)); }
        catch { /* ignore malformed colour, keep default */ }
    }
}
