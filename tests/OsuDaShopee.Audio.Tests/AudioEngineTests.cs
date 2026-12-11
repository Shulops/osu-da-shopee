using NAudio.Wave;
using OsuDaShopee.Audio;
using OsuDaShopee.Core.Beatmaps;
using OsuDaShopee.Core.Settings;

namespace OsuDaShopee.Audio.Tests;

public sealed class AudioEngineTests
{
    [Fact]
    public void ProceduralHitsounds_AllEffects_NonEmptyFiniteAndBounded()
    {
        Dictionary<SoundEffectId, float[]> bank = ProceduralHitsounds.BuildAll(48000);

        SoundEffectId[] allEffects = Enum.GetValues<SoundEffectId>();
        Assert.Equal(allEffects.Length, bank.Count);

        foreach (SoundEffectId id in allEffects)
        {
            Assert.True(bank.TryGetValue(id, out float[]? samples), $"Missing hitsound {id}");
            Assert.NotNull(samples);
            Assert.True(samples.Length > 512, $"{id} buffer too short: {samples.Length}");
            Assert.Equal(0, samples.Length % 2);

            double sumSq = 0.0;
            float peak = 0.0f;
            foreach (float s in samples)
            {
                Assert.True(float.IsFinite(s), $"{id} contains non-finite sample {s}");
                float abs = MathF.Abs(s);
                if (abs > peak)
                    peak = abs;
                sumSq += s * s;
            }

            double rms = Math.Sqrt(sumSq / samples.Length);
            Assert.True(rms > 0.005, $"{id} RMS too quiet: {rms}");
            Assert.True(peak <= 1.0f, $"{id} peak exceeds 1.0f: {peak}");
        }
    }

    [Fact]
    public void ProceduralHitsounds_SkinOverrideWav_LoadsValidAndFallsBackOnCorrupt()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"ods-skin-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            string validWavPath = Path.Combine(tempDir, "hitnormal.wav");
            var pcm22kMono = new float[2205];
            for (int i = 0; i < pcm22kMono.Length; i++)
                pcm22kMono[i] = 0.5f * MathF.Sin(2f * MathF.PI * 660f * i / 22050f);

            using (var writer = new WaveFileWriter(validWavPath, WaveFormat.CreateIeeeFloatWaveFormat(22050, 1)))
            {
                writer.WriteSamples(pcm22kMono, 0, pcm22kMono.Length);
            }

            string corruptWavPath = Path.Combine(tempDir, "HitClap.wav");
            File.WriteAllBytes(corruptWavPath, [0x42, 0x41, 0x44, 0x21, 0x00, 0xFF]);

            Dictionary<SoundEffectId, float[]> bank = ProceduralHitsounds.BuildAll(48000, tempDir);

            // Resampled 0.1s @ 48kHz stereo should be ~9600 floats (well above synthesized ~65ms HitNormal)
            Assert.True(bank[SoundEffectId.HitNormal].Length >= 9000,
                $"Expected overridden resampled HitNormal length >= 9000, got {bank[SoundEffectId.HitNormal].Length}");
            Assert.Equal(0, bank[SoundEffectId.HitNormal].Length % 2);

            // Corrupt HitClap override must cleanly fall back to synthesized sample
            Assert.True(bank[SoundEffectId.HitClap].Length > 512);
            foreach (float s in bank[SoundEffectId.HitClap])
                Assert.True(float.IsFinite(s) && MathF.Abs(s) <= 1.0f);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void RhythmAudioMixer_MixesMusicAnd32Voices_WithoutClippingOrSampleDrift()
    {
        const int sampleRate = 48000;
        Dictionary<SoundEffectId, float[]> hitsounds = ProceduralHitsounds.BuildAll(sampleRate);
        var mixer = new RhythmAudioMixer(sampleRate, hitsounds);

        // 1 second stereo music at loud amplitude
        var music = new float[sampleRate * 2];
        for (int i = 0; i < sampleRate; i++)
        {
            float val = 0.85f * MathF.Sin(2f * MathF.PI * 220f * i / sampleRate);
            music[i * 2] = val;
            music[i * 2 + 1] = val;
        }

        mixer.LoadMusic(music, sampleRate);
        Assert.Equal(1000.0, mixer.MusicDurationMs, precision: 2);

        for (int v = 0; v < 32; v++)
            mixer.TriggerHitsound(v % 2 == 0 ? SoundEffectId.HitNormal : SoundEffectId.HitFinish, 1.0f);

        mixer.Play();
        Assert.True(mixer.IsMusicPlaying);

        var chunk = new float[480 * 2];
        for (int step = 0; step < 100; step++)
        {
            int samplesRead = mixer.Read(chunk.AsSpan());
            Assert.Equal(chunk.Length, samplesRead);
            foreach (float s in chunk)
            {
                Assert.True(float.IsFinite(s), "Mixer output sample is non-finite");
                Assert.True(MathF.Abs(s) <= 1.0f, $"Mixer output clipped past [-1, 1]: {s}");
            }
        }

        Assert.Equal(48000L, mixer.MixedMusicFrames);
        Assert.Equal(48000L, mixer.TotalOutputFramesMixed);

        mixer.SeekMs(500.0);
        Assert.Equal(24000L, mixer.MixedMusicFrames);

        Span<float> spectrum = stackalloc float[32];
        mixer.CopySpectrumBars(spectrum);
        float maxBar = 0f;
        for (int i = 0; i < 32; i++)
        {
            Assert.True(float.IsFinite(spectrum[i]), $"Spectrum bar {i} is non-finite");
            Assert.InRange(spectrum[i], 0.0f, 1.0f);
            if (spectrum[i] > maxBar)
                maxBar = spectrum[i];
        }

        Assert.True(maxBar > 0.0f, "Spectrum visualizer reported all zeros despite active audio");
    }

