using ErikTerm.App.Ipc;

namespace ErikTerm.App;

/// <summary>
/// Creating erikterm's state folder (<c>$XDG_STATE_HOME/erikterm</c>, default <c>~/.local/state/erikterm</c>) and the
/// folders in it. It holds the session, the history, crash logs and what automations ran, so it is for its user
/// only: 0700 on Unix. Many parts of erikterm write there and whichever runs first makes the folder, so every one of
/// them makes it through here. On Windows it is under <c>%LOCALAPPDATA%</c>, which is the user's own already.
/// </summary>
internal static class StateFolder
{
    private const UnixFileMode Private = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    /// <summary>
    /// Makes the state folder <paramref name="directory"/> when it isn't there, for its user only, and closes one of
    /// the user's own that an earlier version left open to others. A folder above it that has to be made as well
    /// (<c>~/.local/state</c>) is not erikterm's and gets the usual mode. Throws what
    /// <see cref="Directory.CreateDirectory(string)"/> throws.
    /// </summary>
    public static void Ensure(string directory)
    {
        Create(directory);
        if (NeedsClosing(UnixFiles.Supported ? UnixFiles.LStat(directory) : null, UnixFiles.Supported ? UnixFiles.EffectiveUid : 0))
            Close(directory);
    }

    /// <summary>
    /// The folder <paramref name="name"/> in the state folder <paramref name="stateFolder"/>, both made as
    /// <see cref="Ensure(string)"/> makes them: the state folder first, since a folder made on the way to another
    /// one gets the usual mode, not the private one.
    /// </summary>
    public static string Ensure(string stateFolder, string name)
    {
        Ensure(stateFolder);
        string directory = Path.Combine(stateFolder, name);
        Ensure(directory);
        return directory;
    }

    /// <summary>
    /// Makes <paramref name="directory"/> when it isn't there, for its user only, and leaves one that exists as it is:
    /// for a folder that may be the user's own choice (a file saved next to another program's settings).
    /// </summary>
    public static void Create(string directory)
    {
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(directory);
        else Directory.CreateDirectory(directory, Private); // mkdir(0700): never wider, also for a moment
    }

    /// <summary>
    /// True for a real folder of the user's own that group or others can enter, read or write. A link is left alone
    /// (where it points is the user's arrangement), and so is a folder of somebody else.
    /// </summary>
    internal static bool NeedsClosing(UnixFiles.Info? info, uint user) =>
        info is { Type: UnixFiles.S_IFDIR } folder && folder.Uid == user && (folder.Permissions & 0x3F) != 0;

    private static void Close(string directory)
    {
        if (OperatingSystem.IsWindows()) return;
        try { File.SetUnixFileMode(directory, Private); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* what is written into it is private by itself; the folder stays as it was */ }
    }
}
