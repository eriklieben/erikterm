using System.Diagnostics;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using ErikTerm.App.Ipc;

namespace ErikTerm.App.Prompt;

/// <summary>
/// The question <c>erikterm prompt print</c> asks a running erikterm or prompt service, once per prompt in the shells that
/// can't ask a socket themselves (bash, fish). Written for a process that lives a few milliseconds: one blocking
/// connection, the request written field by field and the raw text as the answer (as the zsh hook gets it), because the
/// threads of <see cref="IpcClient"/> and the JSON serializer's first use cost it more than the question itself.
/// </summary>
internal static class PromptSocket
{
    /// <summary>The longest answer taken; a prompt is far shorter.</summary>
    private const int MaxAnswerBytes = 1024 * 1024;

    /// <summary>The prompt, or null when no whole one came within <paramref name="timeout"/> (connecting included).</summary>
    /// <exception cref="SocketException">Nothing is listening, or it took too long.</exception>
    public static string? Ask(string path, PromptQuery query, TimeSpan timeout)
    {
        long start = Stopwatch.GetTimestamp();
        using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        socket.SendTimeout = (int)timeout.TotalMilliseconds; // on Unix connecting waits no longer than this either
        socket.Connect(new UnixDomainSocketEndPoint(path));
        socket.Send(Request(query));
        byte[] buffer = new byte[8192];
        int length = 0;
        while (true)
        {
            int leftMs = (int)(timeout - Stopwatch.GetElapsedTime(start)).TotalMilliseconds;
            if (leftMs <= 0) return null;
            if (!socket.Poll(leftMs * 1000, SelectMode.SelectRead)) return null; // not ReceiveTimeout: macOS refuses it once the other side hung up
            int n = socket.Receive(buffer.AsSpan(length));
            if (n == 0) return Answer(buffer.AsSpan(0, length));
            length += n;
            if (IsRefusal(buffer.AsSpan(0, length)) || length >= MaxAnswerBytes) return null;
            if (length == buffer.Length) Array.Resize(ref buffer, length * 2);
        }
    }

    /// <summary>The text up to the end of the connection, when it is a whole prompt: LEFT, RIGHT and TRANSIENT.</summary>
    internal static string? Answer(ReadOnlySpan<byte> bytes) =>
        bytes.Count((byte)PromptBuilder.RightSeparator) == 2 ? Encoding.UTF8.GetString(bytes) : null;

    /// <summary>A line of JSON instead of a prompt (an error): the connection stays open after it. JSON never holds the separator itself.</summary>
    internal static bool IsRefusal(ReadOnlySpan<byte> bytes) =>
        bytes[0] == '{' && bytes[^1] == '\n' && !bytes.Contains((byte)PromptBuilder.RightSeparator);

    /// <summary>The request line for <paramref name="q"/>, asking for the raw text once, without the prompt drawn again later.</summary>
    internal static byte[] Request(PromptQuery q)
    {
        using var stream = new MemoryStream(4096);
        using (var json = new Utf8JsonWriter(stream))
        {
            json.WriteStartObject();
            json.WriteString("command", "prompt");
            json.WriteStartObject("shell_prompt");
            Text(json, "shell", q.Shell);
            Text(json, "cwd", q.Cwd);
            Number(json, "exit", q.Exit);
            Number(json, "duration_ms", q.DurationMs);
            Number(json, "width", q.Width);
            Text(json, "path", q.Path);
            json.WriteBoolean("raw", true);
            json.WriteBoolean("first", q.First);
            if (q.Facts is { } facts) Facts(json, facts);
            json.WriteEndObject();
            json.WriteEndObject();
        }
        stream.WriteByte((byte)'\n');
        return stream.ToArray();
    }

    private static void Facts(Utf8JsonWriter json, PromptFacts f)
    {
        json.WriteStartObject("facts");
        json.WriteBoolean("elevated", f.Elevated);
        json.WriteBoolean("ssh", f.Ssh);
        json.WriteBoolean("container", f.Container);
        json.WriteBoolean("codespaces", f.Codespaces);
        json.WriteBoolean("erikterm", f.Erikterm);
        Text(json, "user", f.User);
        Text(json, "host", f.Host);
        Text(json, "os", f.Os);
        json.WriteEndObject();
    }

    private static void Text(Utf8JsonWriter json, string name, string? value)
    {
        if (value is not null) json.WriteString(name, value);
    }

    private static void Number(Utf8JsonWriter json, string name, long? value)
    {
        if (value is { } n) json.WriteNumber(name, n);
    }
}
