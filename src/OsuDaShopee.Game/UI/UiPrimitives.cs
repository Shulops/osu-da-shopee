using System.Numerics;
using OsuDaShopee.Audio;
using OsuDaShopee.Core.Settings;
using OsuDaShopee.Game.Rendering;
using Raylib_cs;

namespace OsuDaShopee.Game.UI;

/// <summary>
/// Theme-adaptive modern UI primitives rendered strictly via <see cref="FontManager"/>
/// across Neon Glass, Frutiger Aero, Monochrome Dark, and Monochrome Light themes.
/// </summary>
public static class UiPrimitives
{
    public static void DrawGlassPanel(
        Rectangle rect,
        UiTheme theme,
        float radius = 14f,
        bool highlighted = false,
        Color? accentOverride = null,
        float alpha = 1f,
        bool opaqueBackdrop = false)
    {
        ArgumentNullException.ThrowIfNull(theme);

        float safeAlpha = Math.Clamp(alpha, 0f, 1f);
        if (safeAlpha <= 0.002f || rect.Width <= 1f || rect.Height <= 1f)
            return;

        float roundness = ComputeRoundness(rect, radius);
        Color accent = accentOverride ?? theme.PrimaryAccent;

        // Soft ambient drop shadow
        float shadowOffsetY = theme.IsLightMode ? 5f : 8f;
        Color shadowCol = theme.IsLightMode
            ? new Color((byte)15, (byte)23, (byte)42, (byte)(28 * safeAlpha))
            : new Color((byte)2, (byte)4, (byte)10, (byte)((highlighted ? 150 : 112) * safeAlpha));
        Raylib.DrawRectangleRounded(
            new Rectangle(rect.X, rect.Y + shadowOffsetY, rect.Width, rect.Height),
            roundness,
            12,
            shadowCol);

        // Panel glass body
        Color fill = theme.PanelFill;
        if (opaqueBackdrop)
        {
            byte modalAlpha = theme.IsLightMode ? (byte)248 : (byte)242;
            fill = new Color(fill.R, fill.G, fill.B, modalAlpha);
        }
        if (highlighted)
        {
            float tintMix = theme.Id switch
            {
                VisualThemeId.NeonGlass => 0.14f,
                VisualThemeId.FrutigerAero => 0.18f,
                VisualThemeId.MonochromeDark => 0.09f,
                VisualThemeId.MonochromeLight => 0.06f,
                _ => 0.12f
            };
            fill = UiTheme.LerpColor(fill, accent, tintMix);
        }

        Raylib.DrawRectangleRounded(rect, roundness, 12, UiTheme.WithAlpha(fill, safeAlpha));

        // Smooth top-edge specular gradient sheen (replaces the old harsh 44% horizontal cutoff box!)
        if (theme.IsGlossyAero)
        {
            float sheenH = MathF.Min(72f, rect.Height * 0.28f);
            Color topSheen = new Color((byte)195, (byte)245, (byte)255, (byte)((highlighted ? 52 : 34) * safeAlpha));
            Color fadeZero = new Color((byte)195, (byte)245, (byte)255, (byte)0);
            Raylib.DrawRectangleGradientV(
                (int)MathF.Round(rect.X + 4f),
                (int)MathF.Round(rect.Y + 2f),
                Math.Max(1, (int)MathF.Round(rect.Width - 8f)),
                Math.Max(1, (int)MathF.Round(sheenH)),
                topSheen,
                fadeZero);

            // Crisp luminous aqua top specular rim
            Raylib.DrawLineEx(
                new Vector2(rect.X + radius * 0.65f, rect.Y + 1.5f),
                new Vector2(rect.X + rect.Width - radius * 0.65f, rect.Y + 1.5f),
                1.35f,
                new Color((byte)225, (byte)252, (byte)255, (byte)(145 * safeAlpha)));
        }
        else if (theme.Id == VisualThemeId.NeonGlass)
        {
            float sheenH = MathF.Min(54f, rect.Height * 0.22f);
            Color topSheen = UiTheme.WithAlpha(highlighted ? accent : Color.White, (highlighted ? 0.10f : 0.045f) * safeAlpha);
            Color fadeZero = UiTheme.WithAlpha(highlighted ? accent : Color.White, 0f);
            Raylib.DrawRectangleGradientV(
                (int)MathF.Round(rect.X + 4f),
                (int)MathF.Round(rect.Y + 2f),
                Math.Max(1, (int)MathF.Round(rect.Width - 8f)),
                Math.Max(1, (int)MathF.Round(sheenH)),
                topSheen,
                fadeZero);

            // Subtle inner glass reflection rim
            Raylib.DrawLineEx(
                new Vector2(rect.X + radius * 0.7f, rect.Y + 1.5f),
                new Vector2(rect.X + rect.Width - radius * 0.7f, rect.Y + 1.5f),
                1.1f,
                UiTheme.WithAlpha(highlighted ? accent : Color.White, (highlighted ? 0.42f : 0.16f) * safeAlpha));

            if (highlighted)
            {
                Color haloCol = accentOverride ?? UiTheme.LerpColor(theme.PrimaryAccent, theme.SecondaryAccent, 0.25f);
                Raylib.DrawRectangleRoundedLinesEx(
                    new Rectangle(rect.X - 1f, rect.Y - 1f, rect.Width + 2f, rect.Height + 2f),
                    roundness,
                    12,
                    3.6f,
                    UiTheme.WithAlpha(haloCol, 0.24f * safeAlpha));
            }
        }

        // Crisp perimeter border
        Color borderCol;
        float borderThick;
        if (theme.Id == VisualThemeId.MonochromeDark || theme.Id == VisualThemeId.MonochromeLight)
        {
            borderCol = highlighted ? accent : (accentOverride ?? theme.PanelBorder);
            borderThick = highlighted ? 1.5f : 1.0f;
        }
        else
        {
            borderCol = highlighted ? accent : (accentOverride ?? theme.PanelBorder);
            borderThick = highlighted ? 1.8f : 1.25f;
        }

        Raylib.DrawRectangleRoundedLinesEx(rect, roundness, 12, borderThick, UiTheme.WithAlpha(borderCol, safeAlpha));
    }

