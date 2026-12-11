using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace OsuDaShopee.Audio;

public enum SoundEffectId
{
    HitNormal,
    HitWhistle,
    HitFinish,
    HitClap,
    SliderTick,
    SliderSlide,
    SpinnerBonus,
    ComboBreak,
    MenuHit,
    MenuHover
}

/// <summary>
/// Synthesizes all 10 gameplay/UI hitsounds procedurally at startup and loads optional WAV overrides.
/// </summary>
public static class ProceduralHitsounds
{
    private const float MaxAllowedPeak = 0.95f;

    public static Dictionary<SoundEffectId, float[]> BuildAll(
        int targetSampleRate,
        string? skinOverrideDir = null,
        string? fallbackSkinDir = null)
    {
        if (targetSampleRate <= 0)
            throw new ArgumentOutOfRangeException(nameof(targetSampleRate), "Sample rate must be positive.");

        var bank = new Dictionary<SoundEffectId, float[]>(10)
        {
            [SoundEffectId.HitNormal] = SynthesizeHitNormal(targetSampleRate),
            [SoundEffectId.HitWhistle] = SynthesizeHitWhistle(targetSampleRate),
            [SoundEffectId.HitFinish] = SynthesizeHitFinish(targetSampleRate),
            [SoundEffectId.HitClap] = SynthesizeHitClap(targetSampleRate),
            [SoundEffectId.SliderTick] = SynthesizeSliderTick(targetSampleRate),
            [SoundEffectId.SliderSlide] = SynthesizeSliderSlide(targetSampleRate),
            [SoundEffectId.SpinnerBonus] = SynthesizeSpinnerBonus(targetSampleRate),
            [SoundEffectId.ComboBreak] = SynthesizeComboBreak(targetSampleRate),
            [SoundEffectId.MenuHit] = SynthesizeMenuHit(targetSampleRate),
            [SoundEffectId.MenuHover] = SynthesizeMenuHover(targetSampleRate)
        };

        // Apply base/default skin first (e.g. bundled hitnormal.wav), then active osu! skin overrides on top.
        if (!string.IsNullOrWhiteSpace(fallbackSkinDir) && Directory.Exists(fallbackSkinDir))
            ApplySkinOverrides(bank, targetSampleRate, fallbackSkinDir);

        if (!string.IsNullOrWhiteSpace(skinOverrideDir)
            && Directory.Exists(skinOverrideDir)
            && !string.Equals(Path.GetFullPath(skinOverrideDir), string.IsNullOrWhiteSpace(fallbackSkinDir) ? string.Empty : Path.GetFullPath(fallbackSkinDir), StringComparison.OrdinalIgnoreCase))
        {
            ApplySkinOverrides(bank, targetSampleRate, skinOverrideDir);
        }

        return bank;
    }

    private static void ApplySkinOverrides(
        Dictionary<SoundEffectId, float[]> bank,
        int targetSampleRate,
        string skinOverrideDir)
    {
        string[] audioFiles;
        try
        {
            audioFiles = Directory.GetFiles(skinOverrideDir, "*.*", SearchOption.TopDirectoryOnly)
                .Where(f =>
                {
                    string ext = Path.GetExtension(f);
                    return ext.Equals(".wav", StringComparison.OrdinalIgnoreCase)
                        || ext.Equals(".ogg", StringComparison.OrdinalIgnoreCase)
                        || ext.Equals(".mp3", StringComparison.OrdinalIgnoreCase);
                })
                .ToArray();
        }
        catch
        {
            return;
        }

        // Rank candidates per SoundEffectId so explicit direct names and normal-* osu! skin samples take precedence over soft-*/drum-*,
        // and .wav > .ogg > .mp3 when identical stems exist.
        var candidates = new List<(SoundEffectId Id, int Priority, string FilePath)>();
        foreach (string filePath in audioFiles)
        {
            string stem = Path.GetFileNameWithoutExtension(filePath);
            if (!TryMapSkinStem(stem, out SoundEffectId id, out int stemPriority))
                continue;

            string ext = Path.GetExtension(filePath);
            int extPriority = ext.Equals(".wav", StringComparison.OrdinalIgnoreCase) ? 3
                : ext.Equals(".ogg", StringComparison.OrdinalIgnoreCase) ? 2
                : 1;

            candidates.Add((id, stemPriority * 10 + extPriority, filePath));
        }

        // Apply from lowest priority to highest priority so highest valid file wins cleanly.
        candidates.Sort(static (a, b) => a.Priority.CompareTo(b.Priority));

        foreach (var (id, _, filePath) in candidates)
        {
            try
            {
                float[] decoded = DecodeSkinAudioFile(filePath, targetSampleRate);
                if (decoded.Length >= 2 && HasAudibleSignal(decoded))
                {
                    decoded = TrimLeadingAndTrailingSilence(decoded, targetSampleRate);
                    CapPeak(decoded, MaxAllowedPeak);
                    bank[id] = decoded;
                }
            }
            catch
            {
                // Corrupt or unsupported override audio falls back cleanly to previous/synthesized sound.
            }
        }
    }

