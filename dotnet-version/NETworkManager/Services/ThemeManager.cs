using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace NETworkManager.Services;

/// <summary>A selectable accent colour, with the labels used by the settings UI.</summary>
public readonly record struct AccentOption(string Id, string Persian, string English, string Swatch);

/// <summary>
/// Swaps the merged resource dictionaries that carry the palette at runtime.
/// <para>
/// The control templates in <c>Themes/Controls.xaml</c> reach the colours through
/// <c>DynamicResource</c>, so replacing the palette (or the accent override that is merged
/// right after it) repaints every live control — no window recreation and no restart.
/// </para>
/// </summary>
public static class ThemeManager
{
    public const string DarkMode = "dark";
    public const string LightMode = "light";

    private sealed record AccentSpec(
        string Persian, string English,
        string DarkBase, string DarkSoft, string DarkText,
        string LightBase, string LightSoft, string LightText);

    // base = button/border colour, soft = tinted background, text = readable label on soft.
    private static readonly Dictionary<string, AccentSpec> AccentTable = new()
    {
        ["amber"] = new("کهربایی", "Amber", "#FFB454", "#2E2415", "#FFC978", "#C97A16", "#FBF0DC", "#8A5410"),
        ["blue"] = new("آبی", "Blue", "#55A6FF", "#1A3557", "#8CCBFF", "#2E7BD0", "#DCEBFF", "#12508F"),
        ["sky"] = new("فیروزه‌ای", "Sky", "#38BDF8", "#123548", "#7DD3FC", "#0E86BE", "#D8F1FD", "#0A5F87"),
        ["mint"] = new("نعنایی", "Mint", "#39D6B0", "#12352C", "#5FE3C0", "#0F9E7C", "#D8F6EC", "#0A6A52"),
        ["violet"] = new("بنفش", "Violet", "#A78BFA", "#2B2350", "#C4B5FD", "#6D4FD6", "#E9E2FE", "#452C9A"),
        ["rose"] = new("سرخابی", "Rose", "#F26D6D", "#3A1A1E", "#F8A0A0", "#CC474F", "#FBE3E4", "#93262C"),
        ["slate"] = new("خاکستری", "Slate", "#9FB3C8", "#263344", "#BFD0E2", "#55708B", "#E7EDF4", "#2F4A64"),
    };

    private static readonly Dictionary<string, ResourceDictionary> PaletteCache = new();
    private static ResourceDictionary? _accentDictionary;
    private static string _applied = "";

    public static string Mode { get; private set; } = DarkMode;
    public static string AccentId { get; private set; } = DefaultAccentId;

    /// <summary>Accent used on a first run and whenever a stored id is unknown.</summary>
    public const string DefaultAccentId = "amber";

    public static bool IsDark => Mode != LightMode;

    public static bool IsValidAccent(string id) => AccentTable.ContainsKey(id);

    /// <summary>Accent choices, with the swatch colour that matches the active mode.</summary>
    public static IEnumerable<AccentOption> Accents =>
        AccentTable.Select(kv => new AccentOption(kv.Key, kv.Value.Persian, kv.Value.English,
            IsDark ? kv.Value.DarkBase : kv.Value.LightBase));

    public static string AccentName(string id, bool persian) =>
        AccentTable.TryGetValue(id, out var spec) ? (persian ? spec.Persian : spec.English) : id;

    /// <summary>Look up a theme brush by key (always the currently merged instance).</summary>
    public static Brush Brush(string key) => (Brush)Application.Current.Resources[key]!;

    /// <summary>Look up the colour behind a theme brush, e.g. for GDI/DWM calls.</summary>
    public static Color ColorOf(string key) => ((SolidColorBrush)Application.Current.Resources[key]!).Color;

