using NAudio.Wave;
using OsuDaShopee.Core.Beatmaps;

namespace OsuDaShopee.Audio;

/// <summary>
/// Lock-free, zero-allocation real-time audio mixer combining stereo music RAM playback,
/// a 32-voice hitsound pool, soft limiting, and a 32-band spectrum visualizer tap.
/// </summary>
public sealed class RhythmAudioMixer : ISampleProvider
{
    private const int MaxVoices = 32;
    private const int TriggerQueueCapacity = 128; // power of 2
    private const int TriggerQueueMask = TriggerQueueCapacity - 1;
    private const int SpectrumWindowSize = 512; // power of 2
    private const int SpectrumRingMask = SpectrumWindowSize - 1;
    private const int SpectrumBarCount = 32;
    private const float LimiterThreshold = 0.92f;
    private const float LimiterHeadroom = 1.0f - LimiterThreshold;

    private readonly int _sampleRate;
    private readonly float[]?[] _hitsoundBuffers;
    private readonly ActiveVoice[] _voices = new ActiveVoice[MaxVoices];
    private readonly TriggerSlot[] _triggerQueue = new TriggerSlot[TriggerQueueCapacity];

    private readonly float[] _spectrumRing = new float[SpectrumWindowSize];
    private readonly float[] _spectrumSnapshot = new float[SpectrumWindowSize];
    private readonly float[] _hannWindow = new float[SpectrumWindowSize];
    private readonly float[] _goertzelCoeffs = new float[SpectrumBarCount];
    private readonly float[] _smoothedSpectrum = new float[SpectrumBarCount];

    private long _enqueuePos;
    private long _dequeuePos;
    private long _voiceAgeCounter;

    private MusicTrack? _currentTrack;
    private long _totalOutputFramesMixed;
    private long _syncSeq;
    private int _spectrumRingWritePos;

    private float _masterVolume = 0.85f;
    private float _musicVolume = 0.80f;
    private float _sfxVolume = 0.90f;
    private long _playbackRateBits = BitConverter.DoubleToInt64Bits(1.0);

    public RhythmAudioMixer(int sampleRate, Dictionary<SoundEffectId, float[]> hitsounds)
    {
        if (sampleRate <= 0)
            throw new ArgumentOutOfRangeException(nameof(sampleRate), "Mixer sample rate must be positive.");
        ArgumentNullException.ThrowIfNull(hitsounds);

        _sampleRate = sampleRate;
        WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(sampleRate, 2);

        SoundEffectId[] ids = Enum.GetValues<SoundEffectId>();
        _hitsoundBuffers = new float[ids.Length][];
        foreach (SoundEffectId id in ids)
        {
            if (hitsounds.TryGetValue(id, out float[]? data) && data is { Length: >= 2 })
                _hitsoundBuffers[(int)id] = data;
        }

        for (int i = 0; i < TriggerQueueCapacity; i++)
            _triggerQueue[i].Sequence = i;

        InitSpectrumTables();
    }

    public void ReplaceHitsoundBank(Dictionary<SoundEffectId, float[]> hitsounds)
    {
        ArgumentNullException.ThrowIfNull(hitsounds);
        foreach (SoundEffectId id in Enum.GetValues<SoundEffectId>())
        {
            if (hitsounds.TryGetValue(id, out float[]? data) && data is { Length: >= 2 })
                Volatile.Write(ref _hitsoundBuffers[(int)id], data);
        }
    }

    public WaveFormat WaveFormat { get; }

    public long MixedMusicFrames
    {
        get
        {
            MusicTrack? track = Volatile.Read(ref _currentTrack);
            return track is not null ? Interlocked.Read(ref track.FrameCursor) : 0L;
        }
    }

    public bool IsMusicPlaying
    {
        get
        {
            MusicTrack? track = Volatile.Read(ref _currentTrack);
            return track is not null && Volatile.Read(ref track.IsPlaying) != 0;
        }
    }

    public double MusicDurationMs
    {
        get
        {
            MusicTrack? track = Volatile.Read(ref _currentTrack);
            return track is null ? 0.0 : (track.FrameCount * 1000.0) / _sampleRate;
        }
    }

    public long TotalOutputFramesMixed => Volatile.Read(ref _totalOutputFramesMixed);