    private static bool TryMapSkinStem(string stem, out SoundEffectId id, out int priority)
    {
        id = default;
        priority = 0;
        if (string.IsNullOrWhiteSpace(stem) || int.TryParse(stem, out _))
            return false;

        if (Enum.TryParse(stem, ignoreCase: true, out SoundEffectId direct) && Enum.IsDefined(direct))
        {
            id = direct;
            priority = 4; // Highest: direct name (hitnormal, combobreak, spinnerbonus, etc.)
            return true;
        }

        string lower = stem.Trim().ToLowerInvariant();
        if (lower is "menuclick" or "menuhit")
        {
            id = SoundEffectId.MenuHit;
            priority = 3;
            return true;
        }
        if (lower is "click-short" or "click-short-confirm" or "menuback")
        {
            id = SoundEffectId.MenuHover;
            priority = 2;
            return true;
        }

        // Standard osu! skin sample-set prefixes: normal-* (prio 3) > soft-* (prio 2) > drum-* (prio 1)
        int setPrio = 0;
        string suffix = lower;
        if (lower.StartsWith("normal-", StringComparison.Ordinal))
        {
            setPrio = 3;
            suffix = lower["normal-".Length..];
        }
        else if (lower.StartsWith("soft-", StringComparison.Ordinal))
        {
            setPrio = 2;
            suffix = lower["soft-".Length..];
        }
        else if (lower.StartsWith("drum-", StringComparison.Ordinal))
        {
            setPrio = 1;
            suffix = lower["drum-".Length..];
        }
        else
        {
            return false;
        }

        switch (suffix)
        {
            case "hitnormal": id = SoundEffectId.HitNormal; priority = setPrio; return true;
            case "hitwhistle": id = SoundEffectId.HitWhistle; priority = setPrio; return true;
            case "hitfinish": id = SoundEffectId.HitFinish; priority = setPrio; return true;
            case "hitclap": id = SoundEffectId.HitClap; priority = setPrio; return true;
            case "slidertick": id = SoundEffectId.SliderTick; priority = setPrio; return true;
            case "sliderslide": id = SoundEffectId.SliderSlide; priority = setPrio; return true;
            default: return false;
        }
    }

    private static float[] DecodeSkinAudioFile(string filePath, int targetSampleRate)
    {
        string ext = Path.GetExtension(filePath);
        if (ext.Equals(".ogg", StringComparison.OrdinalIgnoreCase))
            return Mp3Decoder.DecodeVorbisToStereo(filePath, targetSampleRate);

        if (ext.Equals(".mp3", StringComparison.OrdinalIgnoreCase))
        {
            using var reader = new MediaFoundationReader(filePath);
            return AudioResampler.DrainToStereo(reader.ToSampleProvider(), targetSampleRate);
        }

        using var wavReader = new AudioFileReader(filePath);
        return AudioResampler.DrainToStereo(wavReader, targetSampleRate);
    }

