using ErikTerm.App.Automations;
using ErikTerm.App.Cli;

namespace ErikTerm.Tests;

/// <summary>automation-runs.jsonl: appended, read newest first, trimmed when large, and as erikterm cli automation log prints it.</summary>
public class AutomationLogTests
{
    private static AutomationLogEntry Entry(string name, long started, AutomationRunState state = AutomationRunState.Done) => new()
    {
        Automation = name, Slot = started, Started = started, Ended = started + 90_000, State = state, CostUsd = 0.12, Prompt = "Check", Output = "line 1\nline 2",
    };

    [Test]
    public async Task Runs_are_read_back_newest_first_and_by_name()
    {
        // Arrange
        var dir = Directory.CreateTempSubdirectory("erikterm-log-").FullName;
        try
        {
            var log = new AutomationLog(Path.Combine(dir, AutomationLog.FileName));
            log.Append(Entry("deps", 1000));
            log.Append(Entry("telemetry", 2000));
            log.Append(Entry("deps", 3000, AutomationRunState.Skipped));
            File.AppendAllText(log.Path, "not json\n");

            // Act
            var all = log.Read();
            var deps = log.Read("deps", limit: 1);

            // Assert
            await Assert.That(all.Select(e => e.Started)).IsEquivalentTo(new long[] { 3000, 2000, 1000 });
            await Assert.That(deps.Single().State).IsEqualTo(AutomationRunState.Skipped);
            await Assert.That(all[^1].Output).IsEqualTo("line 1\nline 2");
            if (!OperatingSystem.IsWindows())
                await Assert.That(File.GetUnixFileMode(log.Path)).IsEqualTo(UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Test]
    public async Task A_long_output_keeps_its_end()
    {
        // Arrange
        var dir = Directory.CreateTempSubdirectory("erikterm-log-").FullName;
        try
        {
            var log = new AutomationLog(Path.Combine(dir, AutomationLog.FileName));
            var entry = Entry("deps", 1000);
            entry.Output = new string('a', 10_000) + "THE END";

            // Act
            log.Append(entry);

            // Assert
            var output = log.Read().Single().Output!;
            await Assert.That(output.Length).IsEqualTo(AutomationLog.MaxOutputChars);
            await Assert.That(output).StartsWith("…").And.EndsWith("THE END");
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Test]
    public async Task The_log_prints_a_line_per_run()
    {
        // Arrange
        var entries = new List<AutomationLogEntry>
        {
            new() { Automation = "deps", Started = 1_766_152_800_000, Ended = 1_766_153_640_000, State = AutomationRunState.Done, Cleaned = true, CostUsd = 0.12, Detail = "nothing changed" },
            new() { Automation = "deps", Started = 1_766_149_200_000, Ended = 1_766_149_200_000, State = AutomationRunState.Skipped, Detail = "its previous run is still going" },
        };

        // Act
        string text = AutomationCli.FormatLog(entries, full: false, TimeZoneInfo.Utc);

        // Assert
        string[] lines = text.TrimEnd().Split('\n');
        await Assert.That(lines[0]).StartsWith("STARTED");
        await Assert.That(lines[1]).Contains("Fri Dec 19 14:00").And.Contains("nothing to do").And.Contains("$0.12").And.Contains("14m");
        await Assert.That(lines[2]).Contains("skipped").And.Contains("its previous run is still going");
    }

    [Test]
    [RunOn(OS.Linux | OS.MacOS)] // file modes
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public async Task The_log_is_private_from_its_first_line_and_stays_so_when_it_is_trimmed()
    {
        // Arrange
        var dir = Directory.CreateTempSubdirectory("erikterm-log-").FullName;
        try
        {
            var log = new AutomationLog(Path.Combine(dir, AutomationLog.FileName));
            var entry = Entry("deps", 1000);
            entry.Output = new string('x', AutomationLog.MaxOutputChars);

            // Act
            log.Append(entry);
            var first = File.GetUnixFileMode(log.Path);
            for (int i = 0; new FileInfo(log.Path).Length < AutomationLog.MaxBytes - 2 * AutomationLog.MaxOutputChars && i < 5000; i++) log.Append(entry);
            long beforeTrim = new FileInfo(log.Path).Length;
            log.Append(entry);
            log.Append(entry);

            // Assert
            await Assert.That(first).IsEqualTo(UnixFileMode.UserRead | UnixFileMode.UserWrite);
            await Assert.That(new FileInfo(log.Path).Length).IsLessThan(beforeTrim);
            await Assert.That(File.GetUnixFileMode(log.Path)).IsEqualTo(UnixFileMode.UserRead | UnixFileMode.UserWrite);
            await Assert.That(File.Exists(log.Path + ".tmp")).IsFalse();
        }
        finally { Directory.Delete(dir, recursive: true); }
    }
}