    public static bool DrawButton(
        Rectangle rect,
        string label,
        FontManager font,
        UiTheme theme,
        bool isPrimary = false,
        bool isSelected = false,
        Color? accentOverride = null,
        AudioEngine? audio = null,
        int fontSize = 17,
        bool isDanger = false,
        bool enabled = true,
        float alpha = 1f,
        bool interactable = true)
    {
        ArgumentNullException.ThrowIfNull(font);
        ArgumentNullException.ThrowIfNull(theme);

        float safeAlpha = Math.Clamp(alpha, 0f, 1f);
        if (safeAlpha <= 0.002f || rect.Width <= 1f || rect.Height <= 1f)
            return false;

        Vector2 mouse = Raylib.GetMousePosition();
        bool hovered = enabled && interactable && Raylib.CheckCollisionPointRec(mouse, rect);
        bool pressed = hovered && Raylib.IsMouseButtonDown(MouseButton.Left);
        bool clicked = hovered && Raylib.IsMouseButtonPressed(MouseButton.Left);

        if (clicked)
            audio?.Mixer.TriggerHitsound(SoundEffectId.MenuHit);

        float renderAlpha = enabled ? safeAlpha : safeAlpha * 0.44f;
        bool active = hovered || isSelected;

        Color accent = isDanger
            ? (theme.IsLightMode ? new Color(185, 28, 28, 255) : new Color(244, 63, 94, 255))
            : (accentOverride ?? theme.PrimaryAccent);

        Color secondary = accentOverride ?? theme.SecondaryAccent;

        Rectangle drawRect = pressed
            ? new Rectangle(rect.X + 1f, rect.Y + 1.5f, rect.Width - 2f, rect.Height - 2f)
            : (active && isPrimary ? new Rectangle(rect.X - 1f, rect.Y - 1f, rect.Width + 2f, rect.Height + 2f) : rect);

        float roundness = ComputeRoundness(drawRect, MathF.Min(12f, drawRect.Height * 0.32f));

        Color fill;
        Color border;
        Color textCol;

        if (!enabled)
        {
            fill = theme.IsLightMode
                ? new Color(226, 232, 240, 210)
                : new Color(26, 32, 48, 200);
            border = UiTheme.WithAlpha(theme.PanelBorder, 0.45f);
            textCol = theme.TextMuted;
            renderAlpha = safeAlpha * 0.72f;
        }
        else if (isPrimary)
        {
            if (theme.Id == VisualThemeId.MonochromeDark)
            {
                fill = active ? new Color(255, 255, 255, 255) : new Color(235, 240, 248, 255);
                border = Color.White;
                textCol = new Color(10, 11, 15, 255);
            }
            else if (theme.Id == VisualThemeId.MonochromeLight)
            {
                fill = active ? new Color(30, 34, 44, 255) : new Color(17, 19, 24, 255);
                border = fill;
                textCol = Color.White;
            }
            else
            {
                Color vivid = UiTheme.LerpColor(accent, secondary, active ? 0.34f : 0.18f);
                fill = UiTheme.LerpColor(theme.PanelFill, vivid, active ? 0.88f : 0.74f);
                border = active ? Color.White : accent;
                textCol = Color.White;
                if (theme.Id == VisualThemeId.NeonGlass && !isDanger)
                    textCol = Color.White;
            }
        }
        else
        {
            if (isDanger)
            {
                fill = UiTheme.LerpColor(theme.PanelFill, accent, active ? 0.28f : 0.14f);
                border = active ? accent : UiTheme.WithAlpha(accent, 0.72f);
                textCol = theme.IsLightMode && active ? accent : theme.TextPrimary;
            }
            else
            {
                float mix = active ? (theme.IsLightMode ? 0.10f : 0.24f) : (isSelected ? 0.16f : 0.0f);
                fill = mix > 0f ? UiTheme.LerpColor(theme.PanelFill, accent, mix) : theme.PanelFill;
                border = active ? accent : theme.PanelBorder;
                textCol = theme.TextPrimary;
            }
        }

        if (enabled && isPrimary && !theme.IsLightMode && theme.Id != VisualThemeId.MonochromeDark)
        {
            Raylib.DrawRectangleRoundedLinesEx(
                new Rectangle(drawRect.X - 1.5f, drawRect.Y - 1.5f, drawRect.Width + 3f, drawRect.Height + 3f),
                roundness,
                10,
                4.0f,
                UiTheme.WithAlpha(accent, (active ? 0.34f : 0.20f) * renderAlpha));
        }

        Raylib.DrawRectangleRounded(drawRect, roundness, 10, UiTheme.WithAlpha(fill, renderAlpha));

        if (enabled && (theme.IsGlossyAero || isPrimary))
        {
            float sheenH = MathF.Min(28f, drawRect.Height * 0.48f);
            byte topAlpha = (byte)((theme.IsGlossyAero ? (active ? 58 : 38) : (active ? 44 : 28)) * renderAlpha);
            Raylib.DrawRectangleGradientV(
                (int)MathF.Round(drawRect.X + 3f),
                (int)MathF.Round(drawRect.Y + 2f),
                Math.Max(1, (int)MathF.Round(drawRect.Width - 6f)),
                Math.Max(1, (int)MathF.Round(sheenH)),
                new Color((byte)255, (byte)255, (byte)255, topAlpha),
                new Color((byte)255, (byte)255, (byte)255, (byte)0));
        }

        float borderWidth = theme.Id is VisualThemeId.MonochromeDark or VisualThemeId.MonochromeLight
            ? (active ? 1.5f : 1.0f)
            : (active ? 1.8f : 1.25f);
        Raylib.DrawRectangleRoundedLinesEx(drawRect, roundness, 10, borderWidth, UiTheme.WithAlpha(border, renderAlpha));

        if (!isPrimary && isSelected && enabled)
        {
            float barW = MathF.Min(drawRect.Width * 0.36f, 44f);
            Raylib.DrawRectangleRounded(
                new Rectangle(drawRect.X + (drawRect.Width - barW) * 0.5f, drawRect.Y + drawRect.Height - 4f, barW, 2.5f),
                0.5f,
                4,
                UiTheme.WithAlpha(accent, 0.92f * renderAlpha));
        }

        string safeLabel = font.TruncateWithEllipsis(label, fontSize, drawRect.Width - 20f, bold: isPrimary || active);
        font.DrawTextCentered(
            safeLabel,
            new Vector2(drawRect.X + drawRect.Width * 0.5f, drawRect.Y + drawRect.Height * 0.5f),
            fontSize,
            UiTheme.WithAlpha(textCol, renderAlpha),
            bold: isPrimary || isSelected || hovered);

        return clicked;
    }