    private static float[] TrimLeadingAndTrailingSilence(float[] stereoPcm, int sampleRate)
    {
        int frames = stereoPcm.Length / 2;
        if (frames <= 64)
            return stereoPcm;

        float peak = 0f;
        for (int i = 0; i < stereoPcm.Length; i++)
        {
            float a = MathF.Abs(stereoPcm[i]);
            if (float.IsFinite(a) && a > peak)
                peak = a;
        }

        if (peak <= 1e-5f)
            return stereoPcm;

        float startThreshold = peak * 0.015f;
        float endThreshold = peak * 0.004f;
        int leadPadFrames = Math.Max(1, sampleRate / 2000); // ~0.5 ms tight attack ramp
        int tailPadFrames = Math.Max(1, sampleRate / 100);  // ~10 ms clean decay tail

        int startFrame = 0;
        for (int f = 0; f < frames; f++)
        {
            float a = MathF.Max(MathF.Abs(stereoPcm[f * 2]), MathF.Abs(stereoPcm[f * 2 + 1]));
            if (a >= startThreshold)
            {
                startFrame = Math.Max(0, f - leadPadFrames);
                break;
            }
        }

        int endFrame = frames - 1;
        for (int f = frames - 1; f >= startFrame; f--)
        {
            float a = MathF.Max(MathF.Abs(stereoPcm[f * 2]), MathF.Abs(stereoPcm[f * 2 + 1]));
            if (a >= endThreshold)
            {
                endFrame = Math.Min(frames - 1, f + tailPadFrames);
                break;
            }
        }

        int trimmedFrames = endFrame - startFrame + 1;
        if (trimmedFrames <= 0 || (startFrame == 0 && endFrame == frames - 1))
            return stereoPcm;

        var trimmed = new float[trimmedFrames * 2];
        Array.Copy(stereoPcm, startFrame * 2, trimmed, 0, trimmed.Length);

        // Apply tiny de-click fade-in/fade-out ramps at boundaries
        int fadeIn = Math.Min(leadPadFrames, trimmedFrames);
        for (int f = 0; f < fadeIn; f++)
        {
            float g = (float)f / fadeIn;
            trimmed[f * 2] *= g;
            trimmed[f * 2 + 1] *= g;
        }

        int fadeOut = Math.Min(tailPadFrames, trimmedFrames);
        for (int f = 0; f < fadeOut; f++)
        {
            int idx = trimmedFrames - 1 - f;
            float g = (float)f / fadeOut;
            trimmed[idx * 2] *= g;
            trimmed[idx * 2 + 1] *= g;
        }

        return trimmed;
    }

    private static float[] SynthesizeHitNormal(int sampleRate)
    {
        int frames = Math.Max(512, (int)Math.Ceiling(0.070 * sampleRate));
        var buf = new float[frames * 2];
        var rng = new Random(1001);

        double phaseBody = 0.0;
        double phaseClick = 0.0;
        float lpNoise = 0f;

        for (int i = 0; i < frames; i++)
        {
            double t = (double)i / sampleRate;
            double attack = Math.Min(1.0, t / 0.0012);

            double freq = 58.0 + 127.0 * Math.Exp(-t / 0.011);
            phaseBody += 2.0 * Math.PI * freq / sampleRate;
            double body = Math.Sin(phaseBody) * Math.Exp(-t / 0.019) * attack;

            phaseClick += 2.0 * Math.PI * 1850.0 / sampleRate;
            float white = (float)(rng.NextDouble() * 2.0 - 1.0);
            lpNoise = lpNoise * 0.55f + white * 0.45f;
            double clickEnv = Math.Exp(-t / 0.0022);
            double click = (0.45 * Math.Sin(phaseClick) + 0.55 * lpNoise) * clickEnv;

            float left = (float)(0.88 * body + 0.38 * click);
            float right = (float)(0.88 * body + 0.34 * click);
            buf[i * 2] = left;
            buf[i * 2 + 1] = right;
        }

        FinalizeBuffer(buf, sampleRate, targetPeak: 0.88f, fadeOutMs: 4.0);
        return buf;
    }

