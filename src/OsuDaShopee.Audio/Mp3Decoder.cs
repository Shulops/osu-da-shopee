using System.Text.RegularExpressions;
using NAudio.Wave;
using OsuDaShopee.Core.Beatmaps;

namespace OsuDaShopee.Audio;

public sealed class Mp3DecodeException : Exception
{
    public Mp3DecodeException(string message)
        : base(message)
    {
    }

    public Mp3DecodeException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

public sealed record DecodedMp3(
    float[] MonoDsp44100,
    float[] StereoPlayback,
    int PlaybackSampleRate,
    BeatmapSetMetadata Metadata,
    byte[]? CoverArtBytes);

/// <summary>
/// Decodes MP3 files via Media Foundation (with Mp3FileReader fallback), extracts ID3 tags and cover art
/// via TagLibSharp, and builds a 240-bar normalized RMS waveform summary.
/// </summary>
public static partial class Mp3Decoder
{
    public const int DspSampleRate = 44100;

    [GeneratedRegex(@"^\s*\d{1,3}\s*(?:-\s+|\.\s+|\)\s+)")]
    private static partial Regex LeadingTrackNumberRegex();

    [GeneratedRegex(@"\s{2,}")]
    private static partial Regex MultiSpaceRegex();

    public static DecodedMp3 Decode(string filePath, int targetPlaybackSampleRate = 48000)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            throw new Mp3DecodeException("Audio file path cannot be null or empty.");

        if (targetPlaybackSampleRate <= 0)
            throw new ArgumentOutOfRangeException(nameof(targetPlaybackSampleRate), "Sample rate must be positive.");

        if (!File.Exists(filePath))
            throw new Mp3DecodeException($"Audio file not found: '{filePath}'.");

        ReadTagMetadata(
            filePath,
            out string title,
            out string artist,
            out string album,
            out byte[]? coverArtBytes);

        float[] stereoPlayback = DecodeAudioToStereo(filePath, targetPlaybackSampleRate);
        if (stereoPlayback.Length < 2)
            throw new Mp3DecodeException($"Decoded audio from '{filePath}' contains zero samples.");

        float[] monoPlayback = DownmixStereoToMono(stereoPlayback);
        float[] monoDsp44100 = AudioResampler.ResampleInterleaved(
            monoPlayback,
            channels: 1,
            sourceRate: targetPlaybackSampleRate,
            targetRate: DspSampleRate);

        if (monoDsp44100.Length == 0)
            throw new Mp3DecodeException($"Resampled DSP stream for '{filePath}' is empty.");

        double durationMs = ((stereoPlayback.Length / 2.0) / targetPlaybackSampleRate) * 1000.0;
        float[] waveformPeaks = ComputeWaveformPeaks(monoDsp44100, barCount: 240);

        var metadata = new BeatmapSetMetadata
        {
            SongId = string.Empty,
            Title = title,
            Artist = artist,
            Album = album,
            DurationMs = durationMs,
            WaveformPeaks = waveformPeaks,
            HasCoverArt = coverArtBytes is { Length: > 0 }
        };

        return new DecodedMp3(monoDsp44100, stereoPlayback, targetPlaybackSampleRate, metadata, coverArtBytes);
    }

    public static string SanitizeFallbackTitle(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            return "Unknown Track";

        string stem = Path.GetFileNameWithoutExtension(filePath);
        if (string.IsNullOrWhiteSpace(stem))
            return "Unknown Track";

        string normalized = stem.Replace('_', ' ');
        normalized = MultiSpaceRegex().Replace(normalized, " ").Trim();

        string stripped = LeadingTrackNumberRegex().Replace(normalized, string.Empty).Trim();
        return string.IsNullOrWhiteSpace(stripped) ? normalized : stripped;
    }

