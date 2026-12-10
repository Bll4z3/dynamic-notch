using System.Buffers.Binary;
using System.IO;
using System.IO.Pipes;

namespace DynamicNotch.ClaudeCode;

/// <summary>
/// <c>DynamicNotch.exe --claude-hook [--pipe name]</c>: the command every installed Claude Code hook runs (see
/// <see cref="ClaudeHookInstaller"/>). Reads the hook's JSON from stdin, hands it to the running notch over its pipe
/// (<see cref="ClaudeHookPipe"/>) and prints the notch's answer to stdout. It always exits 0 with no output when anything
/// goes wrong (the notch isn't running, Claude Code integration is off, the pipe broke), so Claude Code carries on as if
/// there were no hook and never shows a hook error.
///
/// It runs before any WinUI start-up (Program.Main) and keeps to plain synchronous I/O, so it starts and ends fast: Claude
/// Code waits for it on every hook it is installed for.
/// </summary>
public static class ClaudeHookRelay
{
    /// <summary>How long to wait for a free pipe instance when the notch is up but busy.</summary>
    private const int ConnectTimeoutMs = 2000;

    public static void Run(string[] args)
    {
        try
        {
            long startedAt = DateTime.UtcNow.Ticks;
            string pipe = ArgAfter(args, "--pipe") ?? ClaudeHookPipe.DefaultName;
            byte[] input = ReadStdin();
            if (input.Length == 0 || input.Length > ClaudeHookPipe.MaxFrame - 8) return;

            // No notch serving the pipe: done at once (a connect to a missing pipe would wait out its whole timeout).
            if (!Mutex.TryOpenExisting(ClaudeHookPipe.ReadyMutexName(pipe), out var ready)) return;
            ready.Dispose();

            using var client = new NamedPipeClientStream(".", pipe, PipeDirection.InOut, PipeOptions.CurrentUserOnly);
            client.Connect(ConnectTimeoutMs);

            var frame = new byte[8 + input.Length];
            BinaryPrimitives.WriteInt64LittleEndian(frame, startedAt);
            input.CopyTo(frame, 8);
            // Synchronous on purpose: the async helpers would pull in the thread pool for nothing.
            ClaudeHookPipe.WriteFrameAsync(client, frame).GetAwaiter().GetResult();
            // The notch answers at once for events it only watches; for a decision (a permission, a question) it answers
            // when the person has chosen. Claude Code ends this process at the hook's timeout if nobody does.
            var reply = ClaudeHookPipe.ReadFrameAsync(client).GetAwaiter().GetResult();
            if (reply is not { Length: > 0 }) return;
            using var stdout = Console.OpenStandardOutput();
            stdout.Write(reply);
            stdout.Flush();
        }
        catch
        {
            // Never fail a hook: no output and exit code 0 mean "no opinion" to Claude Code.
        }
    }

    private static byte[] ReadStdin()
    {
        using var stdin = Console.OpenStandardInput();
        using var buffer = new MemoryStream();
        stdin.CopyTo(buffer);
        return buffer.ToArray();
    }

    private static string? ArgAfter(string[] args, string name)
    {
        int i = Array.FindIndex(args, a => a.Equals(name, StringComparison.OrdinalIgnoreCase));
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }
}