    private static float[] SynthesizeHitWhistle(int sampleRate)
    {
        int frames = Math.Max(512, (int)Math.Ceiling(0.130 * sampleRate));
        var buf = new float[frames * 2];
        var rng = new Random(1002);

        float prevNoise = 0f;
        for (int i = 0; i < frames; i++)
        {
            double t = (double)i / sampleRate;
            double attack = Math.Min(1.0, t / 0.002);
            double env = attack * Math.Exp(-t / 0.036);

            double h1 = Math.Sin(2.0 * Math.PI * 1650.0 * t);
            double h2 = 0.68 * Math.Sin(2.0 * Math.PI * 2480.0 * t + 0.3);
            double h3 = 0.42 * Math.Sin(2.0 * Math.PI * 3320.0 * t + 0.7);
            double airTone = 0.18 * Math.Sin(2.0 * Math.PI * 4950.0 * t);

            float rawNoise = (float)(rng.NextDouble() * 2.0 - 1.0);
            float hpNoise = rawNoise - prevNoise * 0.85f;
            prevNoise = rawNoise;
            double breath = hpNoise * 0.14 * Math.Exp(-t / 0.025);

            double stereoOffset = 0.04 * Math.Sin(2.0 * Math.PI * 2480.0 * (t + 0.00018));
            buf[i * 2] = (float)((h1 + h2 + h3 + airTone) * env + breath + stereoOffset * env);
            buf[i * 2 + 1] = (float)((h1 + h2 + h3 + airTone) * env + breath - stereoOffset * env);
        }

        FinalizeBuffer(buf, sampleRate, targetPeak: 0.76f, fadeOutMs: 8.0);
        return buf;
    }

    private static float[] SynthesizeHitFinish(int sampleRate)
    {
        int frames = Math.Max(512, (int)Math.Ceiling(0.380 * sampleRate));
        var buf = new float[frames * 2];
        var rng = new Random(1003);

        ReadOnlySpan<double> partials = [420.0, 635.0, 980.0, 1490.0, 2310.0, 3670.0, 5410.0];
        float prevL = 0f;
        float prevR = 0f;

        for (int i = 0; i < frames; i++)
        {
            double t = (double)i / sampleRate;
            double attack = Math.Min(1.0, t / 0.0025);
            double noiseEnv = attack * Math.Exp(-t / 0.115);
            double metalEnv = attack * Math.Exp(-t / 0.135);

            float rawL = (float)(rng.NextDouble() * 2.0 - 1.0);
            float rawR = (float)(rng.NextDouble() * 2.0 - 1.0);
            float hpL = rawL - 0.82f * prevL;
            float hpR = rawR - 0.82f * prevR;
            prevL = rawL;
            prevR = rawR;

            double metalL = 0.0;
            double metalR = 0.0;
            for (int p = 0; p < partials.Length; p++)
            {
                double weight = 1.0 / (1.0 + p * 0.45);
                double ph = 2.0 * Math.PI * partials[p] * t;
                metalL += weight * Math.Sin(ph + p * 0.4);
                metalR += weight * Math.Sin(ph + p * 0.9);
            }

            double punch = 0.45 * Math.Sin(2.0 * Math.PI * (140.0 * Math.Exp(-t / 0.02)) * t) * Math.Exp(-t / 0.018);

            buf[i * 2] = (float)(hpL * 0.55 * noiseEnv + metalL * 0.16 * metalEnv + punch);
            buf[i * 2 + 1] = (float)(hpR * 0.55 * noiseEnv + metalR * 0.16 * metalEnv + punch);
        }

        FinalizeBuffer(buf, sampleRate, targetPeak: 0.88f, fadeOutMs: 18.0);
        return buf;
    }

