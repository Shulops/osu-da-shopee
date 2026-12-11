namespace OsuDaShopee.Audio;

/// <summary>
/// Sub-millisecond monotonic audio clock with negative lead-in and WASAPI hardware PLL synchronization.
/// </summary>
public sealed class SyncClock
{
    private const double FineDriftThresholdMs = 2.0;
    private const double CoarseDriftThresholdMs = 25.0;
    private const double FinePllFactor = 0.05;
    private const double CoarsePllFactor = 0.25;

    public double CurrentTimeMs { get; private set; }
    public double GlobalAudioOffsetMs { get; set; }
    public bool IsRunning { get; private set; }
    public bool HasMusicStarted { get; private set; }

    public event Action? OnMusicStartRequested;

    public void StartWithLeadIn(double leadInStartMs = -1800.0)
    {
        double safeStart = double.IsFinite(leadInStartMs) ? leadInStartMs : -1800.0;
        double offset = double.IsFinite(GlobalAudioOffsetMs) ? GlobalAudioOffsetMs : 0.0;
        CurrentTimeMs = safeStart;
        IsRunning = true;

        if (safeStart >= offset)
        {
            HasMusicStarted = true;
            OnMusicStartRequested?.Invoke();
        }
        else
        {
            HasMusicStarted = false;
        }
    }

    public void SeekTo(double timeMs, bool musicAlreadyStarted = true)
    {
        if (!double.IsFinite(timeMs))
            return;

        CurrentTimeMs = timeMs;
        HasMusicStarted = musicAlreadyStarted;
    }

    public void Pause()
    {
        IsRunning = false;
    }

    public void Resume()
    {
        IsRunning = true;
    }

    public void Update(
        double qpcDeltaMs,
        double hardwareMusicTimeMs,
        bool isHardwarePlaying,
        bool allowBackwardSeek = false)
    {
        if (!IsRunning)
            return;

        double safeDelta = double.IsFinite(qpcDeltaMs) && qpcDeltaMs > 0.0 ? qpcDeltaMs : 0.0;
        double previousFrameTimeMs = CurrentTimeMs;
        double steppedTimeMs = previousFrameTimeMs + safeDelta;

        double offset = double.IsFinite(GlobalAudioOffsetMs) ? GlobalAudioOffsetMs : 0.0;
        bool startedThisStep = false;
        if (!HasMusicStarted && steppedTimeMs >= offset)
        {
            HasMusicStarted = true;
            startedThisStep = true;
            CurrentTimeMs = steppedTimeMs;
            OnMusicStartRequested?.Invoke();
        }

        if (!HasMusicStarted || startedThisStep || !isHardwarePlaying || !double.IsFinite(hardwareMusicTimeMs))
        {
            CurrentTimeMs = allowBackwardSeek ? steppedTimeMs : Math.Max(previousFrameTimeMs, steppedTimeMs);
            return;
        }

        double targetMs = hardwareMusicTimeMs + offset;
        double error = targetMs - steppedTimeMs;
        double absError = Math.Abs(error);

        double corrected;
        if (absError <= FineDriftThresholdMs)
            corrected = steppedTimeMs + error * FinePllFactor;
        else if (absError <= CoarseDriftThresholdMs)
            corrected = steppedTimeMs + error * CoarsePllFactor;
        else
            corrected = targetMs;

        CurrentTimeMs = allowBackwardSeek ? corrected : Math.Max(previousFrameTimeMs, corrected);
    }
}