    public static float[] ComputeWaveformPeaks(ReadOnlySpan<float> monoSamples, int barCount = 240)
    {
        if (barCount <= 0)
            throw new ArgumentOutOfRangeException(nameof(barCount), "Bar count must be positive.");

        var bars = new float[barCount];
        if (monoSamples.IsEmpty)
            return bars;

        int total = monoSamples.Length;
        float maxRms = 0f;

        for (int b = 0; b < barCount; b++)
        {
            int start = (int)((long)b * total / barCount);
            int end = (int)((long)(b + 1) * total / barCount);
            if (end <= start)
                end = Math.Min(total, start + 1);

            double sumSq = 0.0;
            int count = end - start;
            for (int i = start; i < end; i++)
            {
                float s = monoSamples[i];
                if (float.IsFinite(s))
                    sumSq += (double)s * s;
            }

            float rms = count > 0 ? (float)Math.Sqrt(sumSq / count) : 0f;
            if (!float.IsFinite(rms))
                rms = 0f;

            bars[b] = rms;
            if (rms > maxRms)
                maxRms = rms;
        }

        if (maxRms > 1e-7f)
        {
            for (int b = 0; b < barCount; b++)
                bars[b] = Math.Clamp(bars[b] / maxRms, 0f, 1f);
        }
        else
        {
            Array.Clear(bars);
        }

        return bars;
    }

    private static float[] DecodeAudioToStereo(string filePath, int targetSampleRate)
    {
        Exception? mfError = null;
        try
        {
            using var mfReader = new MediaFoundationReader(
                filePath,
                new MediaFoundationReader.MediaFoundationReaderSettings { RequestFloatOutput = true });
            return AudioResampler.DrainToStereo(mfReader.ToSampleProvider(), targetSampleRate);
        }
        catch (Exception ex)
        {
            mfError = ex;
        }

        try
        {
            using var mp3Reader = new Mp3FileReader(filePath);
            return AudioResampler.DrainToStereo(mp3Reader.ToSampleProvider(), targetSampleRate);
        }
        catch (Exception mp3Ex)
        {
            throw new Mp3DecodeException(
                $"Failed to decode MP3 file '{filePath}': {mp3Ex.Message}",
                mfError is not null ? new AggregateException(mfError, mp3Ex) : mp3Ex);
        }
    }

    private static float[] DownmixStereoToMono(ReadOnlySpan<float> stereo)
    {
        int frames = stereo.Length / 2;
        var mono = new float[frames];
        for (int i = 0; i < frames; i++)
        {
            float m = 0.5f * (stereo[i * 2] + stereo[i * 2 + 1]);
            mono[i] = float.IsFinite(m) ? m : 0f;
        }

        return mono;
    }

    private static void ReadTagMetadata(
        string filePath,
        out string title,
        out string artist,
        out string album,
        out byte[]? coverArtBytes)
    {
        title = SanitizeFallbackTitle(filePath);
        artist = "Unknown Artist";
        album = string.Empty;
        coverArtBytes = null;

        try
        {
            using TagLib.File tagFile = TagLib.File.Create(filePath);
            if (!string.IsNullOrWhiteSpace(tagFile.Tag.Title))
                title = tagFile.Tag.Title.Trim();

            if (!string.IsNullOrWhiteSpace(tagFile.Tag.FirstPerformer))
                artist = tagFile.Tag.FirstPerformer.Trim();
            else if (!string.IsNullOrWhiteSpace(tagFile.Tag.FirstAlbumArtist))
                artist = tagFile.Tag.FirstAlbumArtist.Trim();

            if (!string.IsNullOrWhiteSpace(tagFile.Tag.Album))
                album = tagFile.Tag.Album.Trim();

            if (tagFile.Tag.Pictures is { Length: > 0 } pictures &&
                pictures[0]?.Data?.Data is { Length: > 0 } rawBytes)
            {
                coverArtBytes = rawBytes;
            }
        }
        catch
        {
            // Missing or malformed ID3 tags fall back cleanly to sanitized filename metadata.
        }
    }
}
