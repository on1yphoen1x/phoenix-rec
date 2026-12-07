using System.Diagnostics;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json.Serialization;

namespace Ember;

// Windows builds are published to the same GitHub repo as the Mac app, under
// windows-build-N tags that are never marked as the latest release.
public sealed class Updater
{
    const string ReleasesUrl = "https://api.github.com/repos/on1yphoen1x/phoenix-rec/releases?per_page=30";
    const string TagPrefix = "windows-build-";
    const string AssetName = "EmberSetup.exe";

    sealed record Asset(
        [property: JsonPropertyName("name")] string Name,
        [property: JsonPropertyName("browser_download_url")] string DownloadUrl);

    sealed record Release(
        [property: JsonPropertyName("tag_name")] string TagName,
        [property: JsonPropertyName("draft")] bool Draft,
        [property: JsonPropertyName("assets")] List<Asset> Assets);

    public sealed record Available(int Build, string DownloadUrl);

    static readonly HttpClient Http = CreateClient();

    static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Ember-Windows");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return client;
    }

    public static int CurrentBuild => Assembly.GetEntryAssembly()?.GetName().Version?.Build ?? 0;

    public Available? Update { get; private set; }
    public bool IsInstalling { get; private set; }

    public async Task<Available?> CheckAsync()
    {
        try
        {
            var releases = await Http.GetFromJsonAsync<List<Release>>(ReleasesUrl) ?? [];
            var newest = releases
                .Where(r => !r.Draft && r.TagName.StartsWith(TagPrefix, StringComparison.Ordinal))
                .Select(r => (Build: int.TryParse(r.TagName[TagPrefix.Length..], out var n) ? n : 0,
                              Asset: r.Assets.FirstOrDefault(a => a.Name == AssetName)))
                .Where(r => r.Asset != null)
                .OrderByDescending(r => r.Build)
                .FirstOrDefault();

            Update = newest.Asset != null && newest.Build > CurrentBuild
                ? new Available(newest.Build, newest.Asset.DownloadUrl)
                : null;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
        }
        return Update;
    }

    // The installer runs silently, closes this copy of Ember, replaces the files
    // and starts the new version again.
    public async Task InstallAsync()
    {
        if (Update == null || IsInstalling) return;
        IsInstalling = true;
        try
        {
            var setup = Path.Combine(Path.GetTempPath(), $"EmberSetup-{Update.Build}.exe");
            await using (var download = await Http.GetStreamAsync(Update.DownloadUrl))
            await using (var file = File.Create(setup))
            {
                await download.CopyToAsync(file);
            }

            Process.Start(new ProcessStartInfo(setup, "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS")
            {
                UseShellExecute = true,
            });
        }
        finally
        {
            IsInstalling = false;
        }
    }
}
