using System.Diagnostics;
using System.Globalization;

namespace Ember;

// ffmpeg grabs the display with Desktop Duplication (ddagrab) and writes short
// MPEG-TS segments with continuous timestamps. TS files stay readable while still
// being written, so saving a clip can join every segment including the open one
// by plain byte concatenation, then trim the result from the end.
public sealed class ReplayBuffer : IDisposable
{
    const int SegmentSeconds = 5;

    readonly string folder = Path.Combine(Path.GetTempPath(), "Ember", $"buffer-{Environment.ProcessId}");
    readonly System.Threading.Timer pruneTimer;
    readonly SemaphoreSlim saving = new(1, 1);
    Process? ffmpeg;
    AudioPipe? systemAudio;
    AudioPipe? microphone;
    bool hasMicrophone;
    string log = "";

    public bool IsRunning => ffmpeg is { HasExited: false };
    public DateTime StartedAt { get; private set; }
    public string Encoder { get; private set; } = "";

    public event Action? StateChanged;
    public event Action<string>? Failed;

    public ReplayBuffer()
    {
        pruneTimer = new System.Threading.Timer(_ => Prune(), null, Timeout.Infinite, Timeout.Infinite);
    }

    public async Task StartAsync()
    {
        if (IsRunning) return;
        var settings = Settings.Current;

        if (Directory.Exists(folder)) Directory.Delete(folder, true);
        Directory.CreateDirectory(folder);
        log = "";

        Encoder = await Ffmpeg.EncoderAsync();
        systemAudio = await Task.Run(AudioPipe.SystemAudio);
        hasMicrophone = false;
        if (settings.RecordsMicrophone)
        {
            try
            {
                var micId = settings.MicrophoneId;
                microphone = await Task.Run(() => AudioPipe.Microphone(micId));
                hasMicrophone = true;
            }
            catch (Exception)
            {
                microphone = null;
            }
        }

        var height = settings.Quality.Height().ToString(CultureInfo.InvariantCulture);
        var video = $"ddagrab=output_idx={settings.DisplayIndex}:framerate=60:draw_mouse=1,hwdownload,format=bgra," +
                    $"scale=-2:'min(ih,{height})':flags=fast_bilinear,format=nv12[v]";

        var args = new List<string> { "-hide_banner", "-loglevel", "warning", "-y" };
        args.AddRange(systemAudio.InputArgs());
        if (microphone != null) args.AddRange(microphone.InputArgs());
        args.AddRange(["-filter_complex", video, "-map", "[v]", "-map", "0:a"]);
        if (microphone != null) args.AddRange(["-map", "1:a"]);
        args.AddRange(Ffmpeg.VideoEncoderArgs(Encoder, settings.Quality.Bitrate()));
        args.AddRange(["-c:a", "aac", "-b:a", "160k", "-ar", "48000", "-ac", "2"]);
        args.AddRange(["-f", "segment", "-segment_time", SegmentSeconds.ToString(CultureInfo.InvariantCulture),
            "-segment_format", "mpegts", "-reset_timestamps", "0",
            Path.Combine(folder, "seg%06d.ts")]);

        var process = new Process { StartInfo = Ffmpeg.StartInfo(args), EnableRaisingEvents = true };
        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data == null) return;
            var updated = log + e.Data + "\n";
            log = updated.Length > 4000 ? updated[^4000..] : updated;
        };
        process.Exited += (_, _) => OnExited(process);

        try
        {
            process.Start();
        }
        catch (Exception ex)
        {
            ReleaseAudio();
            Failed?.Invoke($"Couldn't start ffmpeg: {ex.Message}");
            return;
        }
        ChildProcesses.Track(process);
        process.BeginErrorReadLine();
        ffmpeg = process;
        StartedAt = DateTime.Now;

        var connections = Task.Run(async () =>
        {
            await systemAudio.StartAsync();
            if (microphone != null) await microphone.StartAsync();
        });
        if (await Task.WhenAny(connections, Task.Delay(TimeSpan.FromSeconds(10))) != connections || connections.IsFaulted)
        {
            Stop();
            Failed?.Invoke("ffmpeg didn't pick up the audio. " + Ffmpeg.LastLines(log));
            return;
        }

        pruneTimer.Change(TimeSpan.FromSeconds(SegmentSeconds), TimeSpan.FromSeconds(SegmentSeconds));
        StateChanged?.Invoke();
    }

    void OnExited(Process process)
    {
        if (process != ffmpeg) return;
        ffmpeg = null;
        pruneTimer.Change(Timeout.Infinite, Timeout.Infinite);
        ReleaseAudio();
        if (!stopping)
        {
            Failed?.Invoke("Clipping stopped unexpectedly. " + Ffmpeg.LastLines(log));
        }
        StateChanged?.Invoke();
    }

    bool stopping;

    public void Stop()
    {
        var process = ffmpeg;
        if (process == null) return;
        stopping = true;
        try
        {
            // "q" lets ffmpeg close the current segment cleanly.
            process.StandardInput.Write('q');
            process.StandardInput.Flush();
            if (!process.WaitForExit(3000)) process.Kill(true);
        }
        catch (Exception)
        {
            try { process.Kill(true); } catch (Exception) { }
        }
        process.WaitForExit(2000);
        ffmpeg = null;
        stopping = false;
        pruneTimer.Change(Timeout.Infinite, Timeout.Infinite);
        ReleaseAudio();
        StateChanged?.Invoke();
    }

    void ReleaseAudio()
    {
        var system = systemAudio;
        var mic = microphone;
        systemAudio = null;
        microphone = null;
        if (system == null && mic == null) return;
        Task.Run(() =>
        {
            system?.Dispose();
            mic?.Dispose();
        }).Wait(3000);
    }

    IReadOnlyList<string> Segments() =>
        Directory.Exists(folder)
            ? Directory.GetFiles(folder, "seg*.ts").Order(StringComparer.Ordinal).ToList()
            : [];

    void Prune()
    {
        var keep = 120 / SegmentSeconds + 6;
        var segments = Segments();
        foreach (var old in segments.Take(Math.Max(0, segments.Count - keep)))
        {
            try { File.Delete(old); } catch (IOException) { }
        }
    }

    public async Task<string> SaveClipAsync()
    {
        if (!IsRunning) throw new InvalidOperationException("Clipping isn't running. Start it from the Ember tray icon.");
        await saving.WaitAsync();
        try
        {
            var seconds = Settings.Current.ClipSeconds;
            var needed = seconds / SegmentSeconds + 2;
            var segments = Segments().TakeLast(needed).ToList();
            if (segments.Count == 0) throw new InvalidOperationException("Nothing has been captured yet. Try again in a few seconds.");

            var outputFolder = Settings.Current.EnsureSaveFolder();
            var name = $"Ember {DateTime.Now:yyyy-MM-dd HH-mm-ss}";
            var output = Path.Combine(outputFolder, name + ".mp4");
            var joined = Path.Combine(folder, $"join-{Guid.NewGuid():N}.ts");

            // Copy first so the pruner can't delete a segment mid-read.
            await using (var target = File.Create(joined))
            {
                foreach (var segment in segments)
                {
                    await using var source = new FileStream(segment, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    await source.CopyToAsync(target);
                }
            }

            try
            {
                var mapMic = hasMicrophone
                    ? new[] { "-metadata:s:a:0", "title=Game audio", "-metadata:s:a:1", "title=Microphone" }
                    : ["-metadata:s:a:0", "title=Game audio"];
                var result = await Ffmpeg.RunAsync([
                    "-hide_banner", "-y", "-sseof", $"-{seconds}", "-i", joined,
                    "-map", "0", "-c", "copy", "-avoid_negative_ts", "make_zero", .. mapMic, "-movflags", "+faststart", output,
                ], TimeSpan.FromMinutes(2));

                if (result.ExitCode != 0 || !File.Exists(output))
                {
                    throw new InvalidOperationException("Saving the clip failed. " + Ffmpeg.LastLines(result.Log));
                }
            }
            finally
            {
                File.Delete(joined);
            }
            return output;
        }
        finally
        {
            saving.Release();
        }
    }

    public void Dispose()
    {
        Stop();
        pruneTimer.Dispose();
        try
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
        }
        catch (IOException)
        {
        }
    }
}
