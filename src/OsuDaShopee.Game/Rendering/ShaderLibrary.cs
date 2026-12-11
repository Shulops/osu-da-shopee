using System.Numerics;
using Raylib_cs;

namespace OsuDaShopee.Game.Rendering;

/// <summary>
/// Compiles and caches GLSL 330 shaders via <see cref="Raylib.LoadShaderFromMemory(string?, string?)"/>
/// along with pre-resolved uniform locations and a shared 1x1 white quad texture.
/// </summary>
public sealed class ShaderLibrary : IDisposable
{
    public const float SdfCircleRadiusNorm = 0.80f;
    public const float SdfCircleQuadScale = 1.0f / SdfCircleRadiusNorm;
    public const float SdfRingRadiusNorm = 0.84f;
    public const float SdfRingQuadScale = 1.0f / SdfRingRadiusNorm;

    public const string SdfCircleFragmentSource = """
        #version 330

        in vec2 fragTexCoord;
        in vec4 fragColor;

        uniform vec4 colDiffuse;
        uniform vec4 uBorderColor;
        uniform float uCircleSpan;
        uniform float uGlow;
        uniform float uGlossy;

        out vec4 finalColor;

        void main()
        {
            vec2 p = fragTexCoord * 2.0 - 1.0;
            float dist = length(p);
            float aa = max(fwidth(dist), 0.005);

            vec4 baseCol = fragColor * colDiffuse;
            float span = clamp(uCircleSpan, 0.30, 0.99);
            float borderInner = span * 0.87;
            float innerBevel = span * 0.82;

            float outerMask = 1.0 - smoothstep(span - aa, span + aa, dist);
            float borderMix = smoothstep(borderInner - aa, borderInner + aa, dist);

            float fillT = smoothstep(0.0, borderInner, dist);
            vec3 fillRgb = mix(min(baseCol.rgb * 1.20 + vec3(0.06), vec3(1.0)), baseCol.rgb * 0.72, fillT);
            float innerRim = smoothstep(innerBevel - aa, innerBevel + aa, dist) * (1.0 - borderMix);
            fillRgb = mix(fillRgb, fillRgb * 0.68, innerRim * 0.45);

            if (uGlossy > 0.5)
            {
                float topArch = (1.0 - smoothstep(-0.58, 0.15, p.y))
                    * (1.0 - smoothstep(borderInner * 0.25, borderInner, length(vec2(p.x * 0.85, p.y + 0.16))));
                fillRgb = mix(fillRgb, vec3(1.0), topArch * 0.52);
            }

            vec3 circleRgb = mix(fillRgb, uBorderColor.rgb, borderMix);
            float circleAlpha = mix(0.76, uBorderColor.a, borderMix) * outerMask;

            float glowFalloff = exp(-max(dist - span, 0.0) * 12.0) * (1.0 - smoothstep(0.90, 1.0, dist));
            float glowAlpha = (1.0 - outerMask) * glowFalloff * clamp(uGlow, 0.0, 2.0) * 0.55;

            float combinedAlpha = clamp(circleAlpha + glowAlpha * (1.0 - circleAlpha), 0.0, 1.0);
            vec3 glowRgb = min(baseCol.rgb * 1.15 + vec3(0.08), vec3(1.0));
            vec3 outRgb = mix(glowRgb, circleRgb, circleAlpha / max(combinedAlpha, 1e-4));

            finalColor = vec4(outRgb, combinedAlpha * baseCol.a);
        }
        """;

