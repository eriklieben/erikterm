namespace ErikTerm.IntegrationTests.Scenarios;

/// <summary>Selecting with the mouse past what is on screen: a drag held outside the pane scrolls the history.</summary>
public class SelectionDragTests
{
    // More lines than the drag can scroll through before the last shot, each of its own length so every scrolled row differs.
    private static readonly string Lines = string.Concat(Enumerable.Range(1, 600).Select(i => $"line {i} {new string('#', i % 50)}\\r\\n"));

    [Test]
    public async Task A_drag_held_above_the_pane_keeps_scrolling_without_the_mouse_moving()
    {
        // Arrange: the button goes down in the pane, the pointer moves once to above its top edge, and then nothing moves.
        await using var run = AppRun.Start(new Scenario
        {
            Script = $"""
                sleep:600
                feed:{Lines}
                sleep:400
                down:300,300
                drag:300,2
                shot:held.bmp
                sleep:1000
                shot:held-longer.bmp
                up:300,2
                sleep:300
                wait-file:done
                close-window
                """,
        });

        // Act
        var held = await Checks.RenderedAsync(run, "held.bmp");
        var heldLonger = await Checks.RenderedAsync(run, "held-longer.bmp");

        // Assert: a second later other lines are on screen. One line per mouse move would leave the two frames the same.
        await Checks.DifferAsync(held, heldLonger, share: 0.01, because: "the view went on scrolling while the button was held");
        run.Release("done");
        await Checks.CleanExitAsync(run);
    }
}