    [Fact]
    public void RhythmAudioMixer_ResamplesMusicAndClampsVolumes()
    {
        Dictionary<SoundEffectId, float[]> hitsounds = ProceduralHitsounds.BuildAll(48000);
        var mixer = new RhythmAudioMixer(48000, hitsounds);

        // 0.5 seconds at 44100 Hz stereo
        int frames44k = 22050;
        var music44k = new float[frames44k * 2];
        for (int i = 0; i < frames44k; i++)
        {
            float val = 0.4f * MathF.Sin(2f * MathF.PI * 440f * i / 44100f);
            music44k[i * 2] = val;
            music44k[i * 2 + 1] = val;
        }

        mixer.LoadMusic(music44k, 44100);
        Assert.InRange(mixer.MusicDurationMs, 495.0, 505.0);

        mixer.MasterVolume = 2.5f;
        mixer.MusicVolume = -1.0f;
        mixer.SfxVolume = float.NaN;
        Assert.Equal(1.0f, mixer.MasterVolume);
        Assert.Equal(0.0f, mixer.MusicVolume);
        Assert.InRange(mixer.SfxVolume, 0.0f, 1.0f);

        // Paused music + TriggerHitFlags should output SFX without advancing music frames
        mixer.TriggerHitFlags(HitSoundFlags.Finish | HitSoundFlags.Clap, 1.0f);
        var buf = new float[960];
        int read = mixer.Read(buf.AsSpan());
        Assert.Equal(960, read);
        Assert.Equal(0L, mixer.MixedMusicFrames);
        Assert.Equal(480L, mixer.TotalOutputFramesMixed);
        Assert.Contains(buf, s => MathF.Abs(s) > 1e-4f);
    }

    [Fact]
    public void SyncClock_LeadInToMusic_PllConvergenceAndMonotonicity()
    {
        var clock = new SyncClock();
        int musicStartCalls = 0;
        clock.OnMusicStartRequested += () => musicStartCalls++;

        clock.StartWithLeadIn(-1500.0);
        Assert.True(clock.IsRunning);
        Assert.False(clock.HasMusicStarted);
        Assert.Equal(-1500.0, clock.CurrentTimeMs, precision: 6);

        const double dt = 6.94; // 144 Hz frame delta
        double prev = clock.CurrentTimeMs;
        for (int i = 0; i < 230; i++)
        {
            clock.Update(dt, hardwareMusicTimeMs: 0.0, isHardwarePlaying: false);
            Assert.True(clock.CurrentTimeMs >= prev, "Clock regressed during lead-in");
            prev = clock.CurrentTimeMs;
        }

        Assert.True(clock.HasMusicStarted);
        Assert.Equal(1, musicStartCalls);
        Assert.True(clock.CurrentTimeMs >= 0.0);

        // +1.5 ms hardware ahead error -> gentle 0.05 PLL pull forward
        double beforePosErr = clock.CurrentTimeMs;
        double hwAhead = beforePosErr + dt + 1.5;
        clock.Update(dt, hwAhead, isHardwarePlaying: true);
        double expectedPosErr = beforePosErr + dt + (1.5 * 0.05);
        Assert.Equal(expectedPosErr, clock.CurrentTimeMs, precision: 4);
        Assert.True(clock.CurrentTimeMs >= beforePosErr);

        // -1.5 ms hardware behind error -> slows gently without going below previous frame time
        double beforeNegErr = clock.CurrentTimeMs;
        double hwBehind = beforeNegErr + dt - 1.5;
        clock.Update(dt, hwBehind, isHardwarePlaying: true);
        double expectedNegErr = beforeNegErr + dt - (1.5 * 0.05);
        Assert.Equal(expectedNegErr, clock.CurrentTimeMs, precision: 4);
        Assert.True(clock.CurrentTimeMs >= beforeNegErr, "Monotonicity violated on -1.5 ms drift");

        // Larger negative error with small dt must still clamp >= previous frame time
        double beforeClamp = clock.CurrentTimeMs;
        clock.Update(1.0, hardwareMusicTimeMs: beforeClamp - 15.0, isHardwarePlaying: true);
        Assert.Equal(beforeClamp, clock.CurrentTimeMs, precision: 6);

        // +40 ms error (> 25 ms threshold) -> clean snap
        double beforeSnap = clock.CurrentTimeMs;
        double hwSnap = beforeSnap + dt + 40.0;
        clock.Update(dt, hwSnap, isHardwarePlaying: true);
        Assert.Equal(hwSnap, clock.CurrentTimeMs, precision: 4);
    }