    public const string SdfRingFragmentSource = """
        #version 330

        in vec2 fragTexCoord;
        in vec4 fragColor;

        uniform vec4 colDiffuse;
        uniform float uRingRadiusNorm;
        uniform float uThickness;
        uniform float uGlow;

        out vec4 finalColor;

        void main()
        {
            vec2 p = fragTexCoord * 2.0 - 1.0;
            float dist = length(p);
            float aa = max(fwidth(dist), 0.005);

            vec4 baseCol = fragColor * colDiffuse;
            float ringR = clamp(uRingRadiusNorm, 0.25, 0.96);
            float halfT = max(uThickness * 0.5, 0.005);
            float d = abs(dist - ringR);

            float coreMask = 1.0 - smoothstep(halfT - aa, halfT + aa, d);
            float glowMask = exp(-max(d - halfT, 0.0) * 16.0) * (1.0 - smoothstep(0.92, 1.0, dist)) * clamp(uGlow, 0.0, 2.0) * 0.52;

            float outAlpha = clamp(max(coreMask, glowMask), 0.0, 1.0);
            vec3 coreRgb = mix(baseCol.rgb, vec3(1.0), 0.22 * coreMask);
            vec3 outRgb = mix(baseCol.rgb, coreRgb, coreMask / max(coreMask + glowMask, 1e-4));

            finalColor = vec4(outRgb, outAlpha * baseCol.a);
        }
        """;

    public const string SliderDepthVertexSource = """
        #version 330

        in vec3 vertexPosition;
        in vec2 vertexTexCoord;
        in vec4 vertexColor;

        out vec2 fragTexCoord;
        out vec4 fragColor;

        uniform mat4 mvp;

        void main()
        {
            fragTexCoord = vertexTexCoord;
            fragColor = vertexColor;
            gl_Position = mvp * vec4(vertexPosition, 1.0);
        }
        """;

    public const string SliderDepthFragmentSource = """
        #version 330

        in vec2 fragTexCoord;
        in vec4 fragColor;

        uniform vec4 colDiffuse;
        uniform vec4 uBorderColor;
        uniform float uBorderStart;
        uniform float uBodyAlpha;
        uniform float uGlossy;

        out vec4 finalColor;

        void main()
        {
            float dist = length(fragTexCoord);
            float aa = max(fwidth(dist), 0.008);
            if (dist > 1.0)
                discard;

            float outerAlpha = 1.0 - smoothstep(1.0 - aa, 1.0, dist);
            if (outerAlpha <= 0.001)
                discard;

            gl_FragDepth = clamp(dist * 0.98 + 0.01, 0.01, 0.99);

            vec4 baseCol = fragColor * colDiffuse;
            float bStart = clamp(uBorderStart, 0.40, 0.96);
            float spineT = clamp(1.0 - dist / bStart, 0.0, 1.0);
            vec3 bodyRgb = mix(baseCol.rgb * 0.72, min(baseCol.rgb * 1.18 + vec3(0.06), vec3(1.0)), pow(spineT, 1.5) * 0.65);

            if (uGlossy > 0.5)
            {
                float sheen = (1.0 - smoothstep(0.0, 0.65, dist)) * 0.34;
                bodyRgb = mix(bodyRgb, vec3(1.0), sheen);
            }

            float borderMask = smoothstep(bStart - aa, bStart + aa, dist);
            vec3 rgb = mix(bodyRgb, uBorderColor.rgb, borderMask);
            float bodyA = clamp(uBodyAlpha * baseCol.a, 0.0, 1.0);
            float borderA = clamp(uBorderColor.a * baseCol.a, 0.0, 1.0);
            float alpha = mix(bodyA, borderA, borderMask) * outerAlpha;

            finalColor = vec4(rgb, alpha);
        }
        """;

