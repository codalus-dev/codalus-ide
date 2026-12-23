using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace Codalus.Setup;

/// <summary>
/// Velopack's installer at the end of this program: its bytes, the app's Velopack id and version, then a footer of a
/// fixed size (the installer's length, the installed app's size, the id and version's length and a marker). <c>eng/package.sh</c> appends it
/// with <c>codalus-release setup-bundle</c>.
/// </summary>
internal sealed record SetupPayload(string Program, long Offset, long Length, long InstalledSize, string Id, string Version)
{
    private const int FooterSize = 8 + 8 + 4 + 16;

    private static ReadOnlySpan<byte> Marker => "CODALUS-SETUP-01"u8;

    /// <summary>Writes <paramref name="output"/>: the program, then the installer and its footer.</summary>
    public static void Append(string program, string installer, string output, string id, string version, long installedSize)
    {
        using var target = File.Create(output);
        using (var source = File.OpenRead(program))
        {
            source.CopyTo(target);
        }

        using var payload = File.OpenRead(installer);
        payload.CopyTo(target);

        var name = Encoding.UTF8.GetBytes($"{id} {version}");
        target.Write(name);
        Span<byte> footer = stackalloc byte[FooterSize];
        BinaryPrimitives.WriteInt64LittleEndian(footer, payload.Length);
        BinaryPrimitives.WriteInt64LittleEndian(footer[8..], installedSize);
        BinaryPrimitives.WriteInt32LittleEndian(footer[16..], name.Length);
        Marker.CopyTo(footer[20..]);
        target.Write(footer);
    }

    /// <summary>The installer in <paramref name="program"/>; null when there is none (a build of its own, or a cut-off download).</summary>
    public static SetupPayload? Read(string program)
    {
        using var file = File.OpenRead(program);
        if (file.Length < FooterSize)
        {
            return null;
        }

        Span<byte> footer = stackalloc byte[FooterSize];
        file.Position = file.Length - FooterSize;
        file.ReadExactly(footer);
        var length = BinaryPrimitives.ReadInt64LittleEndian(footer);
        var installed = BinaryPrimitives.ReadInt64LittleEndian(footer[8..]);
        var nameLength = BinaryPrimitives.ReadInt32LittleEndian(footer[16..]);
        if (!footer[20..].SequenceEqual(Marker) || length <= 0 || installed < 0 || nameLength is < 0 or > 256
            || length > file.Length - FooterSize - nameLength)
        {
            return null;
        }

        var name = new byte[nameLength];
        file.Position = file.Length - FooterSize - nameLength;
        file.ReadExactly(name);
        return Encoding.UTF8.GetString(name).Split(' ') is [var id, var version]
            ? new SetupPayload(program, file.Length - FooterSize - nameLength - length, length, installed, id, version)
            : null;
    }

    /// <summary>Copies the installer into <paramref name="folder"/> and returns its path.</summary>
    public string Extract(string folder, CancellationToken cancellationToken)
    {
        var path = Path.Combine(folder, string.Create(CultureInfo.InvariantCulture, $"codalus-{Version}-installer.exe"));
        using var source = File.OpenRead(Program);
        source.Position = Offset;
        using var target = File.Create(path);
        var buffer = new byte[1 << 20];
        for (var left = Length; left > 0;)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var read = source.Read(buffer, 0, (int)Math.Min(buffer.Length, left));
            if (read == 0)
            {
                throw new EndOfStreamException();
            }

            target.Write(buffer, 0, read);
            left -= read;
        }

        return path;
    }
}
