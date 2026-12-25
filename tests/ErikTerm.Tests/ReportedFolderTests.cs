using ErikTerm.App;
using ErikTerm.App.Panes;
using ErikTerm.Core.Images;

namespace ErikTerm.Tests;

/// <summary>
/// A folder that output names is not looked at on Windows when it is a network or device path
/// (<see cref="NetworkPaths"/>): Windows answers any question about <c>\\server\share</c> by signing the user in to
/// that server. A directory report (OSC 7) can come from anything that prints in a pane, so such a path is dropped
/// where the report is read, before anyone can ask whether it exists; only the pane's own shell, whose report carries
/// its key, may be in such a folder. The decisions take <c>windows</c>, so they are tested on every system.
/// </summary>
public class ReportedFolderTests
{
    private static bool IsLocal(string host) => host is "" or "localhost" or "mybox";

    public static IEnumerable<string> NetworkReports() =>
    [
        "file:////evil.example/share",                        // an empty host, then //server/share
        "file://localhost//evil.example/share",
        "file://mybox//evil.example/share/dir",
        "file://///evil.example/share",
        "file:///%2F%2Fevil.example/share",                   // the slashes percent-encoded
        "file:///%5C%5Cevil.example%5Cshare",                 // backslashes
        "file:///%5Cevil.example%5Cshare",                    // one of each
        @"file:///\evil.example\share",
        "file:////./pipe/name",                               // device paths
        "file:////%3F/UNC/evil.example/share",
        "file:///%5C%3F%3F%5CUNC%5Cevil.example%5Cshare",
        "file:///%3F%3F/UNC/evil.example/share",
    ];

    // ---- The directory report ---------------------------------------------------------------------------

    [Test]
    [MethodDataSource(nameof(NetworkReports))]
    public async Task A_reported_network_folder_is_no_directory_on_windows(string uri)
    {
        // Act
        string? dir = PaneCwd.FromOsc7(uri, IsLocal, windows: true);

        // Assert: null, so nothing downstream can ask the file system about it
        await Assert.That(dir).IsNull();
    }

    [Test]
    [MethodDataSource(nameof(NetworkReports))]
    public async Task What_the_report_names_is_what_the_network_rule_refuses(string uri)
    {
        // Act: the same report read as the pane's own shell's shows the path that was refused
        string? path = PaneCwd.FromOsc7(uri, IsLocal, windows: true, fromShell: true);

        // Assert
        await Assert.That(path).IsNotNull();
        await Assert.That(NetworkPaths.IsNetworkOrDevice(path, windows: true)).IsTrue();
    }

    [Test]
    [Arguments("file://mybox//fileserver/projects/shop", "//fileserver/projects/shop")]
    [Arguments("file:////fileserver/projects", "//fileserver/projects")]
    public async Task The_panes_own_shell_may_be_in_a_network_folder(string uri, string expected)
    {
        // Arrange: PowerShell in \\fileserver\projects reports it this way, with the pane's key

        // Act
        string? dir = PaneCwd.FromOsc7(uri, IsLocal, windows: true, fromShell: true);

        // Assert
        await Assert.That(dir).IsEqualTo(expected);
    }

    [Test]
    [Arguments("file:///C:/src/erikterm", "C:/src/erikterm")]
    [Arguments("file://localhost/C:/Program%20Files", "C:/Program Files")]
    [Arguments("file:///Z:/share/mapped", "Z:/share/mapped")]     // a share with a drive letter is an ordinary path
    [Arguments("file:///home/me/src", "/home/me/src")]            // a WSL shell's folder
    [Arguments("file:///C:/a//b", "C:/a//b")]                     // two slashes inside a path are not a server
    public async Task A_reported_local_folder_on_windows_is_taken_as_before(string uri, string expected)
    {
        // Act
        string? dir = PaneCwd.FromOsc7(uri, IsLocal, windows: true);

        // Assert
        await Assert.That(dir).IsEqualTo(expected);
    }

    [Test]
    [Arguments("file:////srv/data", "//srv/data")]
    [Arguments("file://localhost//srv/data", "//srv/data")]
    [Arguments(@"file:///\odd\name", @"/\odd\name")]
    public async Task Elsewhere_two_slashes_mean_one_and_the_folder_is_kept(string uri, string expected)
    {
        // Act
        string? dir = PaneCwd.FromOsc7(uri, IsLocal, windows: false);

        // Assert
        await Assert.That(dir).IsEqualTo(expected);
    }

    [Test]
    public async Task A_report_from_another_computer_is_still_no_directory()
    {
        // Act: also not for the pane's own shell (one inside ssh has no key anyway)
        string? dir = PaneCwd.FromOsc7("file://evil.example/share", IsLocal, windows: true, fromShell: true);

        // Assert
        await Assert.That(dir).IsNull();
    }

    // ---- A picture file a program names (kitty graphics, allow_kitty_file_transmission) ------------------

    [Test]
    [Arguments(@"\\evil.example\share\a.png")]
    [Arguments("//evil.example/share/a.png")]
    [Arguments(@"\/evil.example/share/a.png")]     // Windows takes either separator, also one of each
    [Arguments(@"/\evil.example\share\a.png")]
    [Arguments(@"\\.\pipe\name")]
    [Arguments(@"\\?\UNC\evil.example\share\a.png")]
    [Arguments(@"\??\UNC\evil.example\share\a.png")]
    public async Task A_picture_on_a_network_or_device_path_is_never_opened(string path)
    {
        // Act
        bool refused = ImageFiles.IsVirtualPath(path);

        // Assert
        await Assert.That(refused).IsTrue();
    }

    [Test]
    [Arguments(@"C:\Users\me\a.png")]
    [Arguments("C:/Users/me/a.png")]
    [Arguments("/home/me/a.png")]
    [Arguments("/home/me//a.png")]
    [Arguments("/dev/shm/kitty-image")]
    public async Task A_picture_on_a_local_path_is_still_read(string path)
    {
        // Act
        bool refused = ImageFiles.IsVirtualPath(path);

        // Assert
        await Assert.That(refused).IsFalse();
    }
}
