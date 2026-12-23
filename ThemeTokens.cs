using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace LeiWang;

/// <summary>解析后的实际外观（主题 + 配色 + 动效参数），供背景、玻璃高光与网页目录页共用。</summary>
public sealed class ResolvedAppearance
{
    public AppearanceSettings Settings { get; init; } = new();
    public PaletteDefinition Palette { get; init; } = PaletteCatalog.All[0];
    public bool IsDark { get; init; } = true;
    public BackdropMode Backdrop { get; init; } = BackdropMode.Aurora;
    public double Speed { get; init; } = 1.0;
    public double Intensity { get; init; } = 0.72;
    public double GlassOpacity { get; init; } = 0.62;
    public bool AnimationsEnabled { get; init; } = true;
    public bool SpecularEnabled { get; init; } = true;

    public Color Accent { get; init; }
    public Color Accent2 { get; init; }
    public Color Accent3 { get; init; }
    public Color OnAccent { get; init; }
    public Color[] Blobs { get; init; } = [];
    public Color Bg1 { get; init; }
    public Color Bg2 { get; init; }
    public Color Bg3 { get; init; }

    public string AccentHex { get; init; } = "#3FC8FF";
    public string Accent2Hex { get; init; } = "#3B78FF";
    public string Accent3Hex { get; init; } = "#8B6CFF";
    public string OnAccentHex { get; init; } = "#FFFFFF";
    public string[] BlobHex { get; init; } = [];
    public string[] BackgroundHex { get; init; } = [];

    public double SpecularAlpha { get; init; } = 0.54;
    public Color WindowFallback { get; init; } = Colors.Black;
}