    public static bool DrawToggle(
        Rectangle rect,
        string label,
        bool value,
        FontManager font,
        UiTheme theme,
        AudioEngine? audio = null,
        int fontSize = 16,
        float alpha = 1f,
        bool interactable = true)
    {
        ArgumentNullException.ThrowIfNull(font);
        ArgumentNullException.ThrowIfNull(theme);

        float safeAlpha = Math.Clamp(alpha, 0f, 1f);
        Vector2 mouse = Raylib.GetMousePosition();
        bool hovered = interactable && Raylib.CheckCollisionPointRec(mouse, rect);
        bool clicked = hovered && Raylib.IsMouseButtonPressed(MouseButton.Left);

        bool nextValue = value;
        if (clicked)
        {
            nextValue = !value;
            audio?.Mixer.TriggerHitsound(SoundEffectId.MenuHit);
        }

        if (hovered)
        {
            Raylib.DrawRectangleRounded(
                rect,
                ComputeRoundness(rect, 10f),
                8,
                UiTheme.WithAlpha(theme.PrimaryAccent, (theme.IsLightMode ? 0.06f : 0.10f) * safeAlpha));
        }

        float switchW = 46f;
        float switchH = 24f;
        float switchX = rect.X + rect.Width - switchW - 8f;
        float switchY = rect.Y + (rect.Height - switchH) * 0.5f;
        Rectangle switchRect = new(switchX, switchY, switchW, switchH);

        float labelMaxW = MathF.Max(20f, switchX - rect.X - 18f);
        string safeLabel = font.TruncateWithEllipsis(label, fontSize, labelMaxW);
        Vector2 textSize = font.MeasureText(safeLabel, fontSize);
        font.DrawText(
            safeLabel,
            new Vector2(rect.X + 10f, rect.Y + (rect.Height - textSize.Y) * 0.5f),
            fontSize,
            UiTheme.WithAlpha(theme.TextPrimary, safeAlpha));

        Color trackFill = nextValue
            ? theme.PrimaryAccent
            : UiTheme.LerpColor(theme.BackgroundBase, theme.PanelBorder, theme.IsLightMode ? 0.35f : 0.55f);

        Raylib.DrawRectangleRounded(switchRect, 0.5f, 10, UiTheme.WithAlpha(trackFill, safeAlpha));

        if (theme.IsGlossyAero)
        {
            Raylib.DrawRectangleRounded(
                new Rectangle(switchX + 2f, switchY + 2f, switchW - 4f, switchH * 0.44f),
                0.5f,
                8,
                new Color((byte)255, (byte)255, (byte)255, (byte)(52 * safeAlpha)));
        }

        Raylib.DrawRectangleRoundedLinesEx(
            switchRect,
            0.5f,
            10,
            1.1f,
            UiTheme.WithAlpha(nextValue ? theme.PrimaryAccent : theme.PanelBorder, safeAlpha));

        float knobR = 8.5f;
        float knobX = nextValue ? switchX + switchW - 12f : switchX + 12f;
        float knobY = switchY + switchH * 0.5f;

        Color knobColor = (nextValue && theme.Id == VisualThemeId.MonochromeDark)
            ? new Color(10, 11, 15, 255)
            : Color.White;

        if (theme.IsLightMode && !nextValue)
            knobColor = Color.White;

        Raylib.DrawCircleV(new Vector2(knobX, knobY), knobR, UiTheme.WithAlpha(knobColor, safeAlpha));

        return nextValue;
    }

