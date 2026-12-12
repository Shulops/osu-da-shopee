namespace OsuDaShopee.Core.Settings;

public readonly record struct RgbaColor(byte R, byte G, byte B, byte A = 255);

public sealed record ThemeDefinition(
    VisualThemeId Id,
    string DisplayName,
    RgbaColor BackgroundBase,
    RgbaColor PanelFill,
    RgbaColor PanelBorder,
    RgbaColor PrimaryAccent,
    RgbaColor SecondaryAccent,
    RgbaColor TextPrimary,
    RgbaColor TextMuted,
    RgbaColor[] ComboColors,
    RgbaColor CursorCore,
    RgbaColor CursorTrailStart,
    RgbaColor CursorTrailEnd,
    RgbaColor EasyColor,
    RgbaColor NormalColor,
    RgbaColor HardColor,
    bool IsGlossyAero,
    bool IsLightMode,
    float CircleGlowStrength,
    int BackgroundShaderMode);

/// <summary>
/// Pure RGBA theme palette catalog for all four live-switchable visual themes.
/// </summary>
public static class ThemeCatalog
{
    private static readonly ThemeDefinition NeonGlass = new(
        Id: VisualThemeId.NeonGlass,
        DisplayName: "osu! Lazer",
        BackgroundBase: new RgbaColor(0x1C, 0x17, 0x1E),
        PanelFill: new RgbaColor(0x22, 0x1A, 0x26, 228),
        PanelBorder: new RgbaColor(0xFF, 0x66, 0xAA, 96),
        PrimaryAccent: new RgbaColor(0xFF, 0x66, 0xAA),
        SecondaryAccent: new RgbaColor(0x66, 0xCC, 0xFF),
        TextPrimary: new RgbaColor(255, 255, 255),
        TextMuted: new RgbaColor(192, 178, 202),
        ComboColors:
        [
            new RgbaColor(0xFF, 0x66, 0xAA),
            new RgbaColor(0x66, 0xCC, 0xFF),
            new RgbaColor(0xFF, 0xCC, 0x22),
            new RgbaColor(0xB8, 0x77, 0xFF)
        ],
        CursorCore: new RgbaColor(255, 255, 255),
        CursorTrailStart: new RgbaColor(0xFF, 0x66, 0xAA, 225),
        CursorTrailEnd: new RgbaColor(0x66, 0xCC, 0xFF, 0),
        EasyColor: new RgbaColor(0x66, 0xCC, 0xFF),
        NormalColor: new RgbaColor(0xFF, 0xCC, 0x22),
        HardColor: new RgbaColor(0xFF, 0x66, 0xAA),
        IsGlossyAero: false,
        IsLightMode: false,
        CircleGlowStrength: 0.78f,
        BackgroundShaderMode: 0);

    private static readonly ThemeDefinition FrutigerAero = new(
        Id: VisualThemeId.FrutigerAero,
        DisplayName: "Frutiger Aero",
        BackgroundBase: new RgbaColor(0x07, 0x22, 0x3A),
        PanelFill: new RgbaColor(10, 40, 68, 178),
        PanelBorder: new RgbaColor(145, 232, 255, 155),
        PrimaryAccent: new RgbaColor(0x38, 0xC8, 0xFF),
        SecondaryAccent: new RgbaColor(0x2D, 0xE2, 0xC5),
        TextPrimary: new RgbaColor(248, 253, 255),
        TextMuted: new RgbaColor(186, 230, 252),
        ComboColors:
        [
            new RgbaColor(0x38, 0xBD, 0xF8),
            new RgbaColor(0x2D, 0xD4, 0xBF),
            new RgbaColor(0x4A, 0xDE, 0x80),
            new RgbaColor(0x60, 0xA5, 0xFA)
        ],
        CursorCore: new RgbaColor(255, 255, 255),
        CursorTrailStart: new RgbaColor(0x38, 0xBD, 0xF8, 220),
        CursorTrailEnd: new RgbaColor(0x4A, 0xDE, 0x80, 0),
        EasyColor: new RgbaColor(0x4A, 0xDE, 0x80),
        NormalColor: new RgbaColor(0x38, 0xBD, 0xF8),
        HardColor: new RgbaColor(0xFB, 0x71, 0x85),
        IsGlossyAero: true,
        IsLightMode: false,
        CircleGlowStrength: 0.65f,
        BackgroundShaderMode: 1);

