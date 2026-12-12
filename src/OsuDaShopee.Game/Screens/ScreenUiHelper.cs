using System.Numerics;
using OsuDaShopee.Audio;
using OsuDaShopee.Core.Beatmaps;
using OsuDaShopee.Game.Rendering;
using Raylib_cs;

namespace OsuDaShopee.Game.Screens;

internal static class ScreenUiHelper
{
    public static void DrawFullScreenBackdrop(
        Texture2D? blurredBg,
        ShaderLibrary shaders,
        UiTheme theme,
        float timeSec,
        float energy01,
        float dim01,
        int screenW,
        int screenH,
        Vector2 parallaxOffset = default,
        float overscanScale = 1.0f)
    {
        int safeW = Math.Max(1, screenW);
        int safeH = Math.Max(1, screenH);
        float safeDim = Math.Clamp(dim01, 0f, 1f);
        float safeScale = float.IsFinite(overscanScale) ? Math.Clamp(overscanScale, 1.0f, 1.35f) : 1.0f;
        Vector2 safeOffset = float.IsFinite(parallaxOffset.X) && float.IsFinite(parallaxOffset.Y)
            ? parallaxOffset
            : Vector2.Zero;

        float destW = safeW * safeScale;
        float destH = safeH * safeScale;
        float destX = (safeW - destW) * 0.5f + safeOffset.X;
        float destY = (safeH - destH) * 0.5f + safeOffset.Y;
        Rectangle destRect = new(destX, destY, destW, destH);

        bool hasTexture = blurredBg is { } tex
            && tex.Id != 0
            && tex.Width > 0
            && tex.Height > 0
            && Raylib.IsTextureValid(tex);

        if (hasTexture && blurredBg is { } validTex)
        {
            float texW = validTex.Width;
            float texH = validTex.Height;
            float texAspect = texW / texH;
            float winAspect = (float)safeW / safeH;

            Rectangle src;
            if (texAspect > winAspect)
            {
                float cropW = texH * winAspect;
                src = new Rectangle((texW - cropW) * 0.5f, 0f, cropW, texH);
            }
            else
            {
                float cropH = texW / winAspect;
                src = new Rectangle(0f, (texH - cropH) * 0.5f, texW, cropH);
            }

            Raylib.DrawTexturePro(
                validTex,
                src,
                destRect,
                Vector2.Zero,
                0f,
                Color.White);

            if (safeDim > 0.002f)
            {
                Color veil = theme.IsLightMode
                    ? UiTheme.WithAlpha(theme.BackgroundBase, safeDim * 0.94f)
                    : new Color(theme.BackgroundBase.R, theme.BackgroundBase.G, theme.BackgroundBase.B, (byte)Math.Clamp((int)MathF.Round(safeDim * 242f), 0, 242));
                Raylib.DrawRectangle(0, 0, safeW, safeH, veil);
            }
            return;
        }

        if (Raylib.IsShaderValid(shaders.BackgroundShader))
        {
            shaders.SetBackgroundUniforms(timeSec, energy01, theme, new Vector2(destW, destH));
            Raylib.BeginShaderMode(shaders.BackgroundShader);
            Raylib.DrawTexturePro(
                shaders.WhiteTexture,
                new Rectangle(0f, 0f, 1f, 1f),
                destRect,
                Vector2.Zero,
                0f,
                Color.White);
            Raylib.EndShaderMode();
        }
        else
        {
            Raylib.DrawRectangle(0, 0, safeW, safeH, theme.BackgroundBase);
        }

        if (safeDim > 0.002f)
        {
            Color shaderDim = theme.IsLightMode
                ? UiTheme.WithAlpha(theme.BackgroundBase, safeDim * 0.60f)
                : new Color(theme.BackgroundBase.R, theme.BackgroundBase.G, theme.BackgroundBase.B, (byte)Math.Clamp((int)MathF.Round(safeDim * 205f), 0, 205));
            Raylib.DrawRectangle(0, 0, safeW, safeH, shaderDim);
        }
    }