    public static float DrawSlider(
        Rectangle rect,
        string label,
        string valueText,
        float value,
        float min,
        float max,
        FontManager font,
        UiTheme theme,
        ref int activeDragId,
        int controlId,
        float alpha = 1f,
        bool interactable = true)
    {
        ArgumentNullException.ThrowIfNull(font);
        ArgumentNullException.ThrowIfNull(theme);

        float safeAlpha = Math.Clamp(alpha, 0f, 1f);
        float safeMin = float.IsFinite(min) ? min : 0f;
        float safeMax = float.IsFinite(max) && max > safeMin ? max : safeMin + 1f;
        float span = safeMax - safeMin;
        float current = float.IsFinite(value) ? Math.Clamp(value, safeMin, safeMax) : safeMin;

        float padX = 10f;
        float trackX = rect.X + padX;
        float trackW = MathF.Max(24f, rect.Width - padX * 2f);
        float trackH = 6f;
        float trackY = rect.Y + rect.Height - 14f;

        Rectangle hitRect = new(trackX - 10f, trackY - 12f, trackW + 20f, 28f);
        Vector2 mouse = Raylib.GetMousePosition();
        bool hovered = interactable && Raylib.CheckCollisionPointRec(mouse, hitRect);

        if (hovered && Raylib.IsMouseButtonPressed(MouseButton.Left))
            activeDragId = controlId;

        if (activeDragId == controlId)
        {
            if (Raylib.IsMouseButtonDown(MouseButton.Left))
            {
                float t = Math.Clamp((mouse.X - trackX) / trackW, 0f, 1f);
                current = safeMin + t * span;
            }
            else
            {
                activeDragId = 0;
            }
        }

        bool dragging = activeDragId == controlId;
        float norm = Math.Clamp((current - safeMin) / span, 0f, 1f);

        // Top row: label (left) + pill value readout (right)
        Vector2 valSize = font.MeasureText(valueText, 13, bold: true);
        float pillW = valSize.X + 16f;
        float labelMaxW = MathF.Max(24f, rect.Width - padX * 2f - pillW - 10f);
        string safeLabel = font.TruncateWithEllipsis(label, 15, labelMaxW);

        font.DrawText(safeLabel, new Vector2(trackX, rect.Y + 5f), 15, UiTheme.WithAlpha(theme.TextPrimary, safeAlpha));

        Rectangle pillRect = new(rect.X + rect.Width - padX - pillW, rect.Y + 3f, pillW, 21f);
        Color pillBg = UiTheme.WithAlpha(theme.PrimaryAccent, (dragging ? 0.28f : 0.16f) * safeAlpha);
        Raylib.DrawRectangleRounded(pillRect, 0.5f, 6, pillBg);
        font.DrawTextCentered(
            valueText,
            new Vector2(pillRect.X + pillRect.Width * 0.5f, pillRect.Y + pillRect.Height * 0.5f),
            13,
            UiTheme.WithAlpha(dragging ? Color.White : theme.PrimaryAccent, safeAlpha),
            bold: true);

        // Track background
        Rectangle trackRect = new(trackX, trackY, trackW, trackH);
        Color trackBg = UiTheme.LerpColor(theme.BackgroundBase, theme.PanelBorder, theme.IsLightMode ? 0.30f : 0.42f);
        Raylib.DrawRectangleRounded(trackRect, 0.5f, 6, UiTheme.WithAlpha(trackBg, safeAlpha));

        // Active fill bar
        float fillW = MathF.Max(0f, trackW * norm);
        if (fillW > 1.5f)
        {
            Color fillCol = theme.Id is VisualThemeId.NeonGlass or VisualThemeId.FrutigerAero
                ? UiTheme.LerpColor(theme.PrimaryAccent, theme.SecondaryAccent, norm * 0.45f)
                : theme.PrimaryAccent;

            Raylib.DrawRectangleRounded(
                new Rectangle(trackX, trackY, fillW, trackH),
                0.5f,
                6,
                UiTheme.WithAlpha(fillCol, safeAlpha));
        }

        // Modern osu!lazer pill/ring thumb knob
        float thumbX = trackX + fillW;
        float thumbY = trackY + trackH * 0.5f;
        float thumbR = dragging ? 9.5f : (hovered ? 8.5f : 7.2f);

        if ((hovered || dragging) && !theme.IsLightMode)
            Raylib.DrawCircleV(new Vector2(thumbX, thumbY), thumbR + 5.5f, UiTheme.WithAlpha(theme.PrimaryAccent, (dragging ? 0.34f : 0.22f) * safeAlpha));

        Color thumbOuter = dragging ? Color.White : theme.PrimaryAccent;
        Color thumbInner = theme.Id == VisualThemeId.MonochromeDark
            ? new Color(18, 20, 26, 255)
            : (dragging ? theme.PrimaryAccent : Color.White);

        Raylib.DrawCircleV(new Vector2(thumbX, thumbY), thumbR, UiTheme.WithAlpha(thumbOuter, safeAlpha));
        Raylib.DrawCircleV(new Vector2(thumbX, thumbY), thumbR * 0.52f, UiTheme.WithAlpha(thumbInner, safeAlpha));

        return current;
    }

