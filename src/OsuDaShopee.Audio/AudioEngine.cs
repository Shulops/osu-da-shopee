using NAudio.CoreAudioApi;
using NAudio.Wave;
using OsuDaShopee.Core.Settings;

namespace OsuDaShopee.Audio;

/// <summary>
/// Persistent low-latency WASAPI Shared EventSync audio engine hosting <see cref="RhythmAudioMixer"/>
/// and hardware-correlated <see cref="SyncClock"/> synchronization.
/// </summary>
public sealed class AudioEngine : IDisposable
{
    private const int TargetLatencyMs = 12;

    private readonly MMDevice? _device;
    private readonly WasapiPlayer? _player;
    private bool _disposed;

    public AudioEngine(string? skinOverrideDir = null, int fallbackSampleRate = 48000)
    {
        if (fallbackSampleRate <= 0)
            throw new ArgumentOutOfRangeException(nameof(fallbackSampleRate), "Sample rate must be positive.");

        int resolvedRate = fallbackSampleRate;
        MMDevice? activeDevice = null;
        WasapiPlayer? activePlayer = null;
        bool hardwareActive = false;
        double latencyMs = 0.0;

        try
        {
            using var enumerator = new MMDeviceEnumerator();
            if (enumerator.TryGetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia, out MMDevice? defaultDevice) &&
                defaultDevice is not null)
            {
                activeDevice = defaultDevice;
                using AudioClient probeClient = defaultDevice.CreateAudioClient();
                int nativeRate = probeClient.MixFormat.SampleRate;
                if (nativeRate > 0)
                    resolvedRate = nativeRate;
            }
        }
        catch
        {
            activeDevice?.Dispose();
            activeDevice = null;
        }

        SampleRate = resolvedRate;
        Dictionary<SoundEffectId, float[]> hitsounds = ProceduralHitsounds.BuildAll(SampleRate, skinOverrideDir);
        Mixer = new RhythmAudioMixer(SampleRate, hitsounds);
        Clock = new SyncClock();
        Clock.OnMusicStartRequested += HandleMusicStartRequested;

        if (activeDevice is not null)
        {
            try
            {
                activePlayer = new WasapiPlayerBuilder()
                    .WithDevice(activeDevice)
                    .WithSharedMode()
                    .WithEventSync()
                    .WithLatency(TargetLatencyMs)
                    .WithLowLatency(required: false)
                    .WithMmcssThreadPriority("Pro Audio")
                    .WithCategory(AudioStreamCategory.GameMedia)
                    .Build();

                activePlayer.Init(Mixer);
                activePlayer.Play();

                hardwareActive = true;
                double avgMs = activePlayer.AverageLatency.TotalMilliseconds;
                latencyMs = avgMs > 0.0
                    ? avgMs
                    : (activePlayer.LatencyMilliseconds > 0 ? activePlayer.LatencyMilliseconds : TargetLatencyMs);
            }
            catch
            {
                activePlayer?.Dispose();
                activePlayer = null;
                activeDevice.Dispose();
                activeDevice = null;
                hardwareActive = false;
                latencyMs = 0.0;
            }
        }