    public static void DrawGlassPanel(
        Rectangle rect,
        float roundness,
        UiTheme theme,
        float alpha = 1f,
        Color? borderOverride = null)
    {
        float safeAlpha = Math.Clamp(alpha, 0f, 1f);
        if (safeAlpha <= 0.002f)
            return;

        Color shadow = theme.IsLightMode
            ? new Color((byte)15, (byte)23, (byte)42, (byte)(24 * safeAlpha))
            : new Color((byte)0, (byte)0, (byte)0, (byte)(110 * safeAlpha));
        Raylib.DrawRectangleRounded(
            new Rectangle(rect.X, rect.Y + 6f, rect.Width, rect.Height),
            roundness,
            12,
            shadow);

        Color fill = UiTheme.WithAlpha(theme.PanelFill, safeAlpha);
        Raylib.DrawRectangleRounded(rect, roundness, 12, fill);

        if (theme.IsGlossyAero)
        {
            float sheenH = MathF.Min(64f, rect.Height * 0.26f);
            Raylib.DrawRectangleGradientV(
                (int)MathF.Round(rect.X + 4f),
                (int)MathF.Round(rect.Y + 2f),
                Math.Max(1, (int)MathF.Round(rect.Width - 8f)),
                Math.Max(1, (int)MathF.Round(sheenH)),
                new Color((byte)195, (byte)245, (byte)255, (byte)(40 * safeAlpha)),
                new Color((byte)195, (byte)245, (byte)255, (byte)0));
        }

        Color border = UiTheme.WithAlpha(borderOverride ?? theme.PanelBorder, safeAlpha);
        Raylib.DrawRectangleRoundedLinesEx(rect, roundness, 12, 1.5f, border);
    }

    public static bool TrackMouseMovement(Vector2 mousePos, ref Vector2 lastMousePos, ref bool hasLastMousePos)
    {
        if (!hasLastMousePos)
        {
            lastMousePos = mousePos;
            hasLastMousePos = true;
            return false;
        }

        if (Vector2.DistanceSquared(mousePos, lastMousePos) > 1f)
        {
            lastMousePos = mousePos;
            return true;
        }

        return false;
    }

    public static bool UpdateButtonInput(
        Rectangle rect,
        Vector2 mousePos,
        AudioEngine? audio,
        ref bool wasHovered)
    {
        bool hovered = Raylib.CheckCollisionPointRec(mousePos, rect);
        if (hovered && !wasHovered)
            audio?.Mixer.TriggerHitsound(SoundEffectId.MenuHover);
        wasHovered = hovered;

        bool clicked = hovered && Raylib.IsMouseButtonPressed(MouseButton.Left);
        if (clicked)
            audio?.Mixer.TriggerHitsound(SoundEffectId.MenuHit);

        return clicked;
    }

