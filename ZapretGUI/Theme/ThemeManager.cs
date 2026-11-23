using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using WpfApp = System.Windows.Application;
using Color = System.Windows.Media.Color;
using ColorConverter = System.Windows.Media.ColorConverter;
using Point = System.Windows.Point;

namespace ZapretGUI.Theme;

/// <summary>Цвета фоновой сцены (световые полосы, кубы, свет).</summary>
public sealed record ScenePalette(
    Color Top, Color Bottom, Color Haze, Color Rib, Color RibError,
    Color CubeOn, Color CubeOff, Color Emissive, Color KeyLight, Color RimLight, Color Ambient,
    double FlutedOpacity, double GrainOpacity);

/// <summary>
/// Единственный источник цветовых токенов приложения.
/// Тема (светлая/тёмная) × акцент (Аметист / Сталь / Графит).
/// Поверхности — «стекло»: полупрозрачные, поверх фоновой сцены.
/// XAML ссылается на кисти только через DynamicResource.
/// </summary>
public static class ThemeManager
{
    public static bool IsDark { get; private set; } = true;
    public static string Accent { get; private set; } = "Amethyst";
    public static ScenePalette Scene { get; private set; } = null!;

    /// <summary>Срабатывает после применения палитры (сцена перечитывает цвета).</summary>
    public static event Action? Changed;

    // Цвета статусов (строки — для привязок ViewModel).
    public static string StatusOnHex { get; private set; } = "#A897FF";
    public static string StatusBusyHex { get; private set; } = "#C9BFFF";
    public static string StatusPausedHex { get; private set; } = "#E2B56E";
    public static string StatusErrorHex { get; private set; } = "#EE8B86";
    public static string StatusOffHex { get; private set; } = "#6F6C80";

    // ---------------- нейтральные токены ----------------
    private static readonly Dictionary<string, string> DarkBase = new()
    {
        ["TextPrimary"] = "#EEEDF4",
        ["TextSecondary"] = "#A6A3B5",
        ["TextMuted"] = "#858297",
        ["Sidebar"] = "#07FFFFFF",
        ["SurfaceCard"] = "#0FFFFFFF",
        ["SurfaceHover"] = "#17FFFFFF",
        ["SurfacePressed"] = "#22FFFFFF",
        ["SubCard"] = "#0AFFFFFF",
        ["Border"] = "#17FFFFFF",
        ["BorderHover"] = "#26FFFFFF",
        ["BorderStrong"] = "#3AFFFFFF",
        ["NavActiveBg"] = "#12FFFFFF",
        ["NavHoverBg"] = "#0AFFFFFF",
        ["ToggleTrackOff"] = "#858297",
        ["Success"] = "#8CCBA8",
        ["Warning"] = "#E2B56E",
        ["Danger"] = "#EE8B86",
        ["DangerHover"] = "#C94A40",
    };

    private static readonly Dictionary<string, string> LightBase = new()
    {
        ["TextPrimary"] = "#17151F",
        ["TextSecondary"] = "#5F5C6E",
        ["TextMuted"] = "#77748A",
        ["Sidebar"] = "#4DFFFFFF",
        ["SurfaceCard"] = "#B3FFFFFF",
        ["SurfaceHover"] = "#DDFFFFFF",
        ["SurfacePressed"] = "#F5FFFFFF",
        ["SubCard"] = "#80FFFFFF",
        ["Border"] = "#1717151F",
        ["BorderHover"] = "#2617151F",
        ["BorderStrong"] = "#3D17151F",
        ["NavActiveBg"] = "#B3FFFFFF",
        ["NavHoverBg"] = "#66FFFFFF",
        ["ToggleTrackOff"] = "#8C899A",
        ["Success"] = "#2F8A5E",
        ["Warning"] = "#A8661E",
        ["Danger"] = "#C8463D",
        ["DangerHover"] = "#C42B1C",
    };

    // ---------------- акценты ----------------
    private sealed record AccentSet(
        string Background, string Elevated, string Accent, string Hover, string Pressed, string SoftText, string OnAccent,
        string Top, string Bottom, string Haze, string Rib, string CubeOn, string CubeOff, string Emissive, string Rim, string Ambient);

