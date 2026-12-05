using System.Text.Json;

namespace ErikTerm.IntegrationTests.Scenarios;

/// <summary>Recording a pane: the privacy note, the REC pill, and a .cast file that holds what the pane printed.</summary>
public class RecordingTests
{
    [Test]
    public async Task A_recorded_pane_saves_its_output_as_an_asciicast_file()
    {
        // Arrange: recordings go to a folder of the run. The first recording asks first (infobar:0 answers Start).
        string dir = AppRun.NewDirectory();
        string folder = Path.Combine(dir, "rec");
        await using var run = AppRun.Start(new Scenario
        {
            Directory = dir,
            Config = $"recording_folder = {Platform.Toml(folder)}",
            Script = """
                sleep:600
                shot:before.bmp
                action:ToggleRecording
                sleep:400
                infobar:0
                sleep:1200
                shot:recording.bmp
                wait-file:printed
                action:ToggleRecording
                sleep:1000
                shot:saved.bmp
                wait-file:done
                close-window
                """,
        });

        // Act: output only the program makes (the typed command says rec-%s, the output rec-42).
        var before = await Checks.RenderedAsync(run, "before.bmp");
        var recording = await Checks.RenderedAsync(run, "recording.bmp");
        await run.TypeAsync("printf 'rec-%s\\n' $((6*7))");
        await run.WaitForTextAsync("rec-42");
        run.Release("printed");
        await Checks.RenderedAsync(run, "saved.bmp");

        // Assert: the REC pill showed, and the file is asciicast v2 with the output in its "o" events.
        await Checks.DifferAsync(before, recording, because: "the REC pill");
        var files = Directory.GetFiles(folder, "*.cast");
        await Assert.That(files.Length).IsEqualTo(1).Because(run.Output);
        var lines = (await File.ReadAllTextAsync(files[0])).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        using (var header = JsonDocument.Parse(lines[0]))
        {
            await Assert.That(header.RootElement.GetProperty("version").GetInt32()).IsEqualTo(2);
            await Assert.That(header.RootElement.GetProperty("width").GetInt32()).IsGreaterThan(10);
            await Assert.That(header.RootElement.GetProperty("idle_time_limit").GetDouble()).IsEqualTo(2.0);
        }
        var output = new System.Text.StringBuilder();
        double last = 0;
        foreach (var line in lines.Skip(1))
        {
            using var e = JsonDocument.Parse(line);
            double time = e.RootElement[0].GetDouble();
            await Assert.That(time).IsGreaterThanOrEqualTo(last);
            last = time;
            await Assert.That(e.RootElement[1].GetString()).IsNotEqualTo("i"); // input is never recorded by default
            if (e.RootElement[1].GetString() == "o") output.Append(e.RootElement[2].GetString());
        }
        await Assert.That(output.ToString()).Contains("rec-42");
        run.Release("done");
        await Checks.CleanExitAsync(run);
    }
}
