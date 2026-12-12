namespace OsuDaShopee.Audio;

/// <summary>
/// Real-time, zero-allocation stereo WSOLA (Waveform Similarity Overlap-Add) time-stretcher.
/// Accelerates or slows down audio (0.50x to 4.00x) while preserving the natural vocal pitch
/// (no chipmunk/Nightcore pitch shift), with exact Hann-window COLA (Constant Overlap-Add).
/// </summary>
internal sealed class PitchPreservingTimeStretcher
{
    private const int WindowFrames = 2048;        // ~42.7 ms at 48 kHz (ideal for vocal formants & beats)
    private const int SynthesisHop = WindowFrames / 2; // 1024 frames (50% overlap -> exact Hann COLA = 1.0)
    private const int SearchRadius = 384;         // +/- 8 ms phase-alignment search window
    private const int SearchStep = 4;             // Coarse correlation stride for ultra-low CPU
    private const int CorrelationLen = 256;       // Samples compared for phase matching

    private readonly float[] _hann = new float[WindowFrames];
    private readonly float[] _outputRingL = new float[SynthesisHop];
    private readonly float[] _outputRingR = new float[SynthesisHop];
    private readonly float[] _tailL = new float[SynthesisHop];
    private readonly float[] _tailR = new float[SynthesisHop];

    private int _outputReadPos = SynthesisHop; // empty initially
    private long _prevNaturalEndFrame = -1;
    private double _analysisCursor;
    private bool _primed;

    public PitchPreservingTimeStretcher()
    {
        for (int i = 0; i < WindowFrames; i++)
            _hann[i] = 0.5f * (1.0f - MathF.Cos((2.0f * MathF.PI * i) / WindowFrames));
    }

    public void Reset(double startFrame)
    {
        _outputReadPos = SynthesisHop;
        _prevNaturalEndFrame = -1;
        _analysisCursor = double.IsFinite(startFrame) ? Math.Max(0.0, startFrame) : 0.0;
        _primed = false;
        Array.Clear(_tailL);
        Array.Clear(_tailR);
    }

    /// <summary>
    /// Synthesizes up to <paramref name="framesRequested"/> pitch-preserved stereo frames at <paramref name="rate"/>.
    /// Returns the number of output frames written and sets <paramref name="reachedEnd"/> when the track ends.
    /// </summary>
    public int Process(
        float[] stereoPcm,
        long totalFrames,
        double rate,
        float musicGain,
        Span<float> destInterleaved,
        int framesRequested,
        out double newSourceCursor,
        out bool reachedEnd)
    {
        reachedEnd = false;
        if (totalFrames <= 0 || framesRequested <= 0)
        {
            reachedEnd = totalFrames <= 0;
            newSourceCursor = _analysisCursor;
            return 0;
        }

        int written = 0;
        while (written < framesRequested)
        {
            if (_outputReadPos >= SynthesisHop)
            {
                if (!SynthesizeNextHop(stereoPcm, totalFrames, rate))
                {
                    reachedEnd = true;
                    break;
                }
            }

            int avail = SynthesisHop - _outputReadPos;
            int toCopy = Math.Min(avail, framesRequested - written);

            for (int i = 0; i < toCopy; i++)
            {
                int dst = (written + i) << 1;
                int src = _outputReadPos + i;
                destInterleaved[dst] = _outputRingL[src] * musicGain;
                destInterleaved[dst + 1] = _outputRingR[src] * musicGain;
            }

            _outputReadPos += toCopy;
            written += toCopy;
        }

        // Report exact logical position in source frames for lock-step SyncClock tracking
        double bufferedOutFrames = SynthesisHop - _outputReadPos;
        newSourceCursor = Math.Clamp(_analysisCursor - bufferedOutFrames * rate, 0.0, totalFrames);
        return written;
    }