    [Fact]
    public void Mp3Decoder_CorruptFile_ThrowsMp3DecodeException_AndSanitizesFallbackTitle()
    {
        string tempMp3 = Path.Combine(Path.GetTempPath(), $"ods-corrupt-{Guid.NewGuid():N}.mp3");
        File.WriteAllText(tempMp3, "NOT A VALID MP3 STREAM AT ALL 1234567890");

        try
        {
            Assert.Throws<Mp3DecodeException>(() => Mp3Decoder.Decode(tempMp3));
            Assert.Throws<Mp3DecodeException>(() => Mp3Decoder.Decode(tempMp3 + ".missing.mp3"));
        }
        finally
        {
            if (File.Exists(tempMp3))
                File.Delete(tempMp3);
        }

        string clean = Mp3Decoder.SanitizeFallbackTitle("01 - Artist_Name (Official Video).mp3");
        Assert.Equal("Artist Name (Official Video)", clean);

        string cleanDot = Mp3Decoder.SanitizeFallbackTitle(@"C:\Music\07. Cool_Song_Mix.mp3");
        Assert.Equal("Cool Song Mix", cleanDot);

        var mono = new float[44100];
        for (int i = 0; i < mono.Length; i++)
            mono[i] = ((i / 1000) % 2 == 0 ? 0.8f : 0.2f) * MathF.Sin(2f * MathF.PI * 330f * i / 44100f);

        float[] peaks = Mp3Decoder.ComputeWaveformPeaks(mono, barCount: 240);
        Assert.Equal(240, peaks.Length);
        float maxPeak = 0f;
        foreach (float bar in peaks)
        {
            Assert.True(float.IsFinite(bar));
            Assert.InRange(bar, 0.0f, 1.0f);
            if (bar > maxPeak)
                maxPeak = bar;
        }
        Assert.Equal(1.0f, maxPeak, precision: 4);

        float[] silentPeaks = Mp3Decoder.ComputeWaveformPeaks(new float[1000], barCount: 240);
        Assert.Equal(240, silentPeaks.Length);
        Assert.All(silentPeaks, p => Assert.Equal(0.0f, p));
    }

    [Fact]
    public void Mp3Decoder_ValidEncodedMp3_DecodesDspPlaybackAndId3Metadata()
    {
        string tempMp3 = Path.Combine(Path.GetTempPath(), $"ods-valid-{Guid.NewGuid():N}.mp3");

        try
        {
            // Encode 0.6 seconds of 440 Hz stereo 16-bit PCM to a real MP3 via Media Foundation
            const int srcRate = 44100;
            const int frames = 26460;
            var pcmBytes = new byte[frames * 4];
            for (int i = 0; i < frames; i++)
            {
                short s = (short)(Math.Sin(2.0 * Math.PI * 440.0 * i / srcRate) * 18000.0);
                int idx = i * 4;
                pcmBytes[idx] = (byte)(s & 0xFF);
                pcmBytes[idx + 1] = (byte)((s >> 8) & 0xFF);
                pcmBytes[idx + 2] = pcmBytes[idx];
                pcmBytes[idx + 3] = pcmBytes[idx + 1];
            }

            using (var ms = new MemoryStream(pcmBytes))
            using (var raw = new RawSourceWaveStream(ms, new WaveFormat(srcRate, 16, 2)))
            {
                MediaFoundationEncoder.EncodeToMp3(raw, tempMp3, 192000);
            }

            using (TagLib.File tagFile = TagLib.File.Create(tempMp3))
            {
                tagFile.Tag.Title = "Test Track 日本語";
                tagFile.Tag.Performers = ["Test Artist"];
                tagFile.Tag.Album = "Test Album";
                tagFile.Save();
            }

            DecodedMp3 decoded = Mp3Decoder.Decode(tempMp3, targetPlaybackSampleRate: 48000);

            Assert.Equal(48000, decoded.PlaybackSampleRate);
            Assert.True(decoded.StereoPlayback.Length > 40000);
            Assert.Equal(0, decoded.StereoPlayback.Length % 2);
            Assert.True(decoded.MonoDsp44100.Length > 20000);
            Assert.Equal("Test Track 日本語", decoded.Metadata.Title);
            Assert.Equal("Test Artist", decoded.Metadata.Artist);
            Assert.Equal("Test Album", decoded.Metadata.Album);
            Assert.InRange(decoded.Metadata.DurationMs, 450.0, 900.0);
            Assert.Equal(240, decoded.Metadata.WaveformPeaks.Length);
            Assert.All(decoded.StereoPlayback, s => Assert.True(float.IsFinite(s) && MathF.Abs(s) <= 1.5f));
            Assert.All(decoded.MonoDsp44100, s => Assert.True(float.IsFinite(s)));
        }
        finally
        {
            if (File.Exists(tempMp3))
                File.Delete(tempMp3);
        }
    }

