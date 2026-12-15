using System.Diagnostics;
using System.Text.Json;
using NAudio.Wave;

namespace OsuDaShopee.Audio;

public sealed record MediaDownloadResult(
    string Mp3Path,
    string Title,
    string Artist,
    double DurationMs);

/// <summary>
/// Downloads audio from YouTube or Twitter/X video links using yt-dlp (auto-bootstrapped on first use)
/// and converts it to a standard MP3 via Windows Media Foundation without requiring external ffmpeg.
/// </summary>
public static class MediaUrlDownloader
{
    private const string YtDlpReleaseUrl = "https://github.com/yt-dlp/yt-dlp/releases/latest/download/yt-dlp.exe";

    public static bool IsSupportedUrl(string? rawUrl)
    {
        if (string.IsNullOrWhiteSpace(rawUrl))
            return false;

        if (!Uri.TryCreate(rawUrl.Trim(), UriKind.Absolute, out Uri? uri))
            return false;

        return uri.Scheme is "http" or "https";
    }

    public static async Task<MediaDownloadResult> DownloadAsMp3Async(
        string url,
        string workDir,
        Action<string, float>? onProgress = null,
        CancellationToken ct = default)
    {
        if (!IsSupportedUrl(url))
            throw new InvalidOperationException("Link inválido. Cole uma URL completa (http:// ou https://) do YouTube ou X/Twitter.");

        Directory.CreateDirectory(workDir);
        string ytDlpPath = await EnsureYtDlpAsync(onProgress, ct).ConfigureAwait(false);

        onProgress?.Invoke("Baixando áudio do link...", 0.25f);

        string token = Guid.NewGuid().ToString("N")[..10];
        string outTemplate = Path.Combine(workDir, $"dl_{token}.%(ext)s");
        string args = $"--no-playlist --no-warnings --print-json -f \"bestaudio[ext=m4a]/bestaudio[ext=mp4]/best[ext=mp4]/bestaudio/best\" -o \"{outTemplate}\" \"{url.Trim()}\"";

        var psi = new ProcessStartInfo
        {
            FileName = ytDlpPath,
            Arguments = args,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };

        using var proc = Process.Start(psi)
            ?? throw new InvalidOperationException("Não foi possível iniciar o yt-dlp.exe.");

        Task<string> stdoutTask = proc.StandardOutput.ReadToEndAsync(ct);
        Task<string> stderrTask = proc.StandardError.ReadToEndAsync(ct);

        await proc.WaitForExitAsync(ct).ConfigureAwait(false);
        string stdout = await stdoutTask.ConfigureAwait(false);
        string stderr = await stderrTask.ConfigureAwait(false);

        if (proc.ExitCode != 0)
        {
            string errLine = stderr
                .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
                .LastOrDefault(l => l.Contains("ERROR:", StringComparison.OrdinalIgnoreCase))
                ?? stderr.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).LastOrDefault()
                ?? $"Código de saída {proc.ExitCode}";
            throw new InvalidOperationException($"Falha ao baixar áudio: {errLine.Trim()}");
        }

        string title = "Música Baixada";
        string artist = "Desconhecido";
        string? downloadedFile = null;

        foreach (string line in stdout.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            string trimmed = line.Trim();
            if (!trimmed.StartsWith('{'))
                continue;

            try
            {
                using JsonDocument doc = JsonDocument.Parse(trimmed);
                JsonElement root = doc.RootElement;
                if (root.TryGetProperty("title", out JsonElement tEl) && tEl.ValueKind == JsonValueKind.String)
                {
                    string? t = tEl.GetString();
                    if (!string.IsNullOrWhiteSpace(t))
                        title = t.Trim();
                }

                if (root.TryGetProperty("artist", out JsonElement aEl) && aEl.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(aEl.GetString()))
                    artist = aEl.GetString()!.Trim();
                else if (root.TryGetProperty("uploader", out JsonElement uEl) && uEl.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(uEl.GetString()))
                    artist = uEl.GetString()!.Trim();
                else if (root.TryGetProperty("channel", out JsonElement cEl) && cEl.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(cEl.GetString()))
                    artist = cEl.GetString()!.Trim();

                if (root.TryGetProperty("_filename", out JsonElement fEl) && fEl.ValueKind == JsonValueKind.String)
                {
                    string? f = fEl.GetString();
                    if (!string.IsNullOrWhiteSpace(f) && File.Exists(f))
                        downloadedFile = f;
                }
            }
            catch
            {
                // Ignore malformed JSON lines.
            }
        }

        downloadedFile ??= Directory.GetFiles(workDir, $"dl_{token}.*").FirstOrDefault();
        if (string.IsNullOrWhiteSpace(downloadedFile) || !File.Exists(downloadedFile))
            throw new InvalidOperationException("O download terminou, mas o arquivo de áudio não foi encontrado.");

        onProgress?.Invoke("Convertendo para MP3...", 0.75f);

        string mp3Path = Path.Combine(workDir, $"{SanitizeFileName(title)}_{token}.mp3");
        if (downloadedFile.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase))
        {
            File.Move(downloadedFile, mp3Path, overwrite: true);
        }
        else
        {
            try
            {
                using var reader = new MediaFoundationReader(downloadedFile);
                MediaFoundationEncoder.EncodeToMp3(reader, mp3Path, 192000);
            }
            finally
            {
                try { File.Delete(downloadedFile); } catch { }
            }
        }

        try
        {
            using TagLib.File tagFile = TagLib.File.Create(mp3Path);
            tagFile.Tag.Title = title;
            tagFile.Tag.Performers = [artist];
            tagFile.Save();
        }
        catch
        {
            // Ignore tag write errors.
        }

        onProgress?.Invoke("Pronto para recortar!", 1.0f);
        DecodedMp3 decodedProbe = Mp3Decoder.Decode(mp3Path);
        return new MediaDownloadResult(mp3Path, title, artist, decodedProbe.Metadata.DurationMs);
    }

    private static async Task<string> EnsureYtDlpAsync(Action<string, float>? onProgress, CancellationToken ct)
    {
        string localToolsDir = Path.Combine(AppContext.BaseDirectory, "tools");
        string localExe = Path.Combine(localToolsDir, "yt-dlp.exe");
        if (File.Exists(localExe) && new FileInfo(localExe).Length > 1_000_000)
            return localExe;

        string? pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrWhiteSpace(pathEnv))
        {
            foreach (string dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                string candidate = Path.Combine(dir.Trim(), "yt-dlp.exe");
                if (File.Exists(candidate))
                    return candidate;
            }
        }

        onProgress?.Invoke("Baixando motor yt-dlp.exe (1ª vez)...", 0.08f);
        Directory.CreateDirectory(localToolsDir);
        string tempExe = localExe + ".tmp";

        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(3) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("OsuDaShopee/1.4");
        using HttpResponseMessage resp = await http.GetAsync(YtDlpReleaseUrl, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();

        await using (Stream src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
        await using (FileStream dst = File.Create(tempExe))
        {
            await src.CopyToAsync(dst, ct).ConfigureAwait(false);
        }

        File.Move(tempExe, localExe, overwrite: true);
        return localExe;
    }

    private static string SanitizeFileName(string raw)
    {
        char[] invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(raw.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim();
        if (cleaned.Length > 48) cleaned = cleaned[..48];
        return string.IsNullOrWhiteSpace(cleaned) ? "track" : cleaned;
    }
}
