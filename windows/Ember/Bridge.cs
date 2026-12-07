using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Ember;

// Lets Flint show and control Ember's clipping state, matching the Mac bridge.
// One JSON object per line over \\.\pipe\ember-bridge, current user only.
public sealed class Bridge : IDisposable
{
    const string PipeName = "ember-bridge";

    readonly Func<JsonObject> currentState;
    readonly Action<string> onCommand;
    readonly SynchronizationContext ui;
    readonly CancellationTokenSource stopping = new();
    readonly List<StreamWriter> clients = [];

    public Bridge(Func<JsonObject> currentState, Action<string> onCommand)
    {
        this.currentState = currentState;
        this.onCommand = onCommand;
        ui = SynchronizationContext.Current ?? new SynchronizationContext();
        _ = AcceptLoopAsync();
    }

    async Task AcceptLoopAsync()
    {
        while (!stopping.IsCancellationRequested)
        {
            NamedPipeServerStream pipe;
            try
            {
                pipe = new NamedPipeServerStream(PipeName, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(stopping.Token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (IOException)
            {
                await Task.Delay(2000);
                continue;
            }
            _ = ServeAsync(pipe);
        }
    }

    async Task ServeAsync(NamedPipeServerStream pipe)
    {
        var writer = new StreamWriter(pipe, new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
        var state = await RunOnUi(currentState);
        lock (clients) clients.Add(writer);
        try
        {
            await WriteAsync(writer, state);
            using var reader = new StreamReader(pipe, Encoding.UTF8);
            while (!stopping.IsCancellationRequested && await reader.ReadLineAsync(stopping.Token) is { } line)
            {
                string? command = null;
                try
                {
                    var message = JsonNode.Parse(line);
                    if ((string?)message?["type"] == "command") command = (string?)message?["command"];
                }
                catch (JsonException)
                {
                }
                if (command != null) ui.Post(_ => onCommand(command), null);
            }
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException)
        {
        }
        finally
        {
            lock (clients) clients.Remove(writer);
            await pipe.DisposeAsync();
        }
    }

    Task<JsonObject> RunOnUi(Func<JsonObject> work)
    {
        var done = new TaskCompletionSource<JsonObject>();
        ui.Post(_ => done.SetResult(work()), null);
        return done.Task;
    }

    static Task WriteAsync(StreamWriter writer, JsonObject message)
    {
        var text = message.ToJsonString();
        return Task.Run(() =>
        {
            lock (writer)
            {
                try
                {
                    writer.WriteLine(text);
                }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
                {
                }
            }
        });
    }

    public void Broadcast(JsonObject message)
    {
        List<StreamWriter> targets;
        lock (clients) targets = [.. clients];
        foreach (var writer in targets)
        {
            _ = WriteAsync(writer, message);
        }
    }

    public void Dispose()
    {
        stopping.Cancel();
        lock (clients)
        {
            foreach (var writer in clients) writer.Dispose();
            clients.Clear();
        }
    }
}
