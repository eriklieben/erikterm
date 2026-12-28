using System.Text;
using ErikTerm.App;

namespace ErikTerm.Tests;

/// <summary>Which files a link opens in the editor (Links/TextFile.cs).</summary>
public class TextFileTests
{
    [Test]
    [Arguments(new byte[] { }, true)]
    [Arguments(new byte[] { 0x63, 0x61, 0x66, 0xE9, 0x0A }, true)] // Latin-1
    [Arguments(new byte[] { 0xFF, 0xFE, 0x68, 0x00 }, true)] // UTF-16
    [Arguments(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13 }, false)] // PNG
    [Arguments(new byte[] { 0x25, 0x50, 0x44, 0x46, 0x2D, 0x31, 0x2E, 0x37 }, false)] // PDF, without a zero byte
    public async Task The_content_says_whether_it_is_text(byte[] content, bool text)
    {
        // Act
        bool result = TextFile.IsText(content);

        // Assert
        await Assert.That(result).IsEqualTo(text);
    }

    [Test]
    [Arguments("logo.svg", 0, false)]
    [Arguments("logo.svg", 12, true)]
    [Arguments("logo.xml", 0, true)]
    [Arguments("photo.txt", 3, false)]
    public async Task An_svg_is_an_image_unless_a_line_is_named(string name, int line, bool editor)
    {
        // Arrange
        string dir = Directory.CreateTempSubdirectory("erikterm-text-").FullName;
        string path = Path.Combine(dir, name);
        await File.WriteAllBytesAsync(path, name == "photo.txt" ? [0xFF, 0xD8, 0, 0x10] : Encoding.UTF8.GetBytes("<svg/>\n"));

        try
        {
            // Act
            bool result = TextFile.OpensInEditor(path, line);

            // Assert
            await Assert.That(result).IsEqualTo(editor);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Test]
    public async Task A_file_that_cannot_be_read_is_left_to_the_editor()
    {
        // Act
        bool result = TextFile.IsText(Path.Combine(Path.GetTempPath(), "erikterm-no-such-file"));

        // Assert
        await Assert.That(result).IsTrue();
    }
}
