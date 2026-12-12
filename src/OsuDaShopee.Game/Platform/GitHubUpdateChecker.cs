using System.Diagnostics;
using System.Net.Http;
using OsuDaShopee.Core.Settings;

namespace OsuDaShopee.Game.Platform;

/// <summary>
/// Non-blocking background GitHub Release update checker. Silently checks for newer releases on startup
/// and lets the player open the direct .exe download link in their browser.
/// </summary>
public sealed class GitHubUpdateChecker
{
    private static readonly HttpClient Http = new()
    {
        Timeout = TimeSpan.FromSeconds(6)
    };

    private volatile UpdateAvailableInfo? _availableUpdate;
    private volatile bool _dismissed;
    private int _started;

    static GitHubUpdateChecker()
    {
        Http.DefaultRequestHeaders.UserAgent.ParseAdd($"OsuDaShopee/{AppVersionInfo.CurrentVersion}");
        Http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
    }

    public UpdateAvailableInfo? AvailableUpdate => _dismissed ? null : _availableUpdate;

    public void Dismiss()
    {
        _dismissed = true;
    }

    public void StartBackgroundCheck()
    {
        if (Interlocked.Exchange(ref _started, 1) != 0)
            return;

        _ = Task.Run(async () =>
        {
            try
            {
                using HttpResponseMessage resp = await Http.GetAsync(AppVersionInfo.LatestReleaseApiUrl).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                    return;

                string json = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                UpdateAvailableInfo? update = AppVersionInfo.ParseLatestReleaseJson(json, AppVersionInfo.CurrentVersion);
                if (update is not null)
                    _availableUpdate = update;
            }
            catch
            {
                // Offline or GitHub rate-limited — stay completely silent.
            }
        });
    }

    public void OpenDownloadInBrowser()
    {
        string url = _availableUpdate?.DownloadUrl ?? AppVersionInfo.ReleasesPageUrl;
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch
        {
            // Ignore shell launch errors on restricted environments.
        }
    }
}
