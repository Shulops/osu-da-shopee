using System.Numerics;
using OsuDaShopee.Audio;
using OsuDaShopee.Core.Skins;
using Raylib_cs;

namespace OsuDaShopee.Game.Rendering;

public readonly record struct SkinSprite(
    Texture2D Texture,
    bool Is2x,
    bool IsBlank)
{
    public bool IsLoaded => Texture.Id != 0;
    public float LogicalWidth => Is2x ? Texture.Width * 0.5f : Texture.Width;
    public float LogicalHeight => Is2x ? Texture.Height * 0.5f : Texture.Height;
}

/// <summary>
/// Manages installed osu! skins (.osk / skin folders), GPU sprite loading with @2x HD support,
/// skin.ini color/layout rules, and live audio hitsound reloading.
/// </summary>
public sealed class OsuSkinManager : IDisposable
{
    private readonly OsuSkinStore _store;
    private readonly AudioEngine _audio;
    private readonly SliderRenderer _sliders;
    private readonly string _defaultSkinDir;
    private readonly List<Texture2D> _ownedTextures = new();
    private List<InstalledSkinInfo> _installedSkins = new();
    private bool _disposed;

    public OsuSkinManager(
        OsuSkinStore store,
        AudioEngine audio,
        SliderRenderer sliders,
        string defaultSkinDir)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(audio);
        ArgumentNullException.ThrowIfNull(sliders);

