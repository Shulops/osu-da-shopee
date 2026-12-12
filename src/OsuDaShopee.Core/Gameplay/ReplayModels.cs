using System.Numerics;
using System.Text.Json;
using OsuDaShopee.Core.Beatmaps;

namespace OsuDaShopee.Core.Gameplay;

public readonly record struct ReplayFrame(double TimeMs, float X, float Y, byte KeyMask);

/// <summary>
/// Compact persisted gameplay replay storing cursor coordinates and key states over song time.
/// </summary>
public sealed class ReplayData
{
    public string BeatmapId { get; set; } = string.Empty;
    public string SongId { get; set; } = string.Empty;
    public GameplayMods Mods { get; set; }
    public bool NoFailEnabled { get; set; }
    public float PlaybackSpeed { get; set; } = 1.0f;
    public long Score { get; set; }
    public double Accuracy { get; set; }
    public double Pp { get; set; }
    public Grade Grade { get; set; }
    public DateTime RecordedAtUtc { get; set; } = DateTime.UtcNow;
    public List<ReplayFrame> Frames { get; set; } = new();

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = false };

    public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);

    public static ReplayData? FromJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;
        try
        {
            return JsonSerializer.Deserialize<ReplayData>(json, JsonOptions);
        }
        catch
        {
            return null;
        }
    }
}

/// <summary>
/// Records player cursor & key inputs during manual gameplay at ~60Hz (plus every key edge change).
/// </summary>
public sealed class ReplayRecorder
{
    private const double MinIntervalMs = 15.0; // ~66Hz max density for compact files
    private readonly List<ReplayFrame> _frames = new(2048);
    private double _lastRecordedMs = double.NegativeInfinity;
    private byte _lastKeyMask;

    public void Reset()
    {
        _frames.Clear();
        _lastRecordedMs = double.NegativeInfinity;
        _lastKeyMask = 0;
    }

    public void Record(double timeMs, Vector2 playfieldPos, bool k1, bool k2, bool m1, bool m2)
    {
        if (!double.IsFinite(timeMs))
            return;

        byte mask = (byte)((k1 ? 1 : 0) | (k2 ? 2 : 0) | (m1 ? 4 : 0) | (m2 ? 8 : 0));
        bool keyChanged = mask != _lastKeyMask;
        if (!keyChanged && (timeMs - _lastRecordedMs) < MinIntervalMs)
            return;

        _frames.Add(new ReplayFrame(
            System.Math.Round(timeMs, 2),
            float.IsFinite(playfieldPos.X) ? MathF.Round(playfieldPos.X, 2) : 256f,
            float.IsFinite(playfieldPos.Y) ? MathF.Round(playfieldPos.Y, 2) : 192f,
            mask));
        _lastRecordedMs = timeMs;
        _lastKeyMask = mask;
    }

    public ReplayData BuildReplay(
        string beatmapId,
        string songId,
        GameplayMods mods,
        bool noFail,
        float playbackSpeed,
        PlayScoreRecord record) => new()
        {
            BeatmapId = beatmapId,
            SongId = songId,
            Mods = mods,
            NoFailEnabled = noFail,
            PlaybackSpeed = playbackSpeed,
            Score = record.Score,
            Accuracy = record.Accuracy,
            Pp = record.Pp,
            Grade = record.Grade,
            RecordedAtUtc = DateTime.UtcNow,
            Frames = new List<ReplayFrame>(_frames)
        };
}

/// <summary>
/// Plays back a recorded <see cref="ReplayData"/> stream, interpolating cursor position smoothly
/// and emitting exact key press edges synchronized to the song clock.
/// </summary>
public sealed class ReplayPlayer
{
    private readonly List<ReplayFrame> _frames;
    private int _cursor;
    private byte _prevMask;

    public ReplayPlayer(ReplayData replay)
    {
        ArgumentNullException.ThrowIfNull(replay);
        _frames = replay.Frames;
    }

    public bool Key1Down { get; private set; }
    public bool Key2Down { get; private set; }
    public bool Mouse1Down { get; private set; }
    public bool Mouse2Down { get; private set; }

    public void Reset()
    {
        _cursor = 0;
        _prevMask = 0;
        Key1Down = Key2Down = Mouse1Down = Mouse2Down = false;
    }

    public GameplayInputState Sample(double currentTimeMs)
    {
        if (_frames.Count == 0 || !double.IsFinite(currentTimeMs))
            return new GameplayInputState(new Vector2(256f, 192f), 0, false);

        int presses = 0;
        byte latestMask = _prevMask;

        while (_cursor < _frames.Count && _frames[_cursor].TimeMs <= currentTimeMs)
        {
            byte m = _frames[_cursor].KeyMask;
            // Count rising edges across all 4 input bits
            byte rising = (byte)(m & ~latestMask);
            for (int bit = 0; bit < 4; bit++)
            {
                if ((rising & (1 << bit)) != 0)
                    presses++;
            }
            latestMask = m;
            _cursor++;
        }

        _prevMask = latestMask;
        Key1Down = (latestMask & 1) != 0;
        Key2Down = (latestMask & 2) != 0;
        Mouse1Down = (latestMask & 4) != 0;
        Mouse2Down = (latestMask & 8) != 0;

        Vector2 pos;
        if (_cursor <= 0)
        {
            pos = new Vector2(_frames[0].X, _frames[0].Y);
        }
        else if (_cursor >= _frames.Count)
        {
            ReplayFrame last = _frames[^1];
            pos = new Vector2(last.X, last.Y);
        }
        else
        {
            ReplayFrame a = _frames[_cursor - 1];
            ReplayFrame b = _frames[_cursor];
            double span = System.Math.Max(0.01, b.TimeMs - a.TimeMs);
            float t = (float)System.Math.Clamp((currentTimeMs - a.TimeMs) / span, 0.0, 1.0);
            pos = new Vector2(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t);
        }

        bool anyHold = latestMask != 0;
        return new GameplayInputState(pos, presses, anyHold);
    }
}
