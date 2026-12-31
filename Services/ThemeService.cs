using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace CodaPulse.Services;

public static class ThemeService
{
    public const string TokyoStorm = "Tokyo Storm";
    public const string Basalt = "Basalt";

    public static readonly string[] AvailableThemes = [TokyoStorm, Basalt];

    private static ResourceDictionary? _activeThemeDictionary;

    public static string CurrentTheme { get; private set; } = TokyoStorm;

    public static Color GradientStartColor { get; private set; } = Color.FromArgb(255, 0xBB, 0x9A, 0xF7);
    public static Color GradientMidColor { get; private set; } = Color.FromArgb(255, 0x7A, 0xA2, 0xF7);
    public static Color GradientEndColor { get; private set; } = Color.FromArgb(255, 0x7D, 0xCF, 0xFF);
    public static Color WaveformUnplayedColor { get; private set; } = Color.FromArgb(255, 0x2F, 0x35, 0x4D);
    public static Color WaveformHoverColor { get; private set; } = Color.FromArgb(255, 0x41, 0x48, 0x68);

    public static FontFamily HeadingFont { get; private set; } = new("JetBrains Mono Nerd Font, JetBrains Mono, Consolas");
    public static FontFamily UiFont { get; private set; } = new("JetBrains Mono Nerd Font, JetBrains Mono, Consolas");
    public static FontFamily MonoFont { get; private set; } = new("JetBrains Mono Nerd Font, JetBrains Mono, Consolas");

    public static event Action<string>? ThemeChanged;

    public static string NormalizeThemeName(string? name) =>
        string.Equals(name?.Trim(), Basalt, StringComparison.OrdinalIgnoreCase) ? Basalt : TokyoStorm;

    public static void ApplyTheme(string? themeName)
    {
        var normalized = NormalizeThemeName(themeName);
        var resources = Application.Current?.Resources;
        if (resources is null)
        {
            CurrentTheme = normalized;
            return;
        }

        var sourceUri = normalized == Basalt
            ? new Uri("ms-appx:///Themes/BasaltTheme.xaml")
            : new Uri("ms-appx:///Themes/TokyoStormTheme.xaml");

        var nextDict = new ResourceDictionary { Source = sourceUri };

        if (_activeThemeDictionary is not null)
        {
            resources.MergedDictionaries.Remove(_activeThemeDictionary);
        }
        resources.MergedDictionaries.Add(nextDict);
        _activeThemeDictionary = nextDict;

        // Mutate live SolidColorBrush resources in place so all existing XAML elements update immediately
        SyncBrush(resources, nextDict, "BgDeepBrush", "ThemeBgDeepColor");
        SyncBrush(resources, nextDict, "BgPrimaryBrush", "ThemeBgPrimaryColor");
        SyncBrush(resources, nextDict, "BgBaseBrush", "ThemeBgBaseColor");
        SyncBrush(resources, nextDict, "SurfaceCardBrush", "ThemeSurfaceCardColor");
        SyncBrush(resources, nextDict, "BorderSubtleBrush", "ThemeBorderSubtleColor");
        SyncBrush(resources, nextDict, "BorderStrongBrush", "ThemeBorderStrongColor");
        SyncBrush(resources, nextDict, "DividerBrush", "ThemeDividerColor");
        SyncBrush(resources, nextDict, "RemoteBarBgBrush", "ThemeRemoteBarBgColor");

        SyncBrush(resources, nextDict, "TextPrimaryBrush", "ThemeTextPrimaryColor");
        SyncBrush(resources, nextDict, "TextBodyBrush", "ThemeTextBodyColor");
        SyncBrush(resources, nextDict, "TextMutedBrush", "ThemeTextMutedColor");
        SyncBrush(resources, nextDict, "OnAccentBrush", "ThemeOnAccentColor");

        SyncBrush(resources, nextDict, "AccentPurpleBrush", "ThemeAccentPurpleColor");
        SyncBrush(resources, nextDict, "AccentBlueBrush", "ThemeAccentBlueColor");
        SyncBrush(resources, nextDict, "AccentCyanBrush", "ThemeAccentCyanColor");
        SyncBrush(resources, nextDict, "AccentGreenBrush", "ThemeAccentGreenColor");
        SyncBrush(resources, nextDict, "AccentAmberBrush", "ThemeAccentAmberColor");
        SyncBrush(resources, nextDict, "AccentRedBrush", "ThemeAccentRedColor");

        GradientStartColor = GetColor(nextDict, "ThemeGradientStartColor", GradientStartColor);
        GradientMidColor = GetColor(nextDict, "ThemeGradientMidColor", GradientMidColor);
        GradientEndColor = GetColor(nextDict, "ThemeGradientEndColor", GradientEndColor);
        WaveformUnplayedColor = GetColor(nextDict, "ThemeWaveformUnplayedColor", WaveformUnplayedColor);
        WaveformHoverColor = GetColor(nextDict, "ThemeWaveformHoverColor", WaveformHoverColor);

        if (resources.TryGetValue("CodaGradientBrush", out var gradObj) && gradObj is LinearGradientBrush grad)
        {
            if (grad.GradientStops.Count >= 3)
            {
                grad.GradientStops[0].Color = GradientStartColor;
                grad.GradientStops[1].Color = GradientMidColor;
                grad.GradientStops[2].Color = GradientEndColor;
            }
        }

        HeadingFont = GetFont(nextDict, "ThemeHeadingFont", HeadingFont);
        UiFont = GetFont(nextDict, "ThemeUiFont", UiFont);
        MonoFont = GetFont(nextDict, "ThemeMonoFont", MonoFont);

        resources["CodaHeadingFont"] = HeadingFont;
        resources["CodaUiFont"] = UiFont;
        resources["CodaMonoFont"] = MonoFont;

        CurrentTheme = normalized;
        ThemeChanged?.Invoke(normalized);
    }

    public static Color GetBrushColor(string brushKey, Color fallback)
    {
        var resources = Application.Current?.Resources;
        if (resources is not null && resources.TryGetValue(brushKey, out var obj) && obj is SolidColorBrush b)
        {
            return b.Color;
        }
        return fallback;
    }

    public static SolidColorBrush GetBrush(string brushKey, Color fallback)
    {
        var resources = Application.Current?.Resources;
        if (resources is not null && resources.TryGetValue(brushKey, out var obj) && obj is SolidColorBrush b)
        {
            return b;
        }
        return new SolidColorBrush(fallback);
    }

    private static void SyncBrush(ResourceDictionary appRes, ResourceDictionary themeDict, string brushKey, string colorKey)
    {
        if (!themeDict.TryGetValue(colorKey, out var colorObj) || colorObj is not Color color)
        {
            return;
        }

        if (appRes.TryGetValue(brushKey, out var existing) && existing is SolidColorBrush brush)
        {
            brush.Color = color;
        }
        else
        {
            appRes[brushKey] = new SolidColorBrush(color);
        }
    }

    private static Color GetColor(ResourceDictionary dict, string key, Color fallback) =>
        dict.TryGetValue(key, out var obj) && obj is Color c ? c : fallback;

    private static FontFamily GetFont(ResourceDictionary dict, string key, FontFamily fallback) =>
        dict.TryGetValue(key, out var obj) && obj is FontFamily f ? f : fallback;
}
