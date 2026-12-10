using Codalus.Debugging.Host.NetFx;

namespace Codalus.Debugging.Tests;

/// <summary>
/// A module loaded from bytes (ADR 0121: Godot loads a game's assembly with <c>AssemblyLoadContext.LoadFromStream</c>)
/// has no file: the Codalus debugger reads it from the program's memory, and its PDB from where the build wrote it, so its
/// breakpoints bind (<c>GodotDebuggingTests</c> does it with a real game).
/// </summary>
public sealed class InMemoryModuleTests
{
    [Fact]
    public void A_module_read_from_its_bytes_finds_its_pdb_where_it_was_built()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "codalus-debughost.dll");
        using var info = ClrModuleInfo.OpenImage("(in memory)", File.ReadAllBytes(path));

        Assert.Equal("codalus-debughost", info.AssemblyName);
        Assert.True(info.HasSymbols, info.SymbolStatus);
        Assert.True(File.Exists(info.PdbPath), info.PdbPath);
        Assert.Equal("codalus-debughost.pdb", Path.GetFileName(info.PdbPath));
    }

    [Fact]
    public void Bytes_that_arent_an_assembly_say_so()
    {
        Assert.Throws<BadImageFormatException>(() => ClrModuleInfo.OpenImage("(in memory)", new byte[4096]));
    }
}
