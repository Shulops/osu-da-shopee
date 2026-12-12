using System.Numerics;
using System.Text;
using Raylib_cs;

namespace OsuDaShopee.Game.Rendering;

/// <summary>
/// Dynamic Unicode/CJK GPU font renderer packing glyphs on demand into a 2048x2048 RGBA
/// white-with-alpha atlas texture backed by <see cref="FontFallbackChain"/>.
/// </summary>
public sealed class FontManager : IDisposable
{
    public const int AtlasSize = 4096;
    private const int RasterScale = 1; // Exact 1:1 native screen-pixel atlas (backed by 4x4 CPU SSAA) -> zero GPU bilinear blur!
    private const int GlyphPadding = 3;
    private const int MinFontSize = 8;
    private const int MaxFontSize = 160;

    private readonly FontFallbackChain _fallbackChain;
    private readonly Dictionary<GlyphKey, CachedGlyph> _glyphCache = new();
    private Texture2D _atlasTexture;
    private byte[] _uploadScratch = new byte[128 * 128 * 4];
    private int _shelfX = GlyphPadding;
    private int _shelfY = GlyphPadding;
    private int _shelfHeight;
    private bool _disposed;

    public FontManager(string? fontsDirectory = null)
    {
        _fallbackChain = new FontFallbackChain(fontsDirectory);
        _atlasTexture = CreateBlankAtlas();
    }