    private static float[] SynthesizeHitClap(int sampleRate)
    {
        int frames = Math.Max(512, (int)Math.Ceiling(0.115 * sampleRate));
        var buf = new float[frames * 2];
        var rng = new Random(1004);

        // Two micro-echoes 9 ms apart + main tail (~75 ms decay)
        double[] burstStarts = [0.0, 0.009, 0.018];
        double[] burstWeights = [1.0, 0.82, 0.68];

        // Simple bandpass coefficients around 900–2800 Hz via cascaded 1-pole HP + LP
        double dt = 1.0 / sampleRate;
        double hpAlpha = (1.0 / (2.0 * Math.PI * 900.0)) / ((1.0 / (2.0 * Math.PI * 900.0)) + dt);
        double lpAlpha = dt / ((1.0 / (2.0 * Math.PI * 2800.0)) + dt);

        double hpPrevInL = 0, hpPrevOutL = 0, lpOutL = 0;
        double hpPrevInR = 0, hpPrevOutR = 0, lpOutR = 0;

        for (int i = 0; i < frames; i++)
        {
            double t = (double)i / sampleRate;
            double env = 0.0;
            for (int b = 0; b < burstStarts.Length; b++)
            {
                if (t >= burstStarts[b])
                {
                    double localT = t - burstStarts[b];
                    double decay = b < 2 ? 0.0045 : 0.026;
                    env += burstWeights[b] * Math.Exp(-localT / decay);
                }
            }

            double nL = rng.NextDouble() * 2.0 - 1.0;
            double nR = rng.NextDouble() * 2.0 - 1.0;

            hpPrevOutL = hpAlpha * (hpPrevOutL + nL - hpPrevInL);
            hpPrevInL = nL;
            lpOutL += lpAlpha * (hpPrevOutL - lpOutL);

            hpPrevOutR = hpAlpha * (hpPrevOutR + nR - hpPrevInR);
            hpPrevInR = nR;
            lpOutR += lpAlpha * (hpPrevOutR - lpOutR);

            double snap = 0.25 * Math.Sin(2.0 * Math.PI * 1450.0 * t) * Math.Exp(-t / 0.004);
            buf[i * 2] = (float)(lpOutL * env + snap);
            buf[i * 2 + 1] = (float)(lpOutR * env + snap);
        }

        FinalizeBuffer(buf, sampleRate, targetPeak: 0.85f, fadeOutMs: 6.0);
        return buf;
    }

    private static float[] SynthesizeSliderTick(int sampleRate)
    {
        int frames = Math.Max(512, (int)Math.Ceiling(0.036 * sampleRate));
        var buf = new float[frames * 2];

        for (int i = 0; i < frames; i++)
        {
            double t = (double)i / sampleRate;
            double attack = Math.Min(1.0, t / 0.0008);
            double env = attack * Math.Exp(-t / 0.0085);

            double wood = Math.Sin(2.0 * Math.PI * 1150.0 * t)
                        + 0.35 * Math.Sin(2.0 * Math.PI * 2300.0 * t) * Math.Exp(-t / 0.004);

            float sample = (float)(wood * env);
            buf[i * 2] = sample;
            buf[i * 2 + 1] = sample;
        }

        FinalizeBuffer(buf, sampleRate, targetPeak: 0.72f, fadeOutMs: 3.0);
        return buf;
    }

