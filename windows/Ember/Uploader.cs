using System.Globalization;
using System.Net.Http.Headers;
using System.Net.Http.Json;

namespace Ember;

// Uploads go through the share Worker straight into R2. The free Workers plan
// caps a request at 100 MB, so videos are re-encoded to stay under 95 MB.
public static class Uploader
{
    const long UploadLimit = 95_000_000;
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(10) };

    sealed record Ticket(string ShareURL);

    public static async Task<string> UploadAsync(string path)
    {
        var settings = Settings.Current;
        var token = settings.UploadToken;
        if (string.IsNullOrEmpty(token))
        {
            throw new InvalidOperationException("Sharing isn't set up yet. Paste your upload token into Settings > Sharing.");
        }

        var isVideo = path.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase);
        var file = path;
        if (isVideo && (settings.ShrinksSharedClips || new FileInfo(path).Length > UploadLimit))
        {
            file = await ShrinkAsync(path);
        }

        try
        {
            var endpoint = string.IsNullOrWhiteSpace(settings.UploadEndpoint) ? Settings.DefaultUploadEndpoint : settings.UploadEndpoint;
            await using var stream = File.OpenRead(file);
            using var content = new StreamContent(stream);
            content.Headers.ContentType = new MediaTypeHeaderValue(isVideo ? "video/mp4" : "image/png");

            using var request = new HttpRequestMessage(HttpMethod.Put, endpoint.TrimEnd('/') + "/upload") { Content = content };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

            using var response = await Http.SendAsync(request);
            if (!response.IsSuccessStatusCode)
            {
                var body = await response.Content.ReadAsStringAsync();
                throw new InvalidOperationException($"Upload failed ({(int)response.StatusCode}): {body[..Math.Min(body.Length, 300)]}");
            }
            var ticket = await response.Content.ReadFromJsonAsync<Ticket>()
                ?? throw new InvalidOperationException("The upload server sent back an empty reply.");
            return ticket.ShareURL;
        }
        finally
        {
            if (file != path) File.Delete(file);
        }
    }

    // Shared copies are 1080p at up to 6 Mbps with game and mic audio mixed into
    // one track, which is all Discord and browsers play anyway.
    static async Task<string> ShrinkAsync(string path)
    {
        var info = await Ffmpeg.ProbeAsync(path);
        var seconds = Math.Max(1, info.Duration.TotalSeconds);
        var budget = (int)(UploadLimit * 8 / seconds) - 192_000;
        var bitrate = Math.Clamp(budget, 500_000, 6_000_000);

        var output = Path.Combine(Path.GetTempPath(), $"ember-share-{Guid.NewGuid():N}.mp4");
        var encoder = await Ffmpeg.EncoderAsync();
        var args = new List<string> { "-hide_banner", "-y", "-i", path, "-vf", "scale=-2:'min(ih,1080)'" };
        if (info.AudioStreams >= 2)
        {
            args.AddRange(["-filter_complex", "[0:a:0][0:a:1]amix=inputs=2:normalize=0[a]", "-map", "0:v:0", "-map", "[a]"]);
        }
        else
        {
            args.AddRange(["-map", "0:v:0", "-map", "0:a:0?"]);
        }
        args.AddRange(Ffmpeg.VideoEncoderArgs(encoder, bitrate));
        args.AddRange(["-c:a", "aac", "-b:a", "160k", "-movflags", "+faststart", output]);

        var result = await Ffmpeg.RunAsync(args);
        if (result.ExitCode != 0 || !File.Exists(output))
        {
            throw new InvalidOperationException("Shrinking the clip for sharing failed. " + Ffmpeg.LastLines(result.Log));
        }
        return output;
    }

    public static string FormatSize(long bytes) => bytes switch
    {
        >= 1_000_000_000 => (bytes / 1e9).ToString("0.0", CultureInfo.InvariantCulture) + " GB",
        >= 1_000_000 => (bytes / 1e6).ToString("0.0", CultureInfo.InvariantCulture) + " MB",
        _ => Math.Ceiling(bytes / 1e3).ToString(CultureInfo.InvariantCulture) + " KB",
    };
}
