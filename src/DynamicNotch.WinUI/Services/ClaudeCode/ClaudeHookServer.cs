using System.Buffers.Binary;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DynamicNotch.ClaudeCode;

/// <summary>
/// The notch's end of the hook pipe (<see cref="ClaudeHookPipe"/>): accepts relays one connection each, parses the event
/// and hands it to <see cref="Handler"/>, then sends back whatever JSON the handler returns (null = no answer, which
/// Claude Code reads as "carry on"). Each connection is served on its own task, so a handler waiting for the person (a
/// permission, a question) never holds up the next event. While it listens it holds the "ready" mutex the relay checks.
/// </summary>
public sealed class ClaudeHookServer : IDisposable
{
    private readonly string _pipe;
    private CancellationTokenSource? _cts;
    private Task? _loop;

    public ClaudeHookServer(string? pipe = null) => _pipe = pipe ?? ClaudeHookPipe.DefaultName;

    /// <summary>
    /// Called on a pool thread for every event. The token is cancelled when the relay went away (Claude Code ended the
    /// hook at its timeout) or the server stops; the answer is dropped then.
    /// </summary>
    public Func<ClaudeHookEvent, CancellationToken, Task<JsonObject?>>? Handler { get; set; }

    public bool IsRunning => _loop is { IsCompleted: false };
    public string PipeName => _pipe;

    /// <summary>Starts listening. Returns why not when it can't (another copy already serves the pipe).</summary>
    public string? Start()
    {
        if (IsRunning) return null;
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        // The ready mutex: a Mutex belongs to the thread that took it and the loop's awaits hop threads, so one small
        // thread takes it, holds it until the server stops and releases it there.
        var taken = new TaskCompletionSource<bool>();
        var holder = new Thread(() =>
        {
            using var m = new Mutex(true, ClaudeHookPipe.ReadyMutexName(_pipe), out bool created);
            taken.TrySetResult(created);
            if (!created) return;
            ct.WaitHandle.WaitOne();
            try { m.ReleaseMutex(); } catch { /* not ours */ }
        }) { IsBackground = true, Name = "Claude hooks ready" };
        holder.Start();
        if (!taken.Task.GetAwaiter().GetResult())
        {
            _cts.Dispose();
            _cts = null;
            return "Another copy of Dynamic Notch is already receiving Claude Code events.";
        }
        _loop = Task.Run(() => Listen(ct));
        return null;
    }

    private async Task Listen(CancellationToken ct)
    {
        ClaudeCodeLog.Info($"listening on pipe {_pipe}");
        while (!ct.IsCancellationRequested)
        {
            NamedPipeServerStream server;
            try
            {
                server = new NamedPipeServerStream(_pipe, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            }
            catch (Exception ex)
            {
                ClaudeCodeLog.Error("couldn't create the pipe", ex);
                try { await Task.Delay(2000, ct).ConfigureAwait(false); } catch (OperationCanceledException) { break; }
                continue;
            }
            try { await server.WaitForConnectionAsync(ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { server.Dispose(); break; }
            catch (Exception ex)
            {
                server.Dispose();
                ClaudeCodeLog.Warn($"pipe accept failed: {ex.Message}");
                continue;
            }
            _ = Task.Run(() => Serve(server, ct));
        }
        ClaudeCodeLog.Info("stopped listening");
    }

    private async Task Serve(NamedPipeServerStream server, CancellationToken stopping)
    {
        using (server)
        using (var cts = CancellationTokenSource.CreateLinkedTokenSource(stopping))
        {
            try
            {
                var frame = await ClaudeHookPipe.ReadFrameAsync(server, cts.Token).ConfigureAwait(false);
                if (frame is not { Length: > 8 }) return;
                var startedAt = new DateTime(BinaryPrimitives.ReadInt64LittleEndian(frame), DateTimeKind.Utc);
                JsonNode? node;
                try { node = JsonNode.Parse(frame.AsSpan(8)); }
                catch (JsonException ex) { ClaudeCodeLog.Warn($"a hook sent JSON that couldn't be read: {ex.Message}"); await Reply(server, null, cts.Token); return; }
                if (ClaudeHookEvent.Parse(node, startedAt) is not { } e) { await Reply(server, null, cts.Token); return; }

                // A relay that goes away (Claude Code's hook timeout, or the session ended) cancels the handler.
                _ = WatchHangUp(server, cts);
                JsonObject? answer = null;
                if (Handler is { } handler)
                {
                    try { answer = await handler(e, cts.Token).ConfigureAwait(false); }
                    catch (OperationCanceledException) { return; }
                    catch (Exception ex) { ClaudeCodeLog.Error($"handling {e.Name} failed", ex); }
                }
                await Reply(server, answer, cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { }
            catch (IOException) { /* the relay went away */ }
            catch (Exception ex) { ClaudeCodeLog.Error("serving a hook failed", ex); }
        }
    }

    private static async Task Reply(NamedPipeServerStream server, JsonObject? answer, CancellationToken ct)
    {
        byte[] body = answer == null ? Array.Empty<byte>() : Encoding.UTF8.GetBytes(answer.ToJsonString());
        await ClaudeHookPipe.WriteFrameAsync(server, body, ct).ConfigureAwait(false);
        try { server.WaitForPipeDrain(); } catch { /* gone already */ }
    }

    /// <summary>
    /// The relay sends nothing after its one frame, so a read that ends means it hung up: cancel whatever waits on it.
    /// </summary>
    private static async Task WatchHangUp(NamedPipeServerStream server, CancellationTokenSource cts)
    {
        try
        {
            var one = new byte[1];
            while (!cts.IsCancellationRequested)
                if (await server.ReadAsync(one, cts.Token).ConfigureAwait(false) == 0) break;
        }
        catch { /* closed or cancelled */ }
        if (!cts.IsCancellationRequested) try { cts.Cancel(); } catch (ObjectDisposedException) { }
    }

    public void Stop()
    {
        var cts = _cts;
        _cts = null;
        if (cts == null) return;
        cts.Cancel();
        try { _loop?.Wait(1000); } catch { /* cancelled */ }
        cts.Dispose();
        _loop = null;
    }

    public void Dispose() => Stop();
}