    private static float[] SynthesizeSliderSlide(int sampleRate)
    {
        int frames = Math.Max(512, (int)Math.Ceiling(0.180 * sampleRate));
        var buf = new float[frames * 2];
        var rng = new Random(1006);

        float lpL = 0f;
        float lpR = 0f;
        double duration = (double)frames / sampleRate;

        for (int i = 0; i < frames; i++)
        {
            double t = (double)i / sampleRate;
            double phase = t / duration;

            // Integer harmonic cycles across buffer duration for clean loopability
            double hum = 0.35 * Math.Sin(2.0 * Math.PI * Math.Round(260.0 * duration) * phase)
                       + 0.16 * Math.Sin(2.0 * Math.PI * Math.Round(520.0 * duration) * phase);

            float wL = (float)(rng.NextDouble() * 2.0 - 1.0);
            float wR = (float)(rng.NextDouble() * 2.0 - 1.0);
            lpL = lpL * 0.90f + wL * 0.10f;
            lpR = lpR * 0.90f + wR * 0.10f;

            double edgeWindow = 1.0;
            double fadeEdge = Math.Min(phase, 1.0 - phase);
            if (fadeEdge < 0.08)
                edgeWindow = 0.5 - 0.5 * Math.Cos(Math.PI * (fadeEdge / 0.08));

            buf[i * 2] = (float)((hum + lpL * 0.65) * edgeWindow);
            buf[i * 2 + 1] = (float)((hum + lpR * 0.65) * edgeWindow);
        }

        FinalizeBuffer(buf, sampleRate, targetPeak: 0.42f, fadeOutMs: 0.0);
        return buf;
    }

    private static float[] SynthesizeSpinnerBonus(int sampleRate)
    {
        int frames = Math.Max(512, (int)Math.Ceiling(0.220 * sampleRate));
        var buf = new float[frames * 2];

        for (int i = 0; i < frames; i++)
        {
            double t = (double)i / sampleRate;
            double c1 = Math.Sin(2.0 * Math.PI * 880.0 * t) * Math.Exp(-t / 0.055) * Math.Min(1.0, t / 0.002);
            double c2 = t >= 0.014
                ? 0.85 * Math.Sin(2.0 * Math.PI * 1320.0 * (t - 0.014)) * Math.Exp(-(t - 0.014) / 0.060) * Math.Min(1.0, (t - 0.014) / 0.002)
                : 0.0;
            double c3 = t >= 0.028
                ? 0.75 * Math.Sin(2.0 * Math.PI * 1760.0 * (t - 0.028)) * Math.Exp(-(t - 0.028) / 0.075) * Math.Min(1.0, (t - 0.028) / 0.002)
                : 0.0;

            buf[i * 2] = (float)(c1 + c2 * 0.95 + c3 * 1.05);
            buf[i * 2 + 1] = (float)(c1 + c2 * 1.05 + c3 * 0.95);
        }

        FinalizeBuffer(buf, sampleRate, targetPeak: 0.82f, fadeOutMs: 10.0);
        return buf;
    }

    private static float[] SynthesizeComboBreak(int sampleRate)
    {
        int frames = Math.Max(512, (int)Math.Ceiling(0.280 * sampleRate));
        var buf = new float[frames * 2];
        var rng = new Random(1008);

        double phase = 0.0;
        float lpL = 0f;
        float lpR = 0f;

        for (int i = 0; i < frames; i++)
        {
            double t = (double)i / sampleRate;
            double attack = Math.Min(1.0, t / 0.004);
            double env = attack * Math.Exp(-t / 0.092);

            double freq = 75.0 + 245.0 * Math.Exp(-t / 0.075);
            phase += 2.0 * Math.PI * freq / sampleRate;
            double thud = Math.Sin(phase) + 0.25 * Math.Sin(phase * 1.5);

            float wL = (float)(rng.NextDouble() * 2.0 - 1.0);
            float wR = (float)(rng.NextDouble() * 2.0 - 1.0);
            lpL = lpL * 0.93f + wL * 0.07f;
            lpR = lpR * 0.93f + wR * 0.07f;

            buf[i * 2] = (float)((thud * 0.78 + lpL * 0.55) * env);
            buf[i * 2 + 1] = (float)((thud * 0.78 + lpR * 0.55) * env);
        }

        FinalizeBuffer(buf, sampleRate, targetPeak: 0.85f, fadeOutMs: 14.0);
        return buf;
    }