    private static readonly Dictionary<string, AccentSet> DarkAccents = new()
    {
        ["Amethyst"] = new("#0B0A12", "#1B1926", "#A897FF", "#B8AAFF", "#9785F2", "#C9BFFF", "#14102A",
                           "#100C20", "#07060C", "#3B1E8C", "#8A5CFF", "#8F72FF", "#3A3550", "#2B1670", "#7F5CFF", "#2A2540"),
        ["Steel"]    = new("#0A0D13", "#181D27", "#9DB8E6", "#AFC6EE", "#8DA9DA", "#C3D5F2", "#0D1420",
                           "#0D1422", "#06080D", "#1F3A66", "#5F8FD6", "#6D8FC4", "#323A4A", "#142A4D", "#6A9BE0", "#232A36"),
        ["Graphite"] = new("#0C0C0E", "#1C1C21", "#E4E4EA", "#F0F0F4", "#D2D2DA", "#EDEDF2", "#121214",
                           "#141417", "#08080A", "#2E2E38", "#B4B4C6", "#9A9AA8", "#3A3A42", "#1E1E26", "#A8A8BC", "#2A2A30"),
    };

    private static readonly Dictionary<string, AccentSet> LightAccents = new()
    {
        ["Amethyst"] = new("#F4F3F8", "#FFFFFF", "#6E5BE0", "#604DD6", "#5543C4", "#5241C2", "#FFFFFF",
                           "#E9E4FA", "#F8F7FC", "#C9BCFF", "#8C73FF", "#B7A6FF", "#DAD6E7", "#3B2A8A", "#9C86FF", "#9C93B8"),
        ["Steel"]    = new("#F3F5F9", "#FFFFFF", "#3F6AA8", "#375E96", "#2F5284", "#345C94", "#FFFFFF",
                           "#E4EBF5", "#F7F9FC", "#B9CDEA", "#6E95CC", "#A9BFE0", "#D6DCE6", "#1E3A66", "#7EA3D6", "#93A0B5"),
        ["Graphite"] = new("#F4F4F6", "#FFFFFF", "#2A2A33", "#1F1F27", "#16161C", "#2A2A33", "#FFFFFF",
                           "#EAEAEE", "#F9F9FA", "#D2D2DA", "#8E8E9E", "#C4C4CE", "#DDDDE3", "#202028", "#9A9AAA", "#9A9AA4"),
    };