    public const string BlurFragmentSource = """
        #version 330

        in vec2 fragTexCoord;
        in vec4 fragColor;

        uniform sampler2D texture0;
        uniform vec4 colDiffuse;
        uniform vec2 uDirection;
        uniform vec2 uResolution;
        uniform float uRadius;

        out vec4 finalColor;

        void main()
        {
            vec2 stepUv = (uDirection * max(uRadius, 0.0)) / max(uResolution, vec2(1.0));
            const float w0 = 0.227026;
            const float w1 = 0.194595;
            const float w2 = 0.121622;
            const float w3 = 0.054054;
            const float w4 = 0.016216;

            vec4 sum = texture(texture0, clamp(fragTexCoord, vec2(0.001), vec2(0.999))) * w0;
            sum += texture(texture0, clamp(fragTexCoord + stepUv * 1.0, vec2(0.001), vec2(0.999))) * w1;
            sum += texture(texture0, clamp(fragTexCoord - stepUv * 1.0, vec2(0.001), vec2(0.999))) * w1;
            sum += texture(texture0, clamp(fragTexCoord + stepUv * 2.0, vec2(0.001), vec2(0.999))) * w2;
            sum += texture(texture0, clamp(fragTexCoord - stepUv * 2.0, vec2(0.001), vec2(0.999))) * w2;
            sum += texture(texture0, clamp(fragTexCoord + stepUv * 3.0, vec2(0.001), vec2(0.999))) * w3;
            sum += texture(texture0, clamp(fragTexCoord - stepUv * 3.0, vec2(0.001), vec2(0.999))) * w3;
            sum += texture(texture0, clamp(fragTexCoord + stepUv * 4.0, vec2(0.001), vec2(0.999))) * w4;
            sum += texture(texture0, clamp(fragTexCoord - stepUv * 4.0, vec2(0.001), vec2(0.999))) * w4;

            finalColor = sum * fragColor * colDiffuse;
        }
        """;

    public const string BackgroundFragmentSource = """
        #version 330

        in vec2 fragTexCoord;
        in vec4 fragColor;

        uniform vec4 colDiffuse;
        uniform float uTime;
        uniform float uEnergy;
        uniform int uMode;
        uniform vec4 uColorA;
        uniform vec4 uColorB;
        uniform vec4 uBaseColor;
        uniform vec2 uResolution;

        out vec4 finalColor;

        void main()
        {
            vec2 res = max(uResolution, vec2(1.0));
            float aspect = res.x / res.y;
            vec2 uv = fragTexCoord;
            vec2 p = vec2((uv.x - 0.5) * aspect, uv.y - 0.5);
            float t = uTime;
            float e = clamp(uEnergy, 0.0, 1.5);
            vec3 col = uBaseColor.rgb;

            if (uMode == 0)
            {
                // NeonGlass: dark flowing cyber waves + soft cyan/magenta ambient glow
                float w1 = sin(p.x * 3.6 + t * 0.45 + sin(p.y * 2.2 - t * 0.3)) * 0.5 + 0.5;
                float w2 = cos(p.y * 4.2 - t * 0.35 + p.x * 1.8) * 0.5 + 0.5;
                float glowA = exp(-length(p - vec2(-0.35 * aspect * 0.5, -0.15)) * 2.2) * (0.28 + 0.25 * e);
                float glowB = exp(-length(p - vec2(0.35 * aspect * 0.5, 0.18)) * 2.2) * (0.26 + 0.25 * e);
                col += uColorA.rgb * (glowA + 0.06 * w1 * (1.0 + e));
                col += uColorB.rgb * (glowB + 0.05 * w2 * (1.0 + e));
                float vig = 1.0 - smoothstep(0.35, 1.15, length(p));
                col *= (0.78 + 0.22 * vig);
            }
            else if (uMode == 1)
            {
                // FrutigerAero: luminous aquatic sky gradient + drifting bokeh bubbles & caustic rays
                vec3 deepCol = uBaseColor.rgb;
                vec3 midCol = mix(uBaseColor.rgb, uColorA.rgb, 0.36);
                vec3 topCol = mix(uColorA.rgb, uColorB.rgb, 0.42) * 0.65;
                col = mix(deepCol, midCol, 1.0 - smoothstep(0.25, 1.0, uv.y));
                col = mix(col, topCol, (1.0 - smoothstep(0.0, 0.45, uv.y)) * 0.72);

                // Soft caustic rays from upper-left
                float rayCoord = p.x * 4.5 + p.y * 2.1 - t * 0.22;
                float caustic = pow(sin(rayCoord) * 0.5 + 0.5, 3.0) * (1.0 - smoothstep(0.0, 0.95, uv.y));
                col += mix(uColorA.rgb, vec3(1.0), 0.35) * caustic * (0.14 + 0.10 * e);

                // Drifting glass bokeh bubbles
                for (int i = 0; i < 6; i++)
                {
                    float fi = float(i);
                    float speed = 0.035 + 0.012 * mod(fi, 3.0);
                    float bx = sin(fi * 2.17 + t * 0.18) * 0.42 * aspect;
                    float by = 0.65 - fract(fi * 0.19 + t * speed) * 1.3;
                    float r = 0.065 + 0.025 * mod(fi, 3.0);
                    float d = length(p - vec2(bx, by));
                    float fill = (1.0 - smoothstep(r * 0.85, r, d)) * 0.12;
                    float rim = smoothstep(r * 0.72, r * 0.94, d) * (1.0 - smoothstep(r * 0.94, r * 1.02, d)) * 0.28;
                    col += mix(uColorB.rgb, vec3(1.0), 0.45) * (fill + rim) * (1.0 + 0.35 * e);
                }
            }
            else if (uMode == 2)
            {
                // MonochromeDark: matte minimalist micro-grid + breathing radial vignette
                vec2 grid = abs(fract(p * 14.0) - 0.5);
                float line = 1.0 - smoothstep(0.0, 0.035, min(grid.x, grid.y));
                float pulse = 0.045 + 0.04 * e + 0.015 * sin(t * 0.9);
                col += uColorB.rgb * line * pulse;
                float vig = 1.0 - smoothstep(0.15, 0.95, length(p));
                col += uColorA.rgb * vig * (0.04 + 0.05 * e);
            }
            else
            {
                // MonochromeLight: architectural off-white tone waves + whisper-light geometric lines
                float wave = sin(p.x * 3.0 + p.y * 1.5 + t * 0.25) * 0.5 + 0.5;
                col = mix(col, col * 0.94, wave * 0.55);
                vec2 arch = abs(fract(p * 8.0 + vec2(t * 0.015, 0.0)) - 0.5);
                float hair = 1.0 - smoothstep(0.0, 0.022, min(arch.x, arch.y));
                col = mix(col, uColorB.rgb, hair * (0.055 + 0.04 * e));
            }

            finalColor = vec4(clamp(col, 0.0, 1.0), 1.0) * fragColor * colDiffuse;
        }
        """;

