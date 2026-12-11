using System.IO.Compression;
using System.Text;
using OsuDaShopee.Core.Beatmaps;

namespace OsuDaShopee.Audio;

public sealed record ImportedOszBundle(
    byte[] AudioBytes,
    string AudioExtension,
    float[] StereoPlayback,
    int PlaybackSampleRate,
    BeatmapSetMetadata Metadata,
    byte[]? CoverArtBytes,
    List<Beatmap> Beatmaps);

/// <summary>
/// Imports official osu! .osz beatmap archives and standalone .osu files (with adjacent audio/background).
/// </summary>
public static class OszImporter
{
    public static ImportedOszBundle Import(
        string filePath,
        int targetPlaybackSampleRate = 48000,
        Action<string, float>? onProgress = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        if (!File.Exists(filePath))
            throw new Mp3DecodeException($"Arquivo não encontrado: '{filePath}'.");

        string ext = Path.GetExtension(filePath);
        if (ext.Equals(".osz", StringComparison.OrdinalIgnoreCase))
            return ImportOszArchive(filePath, targetPlaybackSampleRate, onProgress);

        if (ext.Equals(".osu", StringComparison.OrdinalIgnoreCase))
            return ImportStandaloneOsuFile(filePath, targetPlaybackSampleRate, onProgress);

        throw new Mp3DecodeException($"Formato não suportado para importação de mapa osu!: '{ext}'.");
    }

