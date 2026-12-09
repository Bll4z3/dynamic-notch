using System.Buffers.Binary;
using System.IO;
using System.IO.Pipes;

namespace DynamicNotch.ClaudeCode;

/// <summary>
/// How Claude Code's hooks reach the notch. Each hook runs <c>DynamicNotch.exe --claude-hook</c> (see
/// <see cref="ClaudeHookRelay"/>), which hands the event to the running notch over a named pipe and prints the notch's
/// answer, if any, for Claude Code to read.
///
/// Why a pipe and a relay instead of Claude Code's "http" hooks: an http hook that can't connect (the notch closed)
/// shows "hook problem" in every Claude Code session, and the relay just exits quietly. The pipe also needs no port or
/// token: it is created for the current Windows user only (<see cref="PipeOptions.CurrentUserOnly"/>), so no other user
/// and no web page can talk to it.
///
/// Wire format, both ways: a frame is a 4-byte little-endian length, then that many bytes. The relay sends one frame
/// (8 bytes of UTC ticks when the hook started, then the hook's stdin JSON); the notch answers with one frame (the JSON
/// to print, or empty for no answer).
/// </summary>
public static class ClaudeHookPipe
{
    /// <summary>The notch's pipe. A dev server passes its own name with <c>--pipe</c> on both sides.</summary>
    public const string DefaultName = "DynamicNotch.ClaudeHooks";

    /// <summary>
    /// Held by whoever serves the pipe, named after it. The relay checks for it before connecting, because connecting to
    /// a pipe that doesn't exist waits out the whole connect timeout.
    /// </summary>
    public static string ReadyMutexName(string pipe) => $@"Local\{pipe}.Ready";

    /// <summary>Largest frame either side accepts (a hook's input with a big tool response, say).</summary>
    public const int MaxFrame = 16 * 1024 * 1024;

    public static async Task WriteFrameAsync(Stream s, ReadOnlyMemory<byte> payload, CancellationToken ct = default)
    {
        var head = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(head, payload.Length);
        await s.WriteAsync(head, ct).ConfigureAwait(false);
        if (payload.Length > 0) await s.WriteAsync(payload, ct).ConfigureAwait(false);
        await s.FlushAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Reads one frame; null when the other side closed first or sent a frame that is too big.</summary>
    public static async Task<byte[]?> ReadFrameAsync(Stream s, CancellationToken ct = default)
    {
        var head = new byte[4];
        if (!await ReadExactlyAsync(s, head, ct).ConfigureAwait(false)) return null;
        int length = BinaryPrimitives.ReadInt32LittleEndian(head);
        if (length < 0 || length > MaxFrame) return null;
        var body = new byte[length];
        return length == 0 || await ReadExactlyAsync(s, body, ct).ConfigureAwait(false) ? body : null;
    }

    private static async Task<bool> ReadExactlyAsync(Stream s, byte[] buffer, CancellationToken ct)
    {
        int read = 0;
        while (read < buffer.Length)
        {
            int n = await s.ReadAsync(buffer.AsMemory(read), ct).ConfigureAwait(false);
            if (n == 0) return false;
            read += n;
        }
        return true;
    }
}
