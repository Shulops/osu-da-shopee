using OsuDaShopee.Core.Settings;
using Raylib_cs;

namespace OsuDaShopee.Game.Rendering;

/// <summary>
/// Raylib-ready color palette and visual style descriptor derived from <see cref="ThemeDefinition"/>.
/// </summary>
public sealed class UiTheme
{
    public UiTheme(ThemeDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        Definition = definition;

        Id = definition.Id;
        DisplayName = definition.DisplayName;
        BackgroundBase = ToRaylib(definition.BackgroundBase);
        PanelFill = ToRaylib(definition.PanelFill);
        PanelBorder = ToRaylib(definition.PanelBorder);
        PrimaryAccent = ToRaylib(definition.PrimaryAccent);
        SecondaryAccent = ToRaylib(definition.SecondaryAccent);
        TextPrimary = ToRaylib(definition.TextPrimary);
        TextMuted = ToRaylib(definition.TextMuted);

        ComboColors = new Color[definition.ComboColors.Length];
        for (int i = 0; i < definition.ComboColors.Length; i++)
            ComboColors[i] = ToRaylib(definition.ComboColors[i]);

        CursorCore = ToRaylib(definition.CursorCore);
        CursorTrailStart = ToRaylib(definition.CursorTrailStart);
        CursorTrailEnd = ToRaylib(definition.CursorTrailEnd);
        EasyColor = ToRaylib(definition.EasyColor);
        NormalColor = ToRaylib(definition.NormalColor);
        HardColor = ToRaylib(definition.HardColor);
        IsGlossyAero = definition.IsGlossyAero;
        IsLightMode = definition.IsLightMode;
        CircleGlowStrength = definition.CircleGlowStrength;
        BackgroundShaderMode = definition.BackgroundShaderMode;
    }

    public ThemeDefinition Definition { get; }
    public VisualThemeId Id { get; }
    public string DisplayName { get; }
    public Color BackgroundBase { get; }
    public Color PanelFill { get; }
    public Color PanelBorder { get; }
    public Color PrimaryAccent { get; }
    public Color SecondaryAccent { get; }
    public Color TextPrimary { get; }
    public Color TextMuted { get; }
    public Color[] ComboColors { get; }
    public Color CursorCore { get; }
    public Color CursorTrailStart { get; }
    public Color CursorTrailEnd { get; }
    public Color EasyColor { get; }
    public Color NormalColor { get; }
    public Color HardColor { get; }
    public bool IsGlossyAero { get; }
    public bool IsLightMode { get; }
    public float CircleGlowStrength { get; }
    public int BackgroundShaderMode { get; }

    public Color GetComboColor(int comboColorIndex)
    {
        if (ComboColors.Length == 0)
            return PrimaryAccent;

        int wrapped = ((comboColorIndex % ComboColors.Length) + ComboColors.Length) % ComboColors.Length;
        return ComboColors[wrapped];
    }

    public static Color ToRaylib(RgbaColor c, byte? alphaOverride = null) =>
        new(c.R, c.G, c.B, alphaOverride ?? c.A);

    public static Color WithAlpha(Color c, float alpha01)
    {
        byte a = (byte)Math.Clamp((int)MathF.Round(c.A * Math.Clamp(alpha01, 0f, 1f)), 0, 255);
        return new Color(c.R, c.G, c.B, a);
    }

    public static Color LerpColor(Color a, Color b, float t)
    {
        float k = Math.Clamp(t, 0f, 1f);
        return new Color(
            (byte)MathF.Round(a.R + (b.R - a.R) * k),
            (byte)MathF.Round(a.G + (b.G - a.G) * k),
            (byte)MathF.Round(a.B + (b.B - a.B) * k),
            (byte)MathF.Round(a.A + (b.A - a.A) * k));
    }
}