    private readonly List<string> _failedShaders = new();
    private readonly int _circleBorderColorLoc;
    private readonly int _circleSpanLoc;
    private readonly int _circleGlowLoc;
    private readonly int _circleGlossyLoc;

    private readonly int _ringRadiusNormLoc;
    private readonly int _ringThicknessLoc;
    private readonly int _ringGlowLoc;

    private readonly int _sliderBorderColorLoc;
    private readonly int _sliderBorderStartLoc;
    private readonly int _sliderBodyAlphaLoc;
    private readonly int _sliderGlossyLoc;

    private readonly int _blurDirectionLoc;
    private readonly int _blurResolutionLoc;
    private readonly int _blurRadiusLoc;

    private readonly int _bgTimeLoc;
    private readonly int _bgEnergyLoc;
    private readonly int _bgModeLoc;
    private readonly int _bgColorALoc;
    private readonly int _bgColorBLoc;
    private readonly int _bgBaseColorLoc;
    private readonly int _bgResolutionLoc;

    private bool _disposed;

    public ShaderLibrary()
    {
        SdfCircleShader = LoadAndValidate("SdfCircleShader", null, SdfCircleFragmentSource);
        SdfRingShader = LoadAndValidate("SdfRingShader", null, SdfRingFragmentSource);
        SliderDepthShader = LoadAndValidate("SliderDepthShader", SliderDepthVertexSource, SliderDepthFragmentSource);
        BlurShader = LoadAndValidate("BlurShader", null, BlurFragmentSource);
        BackgroundShader = LoadAndValidate("BackgroundShader", null, BackgroundFragmentSource);

        Image whiteImg = Raylib.GenImageColor(1, 1, Color.White);
        WhiteTexture = Raylib.LoadTextureFromImage(whiteImg);
        Raylib.UnloadImage(whiteImg);
        Raylib.SetTextureFilter(WhiteTexture, TextureFilter.Bilinear);

        _circleBorderColorLoc = GetLoc(SdfCircleShader, "uBorderColor");
        _circleSpanLoc = GetLoc(SdfCircleShader, "uCircleSpan");
        _circleGlowLoc = GetLoc(SdfCircleShader, "uGlow");
        _circleGlossyLoc = GetLoc(SdfCircleShader, "uGlossy");

        _ringRadiusNormLoc = GetLoc(SdfRingShader, "uRingRadiusNorm");
        _ringThicknessLoc = GetLoc(SdfRingShader, "uThickness");
        _ringGlowLoc = GetLoc(SdfRingShader, "uGlow");

        _sliderBorderColorLoc = GetLoc(SliderDepthShader, "uBorderColor");
        _sliderBorderStartLoc = GetLoc(SliderDepthShader, "uBorderStart");
        _sliderBodyAlphaLoc = GetLoc(SliderDepthShader, "uBodyAlpha");
        _sliderGlossyLoc = GetLoc(SliderDepthShader, "uGlossy");

        _blurDirectionLoc = GetLoc(BlurShader, "uDirection");
        _blurResolutionLoc = GetLoc(BlurShader, "uResolution");
        _blurRadiusLoc = GetLoc(BlurShader, "uRadius");

        _bgTimeLoc = GetLoc(BackgroundShader, "uTime");
        _bgEnergyLoc = GetLoc(BackgroundShader, "uEnergy");
        _bgModeLoc = GetLoc(BackgroundShader, "uMode");
        _bgColorALoc = GetLoc(BackgroundShader, "uColorA");
        _bgColorBLoc = GetLoc(BackgroundShader, "uColorB");
        _bgBaseColorLoc = GetLoc(BackgroundShader, "uBaseColor");
        _bgResolutionLoc = GetLoc(BackgroundShader, "uResolution");

        InitializeDefaults();
    }

