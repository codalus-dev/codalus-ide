using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace Codalus.Rpc.Tests;

/// <summary>
/// An app host's architecture from its header: it picks the .NET folder a project runs from (an x86 app on x64 Windows
/// reads <c>DOTNET_ROOT_X86</c>). A file it can't read, or a header it doesn't know, says nothing.
/// </summary>
public sealed class ExecutableArchitectureTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("codalus-arch-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    /// <summary>A PE file's first bytes: the DOS header pointing at its PE signature and COFF machine.</summary>
    internal static byte[] Pe(ushort machine, int offset = 0x80)
    {
        var bytes = new byte[offset + 24];
        bytes[0] = (byte)'M';
        bytes[1] = (byte)'Z';
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(0x3C), offset);
        "PE\0\0"u8.CopyTo(bytes.AsSpan(offset));
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(offset + 4), machine);
        return bytes;
    }

    internal static byte[] MachO(uint cpu)
    {
        var bytes = new byte[32];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, 0xFEEDFACF);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), cpu);
        return bytes;
    }

    internal static byte[] Elf(ushort machine)
    {
        var bytes = new byte[64];
        bytes[0] = 0x7F;
        "ELF"u8.CopyTo(bytes.AsSpan(1));
        bytes[4] = 2; // 64-bit
        bytes[5] = 1; // little-endian
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(18), machine);
        return bytes;
    }

    private Architecture? Read(byte[] bytes)
    {
        var path = Path.Combine(_dir, Guid.NewGuid().ToString("N"));
        File.WriteAllBytes(path, bytes);
        return ExecutableArchitecture.Read(path);
    }

    [Fact]
    public void A_windows_app_host_says_whether_it_is_32_bit()
    {
        Assert.Equal(Architecture.X86, Read(Pe(0x014C)));
        Assert.Equal(Architecture.X64, Read(Pe(0x8664)));
        Assert.Equal(Architecture.Arm64, Read(Pe(0xAA64, offset: 0x100)));
        Assert.Null(Read(Pe(0x0200))); // Itanium: not one .NET runs on
    }

    [Fact]
    public void A_mac_or_linux_app_host_says_its_architecture()
    {
        Assert.Equal(Architecture.X64, Read(MachO(0x01000007)));
        Assert.Equal(Architecture.Arm64, Read(MachO(0x0100000C)));
        Assert.Equal(Architecture.X64, Read(Elf(0x3E)));
        Assert.Equal(Architecture.Arm64, Read(Elf(0xB7)));
    }

    [Fact]
    public void A_file_it_cannot_tell_says_nothing()
    {
        var universal = new byte[32];
        BinaryPrimitives.WriteUInt32BigEndian(universal, 0xCAFEBABE); // runs as either architecture
        Assert.Null(Read(universal));
        Assert.Null(Read("#!/bin/sh\necho hi\n"u8.ToArray()));
        Assert.Null(Read([]));
        Assert.Null(Read([(byte)'M', (byte)'Z']));
        var pastTheEnd = Pe(0x014C);
        BinaryPrimitives.WriteInt32LittleEndian(pastTheEnd.AsSpan(0x3C), 4096);
        Assert.Null(Read(pastTheEnd));
        Assert.Null(ExecutableArchitecture.Read(Path.Combine(_dir, "missing")));
    }

    [Fact]
    public void The_test_host_has_this_process_architecture()
    {
        // macOS's dotnet can be a universal file, which runs as either.
        Assert.SkipWhen(OperatingSystem.IsMacOS(), "a universal file has no one architecture");
        Assert.Equal(RuntimeInformation.ProcessArchitecture, ExecutableArchitecture.Read(Environment.ProcessPath!));
    }
}
