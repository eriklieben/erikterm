using System.Text;
using ErikTerm.Pty;

namespace ErikTerm.Tests;

/// <summary>When a Windows child gets a NUL after a resize, so a key the MSYS2 runtime swallows isn't a typed one (Pty/ResizeNudge.cs).</summary>
public class ResizeNudgeTests
{
    [Test]
    [Arguments("\e[6n")]
    [Arguments("\e[3;3H")]
    [Arguments("\e[6n\e[12;40H")]
    [Arguments("\e[")]
    [Arguments("\e[12;4")]
    [Arguments("")]
    public async Task WhatConPtyWritesForAResizeIsNotTheChildAnswering(string output)
    {
        // Act: ConPTY asks where the cursor is and puts it back; a sequence may be cut off at the end of a read.
        bool child = ResizeNudge.IsChildOutput(Encoding.ASCII.GetBytes(output));

        // Assert
        await Assert.That(child).IsFalse();
    }

    [Test]
    [Arguments("\r")]
    [Arguments("\e[K")]
    [Arguments("\r\e[K\r$ ")]
    [Arguments("\e[6n$ ")]
    [Arguments("\e[?25l")]
    [Arguments("\eM")]
    public async Task AShellRedrawingItsPromptIsTheChildAnswering(string output)
    {
        // Act: sh's SIGWINCH redraw, other sequences, text after ConPTY's own.
        bool child = ResizeNudge.IsChildOutput(Encoding.ASCII.GetBytes(output));

        // Assert
        await Assert.That(child).IsTrue();
    }

    [Test]
    [Arguments(@"C:\Program Files\Git\usr\bin\sh.exe", @"C:\Program Files\Git\usr\bin\msys-2.0.dll", true)]
    [Arguments(@"C:\msys64\usr\bin\vim.exe", @"C:\msys64\usr\bin\msys-2.0.dll", true)]
    [Arguments(@"C:\cygwin64\bin\bash.exe", @"C:\cygwin64\bin\cygwin1.dll", true)]
    [Arguments(@"C:\Program Files\Git\mingw64\bin\git.exe", @"C:\Program Files\Git\usr\bin\msys-2.0.dll", false)]
    [Arguments(@"C:\Program Files\PowerShell\7\pwsh.exe", @"C:\Program Files\Git\usr\bin\msys-2.0.dll", false)]
    public async Task TheMsysRuntimeIsTheDllNextToTheProgram(string program, string existing, bool expected)
    {
        // Arrange: only one file exists.
        bool Exists(string path) => path == existing;

        // Act
        bool msys = ResizeNudge.IsMsysRuntime(program, Exists);

        // Assert
        await Assert.That(msys).IsEqualTo(expected);
    }

    [Test]
    public async Task AnUnknownProgramIsNotOnTheRuntime()
    {
        // Act
        bool none = ResizeNudge.IsMsysRuntime(null, _ => true);
        bool bare = ResizeNudge.IsMsysRuntime("sh.exe", _ => true);

        // Assert
        await Assert.That(none).IsFalse();
        await Assert.That(bare).IsFalse();
    }
}