    public Shader SdfCircleShader { get; }
    public Shader SdfRingShader { get; }
    public Shader SliderDepthShader { get; }
    public Shader BlurShader { get; }
    public Shader BackgroundShader { get; }
    public Texture2D WhiteTexture { get; }
    public bool AllShadersValid => _failedShaders.Count == 0;
    public IReadOnlyList<string> FailedShaders => _failedShaders;

    public void SetSdfCircleUniforms(float glow, bool glossy, Color borderColor, float circleSpan = SdfCircleRadiusNorm)
    {
        if (!Raylib.IsShaderValid(SdfCircleShader))
            return;

        SetVec4(SdfCircleShader, _circleBorderColorLoc, ToVec4(borderColor));
        SetFloat(SdfCircleShader, _circleSpanLoc, circleSpan);
        SetFloat(SdfCircleShader, _circleGlowLoc, glow);
        SetFloat(SdfCircleShader, _circleGlossyLoc, glossy ? 1f : 0f);
    }

    public void SetSdfRingUniforms(float thickness, float glow, float ringRadiusNorm = SdfRingRadiusNorm)
    {
        if (!Raylib.IsShaderValid(SdfRingShader))
            return;

        SetFloat(SdfRingShader, _ringRadiusNormLoc, ringRadiusNorm);
        SetFloat(SdfRingShader, _ringThicknessLoc, thickness);
        SetFloat(SdfRingShader, _ringGlowLoc, glow);
    }

    public void SetSliderDepthUniforms(Color borderColor, float borderStart, float bodyAlpha, bool glossy)
    {
        if (!Raylib.IsShaderValid(SliderDepthShader))
            return;

        SetVec4(SliderDepthShader, _sliderBorderColorLoc, ToVec4(borderColor));
        SetFloat(SliderDepthShader, _sliderBorderStartLoc, borderStart);
        SetFloat(SliderDepthShader, _sliderBodyAlphaLoc, bodyAlpha);
        SetFloat(SliderDepthShader, _sliderGlossyLoc, glossy ? 1f : 0f);
    }

    public void SetBlurUniforms(Vector2 direction, Vector2 resolution, float radius)
    {
        if (!Raylib.IsShaderValid(BlurShader))
            return;

        SetVec2(BlurShader, _blurDirectionLoc, direction);
        SetVec2(BlurShader, _blurResolutionLoc, resolution);
        SetFloat(BlurShader, _blurRadiusLoc, radius);
    }

