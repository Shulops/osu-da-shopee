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
    public void RhythmAudioMixer_WsolaPitchPreserving_ProducesFiniteAudioAndAdvancesCursorByRate()
    {
        Dictionary<SoundEffectId, float[]> hitsounds = ProceduralHitsounds.BuildAll(48000);
        var mixer = new RhythmAudioMixer(48000, hitsounds)
        {
            MasterVolume = 1.0f,
            MusicVolume = 1.0f,
            SfxVolume = 0.0f
        };

        // 2 seconds of 440 Hz stereo sine wave
        int frames = 96000;
        var music = new float[frames * 2];
        for (int i = 0; i < frames; i++)
        {
            float val = 0.5f * MathF.Sin(2f * MathF.PI * 440f * i / 48000f);
            music[i * 2] = val;
            music[i * 2 + 1] = val;
        }

        mixer.LoadMusic(music, 48000);
        mixer.PlaybackRate = 2.0;
        mixer.Play();

        var buf = new float[4096 * 2];
        int read = mixer.Read(buf.AsSpan());
        Assert.Equal(buf.Length, read);
        Assert.All(buf, s => Assert.True(float.IsFinite(s)));
        Assert.Contains(buf, s => MathF.Abs(s) > 0.05f);
        // At 2.0x speed, 4096 output frames should advance ~8192 music frames
        Assert.InRange(mixer.MixedMusicFrames, 7500L, 9000L);

        // Also test slowed 0.75x playback
        mixer.SeekMs(0.0);
        mixer.PlaybackRate = 0.75;
        Array.Clear(buf);
        mixer.Read(buf.AsSpan());
        Assert.All(buf, s => Assert.True(float.IsFinite(s)));
        Assert.Contains(buf, s => MathF.Abs(s) > 0.05f);
        Assert.InRange(mixer.MixedMusicFrames, 2600L, 3600L);
    }

    [Fact]
    public void AudioTrimmer_AndMediaUrlDownloader_TrimMp3AndValidateUrls()
    {
        Assert.True(MediaUrlDownloader.IsSupportedUrl("https://www.youtube.com/watch?v=dQw4w9WgXcQ"));
        Assert.True(MediaUrlDownloader.IsSupportedUrl("https://x.com/user/status/123456"));
        Assert.False(MediaUrlDownloader.IsSupportedUrl("not a url"));
        Assert.False(MediaUrlDownloader.IsSupportedUrl("ftp://example.com/file.mp3"));

        int sampleRate = 44100;
        int totalFrames = sampleRate * 4; // 4 seconds stereo
        var pcm = new float[totalFrames * 2];
        for (int i = 0; i < totalFrames; i++)
        {
            float v = 0.4f * MathF.Sin(2f * MathF.PI * 440f * i / sampleRate);
            pcm[i * 2] = v;
            pcm[i * 2 + 1] = v;
        }

        string tempMp3 = Path.Combine(Path.GetTempPath(), $"ods-trim-{Guid.NewGuid():N}.mp3");
        try
        {
            AudioTrimmer.TrimToMp3(pcm, sampleRate, startSec: 1.0, endSec: 2.5, tempMp3, "Trimmed Title", "Trimmed Artist");
            Assert.True(File.Exists(tempMp3));

            DecodedMp3 decoded = Mp3Decoder.Decode(tempMp3);
            Assert.InRange(decoded.Metadata.DurationMs, 1300.0, 1750.0);
            Assert.Equal("Trimmed Title", decoded.Metadata.Title);
            Assert.Equal("Trimmed Artist", decoded.Metadata.Artist);
        }
        finally
        {
            if (File.Exists(tempMp3))
                File.Delete(tempMp3);
        }

        // Also test 48000 Hz stereo (common WASAPI native rate)
        int rate48 = 48000;
        var pcm48 = new float[rate48 * 3 * 2];
        for (int i = 0; i < rate48 * 3; i++)
        {
            float v = 0.35f * MathF.Sin(2f * MathF.PI * 440f * i / rate48);
            pcm48[i * 2] = v;
            pcm48[i * 2 + 1] = v;
        }
        string tempMp3_48 = Path.Combine(Path.GetTempPath(), $"ods-trim48-{Guid.NewGuid():N}.mp3");
        try
        {
            AudioTrimmer.TrimToMp3(pcm48, rate48, startSec: 0.5, endSec: 2.0, tempMp3_48, "Trim 48k", "Artist");
            Assert.True(File.Exists(tempMp3_48));
        }
        finally
        {
            if (File.Exists(tempMp3_48))
                File.Delete(tempMp3_48);
        }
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
            mixer.GetSyncSnapshot(out _, out _);
            mixer.CopySpectrumBars(spectrum);
        }
        long allocatedAfter = GC.GetAllocatedBytesForCurrentThread();

        Assert.Equal(allocatedBefore, allocatedAfter);
    }

    [Fact]
    public async Task RhythmAudioMixer_GetSyncSnapshot_IsAtomicAndEofSafeAcrossConcurrentThreads()
    {
        const int sampleRate = 48000;
        const int trackFrames = 48000 * 2; // 2s = 200 chunks of 480 frames
        Dictionary<SoundEffectId, float[]> hitsounds = ProceduralHitsounds.BuildAll(sampleRate);
        var mixer = new RhythmAudioMixer(sampleRate, hitsounds);

        var track = new float[trackFrames * 2];
        for (int i = 0; i < track.Length; i++)
            track[i] = 0.2f * MathF.Sin(i * 0.01f);

        mixer.LoadMusic(track, sampleRate);
        mixer.Play();

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        int readerDone = 0;

        Task readerTask = Task.Run(() =>
        {
            var buf = new float[480 * 2];
            for (int c = 0; c < 220; c++)
            {
                mixer.Read(buf.AsSpan());
                Thread.SpinWait(50);
            }
            Volatile.Write(ref readerDone, 1);
        }, cts.Token);

        long prevMixed = 0;
        long prevTotal = 0;
        while (Volatile.Read(ref readerDone) == 0)
        {
            mixer.GetSyncSnapshot(out long mixed, out long total);
            Assert.True(mixed >= prevMixed, $"MixedMusicFrames regressed: {mixed} < {prevMixed}");
            Assert.True(total >= prevTotal, $"TotalOutputFramesMixed regressed: {total} < {prevTotal}");

            if (total < trackFrames)
                Assert.Equal(total, mixed);
            else
                Assert.Equal(trackFrames, mixed);

            prevMixed = mixed;
            prevTotal = total;
        }

        await readerTask;

        // Verify loading a fresh long track while short tracks hit EOF never inherits stale stop state
        var shortTrack = new float[480 * 2];
        var longTrack = new float[48000 * 4 * 2]; // 4 seconds
        for (int iter = 0; iter < 50; iter++)
        {
            mixer.LoadMusic(shortTrack, sampleRate);
            mixer.Play();
            // Spin-read chunk on background task to create tight EOF window
            Task eofRead = Task.Run(() =>
            {
                var b = new float[480 * 2];
                mixer.Read(b.AsSpan());
            });
            mixer.LoadMusic(longTrack, sampleRate);
            mixer.Play();
            await eofRead;
            Assert.True(mixer.IsMusicPlaying, $"Long track stopped spuriously on iteration {iter}");
            Assert.True(mixer.MixedMusicFrames <= 480L);
        }
    }

    [Fact]
    public void AudioEngine_ResumeGameplay_RespectsGlobalAudioOffsetAndRewindAcrossZero()
    {
        using var engine = new AudioEngine();
        var track = new float[engine.SampleRate * 2 * 2]; // 2 seconds
        for (int i = 0; i < track.Length; i++)
            track[i] = 0.25f * MathF.Sin(i * 0.01f);

        const double offsetMs = 40.0;
        engine.ApplySettings(new UserSettings { GlobalAudioOffsetMs = offsetMs });
        engine.StartGameplayTrack(track, engine.SampleRate, leadInStartMs: -20.0);

        // At -20 + 30 = +10 ms, clock is still before offset (+40 ms), so music stays paused
        engine.UpdateClock(30.0);
        Assert.InRange(engine.Clock.CurrentTimeMs, 9.9, 10.1);
        Assert.False(engine.Clock.HasMusicStarted);
        Assert.False(engine.Mixer.IsMusicPlaying);

        // Crossing +40 ms triggers music start cleanly
        engine.UpdateClock(35.0);
        Assert.True(engine.Clock.HasMusicStarted);
        Assert.True(engine.Mixer.IsMusicPlaying);

        // Pause at ~500 ms and resume with 100 ms rewind (clock -> ~400 ms, audio -> ~360 ms)
        engine.Clock.SeekTo(500.0, musicAlreadyStarted: true);
        engine.PauseGameplay();
        engine.ResumeGameplay(rewindMs: 100.0);

        Assert.True(engine.Clock.IsRunning);
        Assert.True(engine.Clock.HasMusicStarted);
        Assert.True(engine.Mixer.IsMusicPlaying);
        Assert.Equal(400.0, engine.Clock.CurrentTimeMs, precision: 2);

        double mixerMs = (engine.Mixer.MixedMusicFrames * 1000.0) / engine.SampleRate;
        Assert.InRange(mixerMs, 359.5, 360.5);

        // Pause near start (~60 ms) and rewind across audio 0 ms (targetMs = 15 ms, audioTargetMs = -25 ms < 0)
        engine.Clock.SeekTo(60.0, musicAlreadyStarted: true);
        engine.PauseGameplay();
        engine.ResumeGameplay(rewindMs: 45.0);

        Assert.True(engine.Clock.IsRunning);
        Assert.False(engine.Clock.HasMusicStarted);
        Assert.False(engine.Mixer.IsMusicPlaying);
        Assert.Equal(0L, engine.Mixer.MixedMusicFrames);
        Assert.Equal(15.0, engine.Clock.CurrentTimeMs, precision: 2);

        // Advancing to 30 ms (< 40 ms offset) keeps music paused; advancing past 40 ms starts music
        engine.UpdateClock(15.0);
        Assert.False(engine.Clock.HasMusicStarted);
        Assert.False(engine.Mixer.IsMusicPlaying);

        engine.UpdateClock(15.0);
        Assert.True(engine.Clock.HasMusicStarted);
        Assert.True(engine.Mixer.IsMusicPlaying);

        // Negative GlobalAudioOffsetMs (-40 ms): resuming at targetMs = 500 ms seeks mixer to 540 ms
        engine.ApplySettings(new UserSettings { GlobalAudioOffsetMs = -40.0 });
        engine.Clock.SeekTo(600.0, musicAlreadyStarted: true);
        engine.PauseGameplay();
        engine.ResumeGameplay(rewindMs: 100.0);

        Assert.True(engine.Clock.HasMusicStarted);
        Assert.True(engine.Mixer.IsMusicPlaying);
        Assert.Equal(500.0, engine.Clock.CurrentTimeMs, precision: 2);
        double negOffsetMixerMs = (engine.Mixer.MixedMusicFrames * 1000.0) / engine.SampleRate;
        Assert.InRange(negOffsetMixerMs, 539.5, 540.5);
    }

    [Fact]
    public void ProceduralHitsounds_TrimsLeadingSilenceFromSkinOverride()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"ods-skin-trim-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            string wavPath = Path.Combine(tempDir, "hitnormal.wav");
            const int sr = 48000;
            int leadSilenceFrames = (int)(sr * 0.150); // 150ms silence like user MP3 encoder padding
            int toneFrames = (int)(sr * 0.080);        // 80ms crisp hit
            int tailSilenceFrames = (int)(sr * 0.120); // 120ms trailing silence
            var samples = new float[leadSilenceFrames + toneFrames + tailSilenceFrames];

            for (int i = 0; i < toneFrames; i++)
            {
                float env = MathF.Exp(-i / (sr * 0.025f));
                samples[leadSilenceFrames + i] = 0.85f * env * MathF.Sin(2f * MathF.PI * 1000f * i / sr);
            }

            using (var writer = new WaveFileWriter(wavPath, WaveFormat.CreateIeeeFloatWaveFormat(sr, 1)))
            {
                writer.WriteSamples(samples, 0, samples.Length);
            }

            Dictionary<SoundEffectId, float[]> bank = ProceduralHitsounds.BuildAll(sr, tempDir);
            float[] hit = bank[SoundEffectId.HitNormal];

            // Leading 150ms silence must be trimmed so audible energy begins within < 5ms (< 240 frames)
            int frames = hit.Length / 2;
            Assert.True(frames < sr * 0.15, $"Expected trimmed hitsound < 150ms, got {frames * 1000.0 / sr:F1}ms");

            int firstLoudFrame = -1;
            for (int f = 0; f < frames; f++)
            {
                float a = MathF.Max(MathF.Abs(hit[f * 2]), MathF.Abs(hit[f * 2 + 1]));
                if (a >= 0.05f)
                {
                    firstLoudFrame = f;
                    break;
                }
            }

            Assert.InRange(firstLoudFrame, 0, 240);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void OszImporter_ValidOszArchive_ImportsStandardMapsAudioAndCover()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"ods-osz-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            // Synthesize a 1.5s WAV audio file
            string wavPath = Path.Combine(tempDir, "audio.wav");
            const int sr = 44100;
            var pcm = new float[(int)(sr * 1.5)];
            for (int i = 0; i < pcm.Length; i++)
                pcm[i] = 0.35f * MathF.Sin(2f * MathF.PI * 440f * i / sr);

            using (var writer = new WaveFileWriter(wavPath, WaveFormat.CreateIeeeFloatWaveFormat(sr, 1)))
            {
                writer.WriteSamples(pcm, 0, pcm.Length);
            }

            string easyOsu = """
                osu file format v14
                [General]
                AudioFilename: audio.wav
                Mode: 0
                [Metadata]
                Title:Archive Song
                Artist:Archive Artist
                Creator:TestMapper
                Version:Easy
                [Difficulty]
                HPDrainRate:4
                CircleSize:3.5
                OverallDifficulty:5
                ApproachRate:5
                SliderMultiplier:1.4
                SliderTickRate:1
                [Events]
                0,0,"cover.png",0,0
                [TimingPoints]
                200,500,4,1,0,100,1,0
                [HitObjects]
                128,192,200,5,0
                384,192,700,1,0
                """;

            string hardOsu = """
                osu file format v14
                [General]
                AudioFilename: audio.wav
                Mode: 0
                [Metadata]
                Title:Archive Song
                Artist:Archive Artist
                Creator:TestMapper
                Version:Hard
                [Difficulty]
                HPDrainRate:6
                CircleSize:4.5
                OverallDifficulty:8
                ApproachRate:9
                SliderMultiplier:1.8
                SliderTickRate:2
                [Events]
                0,0,"cover.png",0,0
                [TimingPoints]
                200,333.33,4,1,0,100,1,0
                [HitObjects]
                100,100,200,5,0
                400,280,450,1,0
                100,280,700,1,0
                400,100,950,1,0
                """;

            string maniaOsu = easyOsu.Replace("Mode: 0", "Mode: 3").Replace("Version:Easy", "Version:4K Mania");

            string oszPath = Path.Combine(tempDir, "test-pack.osz");
            using (var zip = System.IO.Compression.ZipFile.Open(oszPath, System.IO.Compression.ZipArchiveMode.Create))
            {
                void AddText(string name, string text)
                {
                    var entry = zip.CreateEntry(name);
                    using var sw = new StreamWriter(entry.Open());
                    sw.Write(text);
                }

                AddText("song - easy.osu", easyOsu);
                AddText("song - hard.osu", hardOsu);
                AddText("song - mania.osu", maniaOsu);

                var audioEntry = zip.CreateEntry("audio.wav");
                using (var fs = File.OpenRead(wavPath))
                using (var es = audioEntry.Open())
                    fs.CopyTo(es);

                var coverEntry = zip.CreateEntry("cover.png");
                using (var es = coverEntry.Open())
                    es.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
            }

            ImportedOszBundle bundle = OszImporter.Import(oszPath, 48000);

            Assert.Equal("Archive Song", bundle.Metadata.Title);
            Assert.Equal("Archive Artist", bundle.Metadata.Artist);
            Assert.True(bundle.Metadata.IsImportedOsu);
            Assert.Equal(240, bundle.Metadata.WaveformPeaks.Length);
            Assert.Equal(".wav", bundle.AudioExtension);
            Assert.NotNull(bundle.CoverArtBytes);
            Assert.True(bundle.StereoPlayback.Length > 48000);

            // Mania diff filtered out; 2 standard diffs remain sorted by StarRating ascending
            Assert.Equal(2, bundle.Beatmaps.Count);
            Assert.True(bundle.Beatmaps[0].StarRating <= bundle.Beatmaps[1].StarRating);
            Assert.Contains(bundle.Beatmaps, b => b.DisplayDifficultyName == "Easy");
            Assert.Contains(bundle.Beatmaps, b => b.DisplayDifficultyName == "Hard");
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void ProceduralHitsounds_LoadsNativeOsuSkinNames_WithNormalPriorityOverSoftAndLiveReload()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"ods-osu-skin-sfx-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            const int sr = 48000;
            void WriteToneWav(string name, float freqHz, float durSec)
            {
                var samples = new float[(int)(sr * durSec)];
                for (int i = 0; i < samples.Length; i++)
                    samples[i] = 0.7f * MathF.Sin(2f * MathF.PI * freqHz * i / sr);
                using var writer = new WaveFileWriter(Path.Combine(tempDir, name), WaveFormat.CreateIeeeFloatWaveFormat(sr, 1));
                writer.WriteSamples(samples, 0, samples.Length);
            }

            // soft-hitnormal is 50ms, normal-hitnormal is 120ms -> normal-hitnormal MUST take priority!
            WriteToneWav("soft-hitnormal.wav", 400f, 0.050f);
            WriteToneWav("normal-hitnormal.wav", 800f, 0.120f);
            WriteToneWav("normal-hitclap.wav", 1200f, 0.090f);

            Dictionary<SoundEffectId, float[]> bank = ProceduralHitsounds.BuildAll(sr, tempDir);

            // 120ms stereo @ 48kHz = ~11520 floats (> 9000, proving normal-hitnormal won over 50ms soft-hitnormal!)
            Assert.True(bank[SoundEffectId.HitNormal].Length >= 9000,
                $"Expected normal-hitnormal (120ms) to override soft-hitnormal (50ms), got {bank[SoundEffectId.HitNormal].Length} floats.");
            Assert.True(bank[SoundEffectId.HitClap].Length >= 6000);

            // Verify live skin reload works safely on AudioEngine without throwing
            using var engine = new AudioEngine();
            engine.ReloadSkinHitsounds(tempDir);
            engine.ReloadSkinHitsounds(null);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void RhythmAudioMixerAndSyncClock_UpTo4xPlaybackSpeed_AdvanceProportionallyAndZeroAlloc()
    {
        const int sampleRate = 48000;
        Dictionary<SoundEffectId, float[]> hitsounds = ProceduralHitsounds.BuildAll(sampleRate);
        var mixer = new RhythmAudioMixer(sampleRate, hitsounds);

        // 4 seconds of stereo sine audio @ 48kHz
        var music = new float[sampleRate * 4 * 2];
        for (int i = 0; i < sampleRate * 4; i++)
        {
            float s = 0.4f * MathF.Sin(2f * MathF.PI * 440f * i / sampleRate);
            music[i * 2] = s;
            music[i * 2 + 1] = s;
        }

        mixer.LoadMusic(music, sampleRate);
        mixer.PlaybackRate = 4.0;
        Assert.Equal(4.0, mixer.PlaybackRate, precision: 6);
        mixer.Play();

        var chunk = new float[480 * 2]; // 10ms output block -> at 4.0x advances 40ms (1920 source frames)!
        mixer.Read(chunk.AsSpan());
        Assert.InRange(mixer.MixedMusicFrames, 1918, 1922);
        Assert.All(chunk, s => Assert.True(float.IsFinite(s) && MathF.Abs(s) <= 1.0f));

        // Zero allocations during 4x variable-rate resampling
        long allocBefore = GC.GetAllocatedBytesForCurrentThread();
        for (int step = 0; step < 25; step++)
            mixer.Read(chunk.AsSpan());
        long allocAfter = GC.GetAllocatedBytesForCurrentThread();
        Assert.Equal(allocBefore, allocAfter);

        // SyncClock advances at 4.0x during lead-in and playback
        var clock = new SyncClock { PlaybackRate = 4.0 };
        clock.StartWithLeadIn(-400.0);
        clock.Update(50.0, 0.0, false); // 50ms real * 4 = +200ms song time -> -200ms
        Assert.Equal(-200.0, clock.CurrentTimeMs, precision: 3);
        clock.Update(60.0, 40.0, true); // +240ms -> +40ms (music started!)
        Assert.True(clock.HasMusicStarted);
        Assert.InRange(clock.CurrentTimeMs, 35.0, 45.0);

        // Clamping out-of-range rates safely
        mixer.PlaybackRate = 99.0;
        Assert.Equal(4.0, mixer.PlaybackRate, precision: 6);
        mixer.PlaybackRate = 0.1;
        Assert.Equal(0.5, mixer.PlaybackRate, precision: 6);
    }
}