    /// <summary>
    /// Draws a filled slanted parallelogram (osu!lazer signature sheared card/button silhouette).
    /// Positive <paramref name="skewPx"/> leans the top edge to the right relative to the bottom edge.
    /// Uses visual CCW winding for Raylib +Y-down screen coordinates.
    /// </summary>
    public static void DrawParallelogram(Rectangle rect, float skewPx, Color fill)
    {
        if (rect.Width <= 1f || rect.Height <= 1f || fill.A == 0)
            return;

        float safeSkew = Math.Clamp(skewPx, -rect.Width * 0.42f, rect.Width * 0.42f);
        Vector2 v0, v1, v2, v3;
        if (safeSkew >= 0f)
        {
            v0 = new Vector2(rect.X + safeSkew, rect.Y);
            v1 = new Vector2(rect.X, rect.Y + rect.Height);
            v2 = new Vector2(rect.X + rect.Width - safeSkew, rect.Y + rect.Height);
            v3 = new Vector2(rect.X + rect.Width, rect.Y);
        }
        else
        {
            float absSkew = -safeSkew;
            v0 = new Vector2(rect.X, rect.Y);
            v1 = new Vector2(rect.X + absSkew, rect.Y + rect.Height);
            v2 = new Vector2(rect.X + rect.Width, rect.Y + rect.Height);
            v3 = new Vector2(rect.X + rect.Width - absSkew, rect.Y);
        }

        Raylib.DrawTriangle(v0, v1, v2, fill);
        Raylib.DrawTriangle(v0, v2, v3, fill);
    }

    /// <summary>
    /// Draws crisp anti-aliased perimeter lines around a slanted parallelogram.
    /// </summary>
    public static void DrawParallelogramLines(Rectangle rect, float skewPx, float thickness, Color border)
    {
        if (rect.Width <= 1f || rect.Height <= 1f || border.A == 0 || thickness <= 0f)
            return;

        float safeSkew = Math.Clamp(skewPx, -rect.Width * 0.42f, rect.Width * 0.42f);
        Vector2 v0, v1, v2, v3;
        if (safeSkew >= 0f)
        {
            v0 = new Vector2(rect.X + safeSkew, rect.Y);
            v1 = new Vector2(rect.X, rect.Y + rect.Height);
            v2 = new Vector2(rect.X + rect.Width - safeSkew, rect.Y + rect.Height);
            v3 = new Vector2(rect.X + rect.Width, rect.Y);
        }
        else
        {
            float absSkew = -safeSkew;
            v0 = new Vector2(rect.X, rect.Y);
            v1 = new Vector2(rect.X + absSkew, rect.Y + rect.Height);
            v2 = new Vector2(rect.X + rect.Width, rect.Y + rect.Height);
            v3 = new Vector2(rect.X + rect.Width - absSkew, rect.Y);
        }

        Raylib.DrawLineEx(v0, v1, thickness, border);
        Raylib.DrawLineEx(v1, v2, thickness, border);
        Raylib.DrawLineEx(v2, v3, thickness, border);
        Raylib.DrawLineEx(v3, v0, thickness, border);
    }

    /// <summary>
    /// Exact point-in-parallelogram hit test matching <see cref="DrawParallelogram"/>.
    /// </summary>
    public static bool CheckPointInParallelogram(Vector2 point, Rectangle rect, float skewPx)
    {
        if (point.Y < rect.Y || point.Y > rect.Y + rect.Height || rect.Height <= 0.5f || rect.Width <= 0.5f)
            return false;

        float safeSkew = Math.Clamp(skewPx, -rect.Width * 0.42f, rect.Width * 0.42f);
        float tY = (point.Y - rect.Y) / rect.Height; // 0 at top, 1 at bottom

        float leftX, rightX;
        if (safeSkew >= 0f)
        {
            leftX = rect.X + safeSkew * (1f - tY);
            rightX = rect.X + rect.Width - safeSkew * tY;
        }
        else
        {
            float absSkew = -safeSkew;
            leftX = rect.X + absSkew * tY;
            rightX = rect.X + rect.Width - absSkew * (1f - tY);
        }

        return point.X >= leftX && point.X <= rightX;
    }

