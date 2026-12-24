using System.Windows;
using System.Windows.Media;

namespace Nexora.App;

/// Applies the persisted theme (dark/light) and accent colour by overriding the
/// application-level brush resources that every style/window references via DynamicResource.
public static class Theme
{
    /// Fired after brushes are re-coloured, so windows that build UI in code can refresh.
    public static event Action? Changed;

    public static void Apply()
    {
        bool light = Settings.Str("theme", "dark") == "light";
        string accent = Settings.Str("accent", "#FF6A00");
        var R = Application.Current.Resources;

        if (light)
        {
            Set(R, "BgBrush", "#FFF3F4F6");
            Set(R, "PanelBrush", "#FFFFFFFF");
            Set(R, "CardBrush", "#FFFFFFFF");
            Set(R, "FgBrush", "#FF15171A");
            Set(R, "MutedBrush", "#FF5B6168");
            Set(R, "BorderBrush", "#22000000");
            Set(R, "PillBrush", "#F2FFFFFF");
            Set(R, "HoverBrush", "#14000000");
            Set(R, "TrackBrush", "#1F000000");
            Set(R, "FieldBrush", "#12000000");
            R["WindowBgBrush"] = Gradient("#FFF7F8FA", "#FFE9ECF1");
            R["Glow1Color"] = Tint(accent, 0x3C);  // light: stronger so it isn't flat
            R["Glow2Color"] = Color.FromArgb(0x2A, 0x4B, 0x7B, 0xC4);
            R["RevealColor"] = Darken(accent, 0.55); // darkened accent → visible on light cards
        }
        else
        {
            Set(R, "BgBrush", "#FF101114");
            Set(R, "PanelBrush", "#FF17181C");
            Set(R, "CardBrush", "#FF1F222A");
            Set(R, "FgBrush", "#FFF2F3F5");
            Set(R, "MutedBrush", "#FF9AA0A6");
            Set(R, "BorderBrush", "#45FFFFFF");
            Set(R, "PillBrush", "#F20C0D10");
            Set(R, "HoverBrush", "#1AFFFFFF");
            Set(R, "TrackBrush", "#22FFFFFF");
            Set(R, "FieldBrush", "#1FFFFFFF");
            R["WindowBgBrush"] = Gradient("#FF15161B", "#FF0C0D10");
            R["Glow1Color"] = Tint(accent, 0x40);  // dark: stronger accent glow
            R["Glow2Color"] = Color.FromArgb(0x33, 0x3B, 0x82, 0xF6); // dark: cool depth
            R["RevealColor"] = Tint(accent, 0xFF); // dark: full accent border on hover
        }
        Set(R, "AccentBrush", accent);
        // Text/icons sitting on the accent fill: pick black or white by accent luminance,
        // so a light accent (e.g. yellow) gets dark glyphs instead of unreadable white.
        try
        {
            var ac = (Color)ColorConverter.ConvertFromString(accent);
            double lum = 0.2126 * ac.R + 0.7152 * ac.G + 0.0722 * ac.B; // 0..255
            var onCol = lum > 150 ? Color.FromRgb(0x14, 0x14, 0x14) : Colors.White;
            if (R["OnAccentBrush"] is SolidColorBrush onsb && !onsb.IsFrozen) onsb.Color = onCol;
            else R["OnAccentBrush"] = new SolidColorBrush(onCol);
        }
        catch { }
        // Nav-selected = accent at ~20% alpha.
        try
        {
            var a = (Color)ColorConverter.ConvertFromString(accent);
            R["NavSelBrush"] = new SolidColorBrush(Color.FromArgb(0x33, a.R, a.G, a.B));
        }
        catch { }
        Changed?.Invoke();
    }

    private static void Set(ResourceDictionary R, string key, string hex)
    {
        try
        {
            var c = (Color)ColorConverter.ConvertFromString(hex);
            // WPF auto-freezes SolidColorBrush resources declared in a ResourceDictionary, so we
            // can't mutate them in place. Swap the frozen brush for a live (non-frozen) instance
            // ONCE; every later switch mutates that same instance, so BOTH DynamicResource and any
            // code-captured snapshot update live on a theme change.
            if (R[key] is SolidColorBrush sb)
            {
                if (!sb.IsFrozen) { sb.Color = c; return; }
                R[key] = new SolidColorBrush(c);
                return;
            }
            R[key] = new SolidColorBrush(c);
        }
        catch { /* ignore malformed colour, keep default */ }
    }

    // Vertical gradient brush from two hex stops (for window backdrops — avoids a flat look).
    private static LinearGradientBrush Gradient(string top, string bottom)
    {
        var b = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0.4, 1) };
        b.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString(top), 0));
        b.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString(bottom), 1));
        b.Freeze();
        return b;
    }

    // Accent hex → a translucent Color at the given alpha (for ambient glow).
    private static Color Tint(string hex, byte alpha)
    {
        try { var c = (Color)ColorConverter.ConvertFromString(hex); return Color.FromArgb(alpha, c.R, c.G, c.B); }
        catch { return Color.FromArgb(alpha, 0xEA, 0xB3, 0x08); }
    }

    // Darken an accent hex toward black by a factor (0-1) so it stays legible on light surfaces.
    private static Color Darken(string hex, double factor)
    {
        try
        {
            var c = (Color)ColorConverter.ConvertFromString(hex);
            return Color.FromArgb(255, (byte)(c.R * factor), (byte)(c.G * factor), (byte)(c.B * factor));
        }
        catch { return Color.FromArgb(255, 0x8A, 0x6A, 0x05); }
    }
}
