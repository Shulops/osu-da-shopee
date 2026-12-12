using System.Runtime.InteropServices;
using StbTrueTypeSharp;

namespace OsuDaShopee.Game.Rendering;

public sealed record GlyphBitmap(
    int Codepoint,
    int Width,
    int Height,
    int OffsetX,
    int OffsetY,
    float AdvanceWidth,
    float LeftSideBearing,
    byte[] AlphaPixels);

/// <summary>
/// Pure <see cref="StbTrueTypeSharp"/> font fallback chain supporting Windows TTF and TTC font
/// collections for Latin, Portuguese accents, symbols (e.g. '★'), Japanese, Korean, and Chinese.
/// </summary>
public sealed unsafe class FontFallbackChain : IDisposable
{
    private readonly List<GCHandle> _pinnedBuffers = new();
    private readonly List<FontFace> _regularFaces = new();
    private readonly List<FontFace> _boldFaces = new();
    private bool _disposed;

    public FontFallbackChain(string? fontsDirectory = null)
    {
        string dir = ResolveFontsDirectory(fontsDirectory);
        var loadedByPath = new Dictionary<string, LoadedFontData>(StringComparer.OrdinalIgnoreCase);

        LoadChain(
            dir,
            loadedByPath,
            _regularFaces,
            [
                ["seguisb.ttf", "segoeui.ttf"],
                ["seguisym.ttf"],
                ["YuGothM.ttc", "yugothm.ttc", "meiryo.ttc", "msgothic.ttc"],
                ["malgun.ttf"],
                ["msyh.ttc", "simsun.ttc"],
                ["arial.ttf"]
            ]);

        LoadChain(
            dir,
            loadedByPath,
            _boldFaces,
            [
                ["segoeuib.ttf"],
                ["seguisym.ttf"],
                ["YuGothB.ttc", "yugothb.ttc", "meiryob.ttc", "msgothic.ttc"],
                ["malgunbd.ttf"],
                ["msyhbd.ttc", "simsun.ttc"],
                ["arialbd.ttf"]
            ]);

        if (_boldFaces.Count == 0 && _regularFaces.Count > 0)
            _boldFaces.AddRange(_regularFaces);
    }

    public int RegularFaceCount => _regularFaces.Count;
    public int BoldFaceCount => _boldFaces.Count;

    public bool CanResolveCodepoint(int codepoint, bool bold = false)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (codepoint < 0)
            return false;