    public void GetSyncSnapshot(out long mixedMusicFrames, out long totalOutputFramesMixed)
    {
        while (true)
        {
            long seq1 = Volatile.Read(ref _syncSeq);
            if ((seq1 & 1L) != 0)
            {
                Thread.SpinWait(1);
                continue;
            }

            Thread.MemoryBarrier();
            MusicTrack? track = Volatile.Read(ref _currentTrack);
            long musicFrames = track is not null ? Interlocked.Read(ref track.FrameCursor) : 0L;
            long totalOut = Volatile.Read(ref _totalOutputFramesMixed);
            Thread.MemoryBarrier();

            long seq2 = Volatile.Read(ref _syncSeq);
            if (seq1 == seq2)
            {
                mixedMusicFrames = musicFrames;
                totalOutputFramesMixed = totalOut;
                return;
            }
        }
    }

    public float MasterVolume
    {
        get => Volatile.Read(ref _masterVolume);
        set => Volatile.Write(ref _masterVolume, ClampVolume(value, Volatile.Read(ref _masterVolume)));
    }

    public float MusicVolume
    {
        get => Volatile.Read(ref _musicVolume);
        set => Volatile.Write(ref _musicVolume, ClampVolume(value, Volatile.Read(ref _musicVolume)));
    }

    public float SfxVolume
    {
        get => Volatile.Read(ref _sfxVolume);
        set => Volatile.Write(ref _sfxVolume, ClampVolume(value, Volatile.Read(ref _sfxVolume)));
    }

    public double PlaybackRate
    {
        get => BitConverter.Int64BitsToDouble(Interlocked.Read(ref _playbackRateBits));
        set
        {
            double clamped = double.IsFinite(value) ? Math.Clamp(value, 0.50, 4.00) : 1.0;
            Interlocked.Exchange(ref _playbackRateBits, BitConverter.DoubleToInt64Bits(clamped));
        }
    }

    public void LoadMusic(float[] stereoPcm, int sampleRate)
    {
        ArgumentNullException.ThrowIfNull(stereoPcm);
        if (sampleRate <= 0)
            throw new ArgumentOutOfRangeException(nameof(sampleRate), "Source sample rate must be positive.");

        if (Volatile.Read(ref _currentTrack) is { } oldTrack)
            Volatile.Write(ref oldTrack.IsPlaying, 0);

        float[] prepared = AudioResampler.ResampleInterleaved(stereoPcm, 2, sampleRate, _sampleRate);
        Volatile.Write(ref _currentTrack, new MusicTrack(prepared));
    }

    public void UnloadMusic()
    {
        if (Volatile.Read(ref _currentTrack) is { } oldTrack)
            Volatile.Write(ref oldTrack.IsPlaying, 0);

        Volatile.Write(ref _currentTrack, null);
    }

    public void Play()
    {
        if (Volatile.Read(ref _currentTrack) is { } track)
            Volatile.Write(ref track.IsPlaying, 1);
    }

    public void Pause()
    {
        if (Volatile.Read(ref _currentTrack) is { } track)
            Volatile.Write(ref track.IsPlaying, 0);
    }

    public void SeekMs(double ms)
    {
        if (!double.IsFinite(ms))
            return;

        MusicTrack? track = Volatile.Read(ref _currentTrack);
        if (track is null)
            return;

        double targetPos = Math.Clamp((ms / 1000.0) * _sampleRate, 0.0, track.FrameCount);
        long targetFrame = (long)Math.Round(targetPos);
        Interlocked.Increment(ref track.SeekGeneration);
        Interlocked.Exchange(ref track.FrameCursorBits, BitConverter.DoubleToInt64Bits(targetPos));
        Interlocked.Exchange(ref track.FrameCursor, targetFrame);
        Interlocked.Increment(ref track.SeekGeneration);
    }

    public void TriggerHitsound(SoundEffectId id, float gain = 1.0f)
    {
        int index = (int)id;
        if ((uint)index >= (uint)_hitsoundBuffers.Length || _hitsoundBuffers[index] is null)
            return;

        float safeGain = float.IsFinite(gain) ? Math.Clamp(gain, 0.0f, 2.0f) : 1.0f;
        if (safeGain <= 0.0f)
            return;

        // Bounded lock-free MPMC enqueue (zero allocation). Drops new trigger gracefully if full.
        while (true)
        {
            long pos = Volatile.Read(ref _enqueuePos);
            ref TriggerSlot slot = ref _triggerQueue[pos & TriggerQueueMask];
            long seq = Volatile.Read(ref slot.Sequence);
            long diff = seq - pos;

            if (diff == 0)
            {
                if (Interlocked.CompareExchange(ref _enqueuePos, pos + 1, pos) == pos)
                {
                    slot.Id = id;
                    slot.Gain = safeGain;
                    Volatile.Write(ref slot.Sequence, pos + 1);
                    return;
                }
            }
            else if (diff < 0)
            {
                return;
            }
        }
    }

