using System.Windows;
using System.Windows.Media;

namespace VaultClip.Themes;

public static class ThemeManager
{
    public const string QuietGraphite = "QuietGraphite";
    public const string PaperIndex = "PaperIndex";
    public const string FieldUnit = "FieldUnit";
    public const string NocturneAmber = "NocturneAmber";

    public static string CurrentTheme { get; private set; } = QuietGraphite;
    public static bool IsDark { get; private set; } = true;

    public static event Action<string>? ThemeChanged;

    public static string NormalizeThemeName(string? name) => name?.Trim() switch
    {
        PaperIndex or "Paper Index" or "01 · Paper Index" => PaperIndex,
        FieldUnit or "Field Unit" or "02 · Field Unit" => FieldUnit,
        NocturneAmber or "Nocturne Amber" or "04 · Nocturne Amber" => NocturneAmber,
        _ => QuietGraphite
    };

    public static void Apply(string? themeName)
    {
        var theme = NormalizeThemeName(themeName);
        CurrentTheme = theme;
        IsDark = theme is QuietGraphite or NocturneAmber;

        var res = Application.Current.Resources;

        // Shared base font stacks with OS fallbacks
        var interFont = new FontFamily("Inter, Segoe UI Variable Text, Segoe UI");
        var monoFont = new FontFamily("JetBrains Mono, Cascadia Mono, Consolas, Courier New");
        res["UiFont"] = interFont;
        res["MonoFont"] = monoFont;

        if (theme == PaperIndex)
        {
            // 01 · Paper Index — Warm Architectural Editorial (zero floating card boxes)
            SetBrush(res, "BgBase", "#F4F1EA");
            SetBrush(res, "BgSidebar", "#F4F1EA");
            SetBrush(res, "BgHeader", "#F4F1EA");
            SetBrush(res, "BgElevated", "#FBFAF7");
            SetBrush(res, "BgWell", "#FBFAF7");
            SetBrush(res, "BgCard", "#FBFAF7");
            SetBrush(res, "BgCardHover", "#ECE8DE");
            SetBrush(res, "BgCardSelected", "#E6EAF8");
            SetBrush(res, "BgInput", "#FBFAF7");
            SetBrush(res, "BorderHairline", "#1C141413");
            SetBrush(res, "BorderStrong", "#38141413");
            SetBrush(res, "TextPrimary", "#141413");
            SetBrush(res, "TextSecondary", "#383734");
            SetBrush(res, "TextMuted", "#686660");
            SetBrush(res, "TextFaint", "#918E86");
            SetBrush(res, "Accent", "#1F44D8");
            SetBrush(res, "AccentHover", "#1736B5");
            SetBrush(res, "AccentSoft", "#161F44D8");
            SetBrush(res, "AccentInk", "#FFFFFF");
            SetBrush(res, "StatusDot", "#1E7A50");
            SetBrush(res, "Danger", "#B83A28");
            SetBrush(res, "DangerSoft", "#18B83A28");
            SetBrush(res, "PinInk", "#1F44D8");
            SetBrush(res, "ScrollThumb", "#28141413");
            SetBrush(res, "ScrollThumbHover", "#48141413");
            SetBrush(res, "NavActiveBg", "#141413");
            SetBrush(res, "NavActiveFg", "#FBFAF7");
            SetBrush(res, "ActiveBarBrush", "#1F44D8");
            SetBrush(res, "WellBorderBrush", "#28141413");
            SetBrush(res, "ButtonBevel", "#00000000");

            res["DisplayFont"] = new FontFamily("Instrument Serif, Georgia, Segoe UI");
            res["RadiusButton"] = new CornerRadius(4);
            res["RadiusSearch"] = new CornerRadius(0);
            res["RadiusCard"] = new CornerRadius(4);
            res["RadiusRow"] = new CornerRadius(0);
            res["RadiusNav"] = new CornerRadius(3);
            res["RadiusPill"] = new CornerRadius(0);
            res["RowBorderThickness"] = new Thickness(0, 0, 0, 1);
            res["RowMargin"] = new Thickness(0);
            res["WellMargin"] = new Thickness(0);
            res["WellBorderThickness"] = new Thickness(0);
            res["SearchBorderThickness"] = new Thickness(0, 0, 0, 1);
            res["ActiveBarWidth"] = 2.0;
            res["HasBevel"] = false;
        }
        else if (theme == FieldUnit)
        {
            // 02 · Field Unit — Braun Tactile Hardware (matte ABS bone + recessed well + signal orange)
            SetBrush(res, "BgBase", "#EFEDE8");
            SetBrush(res, "BgSidebar", "#EFEDE8");
            SetBrush(res, "BgHeader", "#EFEDE8");
            SetBrush(res, "BgElevated", "#EFEDE8");
            SetBrush(res, "BgWell", "#E3DFD7");
            SetBrush(res, "BgCard", "#E3DFD7");
            SetBrush(res, "BgCardHover", "#DBD6CD");
            SetBrush(res, "BgCardSelected", "#FAF9F6");
            SetBrush(res, "BgInput", "#E3DFD7");
            SetBrush(res, "BorderHairline", "#D5D0C6");
            SetBrush(res, "BorderStrong", "#B5AFA4");
            SetBrush(res, "TextPrimary", "#1A1B1E");
            SetBrush(res, "TextSecondary", "#3E3D38");
            SetBrush(res, "TextMuted", "#696760");
            SetBrush(res, "TextFaint", "#8B877E");
            SetBrush(res, "Accent", "#E84A1C");
            SetBrush(res, "AccentHover", "#CF3E14");
            SetBrush(res, "AccentSoft", "#1FE84A1C");
            SetBrush(res, "AccentInk", "#FFFFFF");
            SetBrush(res, "StatusDot", "#E84A1C");
            SetBrush(res, "Danger", "#C23810");
            SetBrush(res, "DangerSoft", "#1AE84A1C");
            SetBrush(res, "PinInk", "#E84A1C");
            SetBrush(res, "ScrollThumb", "#B5AFA4");
            SetBrush(res, "ScrollThumbHover", "#8B877E");
            SetBrush(res, "NavActiveBg", "#1A1B1E");
            SetBrush(res, "NavActiveFg", "#EFEDE8");
            SetBrush(res, "ActiveBarBrush", "#E84A1C");
            SetBrush(res, "WellBorderBrush", "#C7C2B8");
            SetBrush(res, "ButtonBevel", "#1A1B1E");

            res["DisplayFont"] = new FontFamily("Space Grotesk, Inter, Segoe UI");
            res["RadiusButton"] = new CornerRadius(5);
            res["RadiusSearch"] = new CornerRadius(5);
            res["RadiusCard"] = new CornerRadius(6);
            res["RadiusRow"] = new CornerRadius(0);
            res["RadiusNav"] = new CornerRadius(5);
            res["RadiusPill"] = new CornerRadius(4);
            res["RowBorderThickness"] = new Thickness(0, 0, 0, 1);
            res["RowMargin"] = new Thickness(0);
            res["WellMargin"] = new Thickness(10, 0, 10, 10);
            res["WellBorderThickness"] = new Thickness(1);
            res["SearchBorderThickness"] = new Thickness(1);
            res["ActiveBarWidth"] = 3.0;
            res["HasBevel"] = true;
        }
        else if (theme == NocturneAmber)
        {
            // 04 · Nocturne Amber — Precision Dark Instrument (etched hairlines + phosphor amber lock bar)
            SetBrush(res, "BgBase", "#0B0D10");
            SetBrush(res, "BgSidebar", "#111419");
            SetBrush(res, "BgHeader", "#111419");
            SetBrush(res, "BgElevated", "#0B0D10");
            SetBrush(res, "BgWell", "#0B0D10");
            SetBrush(res, "BgCard", "#0B0D10");
            SetBrush(res, "BgCardHover", "#111419");
            SetBrush(res, "BgCardSelected", "#161B22");
            SetBrush(res, "BgInput", "#0B0D10");
            SetBrush(res, "BorderHairline", "#21262F");
            SetBrush(res, "BorderStrong", "#2B323D");
            SetBrush(res, "TextPrimary", "#E8ECF2");
            SetBrush(res, "TextSecondary", "#A8B2C1");
            SetBrush(res, "TextMuted", "#76808E");
            SetBrush(res, "TextFaint", "#4F5764");
            SetBrush(res, "Accent", "#E5A024");
            SetBrush(res, "AccentHover", "#F2B13B");
            SetBrush(res, "AccentSoft", "#1FE5A024");
            SetBrush(res, "AccentInk", "#0B0D10");
            SetBrush(res, "StatusDot", "#E5A024");
            SetBrush(res, "Danger", "#E06C65");
            SetBrush(res, "DangerSoft", "#1FE06C65");
            SetBrush(res, "PinInk", "#E5A024");
            SetBrush(res, "ScrollThumb", "#262D38");
            SetBrush(res, "ScrollThumbHover", "#3A4454");
            SetBrush(res, "NavActiveBg", "#161B22");
            SetBrush(res, "NavActiveFg", "#E5A024");
            SetBrush(res, "ActiveBarBrush", "#E5A024");
            SetBrush(res, "WellBorderBrush", "#21262F");
            SetBrush(res, "ButtonBevel", "#00000000");

            res["DisplayFont"] = new FontFamily("Space Grotesk, Inter, Segoe UI");
            res["RadiusButton"] = new CornerRadius(3);
            res["RadiusSearch"] = new CornerRadius(0);
            res["RadiusCard"] = new CornerRadius(4);
            res["RadiusRow"] = new CornerRadius(0);
            res["RadiusNav"] = new CornerRadius(0);
            res["RadiusPill"] = new CornerRadius(0);
            res["RowBorderThickness"] = new Thickness(0, 0, 0, 1);
            res["RowMargin"] = new Thickness(0);
            res["WellMargin"] = new Thickness(0);
            res["WellBorderThickness"] = new Thickness(0);
            res["SearchBorderThickness"] = new Thickness(0, 0, 0, 1);
            res["ActiveBarWidth"] = 2.0;
            res["HasBevel"] = false;
        }
        else
        {
            // 03 · Quiet Graphite (DEFAULT) — Serene Tonal Depth (almost zero borders!)
            SetBrush(res, "BgBase", "#131314");
            SetBrush(res, "BgSidebar", "#1A1B1D");
            SetBrush(res, "BgHeader", "#131314");
            SetBrush(res, "BgElevated", "#1A1B1D");
            SetBrush(res, "BgWell", "#131314");
            SetBrush(res, "BgCard", "#131314");
            SetBrush(res, "BgCardHover", "#1E1F21");
            SetBrush(res, "BgCardSelected", "#2A2C2F");
            SetBrush(res, "BgInput", "#1E1F21");
            SetBrush(res, "BorderHairline", "#14FFFFFF");
            SetBrush(res, "BorderStrong", "#24FFFFFF");
            SetBrush(res, "TextPrimary", "#E8E9EB");
            SetBrush(res, "TextSecondary", "#B8BCC0");
            SetBrush(res, "TextMuted", "#7F8489");
            SetBrush(res, "TextFaint", "#595E63");
            SetBrush(res, "Accent", "#A8C7FA");
            SetBrush(res, "AccentHover", "#BFD7FC");
            SetBrush(res, "AccentSoft", "#1FA8C7FA");
            SetBrush(res, "AccentInk", "#0B192C");
            SetBrush(res, "StatusDot", "#81C995");
            SetBrush(res, "Danger", "#F28B82");
            SetBrush(res, "DangerSoft", "#1FF28B82");
            SetBrush(res, "PinInk", "#A8C7FA");
            SetBrush(res, "ScrollThumb", "#2E3034");
            SetBrush(res, "ScrollThumbHover", "#45484E");
            SetBrush(res, "NavActiveBg", "#1FA8C7FA");
            SetBrush(res, "NavActiveFg", "#A8C7FA");
            SetBrush(res, "ActiveBarBrush", "#00000000");
            SetBrush(res, "WellBorderBrush", "#00000000");
            SetBrush(res, "ButtonBevel", "#00000000");

            res["DisplayFont"] = interFont;
            res["RadiusButton"] = new CornerRadius(99);
            res["RadiusSearch"] = new CornerRadius(18);
            res["RadiusCard"] = new CornerRadius(14);
            res["RadiusRow"] = new CornerRadius(11);
            res["RadiusNav"] = new CornerRadius(99);
            res["RadiusPill"] = new CornerRadius(99);
            res["RowBorderThickness"] = new Thickness(0);
            res["RowMargin"] = new Thickness(6, 1, 6, 1);
            res["WellMargin"] = new Thickness(0);
            res["WellBorderThickness"] = new Thickness(0);
            res["SearchBorderThickness"] = new Thickness(0);
            res["ActiveBarWidth"] = 0.0;
            res["HasBevel"] = false;
        }

        // Compatibility aliases for InputDialog & shared templates
        res["Emerald"] = res["StatusDot"];
        res["EmeraldSoft"] = res["AccentSoft"];
        res["Amber"] = res["PinInk"];
        res["AmberSoft"] = res["AccentSoft"];
        res["Rose"] = res["Danger"];
        res["RoseSoft"] = res["DangerSoft"];
        res["Violet"] = res["TextSecondary"];
        res["VioletSoft"] = res["BgCardHover"];

        ThemeChanged?.Invoke(theme);
    }

    private static void SetBrush(ResourceDictionary res, string key, string hex)
    {
        var color = (Color)ColorConverter.ConvertFromString(hex);
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        res[key + "Color"] = color;
        res[key] = brush;
    }
}