        return FindFaceForCodepoint(codepoint, bold) is not null;
    }

    public bool TryGetAdvance(int codepoint, int pixelHeight, bool bold, out float advanceWidth)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        int height = Math.Clamp(pixelHeight, 6, 256);
        FontFace? face = FindFaceForCodepoint(codepoint, bold);
        if (face is null)
        {
            advanceWidth = 0f;
            return false;
        }

        float scale = ComputeFontScale(face.Info, height);
        int adv = 0;
        int lsb = 0;
        StbTrueType.stbtt_GetCodepointHMetrics(face.Info, codepoint, &adv, &lsb);
        advanceWidth = adv * scale;
        return true;
    }

    public float GetKerningAdvance(int prevCodepoint, int nextCodepoint, int pixelHeight, bool bold = false)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (prevCodepoint < 0 || nextCodepoint < 0)
            return 0f;

        int height = Math.Clamp(pixelHeight, 6, 256);
        FontFace? face1 = FindFaceForCodepoint(prevCodepoint, bold);
        if (face1 is null)
            return 0f;
        FontFace? face2 = FindFaceForCodepoint(nextCodepoint, bold);
        if (!ReferenceEquals(face1, face2))
            return 0f;

        int kern = StbTrueType.stbtt_GetCodepointKernAdvance(face1.Info, prevCodepoint, nextCodepoint);
        if (kern == 0)
            return 0f;

        return kern * ComputeFontScale(face1.Info, height);
    }

    public (float Ascent, float Descent, float LineHeight) GetVerticalMetrics(int pixelHeight, bool bold = false)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        int height = Math.Clamp(pixelHeight, 6, 256);
        List<FontFace> chain = bold ? _boldFaces : _regularFaces;
        if (chain.Count == 0)
            return (height * 0.80f, -height * 0.20f, height * 1.25f);

        FontFace primary = chain[0];
        float scale = ComputeFontScale(primary.Info, height);
        int ascent = 0;
        int descent = 0;
        int lineGap = 0;
        StbTrueType.stbtt_GetFontVMetrics(primary.Info, &ascent, &descent, &lineGap);

        float ascPx = ascent * scale;
        float descPx = descent * scale;
        float lineHeightPx = (ascent - descent + lineGap) * scale;
        if (lineHeightPx < height * 0.9f)
            lineHeightPx = height * 1.2f;

        return (ascPx, descPx, lineHeightPx);
    }

    public GlyphBitmap? RasterizeGlyph(int codepoint, int pixelHeight, bool bold = false, int rasterScale = 1)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (codepoint < 0)
            return null;

        int height = Math.Clamp(pixelHeight, 6, 256);
        int outScale = Math.Clamp(rasterScale, 1, 4);
        FontFace? face = FindFaceForCodepoint(codepoint, bold);
        if (face is null)
            return null;

        float logicalScale = ComputeFontScale(face.Info, height);
        int adv = 0;
        int lsb = 0;
        StbTrueType.stbtt_GetCodepointHMetrics(face.Info, codepoint, &adv, &lsb);

        float advancePx = adv * logicalScale;
        float lsbPx = lsb * logicalScale;

        // 4x4 CPU supersampling (16 samples/pixel) for razor-crisp 1:1 UI glyphs with silky anti-aliased curves
        int ss = height <= 44 ? 4 : 2;
        float renderScale = logicalScale * outScale * ss;

        int sx0 = 0, sy0 = 0, sx1 = 0, sy1 = 0;
        StbTrueType.stbtt_GetCodepointBitmapBox(face.Info, codepoint, renderScale, renderScale, &sx0, &sy0, &sx1, &sy1);

        int sw = sx1 - sx0;
        int sh = sy1 - sy0;

        if (sw <= 0 || sh <= 0)
            return new GlyphBitmap(codepoint, 0, 0, sx0 / ss, sy0 / ss, advancePx, lsbPx, Array.Empty<byte>());

        // Align bounding box to multiples of ss so downsampling preserves exact baseline/origin registration
        int padLeft = ((sx0 % ss) + ss) % ss;
        int padTop = ((sy0 % ss) + ss) % ss;
        int alignedSx0 = sx0 - padLeft;
        int alignedSy0 = sy0 - padTop;
        int w = (sw + padLeft + ss - 1) / ss;
        int h = (sh + padTop + ss - 1) / ss;

        byte[] hiRes = new byte[sw * sh];
        fixed (byte* outPtr = hiRes)
        {
            StbTrueType.stbtt_MakeCodepointBitmap(face.Info, outPtr, sw, sh, sw, renderScale, renderScale, codepoint);
        }

        // Downsample ss x ss -> 1 with optical sRGB stem-darkening gamma calibrated for dark osu!lazer UI surfaces
        float gamma = height <= 15 ? 0.68f : (height <= 22 ? 0.74f : (height <= 36 ? 0.80f : 0.88f));
        float invDenom = 1f / (255f * ss * ss);
        byte[] pixels = new byte[w * h];
        for (int y = 0; y < h; y++)
        {
            int syBase = y * ss - padTop;
            for (int x = 0; x < w; x++)
            {
                int sxBase = x * ss - padLeft;
                int sum = 0;
                for (int dy = 0; dy < ss; dy++)
                {
                    int sy = syBase + dy;
                    if ((uint)sy >= (uint)sh)
                        continue;
                    int row = sy * sw;
                    for (int dx = 0; dx < ss; dx++)
                    {
                        int sx = sxBase + dx;
                        if ((uint)sx < (uint)sw)
                            sum += hiRes[row + sx];
                    }
                }

                if (sum <= 0)
                {
                    pixels[y * w + x] = 0;
                }
                else
                {
                    float norm = Math.Clamp(sum * invDenom, 0f, 1f);
                    float sharpened = MathF.Pow(norm, gamma);
                    // Gentle contrast crispness for small UI text so stems look razor-sharp instead of fuzzy
                    if (height <= 20 && sharpened > 0.08f && sharpened < 0.94f)
                        sharpened = Math.Clamp((sharpened - 0.5f) * 1.12f + 0.5f, 0f, 1f);
                    pixels[y * w + x] = (byte)Math.Clamp((int)MathF.Round(sharpened * 255f), 0, 255);
                }
            }
        }

        return new GlyphBitmap(codepoint, w, h, alignedSx0 / ss, alignedSy0 / ss, advancePx, lsbPx, pixels);
    }

    private static float ComputeFontScale(StbTrueType.stbtt_fontinfo info, int pixelHeight)
    {
        // stbtt_ScaleForPixelHeight shrinks Segoe UI by ~25% due to tall internal ascent+descent metrics.
        // ScaleForMappingEmToPixels * 0.88 matches native Windows/CSS typography legibility cleanly.
        float emScale = StbTrueType.stbtt_ScaleForMappingEmToPixels(info, pixelHeight * 0.88f);
        if (float.IsFinite(emScale) && emScale > 0f)
            return emScale;
        return StbTrueType.stbtt_ScaleForPixelHeight(info, pixelHeight);
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _regularFaces.Clear();
        _boldFaces.Clear();

        for (int i = 0; i < _pinnedBuffers.Count; i++)
        {
            if (_pinnedBuffers[i].IsAllocated)
                _pinnedBuffers[i].Free();
        }
        _pinnedBuffers.Clear();
    }

    private FontFace? FindFaceForCodepoint(int codepoint, bool bold)
    {
        List<FontFace> chain = bold ? _boldFaces : _regularFaces;
        for (int i = 0; i < chain.Count; i++)
        {
            FontFace face = chain[i];
            if (StbTrueType.stbtt_FindGlyphIndex(face.Info, codepoint) != 0)
                return face;
        }

        return null;
    }

    private void LoadChain(
        string fontsDir,
        Dictionary<string, LoadedFontData> cache,
        List<FontFace> targetChain,
        string[][] candidateGroups)
    {
        for (int g = 0; g < candidateGroups.Length; g++)
        {
            string[] candidates = candidateGroups[g];
            for (int c = 0; c < candidates.Length; c++)
            {
                string path = Path.Combine(fontsDir, candidates[c]);
                if (!File.Exists(path))
                    continue;

                if (!cache.TryGetValue(path, out LoadedFontData? loaded))
                {
                    loaded = TryLoadFontFile(path);
                    if (loaded is null)
                        continue;

                    cache[path] = loaded;
                    _pinnedBuffers.Add(loaded.Handle);
                }

                targetChain.Add(loaded.Face);
                break;
            }
        }
    }

    private static LoadedFontData? TryLoadFontFile(string path)
    {
        byte[] bytes;
        try
        {
            bytes = File.ReadAllBytes(path);
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }

        if (bytes.Length < 12)
            return null;

        GCHandle handle = GCHandle.Alloc(bytes, GCHandleType.Pinned);
        try
        {
            byte* ptr = (byte*)handle.AddrOfPinnedObject();
            int offset = StbTrueType.stbtt_GetFontOffsetForIndex(ptr, 0);
            if (offset < 0)
                offset = 0;

            var info = new StbTrueType.stbtt_fontinfo();
            if (StbTrueType.stbtt_InitFont(info, ptr, offset) == 0)
            {
                handle.Free();
                return null;
            }

            return new LoadedFontData(handle, new FontFace(info));
        }
        catch
        {
            if (handle.IsAllocated)
                handle.Free();
            return null;
        }
    }

    private static string ResolveFontsDirectory(string? overrideDir)
    {
        if (!string.IsNullOrWhiteSpace(overrideDir))
            return overrideDir;

        string winFonts = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
        if (!string.IsNullOrWhiteSpace(winFonts) && Directory.Exists(winFonts))
            return winFonts;

        string winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (!string.IsNullOrWhiteSpace(winDir))
            return Path.Combine(winDir, "Fonts");

        return @"C:\Windows\Fonts";
    }

    private sealed class FontFace(StbTrueType.stbtt_fontinfo info)
    {
        public StbTrueType.stbtt_fontinfo Info { get; } = info;
    }

    private sealed class LoadedFontData(GCHandle handle, FontFace face)
    {
        public GCHandle Handle { get; } = handle;
        public FontFace Face { get; } = face;
    }
}
