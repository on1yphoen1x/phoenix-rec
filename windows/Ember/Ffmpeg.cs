using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Ember;

public sealed record MediaInfo(TimeSpan Duration, int AudioStreams);

public static partial class Ffmpeg
{
    public static string ExePath { get; } = Path.Combine(AppContext.BaseDirectory, "ffmpeg", "ffmpeg.exe");

    static string? encoder;

    // Hardware encoders are tried in order with a tiny test encode. The first one
    // the GPU and driver actually accept wins; libx264 is the fallback.
    public static async Task<string> EncoderAsync()
    {
        if (encoder != null) return encoder;
        foreach (var candidate in new[] { "h264_nvenc", "h264_amf", "h264_qsv" })
        {
            var result = await RunAsync(["-hide_banner", "-f", "lavfi", "-i", "color=black:s=1280x720:r=60:d=0.2",
                "-c:v", candidate, "-f", "null", "-"], TimeSpan.FromSeconds(15));
            if (result.ExitCode == 0)
            {
                encoder = candidate;
                return candidate;
            }
        }
        encoder = "libx264";
        return encoder;
    }

    public static string FriendlyName(string encoderName) => encoderName switch
    {
        "h264_nvenc" => "NVIDIA NVENC",
        "h264_amf" => "AMD AMF",
        "h264_qsv" => "Intel Quick Sync",
        _ => "CPU (x264)",
    };

    public static IEnumerable<string> VideoEncoderArgs(string encoderName, int bitrate)
    {
        var rate = bitrate.ToString(CultureInfo.InvariantCulture);
        var peak = (bitrate * 3 / 2).ToString(CultureInfo.InvariantCulture);
        var buffer = (bitrate * 2).ToString(CultureInfo.InvariantCulture);
        IEnumerable<string> specific = encoderName switch
        {
            "h264_nvenc" => ["-c:v", "h264_nvenc", "-preset", "p4", "-rc", "vbr", "-b:v", rate, "-maxrate", peak, "-bufsize", buffer],
            "h264_amf" => ["-c:v", "h264_amf", "-usage", "lowlatency", "-quality", "speed", "-rc", "vbr_peak", "-b:v", rate, "-maxrate", peak, "-bufsize", buffer],
            "h264_qsv" => ["-c:v", "h264_qsv", "-preset", "veryfast", "-b:v", rate, "-maxrate", peak, "-bufsize", buffer],
            _ => ["-c:v", "libx264", "-preset", "veryfast", "-b:v", rate, "-maxrate", peak, "-bufsize", buffer],
        };
        return specific.Concat(["-g", "60", "-bf", "0", "-pix_fmt", "yuv420p"]);
    }

    public static ProcessStartInfo StartInfo(IEnumerable<string> arguments)
    {
        var info = new ProcessStartInfo(ExePath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
        return info;
    }

    public sealed record Result(int ExitCode, string Log);

    public static async Task<Result> RunAsync(IEnumerable<string> arguments, TimeSpan? timeout = null)
    {
        using var process = new Process { StartInfo = StartInfo(arguments) };
        var log = new StringBuilder();
        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data == null) return;
            lock (log)
            {
                log.AppendLine(e.Data);
                if (log.Length > 64_000) log.Remove(0, log.Length - 32_000);
            }
        };
        process.Start();
        ChildProcesses.Track(process);
        process.BeginErrorReadLine();

        using var cancel = new CancellationTokenSource(timeout ?? TimeSpan.FromMinutes(10));
        try
        {
            await process.WaitForExitAsync(cancel.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill(true);
            return new Result(-1, "ffmpeg took too long and was stopped.");
        }
        lock (log) return new Result(process.ExitCode, log.ToString());
    }

    public static async Task<MediaInfo> ProbeAsync(string path)
    {
        var result = await RunAsync(["-hide_banner", "-i", path], TimeSpan.FromSeconds(20));
        var duration = TimeSpan.Zero;
        var match = DurationPattern().Match(result.Log);
        if (match.Success)
        {
            TimeSpan.TryParse(match.Groups[1].Value, CultureInfo.InvariantCulture, out duration);
        }
        return new MediaInfo(duration, AudioPattern().Matches(result.Log).Count);
    }

    public static string LastLines(string log, int count = 4) =>
        string.Join(Environment.NewLine, log.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).TakeLast(count));

    [GeneratedRegex(@"Duration: (\d+:\d+:\d+\.\d+)")]
    private static partial Regex DurationPattern();

    [GeneratedRegex(@"Stream #0:\d+[^:]*: Audio")]
    private static partial Regex AudioPattern();
}
