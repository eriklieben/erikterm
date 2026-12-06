using System.Diagnostics;

namespace ErikTerm.App.Upgrade;

/// <summary>
/// Checks a binary before erikterm execs into it: <c>--version</c> must answer like an erikterm (an install half done,
/// a binary for another CPU or one missing a library fails here, while this process can still say so), and
/// <c>--handoff-format</c> must name the handoff file version this process writes, or the new one couldn't adopt the
/// shells.
/// </summary>
internal static class UpgradeProbe
{
    public const string FormatArgument = "--handoff-format";

    /// <summary>What the binary said: its version line, or why it can't take over.</summary>
    public readonly record struct Result(bool Ok, string? Version, string? Problem);

    /// <summary>Runs both checks, each given at most <paramref name="timeoutMs"/>.</summary>
    public static Result Check(string binary, int timeoutMs = 3000)
    {
        var (code, output, error) = Run(binary, "--version", timeoutMs);
        if (error is not null) return new Result(false, null, error);
        string version = output.Trim();
        if (code != 0 || !version.StartsWith("erikterm", StringComparison.Ordinal))
            return new Result(false, null, $"{binary} --version {(code != 0 ? $"exited {code}" : "didn't answer like erikterm")}");
        version = version.Split('\n')[0].Trim();
        (code, output, error) = Run(binary, FormatArgument, timeoutMs);
        if (error is not null) return new Result(false, version, error);
        if (code != 0 || !int.TryParse(output.Trim(), out int format))
            return new Result(false, version, "the new version can't take over running shells (it is older than this feature)");
        if (format != HandoffFile.CurrentVersion)
            return new Result(false, version, $"the new version reads handoff format {format}, this one writes {HandoffFile.CurrentVersion}");
        return new Result(true, version, null);
    }

    /// <summary>Runs <paramref name="binary"/> with one argument: exit code and stdout, or the reason it didn't run.</summary>
    internal static (int Code, string Output, string? Error) Run(string binary, string argument, int timeoutMs)
    {
        var start = new ProcessStartInfo(binary)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
        };
        start.ArgumentList.Add(argument);
        // The pane variables of this process mustn't make the probe think it runs inside it.
        foreach (string name in (ReadOnlySpan<string>)["ERIKTERM_SOCKET", "ERIKTERM_PANE", "ERIKTERM_DEBUG_SCRIPT", "ERIKTERM_DEBUG_SCRIPT_FILE"])
            start.Environment.Remove(name);
        try
        {
            using var p = Process.Start(start);
            if (p is null) return (-1, "", $"{binary} didn't start");
            p.StandardInput.Close();
            var stdout = p.StandardOutput.ReadToEndAsync();
            _ = p.StandardError.ReadToEndAsync(); // drained so a chatty child can't block on a full pipe
            if (!p.WaitForExit(timeoutMs))
            {
                try { p.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) { /* it exited after all */ }
                return (-1, "", $"{binary} {argument} didn't answer within {timeoutMs / 1000.0:0.#} s");
            }
            p.WaitForExit(); // the output readers finish
            return (p.ExitCode, stdout.Result, null);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            return (-1, "", $"{binary}: {ex.Message}");
        }
    }
}
