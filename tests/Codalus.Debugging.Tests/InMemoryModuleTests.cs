using Codalus.Debugging.Host.NetFx;

namespace Codalus.Debugging.Tests;

/// <summary>
/// A module loaded from bytes (ADR 0121: Godot loads a game's assembly with <c>AssemblyLoadContext.LoadFromStream</c>)
/// has no file: the Codalus debugger reads it from the program's memory, and its PDB from where the build wrote it, so its
/// breakpoints bind (<c>GodotDebuggingTests</c> does it with a real game). The module is a sample's, built as a user's
/// project is: the repository's own assemblies record their PDB under <c>/_/</c> on CI (a deterministic build maps its
/// paths), which names no file (Linux CI, PR #717's run 48613209086).
/// </summary>
public sealed class InMemoryModuleTests(DebuggeeFixture debuggee) : IClassFixture<DebuggeeFixture>
{
    [Fact]
    public void A_module_read_from_its_bytes_finds_its_pdb_where_it_was_built()
    {
        using var info = ClrModuleInfo.OpenImage("(in memory)", File.ReadAllBytes(debuggee.Dll));

        Assert.Equal("Debuggee", info.AssemblyName);
        Assert.True(info.HasSymbols, info.SymbolStatus);
        Assert.True(File.Exists(info.PdbPath), info.PdbPath);
        Assert.Equal("Debuggee.pdb", Path.GetFileName(info.PdbPath));
        // The build's own, where it wrote it (macOS's temp folder has two spellings, so only the end is compared).
        Assert.Contains(Path.Combine("Debugging", "Debuggee", "obj"), info.PdbPath, StringComparison.Ordinal);
    }

    [Fact]
    public void Bytes_that_arent_an_assembly_say_so()
    {
        Assert.Throws<BadImageFormatException>(() => ClrModuleInfo.OpenImage("(in memory)", new byte[4096]));
    }
}