    public void TriggerHitFlags(HitSoundFlags flags, float gain = 1.0f)
    {
        // Always fire HitNormal cleanly as the core hit feedback; keep secondary layers tasteful so they enhance rather than mask HitNormal.
        TriggerHitsound(SoundEffectId.HitNormal, gain);

        if ((flags & HitSoundFlags.Whistle) != 0)
            TriggerHitsound(SoundEffectId.HitWhistle, gain * 0.42f);

        if ((flags & HitSoundFlags.Finish) != 0)
            TriggerHitsound(SoundEffectId.HitFinish, gain * 0.55f);

        if ((flags & HitSoundFlags.Clap) != 0)
            TriggerHitsound(SoundEffectId.HitClap, gain * 0.48f);
    }

    public int Read(float[] buffer, int offset, int count)
    {
        return Read(buffer.AsSpan(offset, count));
    }

    public int Read(Span<float> buffer)
    {
        int requestedSamples = buffer.Length;
        if (requestedSamples <= 0)
            return 0;

        buffer.Clear();

        int stereoSamples = requestedSamples & ~1;
        int framesRequested = stereoSamples >> 1;

        DrainTriggerQueue();

        float master = Volatile.Read(ref _masterVolume);
        float musicGain = master * Volatile.Read(ref _musicVolume);
        float sfxGain = master * Volatile.Read(ref _sfxVolume);

        MusicTrack? track = Volatile.Read(ref _currentTrack);
        bool trackIsPlaying = track is not null && Volatile.Read(ref track.IsPlaying) != 0;
        long seekGen = 0;
        long startPosBits = 0;
        double endPos = 0.0;
        double rate = PlaybackRate;

        if (track is not null && trackIsPlaying && framesRequested > 0)
        {
            seekGen = Volatile.Read(ref track.SeekGeneration);
            if ((seekGen & 1L) == 0)
            {
                startPosBits = Interlocked.Read(ref track.FrameCursorBits);
                double startPos = BitConverter.Int64BitsToDouble(startPosBits);
                float[] pcm = track.StereoPcm;

                if (Math.Abs(rate - 1.0) < 1e-4)
                {
                    long startFrame = Math.Clamp((long)Math.Floor(startPos), 0L, track.FrameCount);
                    long availableFrames = track.FrameCount - startFrame;
                    int framesToCopy = availableFrames > 0 ? (int)Math.Min(framesRequested, availableFrames) : 0;

                    for (int f = 0; f < framesToCopy; f++)
                    {
                        int srcIdx = (int)((startFrame + f) << 1);
                        int dstIdx = f << 1;
                        buffer[dstIdx] = pcm[srcIdx] * musicGain;
                        buffer[dstIdx + 1] = pcm[srcIdx + 1] * musicGain;
                    }

                    endPos = Math.Min(track.FrameCount, startFrame + framesToCopy);
                }
                else
                {
                    int framesProduced = 0;
                    bool reachedEnd = false;
                    long maxIdx = track.FrameCount - 1;

                    if (maxIdx >= 0)
                    {
                        for (int f = 0; f < framesRequested; f++)
                        {
                            double srcPos = startPos + f * rate;
                            if (srcPos >= track.FrameCount)
                            {
                                reachedEnd = true;
                                break;
                            }

                            long idx0 = (long)srcPos;
                            if (idx0 > maxIdx) idx0 = maxIdx;
                            long idx1 = idx0 < maxIdx ? idx0 + 1 : idx0;
                            float frac = (float)(srcPos - idx0);
                            float invFrac = 1.0f - frac;

                            int s0 = (int)(idx0 << 1);
                            int s1 = (int)(idx1 << 1);
                            int dstIdx = f << 1;

                            buffer[dstIdx] = (pcm[s0] * invFrac + pcm[s1] * frac) * musicGain;
                            buffer[dstIdx + 1] = (pcm[s0 + 1] * invFrac + pcm[s1 + 1] * frac) * musicGain;
                            framesProduced++;
                        }
                    }
                    else
                    {
                        reachedEnd = true;
                    }

                    endPos = reachedEnd
                        ? track.FrameCount
                        : Math.Min(track.FrameCount, startPos + framesProduced * rate);
                }
            }
        }

        if (stereoSamples > 0)
        {
            for (int v = 0; v < MaxVoices; v++)
            {
                ref ActiveVoice voice = ref _voices[v];
                if (!voice.Active || voice.Buffer is null)
                    continue;

                float[] voiceData = voice.Buffer;
                int usableLen = voiceData.Length & ~1;
                int remaining = usableLen - voice.FloatIndex;
                int toMix = remaining < stereoSamples ? remaining : stereoSamples;
                float voiceGain = voice.Gain * sfxGain;

                int srcOffset = voice.FloatIndex;
                for (int i = 0; i < toMix; i++)
                    buffer[i] += voiceData[srcOffset + i] * voiceGain;

                voice.FloatIndex += toMix;
                if (voice.FloatIndex >= usableLen)
                {
                    voice.Active = false;
                    voice.Buffer = null;
                }
            }
        }

        int writePos = _spectrumRingWritePos;
        for (int i = 0; i < stereoSamples; i += 2)
        {
            float l = SoftLimit(buffer[i]);
            float r = SoftLimit(buffer[i + 1]);
            buffer[i] = l;
            buffer[i + 1] = r;

            _spectrumRing[writePos] = 0.5f * (l + r);
            writePos = (writePos + 1) & SpectrumRingMask;
        }
        Volatile.Write(ref _spectrumRingWritePos, writePos);

        if (stereoSamples < requestedSamples)
            buffer[stereoSamples] = SoftLimit(buffer[stereoSamples]);

        // Wait-free single-writer seqlock committing music frame cursor and total output frames together.
        long commitSeq = Volatile.Read(ref _syncSeq);
        Volatile.Write(ref _syncSeq, commitSeq + 1);
        Thread.MemoryBarrier();

        if (track is not null && trackIsPlaying && framesRequested > 0 && (seekGen & 1L) == 0)
        {
            long endPosBits = BitConverter.DoubleToInt64Bits(endPos);
            if (ReferenceEquals(Volatile.Read(ref _currentTrack), track) &&
                Volatile.Read(ref track.SeekGeneration) == seekGen &&
                Interlocked.CompareExchange(ref track.FrameCursorBits, endPosBits, startPosBits) == startPosBits)
            {
                long endFrame = (long)Math.Round(endPos);
                Interlocked.Exchange(ref track.FrameCursor, endFrame);
                if (endPos >= track.FrameCount)
                    Volatile.Write(ref track.IsPlaying, 0);
            }
        }

        Volatile.Write(ref _totalOutputFramesMixed, Volatile.Read(ref _totalOutputFramesMixed) + framesRequested);

        Thread.MemoryBarrier();
        Volatile.Write(ref _syncSeq, commitSeq + 2);

        return requestedSamples;
    }