    public static void DrawButtonVisual(
        Rectangle rect,
        string label,
        FontManager fonts,
        UiTheme theme,
        bool isHovered,
        bool isPrimary,
        bool isDanger,
        bool keyboardSelected = false,
        float alpha = 1f,
        int fontSize = 20)
    {
        float safeAlpha = Math.Clamp(alpha, 0f, 1f);
        bool active = isHovered || keyboardSelected;

        Color accent = isDanger
            ? (theme.IsLightMode ? new Color(185, 28, 28, 255) : new Color(244, 63, 94, 255))
            : theme.PrimaryAccent;

        Color baseFill;
        if (isPrimary || isDanger)
        {
            float baseFrac = active ? 0.34f : 0.22f;
            baseFill = theme.IsLightMode
                ? UiTheme.LerpColor(theme.PanelFill, accent, active ? 0.22f : 0.12f)
                : UiTheme.LerpColor(theme.PanelFill, accent, baseFrac);
        }
        else
        {
            baseFill = active
                ? UiTheme.LerpColor(theme.PanelFill, theme.PrimaryAccent, theme.IsLightMode ? 0.12f : 0.20f)
                : theme.PanelFill;
        }

        Color borderCol = active
            ? accent
            : (isPrimary || isDanger ? UiTheme.WithAlpha(accent, 0.72f) : theme.PanelBorder);

        Rectangle drawRect = active
            ? new Rectangle(rect.X - 2f, rect.Y - 1f, rect.Width + 4f, rect.Height + 2f)
            : rect;

        Raylib.DrawRectangleRounded(drawRect, 0.28f, 10, UiTheme.WithAlpha(baseFill, safeAlpha));

        if (theme.IsGlossyAero)
        {
            Rectangle gloss = new(drawRect.X + 2f, drawRect.Y + 2f, Math.Max(1f, drawRect.Width - 4f), drawRect.Height * 0.46f);
            Raylib.DrawRectangleRounded(
                gloss,
                0.28f,
                8,
                new Color((byte)255, (byte)255, (byte)255, (byte)((active ? 55 : 34) * safeAlpha)));
        }

        Raylib.DrawRectangleRoundedLinesEx(
            drawRect,
            0.28f,
            10,
            active ? 2.0f : 1.3f,
            UiTheme.WithAlpha(borderCol, safeAlpha));

        if (active)
        {
            float pillH = drawRect.Height * 0.54f;
            Raylib.DrawRectangleRounded(
                new Rectangle(drawRect.X + 6f, drawRect.Y + (drawRect.Height - pillH) * 0.5f, 4f, pillH),
                0.5f,
                4,
                UiTheme.WithAlpha(accent, safeAlpha));
        }

        Color textCol = theme.TextPrimary;
        if (theme.IsLightMode && active && (isPrimary || isDanger))
            textCol = accent;

        fonts.DrawTextCentered(
            label,
            new Vector2(drawRect.X + drawRect.Width * 0.5f, drawRect.Y + drawRect.Height * 0.5f),
            fontSize,
            UiTheme.WithAlpha(textCol, safeAlpha),
            bold: isPrimary || active);
    }

    public static Color GetDifficultyColor(DifficultyPreset difficulty, UiTheme theme) => difficulty switch
    {
        DifficultyPreset.Easy => theme.EasyColor,
        DifficultyPreset.Normal => theme.NormalColor,
        DifficultyPreset.Hard => theme.HardColor,
        _ => theme.PrimaryAccent
    };

    public static string GetDifficultyDisplayName(DifficultyPreset difficulty) => difficulty switch
    {
        DifficultyPreset.Easy => "EASY",
        DifficultyPreset.Normal => "NORMAL",
        DifficultyPreset.Hard => "HARD",
        _ => difficulty.ToString().ToUpperInvariant()
    };

    public static string FormatScore8(long score)
    {
        long clamped = Math.Clamp(score, 0L, 99_999_999L);
        int millions = (int)(clamped / 1_000_000L);
        int thousands = (int)((clamped / 1_000L) % 1_000L);
        int ones = (int)(clamped % 1_000L);
        return $"{millions:D2},{thousands:D3},{ones:D3}";
    }

    public static string FormatClockMmSs(double ms)
    {
        if (!double.IsFinite(ms) || ms <= 0.0)
            return "00:00";

        int totalSec = (int)Math.Floor(ms / 1000.0);
        int mins = totalSec / 60;
        int secs = totalSec % 60;
        return $"{mins:D2}:{secs:D2}";
    }

    public static float ComputeSpectrumEnergy(AudioEngine audio, float[] scratch32)
    {
        audio.Mixer.CopySpectrumBars(scratch32);
        float sum = 0f;
        const int lowMidCount = 12;
        for (int i = 0; i < lowMidCount; i++)
            sum += scratch32[i];
        return Math.Clamp(sum / lowMidCount * 1.35f, 0f, 1.25f);
    }
}
