using NAudio.Wave;

namespace OsuDaShopee.Audio;

/// <summary>
/// Trims stereo PCM audio to a user-selected [startSec, endSec] range with click-free edge fades
/// and encodes the result as a standard 192 kbps MP3 file using Windows Media Foundation.
/// </summary>
public static class AudioTrimmer
{
    public static void TrimToMp3(
        float[] stereoPcm,
        int sampleRate,
        double startSec,
        double endSec,
        string outputMp3Path,
        string? title = null,
        string? artist = null)
    {
        ArgumentNullException.ThrowIfNull(stereoPcm);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputMp3Path);

        if (sampleRate <= 0)
            throw new ArgumentOutOfRangeException(nameof(sampleRate), "Sample rate must be positive.");

        int totalFrames = stereoPcm.Length / 2;
        if (totalFrames <= 0)
            throw new ArgumentException("Audio buffer is empty.", nameof(stereoPcm));

        double totalSec = (double)totalFrames / sampleRate;
        double safeStart = double.IsFinite(startSec) ? Math.Clamp(startSec, 0.0, Math.Max(0.0, totalSec - 1.0)) : 0.0;
        double safeEnd = double.IsFinite(endSec) ? Math.Clamp(endSec, safeStart + 1.0, totalSec) : totalSec;

        int startFrame = Math.Clamp((int)Math.Floor(safeStart * sampleRate), 0, totalFrames - 1);
        int endFrame = Math.Clamp((int)Math.Ceiling(safeEnd * sampleRate), startFrame + 1, totalFrames);
        int sliceFrames = endFrame - startFrame;

        int fadeInFrames = Math.Min(sliceFrames / 4, (int)(sampleRate * 0.015));
        int fadeOutFrames = Math.Min(sliceFrames / 4, (int)(sampleRate * 0.025));

        float[] slicedFloat = new float[sliceFrames * 2];
        for (int i = 0; i < sliceFrames; i++)
        {
            float env = 1.0f;
            if (fadeInFrames > 0 && i < fadeInFrames)
                env *= (float)i / fadeInFrames;
            if (fadeOutFrames > 0 && i >= sliceFrames - fadeOutFrames)
                env *= (float)(sliceFrames - 1 - i) / fadeOutFrames;

            int srcIdx = (startFrame + i) * 2;
            slicedFloat[i * 2] = Math.Clamp(stereoPcm[srcIdx] * env, -1.0f, 1.0f);
            slicedFloat[i * 2 + 1] = Math.Clamp(stereoPcm[srcIdx + 1] * env, -1.0f, 1.0f);
        }

        // Standardize to 44100 Hz stereo for universal Windows Media Foundation MP3 encoder compatibility
        const int encodeRate = 44100;
        float[] encodeFloat = sampleRate == encodeRate
            ? slicedFloat
            : AudioResampler.ResampleInterleaved(slicedFloat, channels: 2, sourceRate: sampleRate, targetRate: encodeRate);
        int encodeFrames = encodeFloat.Length / 2;

        byte[] pcm16 = new byte[encodeFrames * 4];
        for (int i = 0; i < encodeFrames; i++)
        {
            short sl = (short)Math.Round(Math.Clamp(encodeFloat[i * 2], -1.0f, 1.0f) * 32767.0f);
            short sr = (short)Math.Round(Math.Clamp(encodeFloat[i * 2 + 1], -1.0f, 1.0f) * 32767.0f);

            int dst = i * 4;
            pcm16[dst] = (byte)(sl & 0xFF);
            pcm16[dst + 1] = (byte)((sl >> 8) & 0xFF);
            pcm16[dst + 2] = (byte)(sr & 0xFF);
            pcm16[dst + 3] = (byte)((sr >> 8) & 0xFF);
        }

        string? dir = Path.GetDirectoryName(outputMp3Path);
        if (!string.IsNullOrWhiteSpace(dir))
            Directory.CreateDirectory(dir);

        using (var ms = new MemoryStream(pcm16))
        using (var raw = new RawSourceWaveStream(ms, new WaveFormat(encodeRate, 16, 2)))
        {
            MediaFoundationEncoder.EncodeToMp3(raw, outputMp3Path, 192000);
        }

        if (!string.IsNullOrWhiteSpace(title) || !string.IsNullOrWhiteSpace(artist))
        {
            try
            {
                using TagLib.File tagFile = TagLib.File.Create(outputMp3Path);
                if (!string.IsNullOrWhiteSpace(title))
                    tagFile.Tag.Title = title.Trim();
                if (!string.IsNullOrWhiteSpace(artist))
                    tagFile.Tag.Performers = [artist.Trim()];
                tagFile.Save();
            }
            catch
            {
                // Ignore ID3 write errors; metadata is also passed directly to LibraryStore.
            }
        }
    }
}