    public void CopySpectrumBars(Span<float> dest32)
    {
        int barCount = Math.Min(SpectrumBarCount, dest32.Length);
        if (barCount <= 0)
            return;

        int ringStart = Volatile.Read(ref _spectrumRingWritePos);
        double mean = 0.0;
        for (int i = 0; i < SpectrumWindowSize; i++)
        {
            float s = _spectrumRing[(ringStart + i) & SpectrumRingMask];
            if (!float.IsFinite(s))
                s = 0f;
            _spectrumSnapshot[i] = s;
            mean += s;
        }

        float dc = (float)(mean / SpectrumWindowSize);
        for (int i = 0; i < SpectrumWindowSize; i++)
            _spectrumSnapshot[i] = (_spectrumSnapshot[i] - dc) * _hannWindow[i];

        const float normScale = 2.0f / SpectrumWindowSize;
        for (int b = 0; b < SpectrumBarCount; b++)
        {
            float coeff = _goertzelCoeffs[b];
            float s1 = 0f;
            float s2 = 0f;
            for (int i = 0; i < SpectrumWindowSize; i++)
            {
                float s0 = _spectrumSnapshot[i] + coeff * s1 - s2;
                s2 = s1;
                s1 = s0;
            }

            float power = s1 * s1 + s2 * s2 - coeff * s1 * s2;
            float mag = MathF.Sqrt(Math.Max(0f, power)) * normScale;
            float compressed = Math.Clamp(MathF.Log10(1.0f + mag * 18.0f) / 1.35f, 0.0f, 1.0f);
            if (!float.IsFinite(compressed))
                compressed = 0f;

            float prev = _smoothedSpectrum[b];
            float alpha = compressed > prev ? 0.55f : 0.25f;
            float smoothed = prev + (compressed - prev) * alpha;
            _smoothedSpectrum[b] = smoothed;

            if (b < barCount)
                dest32[b] = smoothed;
        }
    }