    /// <summary>
    /// Draws an osu!lazer sheared parallelogram button with smooth hover expansion,
    /// luminous left accent stripe, and subtle top specular highlight.
    /// </summary>
    public static bool DrawSlantedButton(
        Rectangle rect,
        string label,
        string? subtitle,
        FontManager font,
        UiTheme theme,
        float skewPx = 14f,
        float hoverExpand01 = 0f,
        bool isPrimary = false,
        bool isSelected = false,
        Color? accentOverride = null,
        AudioEngine? audio = null,
        int fontSize = 19,
        float alpha = 1f,
        bool enabled = true,
        bool interactable = true)
    {
        ArgumentNullException.ThrowIfNull(font);
        ArgumentNullException.ThrowIfNull(theme);

        float safeAlpha = Math.Clamp(alpha, 0f, 1f);
        if (safeAlpha <= 0.002f || rect.Width <= 1f || rect.Height <= 1f)
            return false;

        Vector2 mouse = Raylib.GetMousePosition();
        bool hovered = enabled && interactable && CheckPointInParallelogram(mouse, rect, skewPx);
        bool pressed = hovered && Raylib.IsMouseButtonDown(MouseButton.Left);
        bool clicked = hovered && Raylib.IsMouseButtonPressed(MouseButton.Left);

        if (clicked)
            audio?.Mixer.TriggerHitsound(SoundEffectId.MenuHit);

        float expand = Math.Clamp(hoverExpand01, 0f, 1f);
        if (expand <= 0.001f && hovered)
            expand = 0.65f;

        float extraW = expand * 16f;
        float extraH = expand * 4f;
        float pressInset = pressed ? 2f : 0f;
        Rectangle drawRect = new(
            rect.X - extraW * 0.5f + pressInset,
            rect.Y - extraH * 0.5f + pressInset,
            MathF.Max(10f, rect.Width + extraW - pressInset * 2f),
            MathF.Max(10f, rect.Height + extraH - pressInset * 2f));

        Color accent = accentOverride ?? theme.PrimaryAccent;
        float renderAlpha = enabled ? safeAlpha : safeAlpha * 0.45f;
        bool active = hovered || isSelected || expand > 0.25f;

        // Ambient drop shadow
        DrawParallelogram(
            new Rectangle(drawRect.X + 2f, drawRect.Y + 6f, drawRect.Width, drawRect.Height),
            skewPx,
            new Color((byte)0, (byte)0, (byte)0, (byte)((theme.IsLightMode ? 28 : 120) * renderAlpha)));

        // Outer neon halo when active or primary
        if ((active || isPrimary) && !theme.IsLightMode && enabled)
        {
            DrawParallelogram(
                new Rectangle(drawRect.X - 3f, drawRect.Y - 2f, drawRect.Width + 6f, drawRect.Height + 4f),
                skewPx,
                UiTheme.WithAlpha(accent, (isPrimary ? 0.22f : 0.16f + 0.14f * expand) * renderAlpha));
        }

        // Fill body
        Color fill;
        Color textCol;
        if (isPrimary)
        {
            Color vivid = UiTheme.LerpColor(accent, theme.SecondaryAccent, 0.14f + 0.18f * expand);
            fill = UiTheme.LerpColor(theme.PanelFill, vivid, 0.80f + 0.16f * expand);
            textCol = theme.Id == VisualThemeId.MonochromeDark ? new Color(12, 12, 16, 255) : Color.White;
        }
        else
        {
            float mix = active ? (theme.IsLightMode ? 0.14f : 0.22f + 0.16f * expand) : 0.06f;
            fill = UiTheme.LerpColor(theme.PanelFill, accent, mix);
            textCol = theme.TextPrimary;
        }

        DrawParallelogram(drawRect, skewPx, UiTheme.WithAlpha(fill, renderAlpha));

        // Left slanted vibrant accent bar
        float stripeW = MathF.Min(10f + expand * 4f, drawRect.Width * 0.18f);
        Rectangle stripeRect = new(drawRect.X, drawRect.Y, stripeW + MathF.Abs(skewPx), drawRect.Height);
        DrawParallelogram(
            new Rectangle(drawRect.X, drawRect.Y, MathF.Min(drawRect.Width, stripeW + MathF.Abs(skewPx)), drawRect.Height),
            skewPx,
            UiTheme.WithAlpha(isPrimary ? Color.White : accent, (isPrimary ? 0.35f : 0.92f) * renderAlpha));
        _ = stripeRect;

        // Crisp sheared border
        Color borderCol = active ? (isPrimary ? Color.White : accent) : UiTheme.WithAlpha(accent, 0.55f);
        DrawParallelogramLines(drawRect, skewPx, active ? 2.0f : 1.25f, UiTheme.WithAlpha(borderCol, renderAlpha));

        // Centered label + optional subtitle
        Vector2 center = new(drawRect.X + drawRect.Width * 0.5f + 4f, drawRect.Y + drawRect.Height * 0.5f);
        float textMaxW = MathF.Max(40f, drawRect.Width - MathF.Abs(skewPx) * 2f - 26f);
        string safeLabel = font.TruncateWithEllipsis(label, fontSize, textMaxW, bold: true);

        if (!string.IsNullOrWhiteSpace(subtitle))
        {
            font.DrawTextCentered(safeLabel, new Vector2(center.X, center.Y - 8f), fontSize, UiTheme.WithAlpha(textCol, renderAlpha), bold: true);
            string safeSub = font.TruncateWithEllipsis(subtitle, 12, textMaxW);
            Color subCol = isPrimary ? UiTheme.WithAlpha(Color.White, 0.85f * renderAlpha) : UiTheme.WithAlpha(theme.TextMuted, renderAlpha);
            font.DrawTextCentered(safeSub, new Vector2(center.X, center.Y + 12f), 12, subCol);
        }
        else
        {
            font.DrawTextCentered(safeLabel, center, fontSize, UiTheme.WithAlpha(textCol, renderAlpha), bold: true);
        }

        return clicked;
    }