        _device = activeDevice;
        _player = activePlayer;
        IsHardwareActive = hardwareActive;
        EstimatedHardwareLatencyMs = latencyMs;
    }

    public RhythmAudioMixer Mixer { get; }
    public SyncClock Clock { get; }
    public int SampleRate { get; }
    public bool IsHardwareActive { get; }
    public double EstimatedHardwareLatencyMs { get; }

    public void ApplySettings(UserSettings settings, double localAudioOffsetMs = 0.0)
    {
        ArgumentNullException.ThrowIfNull(settings);

        Mixer.MasterVolume = settings.MasterVolume;
        Mixer.MusicVolume = settings.MusicVolume;
        Mixer.SfxVolume = settings.SfxVolume;
        Mixer.PlaybackRate = settings.PlaybackSpeed;
        Clock.PlaybackRate = settings.PlaybackSpeed;
        double clampedLocal = double.IsFinite(localAudioOffsetMs)
            ? Math.Clamp(localAudioOffsetMs, -150.0, 150.0)
            : 0.0;
        Clock.GlobalAudioOffsetMs = settings.GlobalAudioOffsetMs + clampedLocal;
    }

    public void ReloadSkinHitsounds(string? activeSkinDir, string? defaultSkinDir = null)
    {
        Dictionary<SoundEffectId, float[]> bank = ProceduralHitsounds.BuildAll(SampleRate, activeSkinDir, defaultSkinDir);
        Mixer.ReplaceHitsoundBank(bank);
    }

    public void LoadTrack(float[] stereoPcm, int sampleRate)
    {
        Mixer.LoadMusic(stereoPcm, sampleRate);
    }

    public void UnloadTrack()
    {
        Clock.Pause();
        Mixer.UnloadMusic();
    }

    public void StartGameplayTrack(float[] stereoPcm, int sampleRate, double leadInStartMs = -1800.0)
    {
        Mixer.LoadMusic(stereoPcm, sampleRate);
        double rate = Mixer.PlaybackRate;
        double scaledLeadIn = leadInStartMs < 0.0 ? leadInStartMs * rate : leadInStartMs;
        double offset = double.IsFinite(Clock.GlobalAudioOffsetMs) ? Clock.GlobalAudioOffsetMs : 0.0;
        double audioStartMs = scaledLeadIn - offset;
        if (audioStartMs > 0.0)
            Mixer.SeekMs(audioStartMs);

        Clock.StartWithLeadIn(scaledLeadIn);
    }

    public void PlayPreview(float[] stereoPcm, int sampleRate, double startMs)
    {
        Mixer.LoadMusic(stereoPcm, sampleRate);
        Mixer.SeekMs(startMs);
        Mixer.Play();
        Clock.SeekTo(startMs, musicAlreadyStarted: true);
        Clock.Resume();
    }

    public void StopPreview()
    {
        Mixer.Pause();
        Clock.Pause();
    }

    public void PauseGameplay()
    {
        Mixer.Pause();
        Clock.Pause();
    }

    public void ResumeGameplay(double rewindMs = 0.0)
    {
        double safeRewind = double.IsFinite(rewindMs) && rewindMs > 0.0 ? rewindMs : 0.0;
        double offset = double.IsFinite(Clock.GlobalAudioOffsetMs) ? Clock.GlobalAudioOffsetMs : 0.0;
        double targetMs = Clock.CurrentTimeMs - safeRewind;
        double audioTargetMs = targetMs - offset;

        if (audioTargetMs < 0.0)
        {
            Mixer.Pause();
            Mixer.SeekMs(0.0);
            Clock.SeekTo(targetMs, musicAlreadyStarted: false);
            Clock.Resume();
        }
        else
        {
            Mixer.SeekMs(audioTargetMs);
            Mixer.Play();
            Clock.SeekTo(targetMs, musicAlreadyStarted: true);
            Clock.Resume();
        }
    }

    public void UpdateClock(double dtMs)
    {
        bool isPlaying = Mixer.IsMusicPlaying;
        double hardwareMusicTimeMs = ComputeHardwareMusicTimeMs();
        Clock.Update(dtMs, hardwareMusicTimeMs, isPlaying, allowBackwardSeek: false);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        Clock.OnMusicStartRequested -= HandleMusicStartRequested;
        Mixer.UnloadMusic();

        try
        {
            _player?.Stop();
        }
        catch
        {
            // Ignore device errors during teardown.
        }

        _player?.Dispose();
        _device?.Dispose();
    }

    private void HandleMusicStartRequested()
    {
        Mixer.Play();
    }

    private double ComputeHardwareMusicTimeMs()
    {
        Mixer.GetSyncSnapshot(out long mixedFrames, out long totalMixedOutputFrames);
        double rate = Mixer.PlaybackRate;
        double mixedMs = (mixedFrames * 1000.0) / SampleRate;

        if (!IsHardwareActive || _player is null)
            return mixedMs;

        try
        {
            WaveFormat outFmt = _player.OutputWaveFormat;
            if (outFmt.BlockAlign > 0 && outFmt.SampleRate > 0)
            {
                long posBytes = _player.GetPosition();
                double hwOutputFramesAtEngineRate =
                    ((double)posBytes / outFmt.BlockAlign) * ((double)SampleRate / outFmt.SampleRate);
                double queuedFrames = totalMixedOutputFrames - hwOutputFramesAtEngineRate;

                if (double.IsFinite(queuedFrames))
                {
                    double clampedQueuedFrames = Math.Clamp(queuedFrames, 0.0, SampleRate * 0.25);
                    return ((mixedFrames - clampedQueuedFrames * rate) * 1000.0) / SampleRate;
                }
            }
        }
        catch
        {
            // Fall back to EstimatedHardwareLatencyMs if device endpoint resets mid-stream.
        }

        return mixedMs - EstimatedHardwareLatencyMs * rate;
    }
}
