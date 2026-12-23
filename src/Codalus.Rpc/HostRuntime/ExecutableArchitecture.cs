using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace Codalus.Rpc;

/// <summary>
/// The architecture a native executable runs as, from its header: a PE (Windows), a thin Mach-O (macOS) or an ELF
/// (Linux) file. An app host's architecture picks its .NET root (<c>DOTNET_ROOT_X86</c>, <c>Program Files (x86)\dotnet</c>),
/// which the project's target framework alone doesn't say (<c>PlatformTarget</c>, <c>Prefer32Bit</c>, a
/// <c>RuntimeIdentifier</c>).
/// </summary>
public static class ExecutableArchitecture
{
    /// <summary>The executable's architecture; null when the file can't be read or its header isn't one of these.</summary>
    public static Architecture? Read(string path)
    {
        try
        {
            using var file = File.OpenRead(path);
            Span<byte> header = stackalloc byte[64];
            var read = file.ReadAtLeast(header, header.Length, throwOnEndOfStream: false);
            header = header[..read];
            if (read >= 2 && header[0] == (byte)'M' && header[1] == (byte)'Z')
            {
                if (read < 0x40)
                {
                    return null;
                }

                var offset = BinaryPrimitives.ReadInt32LittleEndian(header[0x3C..]);
                Span<byte> pe = stackalloc byte[6];
                if (offset <= 0 || offset > file.Length - pe.Length)
                {
                    return null;
                }

                file.Position = offset;
                return file.ReadAtLeast(pe, pe.Length, throwOnEndOfStream: false) == pe.Length ? FromPe(pe) : null;
            }

            return FromHeader(header);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>A PE signature (<c>PE\0\0</c>) and the COFF header's machine that follows it.</summary>
    internal static Architecture? FromPe(ReadOnlySpan<byte> signature) =>
        signature.Length >= 6 && signature[0] == (byte)'P' && signature[1] == (byte)'E' && signature[2] == 0 && signature[3] == 0
            ? BinaryPrimitives.ReadUInt16LittleEndian(signature[4..]) switch
            {
                0x014C => Architecture.X86,
                0x8664 => Architecture.X64,
                0xAA64 => Architecture.Arm64,
                0x01C4 => Architecture.Arm,
                _ => null,
            }
            : null;

    /// <summary>A thin 64-bit Mach-O or a little-endian ELF header. A universal Mach-O runs as either: null.</summary>
    internal static Architecture? FromHeader(ReadOnlySpan<byte> header)
    {
        if (header.Length >= 8 && BinaryPrimitives.ReadUInt32LittleEndian(header) == 0xFEEDFACF)
        {
            return BinaryPrimitives.ReadUInt32LittleEndian(header[4..]) switch
            {
                0x01000007 => Architecture.X64,
                0x0100000C => Architecture.Arm64,
                _ => null,
            };
        }

        if (header.Length >= 20 && header[0] == 0x7F && header[1] == (byte)'E' && header[2] == (byte)'L' && header[3] == (byte)'F' && header[5] == 1)
        {
            return BinaryPrimitives.ReadUInt16LittleEndian(header[18..]) switch
            {
                0x03 => Architecture.X86,
                0x3E => Architecture.X64,
                0x28 => Architecture.Arm,
                0xB7 => Architecture.Arm64,
                _ => null,
            };
        }

        return null;
    }
}