    public static void Apply(string mode, string accentId)
    {
        if (!AccentTable.ContainsKey(accentId)) accentId = DefaultAccentId;
        if (mode != LightMode) mode = DarkMode;

        var key = mode + "/" + accentId;
        if (key == _applied) return;
        _applied = key;
        Mode = mode;
        AccentId = accentId;

        var resources = Application.Current.Resources;

        // 1) palette first: [0] = Palette.Dark.xaml | Palette.Light.xaml
        var palette = GetPalette(mode);
        if (resources.MergedDictionaries.Count == 0) resources.MergedDictionaries.Add(palette);
        else if (!ReferenceEquals(resources.MergedDictionaries[0], palette)) resources.MergedDictionaries[0] = palette;

        // 2) accent override merged right after it, so it wins over the palette defaults
        var accent = BuildAccent(mode, accentId);
        if (_accentDictionary is not null && resources.MergedDictionaries.Contains(_accentDictionary))
            resources.MergedDictionaries[resources.MergedDictionaries.IndexOf(_accentDictionary)] = accent;
        else if (resources.MergedDictionaries.Count > 1) resources.MergedDictionaries.Insert(1, accent);
        else resources.MergedDictionaries.Add(accent);
        _accentDictionary = accent;
    }

    private static ResourceDictionary GetPalette(string mode)
    {
        if (PaletteCache.TryGetValue(mode, out var cached)) return cached;
        var file = mode == LightMode ? "Themes/Palette.Light.xaml" : "Themes/Palette.Dark.xaml";
        var palette = new ResourceDictionary { Source = new Uri(file, UriKind.Relative) };
        PaletteCache[mode] = palette;
        return palette;
    }

    private static ResourceDictionary BuildAccent(string mode, string accentId)
    {
        var spec = AccentTable[accentId];
        var (baseHex, softHex, textHex) = mode == LightMode
            ? (spec.LightBase, spec.LightSoft, spec.LightText)
            : (spec.DarkBase, spec.DarkSoft, spec.DarkText);

        return new ResourceDictionary
        {
            ["AccentBrush"] = new SolidColorBrush(FromHex(baseHex)),
            ["AccentSoftBrush"] = new SolidColorBrush(FromHex(softHex)),
            ["AccentTextBrush"] = new SolidColorBrush(FromHex(textHex)),
        };
    }

    private static Color FromHex(string hex) => (Color)ColorConverter.ConvertFromString(hex);

    // ------------------------------------------------------------- title bar
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaUseImmersiveDarkModeBefore20H1 = 19;
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwaBorderColor = 34;
    private const int DwmwaCaptionColor = 35;
    private const int DwmwaTextColor = 36;
    private const int DwmWindowCornerRound = 2;

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    private static int ColorRef(Color c) => c.R | (c.G << 8) | (c.B << 16);

    /// <summary>
    /// Paint the non-client area to match the active theme. The colour attributes only exist on
    /// Windows 11; failures there are ignored so Windows 10 keeps its own caption.
    /// </summary>
    public static void ApplyTitleBar(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero) return;

        var dark = IsDark ? 1 : 0;
        if (DwmSetWindowAttribute(handle, DwmwaUseImmersiveDarkMode, ref dark, sizeof(int)) != 0)
            DwmSetWindowAttribute(handle, DwmwaUseImmersiveDarkModeBefore20H1, ref dark, sizeof(int));

        var round = DwmWindowCornerRound;
        DwmSetWindowAttribute(handle, DwmwaWindowCornerPreference, ref round, sizeof(int));

        var caption = ColorRef(ColorOf("SidebarBrush"));
        var border = ColorRef(ColorOf("StrokeBrush"));
        var text = ColorRef(ColorOf("TextBrush"));

        DwmSetWindowAttribute(handle, DwmwaCaptionColor, ref caption, sizeof(int));
        DwmSetWindowAttribute(handle, DwmwaBorderColor, ref border, sizeof(int));
        DwmSetWindowAttribute(handle, DwmwaTextColor, ref text, sizeof(int));
    }
}