    public static void Apply(bool dark, string? accent = null)
    {
        IsDark = dark;
        if (accent != null && DarkAccents.ContainsKey(accent)) Accent = accent;
        var r = WpfApp.Current?.Resources;

        var n = dark ? DarkBase : LightBase;
        var a = (dark ? DarkAccents : LightAccents)[Accent];

        var tokens = new Dictionary<string, Color>();
        foreach (var (k, hex) in n) tokens[k] = Parse(hex);
        tokens["Background"] = Parse(a.Background);
        tokens["Elevated"] = Parse(a.Elevated);
        // Боковая панель — плотная (почти непрозрачная), чтобы сцена не шумела под навигацией.
        tokens["Sidebar"] = dark ? WithAlpha(Mix(Parse(a.Background), Colors.White, 0.025), 0xF2) : WithAlpha(Parse("#FFFFFF"), 0xD9);
        tokens["Accent"] = Parse(a.Accent);
        tokens["AccentHover"] = Parse(a.Hover);
        tokens["AccentPressed"] = Parse(a.Pressed);
        tokens["AccentSoftText"] = Parse(a.SoftText);
        tokens["OnAccent"] = Parse(a.OnAccent);
        tokens["AccentSoft"] = WithAlpha(Parse(a.Accent), dark ? (byte)0x26 : (byte)0x1F);
        tokens["Selection"] = WithAlpha(Parse(a.Accent), dark ? (byte)0x55 : (byte)0x40);
        tokens["SuccessSoft"] = WithAlpha(tokens["Success"], 0x1F);
        tokens["WarningSoft"] = WithAlpha(tokens["Warning"], 0x1F);
        tokens["DangerSoft"] = WithAlpha(tokens["Danger"], 0x1F);
        // Основная кнопка — светлая «пилюля» на тёмном и тёмная на светлом.
        tokens["Primary"] = dark ? Parse("#F1EFF8") : Parse("#17151F");
        tokens["PrimaryHover"] = dark ? Parse("#FFFFFF") : Parse("#2A2733");
        tokens["OnPrimary"] = dark ? Parse("#121019") : Parse("#FFFFFF");

        StatusOnHex = a.Accent;
        StatusBusyHex = a.SoftText;
        StatusPausedHex = n["Warning"];
        StatusErrorHex = n["Danger"];
        StatusOffHex = n["TextMuted"];

        Scene = MakeScene(dark, a, tokens["Danger"]);

        if (r != null)
        {
            foreach (var (key, color) in tokens)
            {
                r["Color." + key] = color;
                r["Brush." + key] = Frozen(color);
            }

            // Стекло: заливка с бликом сверху-слева и светлая грань.
            var bgc = Parse(a.Background);
            r["Brush.Glass"] = dark
                ? Gradient(new Point(0, 0), new Point(1, 1), new[]
                  {
                      (WithAlpha(Mix(bgc, Colors.White, 0.075), 0xC4), 0.0),
                      (WithAlpha(Mix(bgc, Colors.White, 0.04), 0xB8), 0.5),
                      (WithAlpha(Mix(bgc, Colors.White, 0.02), 0xB0), 1.0)
                  })
                : Gradient(new Point(0, 0), new Point(1, 1), new[]
                  {
                      (Parse("#E6FFFFFF"), 0.0), (Parse("#C7FFFFFF"), 0.5), (Parse("#B8FFFFFF"), 1.0)
                  });
            r["Brush.GlassEdge"] = Gradient(new Point(0, 0), new Point(1, 1), (dark
                ? new[] { ("#38FFFFFF", 0.0), ("#14FFFFFF", 0.4), ("#0CFFFFFF", 0.7), ("#1CFFFFFF", 1.0) }
                : new[] { ("#FFFFFFFF", 0.0), ("#80FFFFFF", 0.4), ("#1417151F", 0.7), ("#2217151F", 1.0) })
                .Select(x => (Parse(x.Item1), x.Item2)).ToArray());
            r["Color.Spotlight"] = dark ? Mix(Parse(a.Accent), Colors.White, 0.55) : Parse(a.Accent);

            Alias(r, "Brush.Surface", "Brush.SurfaceCard");
            Alias(r, "Brush.GlassSurface", "Brush.SurfaceCard");
            Alias(r, "Brush.GlassSurfaceHover", "Brush.SurfaceHover");
            Alias(r, "Brush.GlassSubCard", "Brush.SubCard");
            Alias(r, "Brush.GlassBorder", "Brush.Border");
            Alias(r, "Brush.GlassBorderHover", "Brush.BorderHover");
            Alias(r, "Brush.GlassBorderAccent", "Brush.Accent");
            Alias(r, "Brush.AccentGradient", "Brush.Accent");
            Alias(r, "Brush.AccentCyan", "Brush.AccentSoftText");
            Alias(r, "Brush.Muted", "Brush.TextMuted");
            Alias(r, "Brush.MainBackground", "Brush.Background");
            Alias(r, "Brush.TitleBarBackground", "Brush.Background");
            r["Brush.NavActiveFg"] = r["Brush.TextPrimary"];
            r["Color.MainBackground"] = r["Color.Background"];
            r["Color.TitleBarBackground"] = r["Color.Background"];
        }

        Changed?.Invoke();
    }

    static ThemeManager()
    {
        Scene = MakeScene(true, DarkAccents[Accent], Parse(DarkBase["Danger"]));
    }

    private static ScenePalette MakeScene(bool dark, AccentSet a, Color danger) => new(
        Parse(a.Top), Parse(a.Bottom), Parse(a.Haze), Parse(a.Rib), danger,
        Parse(a.CubeOn), Parse(a.CubeOff), Parse(a.Emissive),
        dark ? Parse("#EDE9FF") : Parse("#FFFFFF"), Parse(a.Rim), Parse(a.Ambient),
        0, dark ? 0.03 : 0.02);

    /// <summary>Совместимость со старым вызовом.</summary>
    public static void Apply(bool dark, bool translucent) => Apply(dark, (string?)null);

    public static Color WindowColor => Parse((IsDark ? DarkAccents : LightAccents)[Accent].Background);
    public static Color BorderColor => IsDark ? Parse("#2A2836") : Parse("#D6D4DE");

    private static void Alias(ResourceDictionary r, string alias, string source) => r[alias] = r[source];

    public static Color Parse(string hex) => (Color)ColorConverter.ConvertFromString(hex);

    public static Color WithAlpha(Color c, byte a) => Color.FromArgb(a, c.R, c.G, c.B);

    public static Color Mix(Color a, Color b, double t) => Color.FromArgb(
        (byte)(a.A + (b.A - a.A) * t), (byte)(a.R + (b.R - a.R) * t),
        (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));

    private static SolidColorBrush Frozen(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    private static LinearGradientBrush Gradient(Point start, Point end, (Color color, double offset)[] stops)
    {
        var g = new LinearGradientBrush { StartPoint = start, EndPoint = end };
        foreach (var (color, offset) in stops) g.GradientStops.Add(new GradientStop(color, offset));
        g.Freeze();
        return g;
    }
}
