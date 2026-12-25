using ErikTerm.App.Integrations;

namespace ErikTerm.App.Cli;

/// <summary>
/// The pane's shell key (<see cref="ShellIntegration.MarkKeyVariable"/>) and the command line tools that start other
/// programs for the user: <c>erikterm ssh</c> and <c>erikterm devcontainer</c>. The key is how the pane's own shell
/// proves its reports; it is for that shell alone. A shell without erikterm's integration never takes it out of its
/// environment, so these tools find it in theirs.
/// <para>
/// They drop it from their own process first thing, before anything is started. Every program they start afterwards
/// (ssh, docker or podman, the devcontainer CLI, a fallback shell) gets its environment from this process, however it
/// is started, so a new call site has nothing to remember.
/// </para>
/// </summary>
internal static class PaneKey
{
    /// <summary>Takes the key out of this process's environment, and so out of that of everything it starts from here on.</summary>
    public static void DropFromThisProcess() => Environment.SetEnvironmentVariable(ShellIntegration.MarkKeyVariable, null);
}