    private bool SynthesizeNextHop(float[] pcm, long totalFrames, double rate)
    {
        long targetStart = (long)Math.Round(_analysisCursor);
        if (targetStart >= totalFrames)
            return false;

        long chosenStart = targetStart;
        if (_primed && _prevNaturalEndFrame >= 0)
        {
            chosenStart = FindBestPhaseAlignedStart(pcm, totalFrames, _prevNaturalEndFrame, targetStart);
        }

        if (!_primed)
        {
            // First hop: fade in smoothly from silence on first half, store second half as tail
            for (int i = 0; i < SynthesisHop; i++)
            {
                long f = chosenStart + i;
                float l = 0f, r = 0f;
                if ((ulong)f < (ulong)totalFrames)
                {
                    int idx = (int)(f << 1);
                    l = pcm[idx];
                    r = pcm[idx + 1];
                }
                _outputRingL[i] = l;
                _outputRingR[i] = r;
            }

            for (int i = 0; i < SynthesisHop; i++)
            {
                long f = chosenStart + SynthesisHop + i;
                float l = 0f, r = 0f;
                if ((ulong)f < (ulong)totalFrames)
                {
                    int idx = (int)(f << 1);
                    l = pcm[idx];
                    r = pcm[idx + 1];
                }
                float w = _hann[SynthesisHop + i];
                _tailL[i] = l * w;
                _tailR[i] = r * w;
            }

            _primed = true;
        }
        else
        {
            // Overlap-add previous grain's second half (_tail) with new grain's first half (exact Hann COLA!)
            for (int i = 0; i < SynthesisHop; i++)
            {
                long f = chosenStart + i;
                float l = 0f, r = 0f;
                if ((ulong)f < (ulong)totalFrames)
                {
                    int idx = (int)(f << 1);
                    l = pcm[idx];
                    r = pcm[idx + 1];
                }
                float w = _hann[i];
                _outputRingL[i] = _tailL[i] + l * w;
                _outputRingR[i] = _tailR[i] + r * w;
            }

            // Prepare new grain's second half as the next tail
            for (int i = 0; i < SynthesisHop; i++)
            {
                long f = chosenStart + SynthesisHop + i;
                float l = 0f, r = 0f;
                if ((ulong)f < (ulong)totalFrames)
                {
                    int idx = (int)(f << 1);
                    l = pcm[idx];
                    r = pcm[idx + 1];
                }
                float w = _hann[SynthesisHop + i];
                _tailL[i] = l * w;
                _tailR[i] = r * w;
            }
        }

        _prevNaturalEndFrame = chosenStart + SynthesisHop;
        _analysisCursor += SynthesisHop * rate;
        _outputReadPos = 0;
        return true;
    }

    private static long FindBestPhaseAlignedStart(float[] pcm, long totalFrames, long referenceFrame, long targetFrame)
    {
        if (referenceFrame < 0 || referenceFrame + CorrelationLen >= totalFrames)
            return targetFrame;

        long minCand = Math.Max(0L, targetFrame - SearchRadius);
        long maxCand = Math.Min(totalFrames - CorrelationLen - 1, targetFrame + SearchRadius);
        if (minCand >= maxCand)
            return targetFrame;

        long bestPos = targetFrame;
        float bestScore = float.NegativeInfinity;

        for (long cand = minCand; cand <= maxCand; cand += SearchStep)
        {
            float corr = 0f;
            float energy = 1e-6f;
            for (int k = 0; k < CorrelationLen; k += 2)
            {
                int refIdx = (int)((referenceFrame + k) << 1);
                int candIdx = (int)((cand + k) << 1);
                float a = pcm[refIdx] + pcm[refIdx + 1];
                float b = pcm[candIdx] + pcm[candIdx + 1];
                corr += a * b;
                energy += b * b;
            }

            float normScore = corr / MathF.Sqrt(energy);
            if (normScore > bestScore)
            {
                bestScore = normScore;
                bestPos = cand;
            }
        }

        return bestPos;
    }
}
