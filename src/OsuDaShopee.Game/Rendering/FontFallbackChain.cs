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
                ["segoeui.ttf"],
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

        float scale = StbTrueType.stbtt_ScaleForPixelHeight(face.Info, height);
        int adv = 0;
        int lsb = 0;
        StbTrueType.stbtt_GetCodepointHMetrics(face.Info, codepoint, &adv, &lsb);
        advanceWidth = adv * scale;
        return true;
    }

    public (float Ascent, float Descent, float LineHeight) GetVerticalMetrics(int pixelHeight, bool bold = false)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        int height = Math.Clamp(pixelHeight, 6, 256);
        List<FontFace> chain = bold ? _boldFaces : _regularFaces;
        if (chain.Count == 0)
            return (height * 0.80f, -height * 0.20f, height * 1.25f);

        FontFace primary = chain[0];
        float scale = StbTrueType.stbtt_ScaleForPixelHeight(primary.Info, height);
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

    public GlyphBitmap? RasterizeGlyph(int codepoint, int pixelHeight, bool bold = false)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (codepoint < 0)
            return null;

        int height = Math.Clamp(pixelHeight, 6, 256);
        FontFace? face = FindFaceForCodepoint(codepoint, bold);
        if (face is null)
            return null;

        float scale = StbTrueType.stbtt_ScaleForPixelHeight(face.Info, height);
        int adv = 0;
        int lsb = 0;
        StbTrueType.stbtt_GetCodepointHMetrics(face.Info, codepoint, &adv, &lsb);

        int x0 = 0, y0 = 0, x1 = 0, y1 = 0;
        StbTrueType.stbtt_GetCodepointBitmapBox(face.Info, codepoint, scale, scale, &x0, &y0, &x1, &y1);

        int w = x1 - x0;
        int h = y1 - y0;
        float advancePx = adv * scale;
        float lsbPx = lsb * scale;

        if (w <= 0 || h <= 0)
            return new GlyphBitmap(codepoint, 0, 0, x0, y0, advancePx, lsbPx, Array.Empty<byte>());

        byte[] pixels = new byte[w * h];
        fixed (byte* outPtr = pixels)
        {
            StbTrueType.stbtt_MakeCodepointBitmap(face.Info, outPtr, w, h, w, scale, scale, codepoint);
        }

        return new GlyphBitmap(codepoint, w, h, x0, y0, advancePx, lsbPx, pixels);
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
