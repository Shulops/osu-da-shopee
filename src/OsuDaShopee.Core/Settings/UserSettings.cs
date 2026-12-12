using System.Text.Json;
using System.Text.Json.Serialization;
using OsuDaShopee.Core.Gameplay;

namespace OsuDaShopee.Core.Settings;

public enum VisualThemeId
{
    NeonGlass,
    FrutigerAero,
    MonochromeDark,
    MonochromeLight
}

public enum FpsCapMode
{
    Fps144,
    Fps240,
    Fps360,
    VSync,
    Uncapped
}

public enum DisplayMode
{
    BorderlessFullscreen,
    Windowed1080p,
    Windowed720p
}

/// <summary>
/// Persisted user configuration with range clamping and safe fallback defaults.
/// </summary>
public sealed class UserSettings
{
    private const int DefaultKey1 = 90;
    private const int DefaultKey2 = 88;
    private const int DefaultPauseKey = 256;
    private const int DefaultRetryKey = 96;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private float _mouseSensitivity = 1.0f;
    private float _masterVolume = 0.85f;
    private float _musicVolume = 0.80f;
    private float _sfxVolume = 0.90f;
    private double _globalAudioOffsetMs;
    private float _backgroundDim = 0.75f;
    private float _cursorSize = 1.0f;
    private float _playbackSpeed = 1.0f;
    private float _parallaxIntensity = 1.0f;
    private float _approachRateOverride;

    public VisualThemeId Theme { get; set; } = VisualThemeId.NeonGlass;
    public bool RawInputEnabled { get; set; } = true;

    public float MouseSensitivity
    {
        get => _mouseSensitivity;
        set => _mouseSensitivity = ClampFinite(value, 0.4f, 3.0f, 1.0f);
    }

    public bool DisableMouseButtonsInGameplay { get; set; }
    public int Key1 { get; set; } = DefaultKey1;
    public int Key2 { get; set; } = DefaultKey2;
    public int PauseKey { get; set; } = DefaultPauseKey;
    public int RetryKey { get; set; } = DefaultRetryKey;

    public float MasterVolume
    {
        get => _masterVolume;
        set => _masterVolume = ClampFinite(value, 0.0f, 1.0f, 0.85f);
    }

    public float MusicVolume
    {
        get => _musicVolume;
        set => _musicVolume = ClampFinite(value, 0.0f, 1.0f, 0.80f);
    }

    public float SfxVolume
    {
        get => _sfxVolume;
        set => _sfxVolume = ClampFinite(value, 0.0f, 1.0f, 0.90f);
    }

    public double GlobalAudioOffsetMs
    {
        get => _globalAudioOffsetMs;
        set => _globalAudioOffsetMs = ClampFinite(value, -150.0, 150.0, 0.0);
    }

    public float BackgroundDim
    {
        get => _backgroundDim;
        set => _backgroundDim = ClampFinite(value, 0.0f, 1.0f, 0.75f);
    }

    public FpsCapMode FpsCap { get; set; } = FpsCapMode.Fps240;
    public DisplayMode DisplayMode { get; set; } = DisplayMode.BorderlessFullscreen;
    public string ActiveSkinId { get; set; } = string.Empty;

    public float CursorSize
    {
        get => _cursorSize;
        set => _cursorSize = ClampFinite(value, 0.5f, 2.0f, 1.0f);
    }

    public bool CursorTrailEnabled { get; set; } = true;
    public bool NoFailEnabled { get; set; }
    public bool AutoplayEnabled { get; set; }
    public GameplayMods ActiveMods { get; set; } = GameplayMods.None;

    public float PlaybackSpeed
    {
        get => _playbackSpeed;
        set => _playbackSpeed = ClampFinite(value, 0.50f, 4.00f, 1.00f);
    }

    /// <summary>
    /// Cursor-driven parallax intensity multiplier for menu backgrounds and HUD layers (0.0 = off, 1.0 = default, 2.0 = strong).
    /// </summary>
    public float ParallaxIntensity
    {
        get => _parallaxIntensity;
        set => _parallaxIntensity = ClampFinite(value, 0.0f, 2.0f, 1.0f);
    }

    /// <summary>
    /// Optional Approach Rate (AR) override. 0.0 means Automatic (uses each beatmap's native AR);
    /// values above 0 are clamped to [4.0, 10.0] and applied live in gameplay and song select.
    /// </summary>
    public float ApproachRateOverride
    {
        get => _approachRateOverride;
        set => _approachRateOverride = SanitizeApproachRateOverride(value);
    }

    public float ResolveEffectiveAr(float beatmapAr)
    {
        float safeMapAr = float.IsFinite(beatmapAr) ? System.Math.Clamp(beatmapAr, 0.0f, 10.0f) : 7.5f;
        return _approachRateOverride > 0.05f ? _approachRateOverride : safeMapAr;
    }

    public string ToJson()
    {
        Normalize();
        return JsonSerializer.Serialize(this, JsonOptions);
    }

    public static UserSettings FromJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return new UserSettings();

        try
        {
            UserSettings? parsed = JsonSerializer.Deserialize<UserSettings>(json, JsonOptions);
            if (parsed is null)
                return new UserSettings();

            parsed.Normalize();
            return parsed;
        }
        catch (JsonException)
        {
            return new UserSettings();
        }
    }

    private void Normalize()
    {
        if (!Enum.IsDefined(Theme))
            Theme = VisualThemeId.NeonGlass;

        if (!Enum.IsDefined(FpsCap))
            FpsCap = FpsCapMode.Fps240;

        if (!Enum.IsDefined(DisplayMode))
            DisplayMode = DisplayMode.BorderlessFullscreen;
        ActiveSkinId = string.IsNullOrWhiteSpace(ActiveSkinId) ? string.Empty : Path.GetFileName(ActiveSkinId.Trim());

        MouseSensitivity = _mouseSensitivity;
        MasterVolume = _masterVolume;
        MusicVolume = _musicVolume;
        SfxVolume = _sfxVolume;
        GlobalAudioOffsetMs = _globalAudioOffsetMs;
        BackgroundDim = _backgroundDim;
        CursorSize = _cursorSize;
        PlaybackSpeed = _playbackSpeed;
        ParallaxIntensity = _parallaxIntensity;
        ApproachRateOverride = _approachRateOverride;
        ActiveMods = ModHelper.Normalize(ActiveMods);

        if (Key1 <= 0) Key1 = DefaultKey1;
        if (Key2 <= 0) Key2 = DefaultKey2;
        if (PauseKey <= 0) PauseKey = DefaultPauseKey;
        if (RetryKey <= 0) RetryKey = DefaultRetryKey;
    }

    private static float ClampFinite(float value, float min, float max, float fallback)
    {
        if (!float.IsFinite(value))
            return fallback;

        return System.Math.Clamp(value, min, max);
    }

    private static double ClampFinite(double value, double min, double max, double fallback)
    {
        if (!double.IsFinite(value))
            return fallback;

        return System.Math.Clamp(value, min, max);
    }

    private static float SanitizeApproachRateOverride(float value)
    {
        if (!float.IsFinite(value) || value <= 0.05f)
            return 0.0f;

        return System.Math.Clamp(value, 4.0f, 10.0f);
    }
}