    public static float? DrawWaveformWidget(
        Rectangle rect,
        float[] peaks,
        float progress01,
        ReadOnlySpan<float> liveSpectrum32,
        UiTheme theme,
        bool interactable = true)
    {
        ArgumentNullException.ThrowIfNull(theme);

        if (rect.Width <= 20f || rect.Height <= 16f)
            return null;

        float safeProg = float.IsFinite(progress01) ? Math.Clamp(progress01, 0f, 1f) : 0f;

        // Recessed container
        float roundness = ComputeRoundness(rect, 12f);
        Color bgCol = theme.IsLightMode
            ? UiTheme.LerpColor(theme.PanelFill, theme.BackgroundBase, 0.45f)
            : UiTheme.LerpColor(theme.BackgroundBase, theme.PanelFill, 0.45f);
        Raylib.DrawRectangleRounded(rect, roundness, 10, UiTheme.WithAlpha(bgCol, 0.92f));
        Raylib.DrawRectangleRoundedLinesEx(rect, roundness, 10, 1.1f, theme.PanelBorder);

        float innerX = rect.X + 14f;
        float innerW = MathF.Max(16f, rect.Width - 28f);
        float innerY = rect.Y + 10f;
        float innerH = MathF.Max(16f, rect.Height - 20f);
        float midY = innerY + innerH * 0.54f;

        int barCount = Math.Clamp((int)(innerW / 6f), 40, 120);
        float pitch = innerW / barCount;
        float barW = MathF.Max(2f, pitch - 2f);

        // Compute average live spectrum pulse
        float globalEnergy = 0f;
        if (!liveSpectrum32.IsEmpty)
        {
            for (int i = 0; i < liveSpectrum32.Length; i++)
                globalEnergy += liveSpectrum32[i];
            globalEnergy = Math.Clamp(globalEnergy / liveSpectrum32.Length, 0f, 1f);
        }

        Color unplayedCol = theme.IsLightMode
            ? UiTheme.WithAlpha(theme.TextMuted, 0.28f)
            : UiTheme.WithAlpha(theme.TextMuted, 0.34f);

        for (int b = 0; b < barCount; b++)
        {
            float barT = (b + 0.5f) / barCount;
            float amp = SamplePeakBucket(peaks, b, barCount);

            float specVal = 0f;
            if (!liveSpectrum32.IsEmpty)
            {
                int specIdx = Math.Clamp((int)(barT * liveSpectrum32.Length), 0, liveSpectrum32.Length - 1);
                specVal = Math.Clamp(liveSpectrum32[specIdx], 0f, 1f);
            }

            float dynamicAmp = Math.Clamp(amp * (0.82f + 0.18f * globalEnergy) + specVal * 0.14f, 0.08f, 1f);
            float totalH = MathF.Max(4f, dynamicAmp * innerH * 0.90f);
            float upH = totalH * 0.62f;
            float downH = totalH * 0.38f;
            float bx = innerX + b * pitch;

            bool played = barT <= safeProg;
            Color barCol;
            if (played)
            {
                barCol = theme.Id switch
                {
                    VisualThemeId.NeonGlass => UiTheme.LerpColor(theme.PrimaryAccent, theme.SecondaryAccent, barT),
                    VisualThemeId.FrutigerAero => UiTheme.LerpColor(theme.PrimaryAccent, theme.SecondaryAccent, barT),
                    VisualThemeId.MonochromeDark => UiTheme.LerpColor(Color.White, theme.SecondaryAccent, barT * 0.55f),
                    VisualThemeId.MonochromeLight => UiTheme.LerpColor(theme.PrimaryAccent, theme.SecondaryAccent, barT * 0.5f),
                    _ => theme.PrimaryAccent
                };
            }
            else
            {
                barCol = unplayedCol;
            }

            Rectangle barRect = new(bx, midY - upH, barW, upH + downH);
            Raylib.DrawRectangleRounded(barRect, 0.45f, 4, barCol);

            if (played && theme.IsGlossyAero && upH > 5f)
            {
                Raylib.DrawRectangleRounded(
                    new Rectangle(bx, midY - upH, barW, MathF.Max(2f, (upH + downH) * 0.38f)),
                    0.45f,
                    4,
                    new Color(255, 255, 255, 58));
            }
        }

        // Playhead line + glowing cap
        float playheadX = innerX + safeProg * innerW;
        Color headCol = theme.Id == VisualThemeId.NeonGlass
            ? UiTheme.LerpColor(theme.PrimaryAccent, Color.White, 0.35f)
            : theme.TextPrimary;
        Raylib.DrawLineEx(new Vector2(playheadX, rect.Y + 6f), new Vector2(playheadX, rect.Y + rect.Height - 6f), 2.2f, headCol);
        Raylib.DrawCircleV(new Vector2(playheadX, rect.Y + 7f), 3.8f, theme.PrimaryAccent);

        // Hover scrub indicator & click seek
        if (interactable)
        {
            Vector2 mouse = Raylib.GetMousePosition();
            Rectangle seekHit = new(innerX, rect.Y, innerW, rect.Height);
            if (Raylib.CheckCollisionPointRec(mouse, seekHit))
            {
                float hoverX = Math.Clamp(mouse.X, innerX, innerX + innerW);
                Raylib.DrawLineEx(
                    new Vector2(hoverX, rect.Y + 8f),
                    new Vector2(hoverX, rect.Y + rect.Height - 8f),
                    1.2f,
                    UiTheme.WithAlpha(theme.TextPrimary, 0.40f));

                if (Raylib.IsMouseButtonPressed(MouseButton.Left))
                    return Math.Clamp((hoverX - innerX) / innerW, 0f, 1f);
            }
        }

        return null;
    }