    [Fact]
    public void AudioEngine_LifecycleAndSettings_OperatesWithoutThrowing()
    {
        using var engine = new AudioEngine();
        Assert.True(engine.SampleRate >= 8000);
        Assert.NotNull(engine.Mixer);
        Assert.NotNull(engine.Clock);

        var settings = new UserSettings
        {
            MasterVolume = 0.6f,
            MusicVolume = 0.7f,
            SfxVolume = 0.8f,
            GlobalAudioOffsetMs = -15.0
        };
        engine.ApplySettings(settings);
        Assert.Equal(0.6f, engine.Mixer.MasterVolume, precision: 4);
        Assert.Equal(0.7f, engine.Mixer.MusicVolume, precision: 4);
        Assert.Equal(0.8f, engine.Mixer.SfxVolume, precision: 4);
        Assert.Equal(-15.0, engine.Clock.GlobalAudioOffsetMs, precision: 4);

        var track = new float[engine.SampleRate * 2];
        engine.StartGameplayTrack(track, engine.SampleRate, leadInStartMs: -50.0);
        Assert.False(engine.Mixer.IsMusicPlaying);

        engine.UpdateClock(30.0);
        Assert.False(engine.Mixer.IsMusicPlaying);

        engine.UpdateClock(30.0);
        Assert.True(engine.Clock.HasMusicStarted);
        Assert.True(engine.Mixer.IsMusicPlaying);

        engine.PauseGameplay();
        Assert.False(engine.Mixer.IsMusicPlaying);
        Assert.False(engine.Clock.IsRunning);

        engine.ResumeGameplay(rewindMs: 5.0);
        Assert.True(engine.Clock.IsRunning);

        engine.PlayPreview(track, engine.SampleRate, startMs: 250.0);
        Assert.True(engine.Mixer.IsMusicPlaying);
        engine.StopPreview();
        Assert.False(engine.Mixer.IsMusicPlaying);

        engine.UnloadTrack();
    }

    [Fact]
    public void RhythmAudioMixer_ReadAndTrigger_PerformZeroHeapAllocations()
    {
        const int sampleRate = 48000;
        Dictionary<SoundEffectId, float[]> hitsounds = ProceduralHitsounds.BuildAll(sampleRate);
        var mixer = new RhythmAudioMixer(sampleRate, hitsounds);
        var music = new float[sampleRate * 2];
        for (int i = 0; i < music.Length; i++)
            music[i] = 0.25f * MathF.Sin(i * 0.02f);

        mixer.LoadMusic(music, sampleRate);
        mixer.Play();

        var chunk = new float[480 * 2];
        Span<float> spectrum = stackalloc float[32];

        // Warmup so JIT and static initialization are complete before measuring allocations
        for (int w = 0; w < 10; w++)
        {
            mixer.TriggerHitFlags(HitSoundFlags.Normal | HitSoundFlags.Clap);
            mixer.Read(chunk.AsSpan());
            mixer.CopySpectrumBars(spectrum);
        }

        long allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
        for (int step = 0; step < 50; step++)
        {
            mixer.TriggerHitsound(SoundEffectId.HitNormal, 0.9f);
            mixer.Read(chunk.AsSpan());
            mixer.CopySpectrumBars(spectrum);
        }
        long allocatedAfter = GC.GetAllocatedBytesForCurrentThread();

        Assert.Equal(allocatedBefore, allocatedAfter);
    }
}