        _store = store;
        _audio = audio;
        _sliders = sliders;
        _defaultSkinDir = defaultSkinDir;
        RefreshInstalledSkins();
    }

    public InstalledSkinInfo? ActiveSkin { get; private set; }
    public OsuSkinIni ActiveIni => ActiveSkin?.Ini ?? DefaultIni;
    public IReadOnlyList<InstalledSkinInfo> InstalledSkins => _installedSkins;
    public bool HasActiveCustomSkin => ActiveSkin is not null;
    public string ActiveDisplayName => ActiveSkin?.DisplayName ?? "Padrão (Tema do Jogo)";

    public SkinSprite? Cursor { get; private set; }
    public SkinSprite? CursorTrail { get; private set; }
    public SkinSprite? CursorMiddle { get; private set; }
    public SkinSprite? HitCircle { get; private set; }
    public SkinSprite? HitCircleOverlay { get; private set; }
    public SkinSprite? ApproachCircle { get; private set; }
    public SkinSprite? SliderBall { get; private set; }
    public SkinSprite? SliderFollowCircle { get; private set; }
    public SkinSprite? ReverseArrow { get; private set; }
    public SkinSprite? SliderScorePoint { get; private set; }
    public SkinSprite? Hit300 { get; private set; }
    public SkinSprite? Hit100 { get; private set; }
    public SkinSprite? Hit50 { get; private set; }
    public SkinSprite? Hit0 { get; private set; }
    public SkinSprite?[] Digits { get; } = new SkinSprite?[10];
    public bool HasAllDigits { get; private set; }

    private static readonly OsuSkinIni DefaultIni = new();

    public void RefreshInstalledSkins()
    {
        _installedSkins = _store.LoadInstalledSkins();
    }

    public bool ActivateSkin(string? skinId)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        UnloadAllTextures();

        RefreshInstalledSkins();
        if (string.IsNullOrWhiteSpace(skinId))
        {
            ActiveSkin = null;
            _audio.ReloadSkinHitsounds(activeSkinDir: null, defaultSkinDir: _defaultSkinDir);
            _sliders.InvalidateAll();
            return true;
        }

        InstalledSkinInfo? info = _store.FindById(skinId);
        if (info is null)
        {
            ActiveSkin = null;
            _audio.ReloadSkinHitsounds(activeSkinDir: null, defaultSkinDir: _defaultSkinDir);
            _sliders.InvalidateAll();
            return false;
        }

        ActiveSkin = info;
        LoadTexturesFromFolder(info.FolderPath, info.Ini);
        _audio.ReloadSkinHitsounds(activeSkinDir: info.FolderPath, defaultSkinDir: _defaultSkinDir);
        _sliders.InvalidateAll();
        return true;
    }

    public InstalledSkinInfo ImportAndActivate(string fileOrFolderPath)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(fileOrFolderPath);

        InstalledSkinInfo imported = Directory.Exists(fileOrFolderPath)
            || Path.GetFileName(fileOrFolderPath).Equals("skin.ini", StringComparison.OrdinalIgnoreCase)
            ? _store.ImportSkinFolder(fileOrFolderPath)
            : _store.ImportOsk(fileOrFolderPath);

        ActivateSkin(imported.SkinId);
        return imported;
    }

    public Color GetComboColor(int comboColorIndex, UiTheme theme)
    {
        List<RgbColor> custom = ActiveIni.ComboColors;
        if (custom.Count > 0)
        {
            int idx = ((comboColorIndex % custom.Count) + custom.Count) % custom.Count;
            RgbColor c = custom[idx];
            return new Color(c.R, c.G, c.B, (byte)255);
        }

        return theme.GetComboColor(comboColorIndex);
    }

    public Color? GetSliderBorderOverride()
    {
        if (ActiveIni.SliderBorder is RgbColor b)
            return new Color(b.R, b.G, b.B, (byte)255);
        return null;
    }

    public Color GetSliderBodyColor(Color comboColor)
    {
        if (ActiveIni.SliderTrackOverride is RgbColor t)
            return new Color(t.R, t.G, t.B, (byte)255);
        return comboColor;
    }

    public void DrawSpriteCentered(
        SkinSprite sprite,
        Vector2 center,
        float targetWidth,
        float targetHeight,
        float rotationDeg,
        Color tint)
    {
        if (!sprite.IsLoaded || sprite.IsBlank || targetWidth <= 0.5f || targetHeight <= 0.5f)
            return;

        Rectangle src = new(0f, 0f, sprite.Texture.Width, sprite.Texture.Height);
        Rectangle dst = new(center.X, center.Y, targetWidth, targetHeight);
        Vector2 origin = new(targetWidth * 0.5f, targetHeight * 0.5f);
        Raylib.DrawTexturePro(sprite.Texture, src, dst, origin, rotationDeg, tint);
    }

    public bool TryDrawComboNumber(Vector2 center, float circleRadiusScreen, int comboNumber, float alpha)
    {
        if (!HasAllDigits || alpha <= 0.004f)
            return false;

        int num = Math.Max(0, comboNumber);
        Span<int> digits = stackalloc int[10];
        int count = 0;
        if (num == 0)
        {
            digits[count++] = 0;
        }
        else
        {
            while (num > 0 && count < digits.Length)
            {
                digits[count++] = num % 10;
                num /= 10;
            }
            digits[..count].Reverse();
        }

        // Standard osu! hitcircle is 128 logical px diameter (64px radius); scale digits proportionally to circle radius
        float spriteScale = circleRadiusScreen / 64f;
        float overlapPx = ActiveIni.HitCircleOverlap * spriteScale;

        float totalWidth = 0f;
        for (int i = 0; i < count; i++)
        {
            SkinSprite sp = Digits[digits[i]]!.Value;
            totalWidth += sp.LogicalWidth * spriteScale;
            if (i + 1 < count)
                totalWidth -= overlapPx;
        }

        Color tint = UiTheme.WithAlpha(Color.White, alpha);
        float penX = center.X - totalWidth * 0.5f;
        for (int i = 0; i < count; i++)
        {
            SkinSprite sp = Digits[digits[i]]!.Value;
            float w = sp.LogicalWidth * spriteScale;
            float h = sp.LogicalHeight * spriteScale;
            DrawSpriteCentered(sp, new Vector2(penX + w * 0.5f, center.Y), w, h, 0f, tint);
            penX += w - overlapPx;
        }

        return true;
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        UnloadAllTextures();
    }

    private void LoadTexturesFromFolder(string folderPath, OsuSkinIni ini)
    {
        if (!Raylib.IsWindowReady())
            return;

        Cursor = TryLoadSprite(folderPath, "cursor");
        CursorTrail = TryLoadSprite(folderPath, "cursortrail");
        CursorMiddle = TryLoadSprite(folderPath, "cursormiddle");

        HitCircle = TryLoadSprite(folderPath, "hitcircle");
        HitCircleOverlay = TryLoadSprite(folderPath, "hitcircleoverlay");
        ApproachCircle = TryLoadSprite(folderPath, "approachcircle");

        SliderBall = TryLoadSprite(folderPath, "sliderb0") ?? TryLoadSprite(folderPath, "sliderb");
        SliderFollowCircle = TryLoadSprite(folderPath, "sliderfollowcircle");
        ReverseArrow = TryLoadSprite(folderPath, "reversearrow");
        SliderScorePoint = TryLoadSprite(folderPath, "sliderscorepoint");

        Hit300 = TryLoadSprite(folderPath, "hit300") ?? TryLoadSprite(folderPath, "hit300-0");
        Hit100 = TryLoadSprite(folderPath, "hit100") ?? TryLoadSprite(folderPath, "hit100-0");
        Hit50 = TryLoadSprite(folderPath, "hit50") ?? TryLoadSprite(folderPath, "hit50-0");
        Hit0 = TryLoadSprite(folderPath, "hit0") ?? TryLoadSprite(folderPath, "hit0-0");

        string prefix = string.IsNullOrWhiteSpace(ini.HitCirclePrefix) ? "default" : ini.HitCirclePrefix;
        bool allLoaded = true;
        for (int d = 0; d < 10; d++)
        {
            SkinSprite? digit = TryLoadSprite(folderPath, $"{prefix}-{d}");
            if (digit is null && !prefix.Equals("default", StringComparison.OrdinalIgnoreCase))
                digit = TryLoadSprite(folderPath, $"default-{d}");
            Digits[d] = digit;
            if (digit is null)
                allLoaded = false;
        }
        HasAllDigits = allLoaded;
    }

    private SkinSprite? TryLoadSprite(string rootFolder, string relativeBaseName)
    {
        string normalized = relativeBaseName.Replace('\\', '/').TrimStart('/');
        string? path2x = FindFileCaseInsensitive(rootFolder, normalized + "@2x.png");
        string? path1x = path2x is null ? FindFileCaseInsensitive(rootFolder, normalized + ".png") : null;
        string? chosen = path2x ?? path1x;
        bool is2x = path2x is not null;

        if (chosen is null)
            return null;

        try
        {
            Image img = Raylib.LoadImage(chosen);
            if (img.Width <= 0 || img.Height <= 0)
            {
                Raylib.UnloadImage(img);
                return null;
            }

            bool isBlank = IsImageTransparentBlank(img);
            Texture2D tex = Raylib.LoadTextureFromImage(img);
            Raylib.UnloadImage(img);

            if (tex.Id == 0)
                return null;

            Raylib.GenTextureMipmaps(ref tex);
            Raylib.SetTextureFilter(tex, TextureFilter.Trilinear);
            Raylib.SetTextureWrap(tex, TextureWrap.Clamp);
            _ownedTextures.Add(tex);
            return new SkinSprite(tex, is2x, isBlank);
        }
        catch
        {
            return null;
        }
    }

    private static unsafe bool IsImageTransparentBlank(Image img)
    {
        // Many pro osu! skins include a 1x1 transparent hit300.png intentionally to hide 300 popups.
        if (img.Width <= 4 && img.Height <= 4)
        {
            Color* pixels = Raylib.LoadImageColors(img);
            if (pixels == null)
                return false;
            try
            {
                int total = img.Width * img.Height;
                for (int i = 0; i < total; i++)
                {
                    if (pixels[i].A > 2)
                        return false;
                }
                return true;
            }
            finally
            {
                Raylib.UnloadImageColors(pixels);
            }
        }
        return false;
    }

    private static string? FindFileCaseInsensitive(string rootFolder, string relPath)
    {
        string direct = Path.Combine(rootFolder, relPath.Replace('/', Path.DirectorySeparatorChar));
        if (File.Exists(direct))
            return direct;

        try
        {
            string? subDir = Path.GetDirectoryName(direct);
            string fileName = Path.GetFileName(direct);
            if (string.IsNullOrWhiteSpace(subDir) || !Directory.Exists(subDir))
                return null;

            return Directory.GetFiles(subDir)
                .FirstOrDefault(f => Path.GetFileName(f).Equals(fileName, StringComparison.OrdinalIgnoreCase));
        }
        catch
        {
            return null;
        }
    }

    private void UnloadAllTextures()
    {
        if (Raylib.IsWindowReady())
        {
            foreach (Texture2D tex in _ownedTextures)
            {
                if (tex.Id != 0)
                    Raylib.UnloadTexture(tex);
            }
        }

        _ownedTextures.Clear();
        Cursor = null;
        CursorTrail = null;
        CursorMiddle = null;
        HitCircle = null;
        HitCircleOverlay = null;
        ApproachCircle = null;
        SliderBall = null;
        SliderFollowCircle = null;
        ReverseArrow = null;
        SliderScorePoint = null;
        Hit300 = null;
        Hit100 = null;
        Hit50 = null;
        Hit0 = null;
        Array.Clear(Digits);
        HasAllDigits = false;
    }
}
