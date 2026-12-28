using ErikTerm.App.Panes;
using ErikTerm.App.Teammates;
using ErikTerm.App.Ui;

namespace ErikTerm.Tests;

/// <summary>A pill opened in a temporary tab (Teammates/TemporaryTab.cs): what it shows, and how everything goes back.</summary>
public partial class WindowTeammatesTests
{
    private TemporaryTab<FakePane> Temporary => _sut.Temporary;

    [Test]
    public async Task A_teammate_opens_with_the_command_and_the_list_it_asked_for()
    {
        // Arrange
        var mate = ParkedTeammate();
        var older = AddRun(5, mate, parked: true);
        var newer = AddRun(6, mate, parked: true);
        var leadsOwn = AddRun(7, _lead);

        // Act
        Temporary.Open(mate);

        // Assert
        await Assert.That(new[] { mate, newer }.All(Temporary.Shows)).IsTrue();
        await Assert.That(new[] { _lead, older, leadsOwn }.Any(Temporary.Shows)).IsFalse();
        await Assert.That(older.LayoutHidden).IsTrue(); // one command on screen at a time, here too
        await Assert.That(_window.Focused).IsEqualTo(mate);
        await Assert.That(mate.Teammate!.LeadId).IsEqualTo(_lead.Id); // it never left its lead's tab
    }

    [Test]
    public async Task Leaving_makes_pills_of_them_again_and_gives_the_focus_back()
    {
        // Arrange
        var mate = ParkedTeammate();
        var run = AddRun(5, mate, parked: true);
        Temporary.Open(mate);

        // Act
        Temporary.Leave();

        // Assert
        await Assert.That((mate.LayoutHidden, run.LayoutHidden)).IsEqualTo((true, true));
        await Assert.That(_window.Focused).IsEqualTo(_lead);
        await Assert.That(Temporary.Root).IsNull();
    }

    [Test]
    public async Task A_pane_that_was_open_beside_its_lead_is_so_again()
    {
        // Arrange
        var mate = ParkedTeammate();
        _sut.Open(mate);

        // Act
        Temporary.Open(mate);
        Temporary.Leave();

        // Assert
        await Assert.That(mate.LayoutHidden).IsFalse();
        await Assert.That(_window.Focused).IsEqualTo(_lead);
    }

    [Test]
    public async Task Opening_another_pill_replaces_the_tab()
    {
        // Arrange
        var mate = ParkedTeammate();
        var run = AddRun(5, _lead, parked: true);
        Temporary.Open(mate);

        // Act
        Temporary.Open(run);

        // Assert
        await Assert.That(Temporary.Root).IsEqualTo(run);
        await Assert.That(Temporary.Title).IsEqualTo("pnpm test");
        await Assert.That(mate.LayoutHidden).IsTrue();
    }

    [Test]
    public async Task Its_pane_closing_ends_the_tab_and_another_of_its_panes_closing_does_not()
    {
        // Arrange
        var mate = ParkedTeammate();
        var run = AddRun(5, mate, parked: true);
        Temporary.Open(mate);

        // Act
        var afterRun = Temporary.FocusAfter(run, _lead);
        var still = Temporary.Root;
        var afterMate = Temporary.FocusAfter(mate, _lead);

        // Assert
        await Assert.That((afterRun, still)).IsEqualTo((mate, mate));
        await Assert.That((afterMate, Temporary.Root)).IsEqualTo((_lead, null));
    }

    [Test]
    public async Task Without_its_lead_nothing_is_temporary_any_more()
    {
        // Arrange
        var mate = ParkedTeammate();
        Temporary.Open(mate);

        // Act
        _window.Layout.Remove(_lead);
        _sut.Sync(_window.Layout);

        // Assert
        await Assert.That(Temporary.Root).IsNull();
        await Assert.That(mate.LayoutHidden).IsFalse();
    }

    [Test]
    public async Task A_pane_without_a_pill_does_not_open()
    {
        // Act
        Temporary.Open(_lead);
        Temporary.Toggle();

        // Assert
        await Assert.That(Temporary.Root).IsNull();
        await Assert.That(_window.Toasts).IsEquivalentTo(["No pill here"]);
    }

    [Test]
    public async Task The_palette_opens_it_and_then_keeps_or_closes_it()
    {
        // Arrange
        AddRun(5, _lead, parked: true);
        var before = new List<Command>();
        var during = new List<Command>();

        // Act
        _sut.AddCommands(before);
        before.Find(c => c.Id == TemporaryTab<FakePane>.ToggleAction)!.Run!();
        _sut.AddCommands(during);
        during.Find(c => c.Id == TemporaryTab<FakePane>.KeepAction)!.Run!();
        bool open = Temporary.Root is not null;
        during.Find(c => c.Id == TemporaryTab<FakePane>.ToggleAction)!.Run!();

        // Assert
        await Assert.That(before.Exists(c => c.Title == "Open in a Temporary Tab: pnpm test")).IsTrue();
        await Assert.That((_window.Kept, open, Temporary.Root)).IsEqualTo((1, true, null));
    }
}
