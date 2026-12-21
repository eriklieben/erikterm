namespace ErikTerm.App.Automations;

/// <summary>
/// The scheduled run a pane was opened for (Automations/AppAutomationHost.cs): the tab's robot icon, and the palette's
/// Automation: This Tab's Run…, which shows these and copies the prompt to do it again by hand. Kept for the pane's life,
/// also after the run is over and the pane is the user's.
/// </summary>
internal sealed record AutomationOrigin(string Name, string Agent, string Schedule, string Prompt, string? Branch, DateTimeOffset StartedAt);
