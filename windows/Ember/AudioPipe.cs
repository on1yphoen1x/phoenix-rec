using System.IO.Pipes;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace Ember;

// Streams one WASAPI device into a named pipe that ffmpeg reads as raw PCM.
public sealed class AudioPipe : IDisposable
{
    readonly IWaveIn capture;
    readonly WasapiOut? silenceKeeper;
    readonly NamedPipeServerStream pipe;
    readonly CancellationTokenSource stopping = new();
    bool connected;

    public string PipePath { get; }
    public WaveFormat Format => capture.WaveFormat;

    AudioPipe(IWaveIn capture, WasapiOut? silenceKeeper, string name)
    {
        this.capture = capture;
        this.silenceKeeper = silenceKeeper;
        PipePath = $@"\\.\pipe\{name}";
        pipe = new NamedPipeServerStream(name, PipeDirection.Out, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous, 0, 1 << 20);
        capture.DataAvailable += OnData;
    }

    public static AudioPipe SystemAudio()
    {
        using var enumerator = new MMDeviceEnumerator();
        var device = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
        var capture = new WasapiLoopbackCapture(device);

        // Loopback capture delivers nothing while the device is silent, which would
        // let the audio fall behind the video. Playing silence keeps it ticking.
        var keeper = new WasapiOut(device, AudioClientShareMode.Shared, true, 100);
        keeper.Init(new SilenceProvider(capture.WaveFormat));
        return new AudioPipe(capture, keeper, $"ember-system-{Environment.ProcessId}");
    }

    public static AudioPipe Microphone(string deviceId)
    {
        using var enumerator = new MMDeviceEnumerator();
        MMDevice device;
        try
        {
            device = string.IsNullOrEmpty(deviceId)
                ? enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications)
                : enumerator.GetDevice(deviceId);
        }
        catch (Exception)
        {
            device = enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications);
        }
        return new AudioPipe(new WasapiCapture(device, true, 50), null, $"ember-mic-{Environment.ProcessId}");
    }

    public static IReadOnlyList<(string Id, string Name)> Microphones()
    {
        using var enumerator = new MMDeviceEnumerator();
        return enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active)
            .Select(d => (d.ID, d.FriendlyName))
            .ToList();
    }

    public IEnumerable<string> InputArgs()
    {
        var format = capture.WaveFormat;
        var sampleFormat = (format.Encoding, format.BitsPerSample) switch
        {
            (WaveFormatEncoding.IeeeFloat, _) or (WaveFormatEncoding.Extensible, 32) => "f32le",
            (_, 24) => "s24le",
            (_, 32) => "s32le",
            _ => "s16le",
        };
        return ["-thread_queue_size", "4096", "-f", sampleFormat, "-ar", format.SampleRate.ToString(),
            "-ac", format.Channels.ToString(), "-i", PipePath];
    }

    public async Task StartAsync()
    {
        silenceKeeper?.Play();
        capture.StartRecording();
        await pipe.WaitForConnectionAsync(stopping.Token);
        connected = true;
    }

    void OnData(object? sender, WaveInEventArgs e)
    {
        if (!connected || e.BytesRecorded == 0) return;
        try
        {
            pipe.Write(e.Buffer, 0, e.BytesRecorded);
        }
        catch (IOException)
        {
            connected = false;
        }
        catch (ObjectDisposedException)
        {
            connected = false;
        }
    }

    public void Dispose()
    {
        connected = false;
        stopping.Cancel();
        capture.DataAvailable -= OnData;
        try { capture.StopRecording(); } catch (Exception) { }
        capture.Dispose();
        silenceKeeper?.Stop();
        silenceKeeper?.Dispose();
        pipe.Dispose();
        stopping.Dispose();
    }
}
