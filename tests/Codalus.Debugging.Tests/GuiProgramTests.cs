using Codalus.Debugging.Host.CoreClr;

namespace Codalus.Debugging.Tests;

/// <summary>
/// Which programs the launcher starts with its standard handles passed to them: Windows GUI executables, which Windows
/// gives none by itself (Godot's, Windows CI, run 48635425969). The output reaching the Debug Console is
/// <c>GodotDebuggingTests</c>' on Windows.
/// </summary>
public sealed class GuiProgramTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("codalus-gui-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Theory]
    [InlineData(2, false, true)] // IMAGE_SUBSYSTEM_WINDOWS_GUI, PE32
    [InlineData(2, true, true)] // PE32+, as Godot's x64 and arm64 builds
    [InlineData(3, true, false)] // IMAGE_SUBSYSTEM_WINDOWS_CUI: a console program gets them from Windows
    public void A_windows_executable_is_gui_by_its_subsystem(ushort subsystem, bool pe32Plus, bool gui) =>
        Assert.Equal(gui, GuiProgram.IsWindowsGui(Executable(subsystem, pe32Plus)));

    [Fact]
    public void Anything_else_is_not()
    {
        var script = Path.Combine(_folder, "run.sh");
        File.WriteAllText(script, "#!/bin/sh\necho hi\n");
        var truncated = Path.Combine(_folder, "short.exe");
        File.WriteAllBytes(truncated, File.ReadAllBytes(Executable(2, true))[..0x90]);

        Assert.False(GuiProgram.IsWindowsGui(script));
        Assert.False(GuiProgram.IsWindowsGui(truncated));
        Assert.False(GuiProgram.IsWindowsGui(Path.Combine(_folder, "missing.exe")));
        Assert.False(GuiProgram.IsWindowsGui(_folder));
    }

    /// <summary>The headers of a Windows executable: MZ, the PE signature at 0x80, the file header and the optional header's subsystem.</summary>
    private string Executable(ushort subsystem, bool pe32Plus)
    {
        var bytes = new byte[0x200];
        bytes[0] = (byte)'M';
        bytes[1] = (byte)'Z';
        BitConverter.GetBytes(0x80).CopyTo(bytes, 0x3C);
        "PE\0\0"u8.ToArray().CopyTo(bytes, 0x80);
        BitConverter.GetBytes((ushort)(pe32Plus ? 0x20B : 0x10B)).CopyTo(bytes, 0x80 + 4 + 20);
        BitConverter.GetBytes(subsystem).CopyTo(bytes, 0x80 + 4 + 20 + 68);
        var path = Path.Combine(_folder, $"program-{subsystem}-{pe32Plus}.exe");
        File.WriteAllBytes(path, bytes);
        return path;
    }
}
