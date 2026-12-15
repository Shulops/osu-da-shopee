using System.Text.Json;

namespace OsuDaShopee.Core.Settings;

public sealed record UpdateAvailableInfo(
    string CurrentVersion,
    string LatestTag,
    string ReleaseUrl,
    string DownloadUrl);

/// <summary>
/// Central application version metadata and pure GitHub Releases API JSON parser / semantic version comparator.
/// </summary>
public static class AppVersionInfo
{
    public const string CurrentVersion = "1.5.0";
    public const string LatestReleaseApiUrl = "https://api.github.com/repos/Shulops/osu-da-shopee/releases/latest";
    public const string ReleasesPageUrl = "https://github.com/Shulops/osu-da-shopee/releases/latest";

    public static bool IsNewerVersion(string? remoteTag, string currentVersion = CurrentVersion)
    {
        if (!TryParseSemanticVersion(remoteTag, out Version? remote) ||
            !TryParseSemanticVersion(currentVersion, out Version? local))
        {
            return false;
        }

        return remote > local;
    }

    public static UpdateAvailableInfo? ParseLatestReleaseJson(string? json, string currentVersion = CurrentVersion)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;

        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            JsonElement root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return null;

            string tag = root.TryGetProperty("tag_name", out JsonElement tagEl) && tagEl.ValueKind == JsonValueKind.String
                ? (tagEl.GetString()?.Trim() ?? string.Empty)
                : string.Empty;

            if (!IsNewerVersion(tag, currentVersion))
                return null;

            string htmlUrl = root.TryGetProperty("html_url", out JsonElement urlEl) && urlEl.ValueKind == JsonValueKind.String
                ? (urlEl.GetString()?.Trim() ?? ReleasesPageUrl)
                : ReleasesPageUrl;

            string downloadUrl = htmlUrl;
            if (root.TryGetProperty("assets", out JsonElement assetsEl) && assetsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement asset in assetsEl.EnumerateArray())
                {
                    string name = asset.TryGetProperty("name", out JsonElement nEl) && nEl.ValueKind == JsonValueKind.String
                        ? (nEl.GetString() ?? string.Empty)
                        : string.Empty;
                    string dl = asset.TryGetProperty("browser_download_url", out JsonElement dEl) && dEl.ValueKind == JsonValueKind.String
                        ? (dEl.GetString()?.Trim() ?? string.Empty)
                        : string.Empty;

                    if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(dl))
                    {
                        downloadUrl = dl;
                        break;
                    }
                }
            }

            return new UpdateAvailableInfo(currentVersion, tag, htmlUrl, downloadUrl);
        }
        catch
        {
            return null;
        }
    }

    private static bool TryParseSemanticVersion(string? raw, out Version? version)
    {
        version = null;
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        string cleaned = raw.Trim();
        if (cleaned.StartsWith('v') || cleaned.StartsWith('V'))
            cleaned = cleaned[1..];

        int dash = cleaned.IndexOf('-');
        if (dash > 0)
            cleaned = cleaned[..dash];

        string[] parts = cleaned.Split('.', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2 || parts.Length > 4)
            return false;

        int major = 0, minor = 0, build = 0, rev = 0;
        if (!int.TryParse(parts[0], out major) || !int.TryParse(parts[1], out minor))
            return false;
        if (parts.Length >= 3 && !int.TryParse(parts[2], out build))
            return false;
        if (parts.Length >= 4 && !int.TryParse(parts[3], out rev))
            return false;

        version = new Version(System.Math.Max(0, major), System.Math.Max(0, minor), System.Math.Max(0, build), System.Math.Max(0, rev));
        return true;
    }
}