    private static readonly ThemeDefinition MonochromeDark = new(
        Id: VisualThemeId.MonochromeDark,
        DisplayName: "Monochrome Dark",
        BackgroundBase: new RgbaColor(0x05, 0x05, 0x07),
        PanelFill: new RgbaColor(16, 17, 22, 225),
        PanelBorder: new RgbaColor(75, 80, 92, 180),
        PrimaryAccent: new RgbaColor(0xFF, 0xFF, 0xFF),
        SecondaryAccent: new RgbaColor(0xA1, 0xA8, 0xB8),
        TextPrimary: new RgbaColor(255, 255, 255),
        TextMuted: new RgbaColor(161, 168, 184),
        ComboColors:
        [
            new RgbaColor(0xF8, 0xFA, 0xFC),
            new RgbaColor(0xCB, 0xD5, 0xE1),
            new RgbaColor(0x94, 0xA3, 0xB8),
            new RgbaColor(0xE2, 0xE8, 0xF0)
        ],
        CursorCore: new RgbaColor(255, 255, 255),
        CursorTrailStart: new RgbaColor(255, 255, 255, 200),
        CursorTrailEnd: new RgbaColor(161, 168, 184, 0),
        EasyColor: new RgbaColor(0xE2, 0xE8, 0xF0),
        NormalColor: new RgbaColor(0xA1, 0xA8, 0xB8),
        HardColor: new RgbaColor(0xFF, 0xFF, 0xFF),
        IsGlossyAero: false,
        IsLightMode: false,
        CircleGlowStrength: 0.25f,
        BackgroundShaderMode: 2);

    private static readonly ThemeDefinition MonochromeLight = new(
        Id: VisualThemeId.MonochromeLight,
        DisplayName: "Monochrome Light",
        BackgroundBase: new RgbaColor(0xF1, 0xF3, 0xF7),
        PanelFill: new RgbaColor(255, 255, 255, 230),
        PanelBorder: new RgbaColor(24, 27, 36, 60),
        PrimaryAccent: new RgbaColor(0x11, 0x13, 0x18),
        SecondaryAccent: new RgbaColor(0x4B, 0x55, 0x63),
        TextPrimary: new RgbaColor(0x11, 0x13, 0x18),
        TextMuted: new RgbaColor(0x52, 0x5B, 0x6B),
        ComboColors:
        [
            new RgbaColor(0x18, 0x1B, 0x24),
            new RgbaColor(0x33, 0x41, 0x55),
            new RgbaColor(0x47, 0x55, 0x69),
            new RgbaColor(0x0F, 0x17, 0x2A)
        ],
        CursorCore: new RgbaColor(0x11, 0x13, 0x18),
        CursorTrailStart: new RgbaColor(0x11, 0x13, 0x18, 200),
        CursorTrailEnd: new RgbaColor(0x4B, 0x55, 0x63, 0),
        EasyColor: new RgbaColor(0x47, 0x55, 0x69),
        NormalColor: new RgbaColor(0x33, 0x41, 0x55),
        HardColor: new RgbaColor(0x0F, 0x17, 0x2A),
        IsGlossyAero: false,
        IsLightMode: true,
        CircleGlowStrength: 0.15f,
        BackgroundShaderMode: 3);

    public static IReadOnlyList<ThemeDefinition> All { get; } =
    [
        NeonGlass,
        FrutigerAero,
        MonochromeDark,
        MonochromeLight
    ];

    public static ThemeDefinition Get(VisualThemeId id) => id switch
    {
        VisualThemeId.NeonGlass => NeonGlass,
        VisualThemeId.FrutigerAero => FrutigerAero,
        VisualThemeId.MonochromeDark => MonochromeDark,
        VisualThemeId.MonochromeLight => MonochromeLight,
        _ => NeonGlass
    };
}
