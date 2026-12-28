using ErikTerm.App.Native;

namespace ErikTerm.Tests;

public class FileTableRoomTests
{
    [Test]
    public async Task Reserve_OnLinux_MakesRoomInTheProcessFileTable()
    {
        if (!OperatingSystem.IsLinux()) return;

        // Arrange
        const string sizeLine = "FDSize:";

        // Act
        bool reserved = FileTableRoom.Reserve();

        // Assert
        string size = (await File.ReadAllLinesAsync("/proc/self/status")).Single(l => l.StartsWith(sizeLine, StringComparison.Ordinal));
        await Assert.That(reserved).IsTrue();
        await Assert.That(int.Parse(size[sizeLine.Length..])).IsGreaterThanOrEqualTo(FileTableRoom.Files);
    }
}