public static class ThemeTokens
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    // ------------------------------------------------------------------
    // 颜色工具
    // ------------------------------------------------------------------
    public static Color Parse(string hex)
    {
        if (string.IsNullOrWhiteSpace(hex))
        {
            return Colors.Transparent;
        }
        string value = hex.Trim();
        if (value.StartsWith('#'))
        {
            value = value[1..];
        }
        if (value.Length == 6)
        {
            return Color.FromRgb(
                byte.Parse(value.AsSpan(0, 2), NumberStyles.HexNumber, Invariant),
                byte.Parse(value.AsSpan(2, 2), NumberStyles.HexNumber, Invariant),
                byte.Parse(value.AsSpan(4, 2), NumberStyles.HexNumber, Invariant));
        }
        if (value.Length == 8)
        {
            return Color.FromArgb(
                byte.Parse(value.AsSpan(0, 2), NumberStyles.HexNumber, Invariant),
                byte.Parse(value.AsSpan(2, 2), NumberStyles.HexNumber, Invariant),
                byte.Parse(value.AsSpan(4, 2), NumberStyles.HexNumber, Invariant),
                byte.Parse(value.AsSpan(6, 2), NumberStyles.HexNumber, Invariant));
        }
        return Colors.Transparent;
    }

    public static string ToHex(Color color)
    {
        return $"#{color.R:X2}{color.G:X2}{color.B:X2}";
    }

    public static string ToRgbTriplet(string hex)
    {
        Color color = Parse(hex);
        return $"{color.R},{color.G},{color.B}";
    }

    public static Color WithAlpha(Color color, double alpha)
    {
        return Color.FromArgb(
            (byte)Math.Round(Math.Clamp(alpha, 0.0, 1.0) * 255.0),
            color.R,
            color.G,
            color.B);
    }

    public static Color Mix(Color from, Color to, double amount)
    {
        double t = Math.Clamp(amount, 0.0, 1.0);
        return Color.FromRgb(
            (byte)Math.Round(from.R + (to.R - from.R) * t),
            (byte)Math.Round(from.G + (to.G - from.G) * t),
            (byte)Math.Round(from.B + (to.B - from.B) * t));
    }

    public static Color Lighten(Color color, double amount)
    {
        return Mix(color, Colors.White, amount);
    }

    public static Color Darken(Color color, double amount)
    {
        return Mix(color, Colors.Black, amount);
    }

    // ------------------------------------------------------------------
    // 主题解析
    // ------------------------------------------------------------------
    public static ResolvedAppearance Resolve(AppearanceSettings settings)
    {
        PaletteDefinition palette = PaletteCatalog.Get(settings.PaletteId);
        bool isDark = settings.Theme switch
        {
            AppearanceTheme.Dark => true,
            AppearanceTheme.Light => false,
            _ => !AppearanceManager.IsSystemLightTheme()
        };

        string[] blobHex = isDark ? palette.Blobs : palette.LightBlobs;
        string[] backgroundHex = isDark ? palette.Background : palette.LightBackground;
        string accentHex = isDark ? palette.Accent : palette.LightAccent;
        string accent2Hex = isDark ? palette.Accent2 : palette.LightAccent2;
        string accent3Hex = isDark ? palette.Accent3 : palette.LightAccent3;
        string onAccentHex = isDark ? palette.OnAccent : palette.LightOnAccent;

        return new ResolvedAppearance
        {
            Settings = settings.Clone(),
            Palette = palette,
            IsDark = isDark,
            Backdrop = settings.Backdrop,
            Speed = Math.Clamp(settings.Speed, 0.2, 2.0),
            Intensity = Math.Clamp(settings.Intensity, 0.0, 1.0),
            GlassOpacity = Math.Clamp(settings.GlassOpacity, 0.30, 1.0),
            AnimationsEnabled = !settings.ReduceMotion,
            SpecularEnabled = settings.Specular,
            Accent = Parse(accentHex),
            Accent2 = Parse(accent2Hex),
            Accent3 = Parse(accent3Hex),
            OnAccent = Parse(onAccentHex),
            Blobs = blobHex.Select(Parse).ToArray(),
            Bg1 = Parse(backgroundHex[0]),
            Bg2 = Parse(backgroundHex[1]),
            Bg3 = Parse(backgroundHex[2]),
            AccentHex = accentHex,
            Accent2Hex = accent2Hex,
            Accent3Hex = accent3Hex,
            OnAccentHex = onAccentHex,
            BlobHex = blobHex,
            BackgroundHex = backgroundHex,
            SpecularAlpha = isDark ? 0.60 : 0.88,
            WindowFallback = Parse(backgroundHex[1])
        };
    }

    // ------------------------------------------------------------------
    // 资源注入：把主题色板写入 Application.Resources，XAML 通过 DynamicResource 引用
    // ------------------------------------------------------------------
    public static void Apply(ResolvedAppearance r)
    {
        ResourceDictionary resources = Application.Current?.Resources
            ?? throw new InvalidOperationException("应用程序资源尚未初始化");

        Color white = Colors.White;
        Color black = Colors.Black;
        double k = Math.Clamp((r.GlassOpacity - 0.30) / 0.70, 0.0, 1.0);

        if (r.IsDark)
        {
            Color text = Parse("#F4F7FF");
            Color secondary = Parse("#C7D2EA");
            Color muted = Parse("#93A1BF");
            Color danger = Parse("#FF7378");
            Color glassTop = Parse("#101A38");
            Color glassBottom = Parse("#070B1C");

            Set(resources, "TextBrush", text);
            Set(resources, "SecondaryTextBrush", secondary);
            Set(resources, "MutedTextBrush", muted);
            Set(resources, "OnAccentBrush", r.OnAccent);
            Set(resources, "DangerBrush", danger);
            Set(resources, "DangerSoftBrush", WithAlpha(danger, 0.16));
            Set(resources, "DangerBorderBrush", WithAlpha(danger, 0.45));
            Set(resources, "AccentBrush", r.Accent);
            Set(resources, "AccentSoftBrush", WithAlpha(r.Accent, 0.18));
            Set(resources, "SurfaceBrush", WithAlpha(white, 0.075));
            Set(resources, "SurfaceAltBrush", WithAlpha(white, 0.045));
            Set(resources, "BorderBrush", WithAlpha(white, 0.16));
            Set(resources, "StrongBorderBrush", WithAlpha(white, 0.28));

            SetBrush(resources, "AccentGradientBrush", Linear(
                new Point(0, 0), new Point(1, 1),
                (0.0, Lighten(r.Accent, 0.18)), (0.52, r.Accent), (1.0, r.Accent2)));
            SetBrush(resources, "PrimaryGradientBrush", Linear(
                new Point(0, 0), new Point(0, 1),
                (0.0, Lighten(r.Accent, 0.16)), (0.48, r.Accent), (1.0, r.Accent2)));
            SetBrush(resources, "DangerBackgroundBrush", Linear(
                new Point(0, 0), new Point(0, 1),
                (0.0, WithAlpha(danger, 0.32)), (1.0, WithAlpha(danger, 0.14))));

            SetBrush(resources, "GlassBaseBrush", Linear(
                new Point(0, 0), new Point(0, 1),
                (0.0, WithAlpha(glassTop, 0.40 + 0.46 * k)),
                (1.0, WithAlpha(glassBottom, 0.28 + 0.46 * k))));
            SetBrush(resources, "GlassGlossBrush", Linear(
                new Point(0, 0), new Point(0, 1),
                (0.0, WithAlpha(white, 0.15)), (0.42, WithAlpha(white, 0.035)), (1.0, WithAlpha(white, 0.0))));
            SetBrush(resources, "GlassBorderBrush", Linear(
                new Point(0, 0), new Point(0, 1),
                (0.0, WithAlpha(white, 0.44)), (0.55, WithAlpha(white, 0.15)), (1.0, WithAlpha(white, 0.07))));

            SetBrush(resources, "FieldBackgroundBrush", Linear(
                new Point(0, 0), new Point(0, 1),
                (0.0, WithAlpha(white, 0.09)), (1.0, WithAlpha(white, 0.045))));
            SetBrush(resources, "FieldBorderBrush", Linear(
                new Point(0, 0), new Point(0, 1),
                (0.0, WithAlpha(white, 0.24)), (1.0, WithAlpha(white, 0.10))));
            Set(resources, "FieldHoverBrush", WithAlpha(white, 0.145));
            Set(resources, "FieldFocusBrush", WithAlpha(white, 0.20));

            Set(resources, "LogBackgroundBrush", WithAlpha(Parse("#020617"), 0.52));
            Set(resources, "LogForegroundBrush", Parse("#C9D8F6"));

            Set(resources, "TabTrackBrush", WithAlpha(white, 0.06));
            Set(resources, "TabTrackBorderBrush", WithAlpha(white, 0.14));
            SetBrush(resources, "TabPillBrush", Linear(
                new Point(0, 0), new Point(1, 0),
                (0.0, Lighten(r.Accent, 0.10)), (0.5, r.Accent2), (1.0, r.Accent3)));
            Set(resources, "TabHoverBrush", WithAlpha(white, 0.085));
            Set(resources, "TabSelectedTextBrush", r.OnAccent);

            Set(resources, "ChipBrush", WithAlpha(white, 0.07));
            Set(resources, "ChipBorderBrush", WithAlpha(white, 0.16));
            Set(resources, "InsetBrush", WithAlpha(white, 0.045));
            Set(resources, "InsetBorderBrush", WithAlpha(white, 0.11));

            Set(resources, "TableLineBrush", WithAlpha(white, 0.075));
            Set(resources, "RowHoverBrush", WithAlpha(white, 0.075));
            Set(resources, "RowSelectedBrush", WithAlpha(r.Accent, 0.22));

            Set(resources, "ScrimBrush", WithAlpha(Parse("#01030A"), 0.62));
            SetBrush(resources, "DrawerBackgroundBrush", Linear(
                new Point(0, 0), new Point(0, 1),
                (0.0, WithAlpha(Parse("#141C36"), 0.95)), (1.0, WithAlpha(Parse("#0A0F22"), 0.93))));
            SetBrush(resources, "DrawerBorderBrush", Linear(
                new Point(0, 0), new Point(0, 1),
                (0.0, WithAlpha(white, 0.40)), (1.0, WithAlpha(white, 0.10))));
            SetBrush(resources, "TitleScrimBrush", Linear(
                new Point(0, 0), new Point(0, 1),
                (0.0, WithAlpha(Parse("#02050E"), 0.62)), (1.0, WithAlpha(Parse("#02050E"), 0.0))));

            Set(resources, "TitleHoverBrush", WithAlpha(white, 0.12));
            Set(resources, "TitlePressedBrush", WithAlpha(white, 0.22));

            Set(resources, "ScrollThumbBrush", WithAlpha(white, 0.22));
            Set(resources, "ScrollThumbHoverBrush", WithAlpha(white, 0.38));
            Set(resources, "ScrollThumbDragBrush", WithAlpha(white, 0.55));

            Set(resources, "SwitchTrackBrush", WithAlpha(white, 0.17));
            Set(resources, "SwitchKnobBrush", white);
            Set(resources, "ProgressTrackBrush", WithAlpha(white, 0.10));
            Set(resources, "SliderTrackBrush", WithAlpha(white, 0.13));
            SetBrush(resources, "SliderFillBrush", Linear(
                new Point(0, 0), new Point(1, 0),
                (0.0, r.Accent), (1.0, r.Accent2)));
            Set(resources, "DividerBrush", WithAlpha(white, 0.085));

            Set(resources, "HoverOverlayBrush", WithAlpha(white, 0.115));
            Set(resources, "PressedOverlayBrush", WithAlpha(white, 0.21));
            Set(resources, "CloseHoverBrush", Parse("#E81123"));
            Set(resources, "ClosePressedBrush", Parse("#C50F1F"));

            Set(resources, "PopupBackgroundBrush", WithAlpha(Parse("#111830"), 0.97));
            Set(resources, "PopupBorderBrush", WithAlpha(white, 0.18));
            Set(resources, "WindowBackgroundBrush", r.Bg2);
            Set(resources, "DotGreenBrush", Parse("#30D158"));

            SetEffect(resources, "CardShadowEffect", black, 46, 18, 0.55);
            SetEffect(resources, "PanelShadowEffect", black, 60, 10, 0.55);
            SetEffect(resources, "PopupShadowEffect", black, 36, 12, 0.55);
            SetEffect(resources, "PrimaryShadowEffect", r.Accent, 26, 9, 0.50);
            SetEffect(resources, "AccentGlowEffect", r.Accent, 18, 0, 0.45);
            SetEffect(resources, "SoftShadowEffect", black, 16, 5, 0.32);
            SetEffect(resources, "PillShadowEffect", black, 12, 3, 0.35);
            SetEffect(resources, "KnobShadowEffect", black, 6, 2, 0.35);
            SetEffect(resources, "DotGlowEffect", Parse("#30D158"), 12, 0, 0.80);
        }
        else
        {
            Color text = Parse("#16233D");
            Color secondary = Parse("#45536E");
            Color muted = Parse("#6B7890");
            Color danger = Parse("#D9362B");

            Set(resources, "TextBrush", text);
            Set(resources, "SecondaryTextBrush", secondary);
            Set(resources, "MutedTextBrush", muted);
            Set(resources, "OnAccentBrush", r.OnAccent);
            Set(resources, "DangerBrush", danger);
            Set(resources, "DangerSoftBrush", WithAlpha(danger, 0.10));
            Set(resources, "DangerBorderBrush", WithAlpha(danger, 0.35));
            Set(resources, "AccentBrush", r.Accent);
            Set(resources, "AccentSoftBrush", WithAlpha(r.Accent, 0.12));
            Set(resources, "SurfaceBrush", WithAlpha(white, 0.58));
            Set(resources, "SurfaceAltBrush", WithAlpha(white, 0.40));
            Set(resources, "BorderBrush", WithAlpha(white, 0.75));
            Set(resources, "StrongBorderBrush", WithAlpha(white, 0.92));

            SetBrush(resources, "AccentGradientBrush", Linear(
                new Point(0, 0), new Point(1, 1),
                (0.0, Lighten(r.Accent, 0.22)), (0.52, r.Accent), (1.0, r.Accent2)));
            SetBrush(resources, "PrimaryGradientBrush", Linear(
                new Point(0, 0), new Point(0, 1),
                (0.0, Lighten(r.Accent, 0.18)), (0.48, r.Accent), (1.0, r.Accent2)));
            SetBrush(resources, "DangerBackgroundBrush", Linear(
                new Point(0, 0), new Point(0, 1),
                (0.0, WithAlpha(danger, 0.26)), (1.0, WithAlpha(danger, 0.12))));

            SetBrush(resources, "GlassBaseBrush", Linear(
                new Point(0, 0), new Point(0, 1),
                (0.0, WithAlpha(white, 0.40 + 0.46 * k)),
                (1.0, WithAlpha(white, 0.24 + 0.46 * k))));
            SetBrush(resources, "GlassGlossBrush", Linear(
                new Point(0, 0), new Point(0, 1),
                (0.0, WithAlpha(white, 0.34)), (0.45, WithAlpha(white, 0.05)), (1.0, WithAlpha(white, 0.0))));
            SetBrush(resources, "GlassBorderBrush", Linear(
                new Point(0, 0), new Point(0, 1),
                (0.0, WithAlpha(white, 0.96)), (0.55, WithAlpha(white, 0.55)), (1.0, WithAlpha(white, 0.38))));

            SetBrush(resources, "FieldBackgroundBrush", Linear(
                new Point(0, 0), new Point(0, 1),
                (0.0, WithAlpha(white, 0.66)), (1.0, WithAlpha(white, 0.46))));
            SetBrush(resources, "FieldBorderBrush", Linear(
                new Point(0, 0), new Point(0, 1),
                (0.0, WithAlpha(white, 0.92)), (1.0, WithAlpha(white, 0.48))));
            Set(resources, "FieldHoverBrush", WithAlpha(white, 0.82));
            Set(resources, "FieldFocusBrush", WithAlpha(white, 0.95));

            Set(resources, "LogBackgroundBrush", WithAlpha(white, 0.46));
            Set(resources, "LogForegroundBrush", Parse("#33445F"));

            Set(resources, "TabTrackBrush", WithAlpha(white, 0.42));
            Set(resources, "TabTrackBorderBrush", WithAlpha(white, 0.82));
            SetBrush(resources, "TabPillBrush", Linear(
                new Point(0, 0), new Point(1, 0),
                (0.0, Lighten(r.Accent, 0.14)), (0.5, r.Accent), (1.0, r.Accent2)));
            Set(resources, "TabHoverBrush", WithAlpha(white, 0.55));
            Set(resources, "TabSelectedTextBrush", r.OnAccent);

            Set(resources, "ChipBrush", WithAlpha(white, 0.55));
            Set(resources, "ChipBorderBrush", WithAlpha(white, 0.85));
            Set(resources, "InsetBrush", WithAlpha(white, 0.40));
            Set(resources, "InsetBorderBrush", WithAlpha(white, 0.72));

            Set(resources, "TableLineBrush", WithAlpha(text, 0.09));
            Set(resources, "RowHoverBrush", WithAlpha(white, 0.58));
            Set(resources, "RowSelectedBrush", WithAlpha(r.Accent, 0.15));

            Set(resources, "ScrimBrush", WithAlpha(Parse("#0E1730"), 0.36));
            SetBrush(resources, "DrawerBackgroundBrush", Linear(
                new Point(0, 0), new Point(0, 1),
                (0.0, WithAlpha(white, 0.95)), (1.0, WithAlpha(white, 0.87))));
            SetBrush(resources, "DrawerBorderBrush", Linear(
                new Point(0, 0), new Point(0, 1),
                (0.0, WithAlpha(white, 0.98)), (1.0, WithAlpha(white, 0.55))));
            SetBrush(resources, "TitleScrimBrush", Linear(
                new Point(0, 0), new Point(0, 1),
                (0.0, WithAlpha(white, 0.72)), (1.0, WithAlpha(white, 0.0))));

            Set(resources, "TitleHoverBrush", WithAlpha(text, 0.08));
            Set(resources, "TitlePressedBrush", WithAlpha(text, 0.14));

            Set(resources, "ScrollThumbBrush", WithAlpha(Parse("#64748B"), 0.42));
            Set(resources, "ScrollThumbHoverBrush", WithAlpha(Parse("#64748B"), 0.58));
            Set(resources, "ScrollThumbDragBrush", WithAlpha(Parse("#64748B"), 0.72));

            Set(resources, "SwitchTrackBrush", WithAlpha(Parse("#64748B"), 0.38));
            Set(resources, "SwitchKnobBrush", white);
            Set(resources, "ProgressTrackBrush", WithAlpha(Parse("#5878A8"), 0.16));
            Set(resources, "SliderTrackBrush", WithAlpha(text, 0.12));
            SetBrush(resources, "SliderFillBrush", Linear(
                new Point(0, 0), new Point(1, 0),
                (0.0, r.Accent), (1.0, r.Accent2)));
            Set(resources, "DividerBrush", WithAlpha(text, 0.10));

            Set(resources, "HoverOverlayBrush", WithAlpha(white, 0.58));
            Set(resources, "PressedOverlayBrush", WithAlpha(white, 0.80));
            Set(resources, "CloseHoverBrush", Parse("#E81123"));
            Set(resources, "ClosePressedBrush", Parse("#C50F1F"));

            Set(resources, "PopupBackgroundBrush", WithAlpha(white, 0.95));
            Set(resources, "PopupBorderBrush", WithAlpha(white, 0.95));
            Set(resources, "WindowBackgroundBrush", r.Bg1);
            Set(resources, "DotGreenBrush", Parse("#2CB84A"));

            SetEffect(resources, "CardShadowEffect", Parse("#2B4C86"), 42, 14, 0.22);
            SetEffect(resources, "PanelShadowEffect", Parse("#1B2E55"), 52, 8, 0.30);
            SetEffect(resources, "PopupShadowEffect", Parse("#2B4C86"), 34, 10, 0.28);
            SetEffect(resources, "PrimaryShadowEffect", r.Accent, 22, 7, 0.40);
            SetEffect(resources, "AccentGlowEffect", r.Accent, 16, 0, 0.35);
            SetEffect(resources, "SoftShadowEffect", Parse("#2B4C86"), 14, 4, 0.18);
            SetEffect(resources, "PillShadowEffect", Parse("#2B4C86"), 10, 2, 0.20);
            SetEffect(resources, "KnobShadowEffect", Parse("#2B4C86"), 5, 1, 0.28);
            SetEffect(resources, "DotGlowEffect", Parse("#30D158"), 10, 0, 0.55);
        }

    }

    private static void Set(ResourceDictionary resources, string key, Color color)
    {
        SolidColorBrush brush = new(color);
        brush.Freeze();
        resources[key] = brush;
    }

    private static void SetBrush(ResourceDictionary resources, string key, Brush brush)
    {
        if (brush.CanFreeze && !brush.IsFrozen)
        {
            brush.Freeze();
        }
        resources[key] = brush;
    }

    private static LinearGradientBrush Linear(
        Point start, Point end, params (double Offset, Color Color)[] stops)
    {
        var brush = new LinearGradientBrush { StartPoint = start, EndPoint = end };
        foreach ((double offset, Color color) in stops)
        {
            brush.GradientStops.Add(new GradientStop(color, offset));
        }
        return brush;
    }

    private static void SetEffect(
        ResourceDictionary resources, string key, Color color, double blur, double depth, double opacity)
    {
        var effect = new DropShadowEffect
        {
            Color = color,
            BlurRadius = blur,
            ShadowDepth = depth,
            Direction = 270,
            Opacity = opacity,
            RenderingBias = RenderingBias.Performance
        };
        effect.Freeze();
        resources[key] = effect;
    }
}