    private static float[] SynthesizeMenuHit(int sampleRate)
    {
        int frames = Math.Max(512, (int)Math.Ceiling(0.065 * sampleRate));
        var buf = new float[frames * 2];

        double phase = 0.0;
        for (int i = 0; i < frames; i++)
        {
            double t = (double)i / sampleRate;
            double attack = Math.Min(1.0, t / 0.0015);
            double env = attack * Math.Exp(-t / 0.017);

            double progress = Math.Min(1.0, t / 0.045);
            double freq = 740.0 + 380.0 * progress;
            phase += 2.0 * Math.PI * freq / sampleRate;

            double glass = Math.Sin(phase) + 0.22 * Math.Sin(phase * 2.0) * Math.Exp(-t / 0.010);
            float sample = (float)(glass * env);
            buf[i * 2] = sample;
            buf[i * 2 + 1] = sample;
        }

        FinalizeBuffer(buf, sampleRate, targetPeak: 0.72f, fadeOutMs: 5.0);
        return buf;
    }

    private static float[] SynthesizeMenuHover(int sampleRate)
    {
        // Keep >= 22ms (~2112 floats @ 48kHz) so Length > 512 and RMS > 0.005 cleanly
        int frames = Math.Max(512, (int)Math.Ceiling(0.022 * sampleRate));
        var buf = new float[frames * 2];

        for (int i = 0; i < frames; i++)
        {
            double t = (double)i / sampleRate;
            double attack = Math.Min(1.0, t / 0.001);
            double env = attack * Math.Exp(-t / 0.0065);
            float sample = (float)(Math.Sin(2.0 * Math.PI * 980.0 * t) * env);
            buf[i * 2] = sample;
            buf[i * 2 + 1] = sample;
        }

        FinalizeBuffer(buf, sampleRate, targetPeak: 0.36f, fadeOutMs: 3.0);
        return buf;
    }

    private static void FinalizeBuffer(float[] buf, int sampleRate, float targetPeak, double fadeOutMs)
    {
        if (fadeOutMs > 0.0)
        {
            int fadeFrames = Math.Min(buf.Length / 2, (int)Math.Ceiling((fadeOutMs / 1000.0) * sampleRate));
            int startFrame = (buf.Length / 2) - fadeFrames;
            for (int f = 0; f < fadeFrames; f++)
            {
                float gain = 1.0f - (float)f / fadeFrames;
                int idx = (startFrame + f) * 2;
                buf[idx] *= gain;
                buf[idx + 1] *= gain;
            }
        }

        float peak = 0f;
        for (int i = 0; i < buf.Length; i++)
        {
            if (!float.IsFinite(buf[i]))
                buf[i] = 0f;

            float abs = MathF.Abs(buf[i]);
            if (abs > peak)
                peak = abs;
        }

        if (peak > 1e-7f)
        {
            float scale = Math.Min(targetPeak, MaxAllowedPeak) / peak;
            for (int i = 0; i < buf.Length; i++)
                buf[i] *= scale;
        }
    }

    private static bool HasAudibleSignal(float[] buf)
    {
        for (int i = 0; i < buf.Length; i++)
        {
            if (float.IsFinite(buf[i]) && MathF.Abs(buf[i]) > 1e-5f)
                return true;
        }
        return false;
    }

    private static void CapPeak(float[] buf, float maxPeak)
    {
        float peak = 0f;
        for (int i = 0; i < buf.Length; i++)
        {
            if (!float.IsFinite(buf[i]))
                buf[i] = 0f;
            float abs = MathF.Abs(buf[i]);
            if (abs > peak)
                peak = abs;
        }

        if (peak > maxPeak)
        {
            float scale = maxPeak / peak;
            for (int i = 0; i < buf.Length; i++)
                buf[i] *= scale;
        }
    }
}

/// <summary>
/// Shared internal PCM resampling and channel-conversion utilities across ProceduralHitsounds, RhythmAudioMixer, and Mp3Decoder.
/// </summary>
internal static class AudioResampler
{
    public static float[] DrainToStereo(ISampleProvider source, int targetSampleRate)
    {
        ISampleProvider current = source;
        int channels = current.WaveFormat.Channels;

        if (channels == 1)
            current = current.ToStereo();
        else if (channels > 2)
            current = new MultiChannelToStereoProvider(current);

        if (current.WaveFormat.SampleRate != targetSampleRate)
            current = new WdlResamplingSampleProvider(current, targetSampleRate);

        return Drain(current, 2);
    }