    public static void DrawToast(
        string message,
        bool isError,
        float alpha,
        float screenW,
        float screenH,
        FontManager font,
        UiTheme theme)
    {
        ArgumentNullException.ThrowIfNull(font);
        ArgumentNullException.ThrowIfNull(theme);

        float safeAlpha = Math.Clamp(alpha, 0f, 1f);
        if (safeAlpha <= 0.005f || string.IsNullOrWhiteSpace(message))
            return;

        const int fontSize = 16;
        float maxToastW = MathF.Max(240f, screenW - 48f);
        string safeMsg = font.TruncateWithEllipsis(message, fontSize, maxToastW - 60f, bold: true);
        Vector2 msgSize = font.MeasureText(safeMsg, fontSize, bold: true);

        float toastW = Math.Clamp(msgSize.X + 60f, 240f, maxToastW);
        float toastH = 44f;
        float toastX = (screenW - toastW) * 0.5f;
        float toastY = screenH - toastH - 22f;

        Color accent = isError
            ? (theme.IsLightMode ? new Color(185, 28, 28, 255) : new Color(244, 63, 94, 255))
            : theme.PrimaryAccent;

        Rectangle rect = new(toastX, toastY, toastW, toastH);
        DrawGlassPanel(rect, theme, radius: 14f, highlighted: true, accentOverride: accent, alpha: safeAlpha);

        Vector2 dotCenter = new(toastX + 20f, toastY + toastH * 0.5f);
        Raylib.DrawCircleV(dotCenter, 5.5f, UiTheme.WithAlpha(accent, safeAlpha));

        font.DrawText(
            safeMsg,
            new Vector2(toastX + 36f, toastY + (toastH - msgSize.Y) * 0.5f),
            fontSize,
            UiTheme.WithAlpha(theme.TextPrimary, safeAlpha),
            bold: true);
    }

    /// <summary>
    /// Draws a crisp hardware-independent GPU pointer arrow for menus and overlays so the cursor is
    /// always 100% visible even in Windows borderless fullscreen (where OpenGL/DWM Direct Flip can hide the OS hardware cursor).
    /// </summary>
    public static void DrawMenuCursor(Vector2 tipPos, UiTheme theme, bool isPressed)
    {
        ArgumentNullException.ThrowIfNull(theme);
        if (!float.IsFinite(tipPos.X) || !float.IsFinite(tipPos.Y))
            return;

        float scale = isPressed ? 0.90f : 1.0f;

        // Sharp modern pointer geometry (CCW winding in Raylib +Y-down screen space)
        Vector2 p0 = tipPos;
        Vector2 p1 = tipPos + new Vector2(0f, 22f) * scale;
        Vector2 p2 = tipPos + new Vector2(6.2f, 16.4f) * scale;
        Vector2 p3 = tipPos + new Vector2(16.2f, 15.0f) * scale;

        // Soft ambient drop shadow
        Vector2 sh = new(1.8f, 2.4f);
        Color shadowCol = new(0, 0, 0, 125);
        Raylib.DrawTriangle(p0 + sh, p1 + sh, p2 + sh, shadowCol);
        Raylib.DrawTriangle(p0 + sh, p2 + sh, p3 + sh, shadowCol);

        // Subtle theme accent aura around pointer tip on dark themes or click
        if (!theme.IsLightMode || isPressed)
        {
            Raylib.DrawCircleV(
                tipPos + new Vector2(5.5f, 10f) * scale,
                isPressed ? 13f : 10f,
                UiTheme.WithAlpha(theme.PrimaryAccent, isPressed ? 0.28f : 0.14f));
        }

        // Crisp high-contrast fill + rim border
        Color fillCol = theme.IsLightMode
            ? new Color(18, 22, 32, 255)
            : Color.White;
        Color outlineCol = theme.IsLightMode
            ? Color.White
            : new Color(8, 12, 22, 245);
        Color accentRim = isPressed ? theme.SecondaryAccent : theme.PrimaryAccent;

        Raylib.DrawTriangle(p0, p1, p2, fillCol);
        Raylib.DrawTriangle(p0, p2, p3, fillCol);

        Raylib.DrawLineEx(p0, p1, 2.1f, outlineCol);
        Raylib.DrawLineEx(p1, p2, 2.1f, outlineCol);
        Raylib.DrawLineEx(p2, p3, 2.1f, outlineCol);
        Raylib.DrawLineEx(p3, p0, 2.1f, outlineCol);

        // Crisp inner accent edge along leading diagonal
        Raylib.DrawLineEx(
            tipPos + new Vector2(1.4f, 3.2f) * scale,
            tipPos + new Vector2(12.2f, 13.4f) * scale,
            1.4f,
            UiTheme.WithAlpha(accentRim, 0.90f));
    }

    private static float SamplePeakBucket(float[] peaks, int bucket, int totalBuckets)
    {
        if (peaks is null || peaks.Length == 0)
            return 0.16f + 0.08f * MathF.Sin(bucket * 0.45f);

        int start = (int)((long)bucket * peaks.Length / totalBuckets);
        int end = (int)((long)(bucket + 1) * peaks.Length / totalBuckets);
        if (end <= start)
            end = Math.Min(peaks.Length, start + 1);

        float maxVal = 0f;
        for (int i = start; i < end; i++)
        {
            float p = peaks[i];
            if (float.IsFinite(p) && p > maxVal)
                maxVal = p;
        }

        return Math.Clamp(maxVal, 0.05f, 1f);
    }

    internal static float ComputeRoundness(Rectangle rect, float radiusPx)
    {
        float minDim = MathF.Max(1f, MathF.Min(rect.Width, rect.Height));
        return Math.Clamp((radiusPx * 2f) / minDim, 0f, 1f);
    }
}