/// <summary>把与桌面端一致的主题色板导出为浏览器目录页使用的 CSS 变量。</summary>
public static class WebAppearanceCss
{
    public static string BuildRootBlock(AppearanceSettings settings, bool dark)
    {
        PaletteDefinition p = PaletteCatalog.Get(settings.PaletteId);
        double k = Math.Clamp((Math.Clamp(settings.GlassOpacity, 0.30, 1.0) - 0.30) / 0.70, 0.0, 1.0);
        double speed = Math.Clamp(settings.Speed, 0.2, 2.0);
        double intensity = Math.Clamp(settings.Intensity, 0.0, 1.0);

        string accent = dark ? p.Accent : p.LightAccent;
        string accent2 = dark ? p.Accent2 : p.LightAccent2;
        string accent3 = dark ? p.Accent3 : p.LightAccent3;
        string onAccent = dark ? p.OnAccent : p.LightOnAccent;
        string[] blobs = dark ? p.Blobs : p.LightBlobs;
        string[] background = dark ? p.Background : p.LightBackground;

        Color accentColor = ThemeTokens.Parse(accent);
        Color accent2Color = ThemeTokens.Parse(accent2);
        Color accent3Color = ThemeTokens.Parse(accent3);

        var css = new StringBuilder();
        css.Append("color-scheme:").Append(dark ? "dark" : "light").Append(';');
        css.Append("--accent:").Append(accent).Append(';');
        css.Append("--accent-2:").Append(accent2).Append(';');
        css.Append("--accent-3:").Append(accent3).Append(';');
        css.Append("--on-accent:").Append(onAccent).Append(';');
        css.Append("--accent-soft:rgba(").Append(ThemeTokens.ToRgbTriplet(accent)).Append(dark ? ",.20" : ",.12").Append(");");
        css.Append("--accent-glow:rgba(").Append(ThemeTokens.ToRgbTriplet(accent)).Append(dark ? ",.50" : ",.34").Append(");");
        css.Append("--bg-1:").Append(background[0]).Append(';');
        css.Append("--bg-2:").Append(background[1]).Append(';');
        css.Append("--bg-3:").Append(background[2]).Append(';');
        double blobAlpha = dark ? 0.30 + 0.55 * intensity : 0.34 + 0.46 * intensity;
        double blobSoftAlpha = blobAlpha * 0.42;
        for (int i = 0; i < 5; i++)
        {
            Color blob = ThemeTokens.Parse(blobs[i]);
            css.Append("--blob-").Append(i + 1).Append(":rgba(")
                .Append(blob.R).Append(',').Append(blob.G).Append(',').Append(blob.B)
                .Append(',').Append(blobAlpha.ToString("0.###", CultureInfo.InvariantCulture)).Append(");");
            css.Append("--blob-").Append(i + 1).Append("-soft:rgba(")
                .Append(blob.R).Append(',').Append(blob.G).Append(',').Append(blob.B)
                .Append(',').Append(blobSoftAlpha.ToString("0.###", CultureInfo.InvariantCulture)).Append(");");
        }
        css.Append("--intensity:").Append(intensity.ToString("0.###", CultureInfo.InvariantCulture)).Append(';');

        css.Append("--text:").Append(dark ? "#F4F7FF" : "#16233D").Append(';');
        css.Append("--text-2:").Append(dark ? "#C7D2EA" : "#45536E").Append(';');
        css.Append("--muted:").Append(dark ? "#93A1BF" : "#6B7890").Append(';');

        if (dark)
        {
            css.Append("--glass-1:rgba(16,26,56,").Append((0.40 + 0.46 * k).ToString("0.###", CultureInfo.InvariantCulture)).Append(");");
            css.Append("--glass-2:rgba(7,11,28,").Append((0.28 + 0.46 * k).ToString("0.###", CultureInfo.InvariantCulture)).Append(");");
            css.Append("--glass-border-1:rgba(255,255,255,.44);--glass-border-2:rgba(255,255,255,.08);");
            css.Append("--gloss-1:rgba(255,255,255,.15);--gloss-2:rgba(255,255,255,.02);");
            css.Append("--item-bg:rgba(255,255,255,.065);--item-border:rgba(255,255,255,.14);--item-hover:rgba(255,255,255,.15);--item-gloss:rgba(255,255,255,.14);--sheen:rgba(255,255,255,.14);");
            css.Append("--chip-bg:rgba(255,255,255,.07);--chip-border:rgba(255,255,255,.16);");
            css.Append("--inset-bg:rgba(255,255,255,.045);--inset-border:rgba(255,255,255,.11);");
            css.Append("--shadow:rgba(0,0,0,.55);--shadow-soft:rgba(0,0,0,.35);");
            css.Append("--icon-file-1:#9AA8C8;--icon-file-2:#5B6B8C;");
            css.Append("--meta-download-bg:rgba(").Append(ThemeTokens.ToRgbTriplet(accent)).Append(",.16);");
        }
        else
        {
            css.Append("--glass-1:rgba(255,255,255,").Append((0.52 + 0.42 * k).ToString("0.###", CultureInfo.InvariantCulture)).Append(");");
            css.Append("--glass-2:rgba(255,255,255,").Append((0.32 + 0.44 * k).ToString("0.###", CultureInfo.InvariantCulture)).Append(");");
            css.Append("--glass-border-1:rgba(255,255,255,.96);--glass-border-2:rgba(255,255,255,.40);");
            css.Append("--gloss-1:rgba(255,255,255,.45);--gloss-2:rgba(255,255,255,.04);");
            css.Append("--item-bg:rgba(255,255,255,.46);--item-border:rgba(255,255,255,.72);--item-hover:rgba(255,255,255,.82);--item-gloss:rgba(255,255,255,.7);--sheen:rgba(255,255,255,.55);");
            css.Append("--chip-bg:rgba(255,255,255,.55);--chip-border:rgba(255,255,255,.85);");
            css.Append("--inset-bg:rgba(255,255,255,.38);--inset-border:rgba(255,255,255,.72);");
            css.Append("--shadow:rgba(43,76,134,.22);--shadow-soft:rgba(43,76,134,.14);");
            css.Append("--icon-file-1:#A7B6D0;--icon-file-2:#6B7C9C;");
            css.Append("--meta-download-bg:rgba(").Append(ThemeTokens.ToRgbTriplet(accent)).Append(",.12);");
        }

        css.Append("--icon-folder-1:").Append(ThemeTokens.ToHex(ThemeTokens.Lighten(accentColor, 0.28))).Append(';');
        css.Append("--icon-folder-2:").Append(accent).Append(';');
        css.Append("--icon-back-1:").Append(ThemeTokens.ToHex(ThemeTokens.Lighten(accent3Color, 0.16))).Append(';');
        css.Append("--icon-back-2:").Append(accent2).Append(';');
        css.Append("--logo-1:").Append(ThemeTokens.ToHex(ThemeTokens.Lighten(accentColor, 0.22))).Append(';');
        css.Append("--logo-2:").Append(accent).Append(';');
        css.Append("--logo-3:").Append(ThemeTokens.ToHex(ThemeTokens.Mix(accent2Color, accent3Color, 0.5))).Append(';');

        double drift = Math.Round(26.0 / speed, 1);
        double driftFast = Math.Round(17.0 / speed, 1);
        double driftSlow = Math.Round(38.0 / speed, 1);
        css.Append("--drift:").Append(drift.ToString("0.#", CultureInfo.InvariantCulture)).Append("s;");
        css.Append("--drift-fast:").Append(driftFast.ToString("0.#", CultureInfo.InvariantCulture)).Append("s;");
        css.Append("--drift-slow:").Append(driftSlow.ToString("0.#", CultureInfo.InvariantCulture)).Append("s;");
        css.Append("--play:").Append(settings.ReduceMotion ? "paused" : "running").Append(';');
        return css.ToString();
    }

    /// <summary>生成完整的 :root 变量块（System 模式同时给出暗色默认值与浅色媒体查询覆盖）。</summary>
    public static string Build(AppearanceSettings settings)
    {
        var css = new StringBuilder();
        switch (settings.Theme)
        {
            case AppearanceTheme.Dark:
                css.Append(":root{").Append(BuildRootBlock(settings, dark: true)).Append('}');
                break;
            case AppearanceTheme.Light:
                css.Append(":root{").Append(BuildRootBlock(settings, dark: false)).Append('}');
                break;
            default:
                css.Append(":root{").Append(BuildRootBlock(settings, dark: true)).Append('}');
                css.Append("@media (prefers-color-scheme: light){:root{")
                    .Append(BuildRootBlock(settings, dark: false)).Append("}}");
                break;
        }
        return css.ToString();
    }
}
