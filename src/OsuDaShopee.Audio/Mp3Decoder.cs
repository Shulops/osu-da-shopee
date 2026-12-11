using System.Text.RegularExpressions;
using NAudio.Wave;
using NVorbis;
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
        string ext = Path.GetExtension(filePath);
        if (ext.Equals(".ogg", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                return DecodeVorbisToStereo(filePath, targetSampleRate);
            }
            catch (Exception oggEx)
            {
                throw new Mp3DecodeException($"Failed to decode OGG audio file '{filePath}': {oggEx.Message}", oggEx);
            }
        }

        bool isMp3 = ext.Equals(".mp3", StringComparison.OrdinalIgnoreCase);

        Exception? mfError = null;
        try
        {
            using var mfReader = new MediaFoundationReader(
                filePath,
                new MediaFoundationReader.MediaFoundationReaderSettings { RequestFloatOutput = true });
            float[] stereo = AudioResampler.DrainToStereo(mfReader.ToSampleProvider(), targetSampleRate);
            if (isMp3)
                stereo = TrimMp3DecoderPrimingDelay(stereo, targetSampleRate, filePath, usedMediaFoundation: true);
            return stereo;
        }
        catch (Exception ex)
        {
            mfError = ex;
        }

        try
        {
            using var mp3Reader = new Mp3FileReader(filePath);
            float[] stereo = AudioResampler.DrainToStereo(mp3Reader.ToSampleProvider(), targetSampleRate);
            if (isMp3)
                stereo = TrimMp3DecoderPrimingDelay(stereo, targetSampleRate, filePath, usedMediaFoundation: false);
            return stereo;
        }
        catch (Exception mp3Ex)
        {
            // Some osu! .osz packs store Ogg Vorbis streams inside a file named .mp3 — try NVorbis as last resort.
            try
            {
                return DecodeVorbisToStereo(filePath, targetSampleRate);
            }
            catch
            {
                throw new Mp3DecodeException(
                    $"Failed to decode audio file '{filePath}': {mp3Ex.Message}",
                    mfError is not null ? new AggregateException(mfError, mp3Ex) : mp3Ex);
            }
        }
    }

    /// <summary>
    /// Windows MediaFoundationReader emits the LAME Xing/Info metadata frame (~26.1ms) plus MP3 encoder/MDCT
    /// priming delay (~25ms), shifting MP3 playback ~46-52ms late compared to osu!/BASS and OGG Vorbis.
    /// Trimming this known priming delay keeps imported .osz MP3 maps and generated beatmaps dead-on synced.
    /// </summary>
    private static float[] TrimMp3DecoderPrimingDelay(
        float[] stereoPcm,
        int targetSampleRate,
        string filePath,
        bool usedMediaFoundation)
    {
        int totalFrames = stereoPcm.Length / 2;
        if (totalFrames < targetSampleRate / 4) // Keep very short clips (< 250ms) untouched
            return stereoPcm;

        double delayMs = EstimateMp3PrimingDelayMs(filePath, usedMediaFoundation);
        int trimFrames = (int)Math.Round(delayMs * targetSampleRate / 1000.0);
        int maxTrimFrames = totalFrames / 5;
        trimFrames = Math.Clamp(trimFrames, 0, maxTrimFrames);

        if (trimFrames <= 0)
            return stereoPcm;

        int remainFloats = (totalFrames - trimFrames) * 2;
        var trimmed = new float[remainFloats];
        Array.Copy(stereoPcm, trimFrames * 2, trimmed, 0, remainFloats);
        return trimmed;
    }

    private static double EstimateMp3PrimingDelayMs(string filePath, bool usedMediaFoundation)
    {
        bool hasXingOrInfo = false;
        int lameEncDelaySamples = -1;

        try
        {
            byte[] header = new byte[16384];
            int read;
            using (var fs = File.OpenRead(filePath))
                read = fs.Read(header, 0, header.Length);

            int scanLimit = read - 4;
            for (int i = 0; i < scanLimit; i++)
            {
                bool isXing = header[i] == (byte)'X' && header[i + 1] == (byte)'i' && header[i + 2] == (byte)'n' && header[i + 3] == (byte)'g';
                bool isInfo = header[i] == (byte)'I' && header[i + 1] == (byte)'n' && header[i + 2] == (byte)'f' && header[i + 3] == (byte)'o';
                if (!isXing && !isInfo)
                    continue;

                hasXingOrInfo = true;
                int lameLimit = Math.Min(read - 24, i + 180);
                for (int j = i; j < lameLimit; j++)
                {
                    if (header[j] == (byte)'L' && header[j + 1] == (byte)'A' && header[j + 2] == (byte)'M' && header[j + 3] == (byte)'E')
                    {
                        int b0 = header[j + 21];
                        int b1 = header[j + 22];
                        int encDelay = (b0 << 4) | (b1 >> 4);
                        if (encDelay is >= 0 and <= 2880)
                            lameEncDelaySamples = encDelay;
                        break;
                    }
                }
                break;
            }
        }
        catch
        {
            // Fall back to standard MP3 delay estimate below.
        }

        // MediaFoundation outputs ~14.15ms more leading delay than Mp3FileReader on Xing/LAME MP3s.
        double encSamples = lameEncDelaySamples >= 0 ? lameEncDelaySamples : 576.0;
        if (usedMediaFoundation)
        {
            double totalSamples = (hasXingOrInfo ? 1152.0 : 0.0) + encSamples + 529.0;
            return Math.Clamp(totalSamples * 1000.0 / 44100.0, 22.0, 56.0);
        }
        else
        {
            double totalSamples = (hasXingOrInfo ? 528.0 : 0.0) + encSamples + 529.0;
            return Math.Clamp(totalSamples * 1000.0 / 44100.0, 14.0, 42.0);
        }
    }

    internal static float[] DecodeVorbisToStereo(string filePath, int targetSampleRate)
    {
        using var vorbis = new VorbisReader(filePath);
        var provider = new VorbisSampleProvider(vorbis);
        return AudioResampler.DrainToStereo(provider, targetSampleRate);
    }

    private sealed class VorbisSampleProvider : NAudio.Wave.ISampleProvider
    {
        private readonly VorbisReader _reader;
        public WaveFormat WaveFormat { get; }

        public VorbisSampleProvider(VorbisReader reader)
        {
            _reader = reader;
            WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(reader.SampleRate, reader.Channels);
        }

        public int Read(float[] buffer, int offset, int count) => _reader.ReadSamples(buffer, offset, count);

        public int Read(Span<float> buffer) => _reader.ReadSamples(buffer);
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