    private static ImportedOszBundle ImportOszArchive(
        string oszPath,
        int targetPlaybackSampleRate,
        Action<string, float>? onProgress)
    {
        onProgress?.Invoke("Abrindo pacote .osz...", 0.12f);

        using ZipArchive archive = ZipFile.OpenRead(oszPath);
        var osuEntries = archive.Entries
            .Where(e => e.Name.EndsWith(".osu", StringComparison.OrdinalIgnoreCase) && e.Length > 0)
            .ToList();

        if (osuEntries.Count == 0)
            throw new Mp3DecodeException("Nenhum arquivo .osu encontrado dentro do pacote .osz.");

        var parsedMaps = new List<ParsedOsuBeatmap>();
        foreach (ZipArchiveEntry entry in osuEntries)
        {
            try
            {
                using Stream s = entry.Open();
                using var sr = new StreamReader(s, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
                string content = sr.ReadToEnd();
                ParsedOsuBeatmap parsed = OsuBeatmapParser.Parse(content);
                if (parsed.Mode == 0 && parsed.Beatmap.Objects.Count > 0)
                    parsedMaps.Add(parsed);
            }
            catch
            {
                // Skip malformed individual .osu difficulty files cleanly.
            }
        }

        if (parsedMaps.Count == 0)
            throw new Mp3DecodeException("O pacote .osz não contém dificuldades válidas do modo osu!standard.");

        onProgress?.Invoke("Extraindo áudio e capa do .osz...", 0.35f);

        ParsedOsuBeatmap primary = parsedMaps[0];
        ZipArchiveEntry? audioEntry = FindZipEntryByName(archive, primary.AudioFilename)
            ?? archive.Entries.FirstOrDefault(e => IsSupportedAudioExt(Path.GetExtension(e.Name)));

        if (audioEntry is null)
            throw new Mp3DecodeException($"Arquivo de áudio '{primary.AudioFilename}' não encontrado no .osz.");

        byte[] audioBytes = ReadAllZipEntryBytes(audioEntry);
        string audioExt = Path.GetExtension(audioEntry.Name);
        if (string.IsNullOrWhiteSpace(audioExt))
            audioExt = ".mp3";

        byte[]? coverBytes = null;
        string? bgName = parsedMaps.Select(m => m.BackgroundFilename).FirstOrDefault(b => !string.IsNullOrWhiteSpace(b));
        ZipArchiveEntry? bgEntry = bgName is not null ? FindZipEntryByName(archive, bgName) : null;
        bgEntry ??= archive.Entries.FirstOrDefault(e =>
        {
            string eExt = Path.GetExtension(e.Name);
            return eExt.Equals(".jpg", StringComparison.OrdinalIgnoreCase)
                || eExt.Equals(".jpeg", StringComparison.OrdinalIgnoreCase)
                || eExt.Equals(".png", StringComparison.OrdinalIgnoreCase);
        });

        if (bgEntry is not null && bgEntry.Length > 0 && bgEntry.Length <= 25 * 1024 * 1024)
            coverBytes = ReadAllZipEntryBytes(bgEntry);

        return FinalizeImport(audioBytes, audioExt, coverBytes, parsedMaps, targetPlaybackSampleRate, onProgress);
    }

    private static ImportedOszBundle ImportStandaloneOsuFile(
        string osuPath,
        int targetPlaybackSampleRate,
        Action<string, float>? onProgress)
    {
        onProgress?.Invoke("Lendo mapa .osu...", 0.15f);

        string dir = Path.GetDirectoryName(osuPath) ?? string.Empty;
        string content = File.ReadAllText(osuPath, Encoding.UTF8);
        ParsedOsuBeatmap parsed = OsuBeatmapParser.Parse(content);
        if (parsed.Mode != 0)
            throw new Mp3DecodeException("Este arquivo .osu não é do modo osu!standard (Mode 0).");
        if (parsed.Beatmap.Objects.Count == 0)
            throw new Mp3DecodeException("O arquivo .osu não contém objetos jogáveis.");

        string audioPath = Path.Combine(dir, parsed.AudioFilename);
        if (!File.Exists(audioPath))
        {
            audioPath = Directory.GetFiles(dir)
                .FirstOrDefault(f => IsSupportedAudioExt(Path.GetExtension(f)))
                ?? throw new Mp3DecodeException($"Áudio '{parsed.AudioFilename}' não encontrado na pasta do arquivo .osu.");
        }

        byte[] audioBytes = File.ReadAllBytes(audioPath);
        string audioExt = Path.GetExtension(audioPath);

        byte[]? coverBytes = null;
        if (!string.IsNullOrWhiteSpace(parsed.BackgroundFilename))
        {
            string bgPath = Path.Combine(dir, parsed.BackgroundFilename);
            if (File.Exists(bgPath))
                coverBytes = File.ReadAllBytes(bgPath);
        }

        return FinalizeImport(audioBytes, audioExt, coverBytes, new List<ParsedOsuBeatmap> { parsed }, targetPlaybackSampleRate, onProgress);
    }

    private static ImportedOszBundle FinalizeImport(
        byte[] audioBytes,
        string audioExt,
        byte[]? coverBytes,
        List<ParsedOsuBeatmap> parsedMaps,
        int targetPlaybackSampleRate,
        Action<string, float>? onProgress)
    {
        onProgress?.Invoke("Decodificando áudio e gerando waveform...", 0.65f);

        string tempAudioPath = Path.Combine(Path.GetTempPath(), $"osudashopee_osz_{Guid.NewGuid():N}{audioExt}");
        DecodedMp3 decoded;
        try
        {
            File.WriteAllBytes(tempAudioPath, audioBytes);
            decoded = Mp3Decoder.Decode(tempAudioPath, targetPlaybackSampleRate);
        }
        finally
        {
            try
            {
                if (File.Exists(tempAudioPath))
                    File.Delete(tempAudioPath);
            }
            catch
            {
                // Best-effort temp cleanup.
            }
        }

        onProgress?.Invoke("Finalizando importação do mapa osu!...", 0.92f);

        ParsedOsuBeatmap primary = parsedMaps[0];
        var orderedMaps = parsedMaps
            .Select(m => m.Beatmap)
            .OrderBy(b => b.StarRating)
            .ThenBy(b => b.DisplayDifficultyName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var allBpms = orderedMaps
            .SelectMany(b => b.TimingPoints)
            .Select(tp => tp.Bpm)
            .Where(bpm => double.IsFinite(bpm) && bpm > 10.0 && bpm < 600.0)
            .ToList();

        double minBpm = allBpms.Count > 0 ? allBpms.Min() : 120.0;
        double maxBpm = allBpms.Count > 0 ? allBpms.Max() : minBpm;
        double durationMs = decoded.Metadata.DurationMs;
        double previewMs = primary.PreviewTimeMs >= 0.0 && primary.PreviewTimeMs < durationMs
            ? primary.PreviewTimeMs
            : durationMs * 0.35;

        var metadata = new BeatmapSetMetadata
        {
            SongId = string.Empty,
            Title = primary.Title,
            Artist = primary.Artist,
            Album = string.IsNullOrWhiteSpace(primary.Creator) ? "osu! Beatmap" : $"Mapped by {primary.Creator}",
            DurationMs = durationMs,
            MinBpm = minBpm,
            MaxBpm = maxBpm,
            PreviewTimeMs = previewMs,
            WaveformPeaks = decoded.Metadata.WaveformPeaks,
            HasCoverArt = coverBytes is { Length: > 0 },
            IsImportedOsu = true
        };

        return new ImportedOszBundle(
            audioBytes,
            audioExt,
            decoded.StereoPlayback,
            decoded.PlaybackSampleRate,
            metadata,
            coverBytes,
            orderedMaps);
    }

    private static ZipArchiveEntry? FindZipEntryByName(ZipArchive archive, string? targetName)
    {
        if (string.IsNullOrWhiteSpace(targetName))
            return null;

        string normalized = targetName.Replace('\\', '/').TrimStart('/');
        return archive.Entries.FirstOrDefault(e =>
                   e.FullName.Replace('\\', '/').Equals(normalized, StringComparison.OrdinalIgnoreCase))
               ?? archive.Entries.FirstOrDefault(e =>
                   e.Name.Equals(Path.GetFileName(normalized), StringComparison.OrdinalIgnoreCase));
    }

    private static byte[] ReadAllZipEntryBytes(ZipArchiveEntry entry)
    {
        using Stream s = entry.Open();
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        return ms.ToArray();
    }

    private static bool IsSupportedAudioExt(string ext) =>
        ext.Equals(".mp3", StringComparison.OrdinalIgnoreCase)
        || ext.Equals(".wav", StringComparison.OrdinalIgnoreCase)
        || ext.Equals(".m4a", StringComparison.OrdinalIgnoreCase)
        || ext.Equals(".ogg", StringComparison.OrdinalIgnoreCase);
}