    public void SetBackgroundUniforms(float timeSec, float energy01, UiTheme theme, Vector2 resolution)
    {
        ArgumentNullException.ThrowIfNull(theme);
        SetBackgroundUniforms(
            timeSec,
            energy01,
            theme.BackgroundShaderMode,
            theme.PrimaryAccent,
            theme.SecondaryAccent,
            theme.BackgroundBase,
            resolution);
    }

    public void SetBackgroundUniforms(
        float timeSec,
        float energy01,
        int mode,
        Color colorA,
        Color colorB,
        Color baseColor,
        Vector2 resolution)
    {
        if (!Raylib.IsShaderValid(BackgroundShader))
            return;

        SetFloat(BackgroundShader, _bgTimeLoc, timeSec);
        SetFloat(BackgroundShader, _bgEnergyLoc, energy01);
        SetInt(BackgroundShader, _bgModeLoc, mode);
        SetVec4(BackgroundShader, _bgColorALoc, ToVec4(colorA));
        SetVec4(BackgroundShader, _bgColorBLoc, ToVec4(colorB));
        SetVec4(BackgroundShader, _bgBaseColorLoc, ToVec4(baseColor));
        SetVec2(BackgroundShader, _bgResolutionLoc, resolution);
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        UnloadIfValid(SdfCircleShader);
        UnloadIfValid(SdfRingShader);
        UnloadIfValid(SliderDepthShader);
        UnloadIfValid(BlurShader);
        UnloadIfValid(BackgroundShader);
        if (WhiteTexture.Id != 0)
            Raylib.UnloadTexture(WhiteTexture);
    }

    private void InitializeDefaults()
    {
        SetSdfCircleUniforms(0.75f, false, Color.White, SdfCircleRadiusNorm);
        SetSdfRingUniforms(0.065f, 0.65f, SdfRingRadiusNorm);
        SetSliderDepthUniforms(Color.White, 0.85f, 0.76f, false);
        SetBlurUniforms(new Vector2(1f, 0f), new Vector2(1280f, 720f), 2.0f);
        SetBackgroundUniforms(
            0f,
            0f,
            0,
            new Color(0, 229, 255, 255),
            new Color(255, 46, 147, 255),
            new Color(11, 14, 23, 255),
            new Vector2(1920f, 1080f));
    }

    private Shader LoadAndValidate(string name, string? vertSource, string fragSource)
    {
        Shader shader = Raylib.LoadShaderFromMemory(vertSource, fragSource);
        if (!Raylib.IsShaderValid(shader) || shader.Id == 0)
            _failedShaders.Add(name);
        return shader;
    }

    private static int GetLoc(Shader shader, string uniformName) =>
        Raylib.IsShaderValid(shader) ? Raylib.GetShaderLocation(shader, uniformName) : -1;

    private static void SetFloat(Shader shader, int loc, float value)
    {
        if (loc >= 0)
            Raylib.SetShaderValue(shader, loc, value, ShaderUniformDataType.Float);
    }

    private static void SetInt(Shader shader, int loc, int value)
    {
        if (loc >= 0)
            Raylib.SetShaderValue(shader, loc, value, ShaderUniformDataType.Int);
    }

    private static void SetVec2(Shader shader, int loc, Vector2 value)
    {
        if (loc >= 0)
            Raylib.SetShaderValue(shader, loc, value, ShaderUniformDataType.Vec2);
    }

    private static void SetVec4(Shader shader, int loc, Vector4 value)
    {
        if (loc >= 0)
            Raylib.SetShaderValue(shader, loc, value, ShaderUniformDataType.Vec4);
    }

    private static Vector4 ToVec4(Color c) =>
        new(c.R / 255f, c.G / 255f, c.B / 255f, c.A / 255f);

    private static void UnloadIfValid(Shader shader)
    {
        if (Raylib.IsShaderValid(shader) && shader.Id != 0)
            Raylib.UnloadShader(shader);
    }
}