    private void DrainTriggerQueue()
    {
        for (int n = 0; n < TriggerQueueCapacity; n++)
        {
            long pos = Volatile.Read(ref _dequeuePos);
            ref TriggerSlot slot = ref _triggerQueue[pos & TriggerQueueMask];
            long seq = Volatile.Read(ref slot.Sequence);
            long diff = seq - (pos + 1);

            if (diff != 0)
                break;

            SoundEffectId id = slot.Id;
            float gain = slot.Gain;
            Volatile.Write(ref _dequeuePos, pos + 1);
            Volatile.Write(ref slot.Sequence, pos + TriggerQueueCapacity);

            AllocateVoice(id, gain);
        }
    }

    private void AllocateVoice(SoundEffectId id, float gain)
    {
        float[]? data = _hitsoundBuffers[(int)id];
        if (data is null || data.Length < 2)
            return;

        int chosenIdx = -1;
        long oldestAge = long.MaxValue;

        for (int i = 0; i < MaxVoices; i++)
        {
            if (!_voices[i].Active)
            {
                chosenIdx = i;
                break;
            }

            if (_voices[i].Age < oldestAge)
            {
                oldestAge = _voices[i].Age;
                chosenIdx = i;
            }
        }

        if (chosenIdx < 0)
            chosenIdx = 0;

        ref ActiveVoice voice = ref _voices[chosenIdx];
        voice.Buffer = data;
        voice.FloatIndex = 0;
        voice.Gain = gain;
        voice.Age = ++_voiceAgeCounter;
        voice.Active = true;
    }

    private void InitSpectrumTables()
    {
        for (int i = 0; i < SpectrumWindowSize; i++)
            _hannWindow[i] = 0.5f * (1.0f - MathF.Cos((2.0f * MathF.PI * i) / (SpectrumWindowSize - 1)));

        double minFreq = 55.0;
        double maxFreq = Math.Min(12000.0, _sampleRate * 0.45);
        double logRatio = Math.Log(maxFreq / minFreq);

        for (int b = 0; b < SpectrumBarCount; b++)
        {
            double frac = b / (double)(SpectrumBarCount - 1);
            double freq = minFreq * Math.Exp(logRatio * frac);
            double omega = (2.0 * Math.PI * freq) / _sampleRate;
            _goertzelCoeffs[b] = (float)(2.0 * Math.Cos(omega));
        }
    }

    private static float SoftLimit(float sample)
    {
        if (!float.IsFinite(sample))
            return 0f;

        float abs = MathF.Abs(sample);
        if (abs <= LimiterThreshold)
            return sample;

        float compressed = LimiterThreshold + LimiterHeadroom * MathF.Tanh((abs - LimiterThreshold) / LimiterHeadroom);
        float limited = sample >= 0f ? compressed : -compressed;
        return Math.Clamp(limited, -1.0f, 1.0f);
    }

    private static float ClampVolume(float value, float fallback)
    {
        return float.IsFinite(value) ? Math.Clamp(value, 0.0f, 1.0f) : fallback;
    }

    private struct ActiveVoice
    {
        public float[]? Buffer;
        public int FloatIndex;
        public float Gain;
        public long Age;
        public bool Active;
    }

    private struct TriggerSlot
    {
        public long Sequence;
        public SoundEffectId Id;
        public float Gain;
    }

    private sealed class MusicTrack
    {
        public readonly float[] StereoPcm;
        public readonly long FrameCount;
        public long FrameCursor;
        public long FrameCursorBits;
        public long SeekGeneration;
        public int IsPlaying;

        public MusicTrack(float[] stereoPcm)
        {
            StereoPcm = stereoPcm;
            FrameCount = stereoPcm.Length / 2;
            FrameCursorBits = BitConverter.DoubleToInt64Bits(0.0);
        }
    }
}