    public bool CanResolveCodepoint(int codepoint, bool bold = false)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _fallbackChain.CanResolveCodepoint(codepoint, bold);
    }

    public void DrawText(string? text, Vector2 pos, int fontSize, Color color, bool bold = false)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (string.IsNullOrEmpty(text))
            return;

        int size = Math.Clamp(fontSize, MinFontSize, MaxFontSize);
        (float ascent, _, float lineHeight) = _fallbackChain.GetVerticalMetrics(size, bold);

        float penX = MathF.Round(pos.X);
        float baselineY = MathF.Round(pos.Y + ascent);
        int prevCodepoint = -1;
        const float invScale = 1f / RasterScale;

        foreach (Rune rune in text.EnumerateRunes())
        {
            if (rune.Value == '\r')
                continue;

            if (rune.Value == '\n')
            {
                penX = MathF.Round(pos.X);
                baselineY = MathF.Round(baselineY + lineHeight);
                prevCodepoint = -1;
                continue;
            }

            if (prevCodepoint >= 0)
                penX += _fallbackChain.GetKerningAdvance(prevCodepoint, rune.Value, size, bold);

            CachedGlyph glyph = GetOrUploadGlyph(rune.Value, size, bold);
            if (glyph.Width > 0 && glyph.Height > 0)
            {
                // Snap every glyph quad to exact integer screen pixels for razor-sharp 1:1 typography (osu!lazer crispness)
                Rectangle src = new(glyph.AtlasX, glyph.AtlasY, glyph.Width, glyph.Height);
                Rectangle dst = new(
                    MathF.Round(penX + glyph.OffsetX * invScale),
                    MathF.Round(baselineY + glyph.OffsetY * invScale),
                    glyph.Width * invScale,
                    glyph.Height * invScale);
                Raylib.DrawTexturePro(_atlasTexture, src, dst, Vector2.Zero, 0f, color);
            }

            penX += glyph.AdvanceWidth;
            prevCodepoint = rune.Value;
        }
    }

    public void DrawTextCentered(string? text, Vector2 center, int fontSize, Color color, bool bold = false)
    {
        if (string.IsNullOrEmpty(text))
            return;

        Vector2 size = MeasureText(text, fontSize, bold);
        Vector2 topLeft = new(
            MathF.Round(center.X - size.X * 0.5f),
            MathF.Round(center.Y - size.Y * 0.5f));
        DrawText(text, topLeft, fontSize, color, bold);
    }

    public void DrawTextRight(string? text, Vector2 rightTop, int fontSize, Color color, bool bold = false)
    {
        if (string.IsNullOrEmpty(text))
            return;

        Vector2 size = MeasureText(text, fontSize, bold);
        Vector2 topLeft = new(
            MathF.Round(rightTop.X - size.X),
            MathF.Round(rightTop.Y));
        DrawText(text, topLeft, fontSize, color, bold);
    }

    public Vector2 MeasureText(string? text, int fontSize, bool bold = false)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (string.IsNullOrEmpty(text))
            return Vector2.Zero;

        int size = Math.Clamp(fontSize, MinFontSize, MaxFontSize);
        (_, _, float lineHeight) = _fallbackChain.GetVerticalMetrics(size, bold);

        float maxLineWidth = 0f;
        float currentWidth = 0f;
        int lineCount = 1;
        int prevCodepoint = -1;

        foreach (Rune rune in text.EnumerateRunes())
        {
            if (rune.Value == '\r')
                continue;

            if (rune.Value == '\n')
            {
                if (currentWidth > maxLineWidth)
                    maxLineWidth = currentWidth;
                currentWidth = 0f;
                lineCount++;
                prevCodepoint = -1;
                continue;
            }

            if (prevCodepoint >= 0)
                currentWidth += _fallbackChain.GetKerningAdvance(prevCodepoint, rune.Value, size, bold);

            currentWidth += MeasureRuneAdvance(rune.Value, size, bold);
            prevCodepoint = rune.Value;
        }

        if (currentWidth > maxLineWidth)
            maxLineWidth = currentWidth;

        return new Vector2(maxLineWidth, lineCount * lineHeight);
    }

    public string TruncateWithEllipsis(string? text, int fontSize, float maxWidth, bool bold = false)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (string.IsNullOrEmpty(text) || maxWidth <= 0f)
            return string.Empty;

        int size = Math.Clamp(fontSize, MinFontSize, MaxFontSize);
        if (MeasureText(text, size, bold).X <= maxWidth)
            return text;

        const string ellipsis = "...";
        float ellipsisWidth = MeasureText(ellipsis, size, bold).X;
        if (ellipsisWidth > maxWidth)
            return string.Empty;

        float limit = maxWidth - ellipsisWidth;
        float acc = 0f;
        int safeUtf16Length = 0;
        int prevCodepoint = -1;

        foreach (Rune rune in text.EnumerateRunes())
        {
            if (rune.Value == '\r' || rune.Value == '\n')
                break;

            float kern = prevCodepoint >= 0 ? _fallbackChain.GetKerningAdvance(prevCodepoint, rune.Value, size, bold) : 0f;
            float adv = kern + MeasureRuneAdvance(rune.Value, size, bold);
            if (acc + adv > limit)
                break;

            acc += adv;
            safeUtf16Length += rune.Utf16SequenceLength;
            prevCodepoint = rune.Value;
        }

        return string.Concat(text.AsSpan(0, safeUtf16Length), ellipsis);
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _glyphCache.Clear();
        if (_atlasTexture.Id != 0)
            Raylib.UnloadTexture(_atlasTexture);
        _fallbackChain.Dispose();
    }

    private float MeasureRuneAdvance(int codepoint, int size, bool bold)
    {
        var key = new GlyphKey(codepoint, size, bold);
        if (_glyphCache.TryGetValue(key, out CachedGlyph cached))
            return cached.AdvanceWidth;

        int resolved = ResolveCodepointWithFallback(codepoint, bold);
        if (resolved >= 0 && _fallbackChain.TryGetAdvance(resolved, size, bold, out float adv))
            return adv;

        return size * 0.5f;
    }

    private CachedGlyph GetOrUploadGlyph(int codepoint, int size, bool bold)
    {
        var key = new GlyphKey(codepoint, size, bold);
        if (_glyphCache.TryGetValue(key, out CachedGlyph cached))
            return cached;

        int resolved = ResolveCodepointWithFallback(codepoint, bold);
        GlyphBitmap? bmp = resolved >= 0 ? _fallbackChain.RasterizeGlyph(resolved, size, bold, RasterScale) : null;
        if (bmp is null)
        {
            var fallback = new CachedGlyph(0, 0, 0, 0, 0, 0, size * 0.5f);
            _glyphCache[key] = fallback;
            return fallback;
        }

        if (bmp.Width <= 0 || bmp.Height <= 0)
        {
            var empty = new CachedGlyph(0, 0, 0, 0, bmp.OffsetX, bmp.OffsetY, bmp.AdvanceWidth);
            _glyphCache[key] = empty;
            return empty;
        }

        if (bmp.Width + GlyphPadding * 2 > AtlasSize || bmp.Height + GlyphPadding * 2 > AtlasSize)
        {
            var oversized = new CachedGlyph(0, 0, 0, 0, bmp.OffsetX, bmp.OffsetY, bmp.AdvanceWidth);
            _glyphCache[key] = oversized;
            return oversized;
        }

        if (_shelfX + bmp.Width + GlyphPadding > AtlasSize)
        {
            _shelfX = GlyphPadding;
            _shelfY += _shelfHeight + GlyphPadding;
            _shelfHeight = 0;
        }

        if (_shelfY + bmp.Height + GlyphPadding > AtlasSize)
        {
            ResetAtlas();
        }

        int atlasX = _shelfX;
        int atlasY = _shelfY;
        _shelfX += bmp.Width + GlyphPadding;
        if (bmp.Height > _shelfHeight)
            _shelfHeight = bmp.Height;

        UploadBitmap(atlasX, atlasY, bmp);

        var entry = new CachedGlyph(atlasX, atlasY, bmp.Width, bmp.Height, bmp.OffsetX, bmp.OffsetY, bmp.AdvanceWidth);
        _glyphCache[key] = entry;
        return entry;
    }

    private int ResolveCodepointWithFallback(int codepoint, bool bold)
    {
        if (_fallbackChain.CanResolveCodepoint(codepoint, bold))
            return codepoint;

        if (_fallbackChain.CanResolveCodepoint('\uFFFD', bold))
            return '\uFFFD';

        if (_fallbackChain.CanResolveCodepoint('?', bold))
            return '?';

        return -1;
    }

    private void UploadBitmap(int atlasX, int atlasY, GlyphBitmap bmp)
    {
        int pixelCount = bmp.Width * bmp.Height;
        int byteCount = pixelCount * 4;
        if (_uploadScratch.Length < byteCount)
            _uploadScratch = new byte[Math.Max(byteCount, _uploadScratch.Length * 2)];

        byte[] alpha = bmp.AlphaPixels;
        for (int i = 0; i < pixelCount; i++)
        {
            int o = i * 4;
            _uploadScratch[o] = 255;
            _uploadScratch[o + 1] = 255;
            _uploadScratch[o + 2] = 255;
            _uploadScratch[o + 3] = alpha[i];
        }

        Raylib.UpdateTextureRec(
            _atlasTexture,
            new Rectangle(atlasX, atlasY, bmp.Width, bmp.Height),
            new ReadOnlySpan<byte>(_uploadScratch, 0, byteCount));
    }

    private void ResetAtlas()
    {
        Rlgl.DrawRenderBatchActive();
        _glyphCache.Clear();
        _shelfX = GlyphPadding;
        _shelfY = GlyphPadding;
        _shelfHeight = 0;

        if (_atlasTexture.Id != 0)
            Raylib.UnloadTexture(_atlasTexture);
        _atlasTexture = CreateBlankAtlas();
    }

    private static Texture2D CreateBlankAtlas()
    {
        Image blank = Raylib.GenImageColor(AtlasSize, AtlasSize, new Color(255, 255, 255, 0));
        Texture2D tex = Raylib.LoadTextureFromImage(blank);
        Raylib.UnloadImage(blank);
        Raylib.SetTextureFilter(tex, TextureFilter.Point);
        Raylib.SetTextureWrap(tex, TextureWrap.Clamp);
        return tex;
    }

    private readonly record struct GlyphKey(int Codepoint, int PixelHeight, bool Bold);

    private readonly record struct CachedGlyph(
        int AtlasX,
        int AtlasY,
        int Width,
        int Height,
        int OffsetX,
        int OffsetY,
        float AdvanceWidth);
}