    public static float[] ResampleInterleaved(float[] interleaved, int channels, int sourceRate, int targetRate)
    {
        if (interleaved.Length == 0)
            return [];

        int usable = interleaved.Length - (interleaved.Length % channels);
        if (usable <= 0)
            return [];

        if (sourceRate == targetRate)
        {
            var copy = new float[usable];
            Array.Copy(interleaved, copy, usable);
            SanitizeFinite(copy);
            return copy;
        }

        float[] sourceData = interleaved;
        if (usable != interleaved.Length)
        {
            sourceData = new float[usable];
            Array.Copy(interleaved, sourceData, usable);
        }

        var provider = new FloatArraySampleProvider(sourceData, sourceRate, channels);
        var resampler = new WdlResamplingSampleProvider(provider, targetRate);
        return Drain(resampler, channels);
    }

    private static float[] Drain(ISampleProvider provider, int channels)
    {
        var result = new List<float>(Math.Max(1024, provider.WaveFormat.SampleRate * channels));
        var scratch = new float[8192];

        while (true)
        {
            int read = provider.Read(scratch.AsSpan());
            if (read <= 0)
                break;

            for (int i = 0; i < read; i++)
            {
                float s = scratch[i];
                result.Add(float.IsFinite(s) ? s : 0f);
            }
        }

        int usable = result.Count - (result.Count % channels);
        if (usable <= 0)
            return [];

        var output = new float[usable];
        result.CopyTo(0, output, 0, usable);
        return output;
    }

    private static void SanitizeFinite(float[] data)
    {
        for (int i = 0; i < data.Length; i++)
        {
            if (!float.IsFinite(data[i]))
                data[i] = 0f;
        }
    }

    private sealed class FloatArraySampleProvider : ISampleProvider
    {
        private readonly float[] _samples;
        private int _position;

        public FloatArraySampleProvider(float[] samples, int sampleRate, int channels)
        {
            _samples = samples;
            WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(sampleRate, channels);
        }

        public WaveFormat WaveFormat { get; }

        public int Read(Span<float> buffer)
        {
            int available = _samples.Length - _position;
            if (available <= 0)
                return 0;

            int toCopy = Math.Min(buffer.Length, available);
            _samples.AsSpan(_position, toCopy).CopyTo(buffer);
            _position += toCopy;
            return toCopy;
        }
    }

    private sealed class MultiChannelToStereoProvider : ISampleProvider
    {
        private readonly ISampleProvider _source;
        private readonly int _sourceChannels;
        private float[] _scratch = new float[4096];

        public MultiChannelToStereoProvider(ISampleProvider source)
        {
            _source = source;
            _sourceChannels = source.WaveFormat.Channels;
            WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(source.WaveFormat.SampleRate, 2);
        }

        public WaveFormat WaveFormat { get; }

        public int Read(Span<float> buffer)
        {
            int outFramesRequested = buffer.Length / 2;
            if (outFramesRequested <= 0)
                return 0;

            int neededSourceSamples = outFramesRequested * _sourceChannels;
            if (_scratch.Length < neededSourceSamples)
                _scratch = new float[neededSourceSamples];

            int sourceRead = _source.Read(_scratch.AsSpan(0, neededSourceSamples));
            int framesRead = sourceRead / _sourceChannels;
            for (int f = 0; f < framesRead; f++)
            {
                int srcBase = f * _sourceChannels;
                float l = _scratch[srcBase];
                float r = _scratch[srcBase + 1];
                if (_sourceChannels > 2)
                {
                    float center = _scratch[srcBase + 2] * 0.7071f;
                    l = (l + center) * 0.75f;
                    r = (r + center) * 0.75f;
                }

                buffer[f * 2] = l;
                buffer[f * 2 + 1] = r;
            }

            return framesRead * 2;
        }
    }
}
