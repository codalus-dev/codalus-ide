using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using System.Text;

namespace Codalus.Debugging.Tests;

/// <summary>
/// Windows on Arm runs an AnyCPU .NET Framework program as x64 under emulation unless its manifest prefers Arm64, and
/// ICorDebug debugs only processes of its own architecture: the Arm64 debugger got DebuggerError on the smoke test's
/// net48 console app and never stopped (run 48689327718). These read the architecture a program runs as from its file:
/// its machine, its flags and the manifest in its resources, which each program here is built with.
/// </summary>
public sealed class DesktopClrArchitectureTests : IDisposable
{
    private const string PreferNativeArm64 = "<assembly><asmv3:application><asmv3:windowsSettings><supportedArchitectures>amd64 arm64</supportedArchitectures></asmv3:windowsSettings></asmv3:application></assembly>";

    private readonly string _folder = Directory.CreateTempSubdirectory("codalus-arch-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void An_anycpu_program_runs_as_x64_on_windows_on_arm_unless_its_manifest_prefers_arm64()
    {
        Assert.True(DesktopClr.RunsAsX64OnArm64(Program("anycpu")));
        Assert.True(DesktopClr.RunsAsX64OnArm64(Program("plain-manifest", manifest: "<assembly><trustInfo /></assembly>")));
        Assert.False(DesktopClr.RunsAsX64OnArm64(Program("native", manifest: PreferNativeArm64)));
        Assert.False(DesktopClr.RunsAsX64OnArm64(Program("native-utf16", manifest: PreferNativeArm64, encoding: Encoding.Unicode)));
        Assert.True(DesktopClr.RunsAsX64OnArm64(Program("amd64-only", manifest: PreferNativeArm64.Replace(" arm64", string.Empty, StringComparison.Ordinal))));

        Assert.True(DesktopClr.RunsAsX64OnArm64(Program("x64", Machine.Amd64)));
        Assert.False(DesktopClr.RunsAsX64OnArm64(Program("arm64", Machine.Arm64)));
        Assert.False(DesktopClr.RunsAsX64OnArm64(Program("prefer32", flags: CorFlags.ILOnly | CorFlags.Requires32Bit | CorFlags.Prefers32Bit)));

        var notManaged = Path.Combine(_folder, "text.exe");
        File.WriteAllText(notManaged, "not a program");
        Assert.False(DesktopClr.RunsAsX64OnArm64(notManaged));
    }

    [Fact]
    public void Words_elsewhere_in_the_file_are_not_its_manifest()
    {
        // A string literal holds the same words (this test assembly's own do): only the resources count.
        var program = Program("literal");
        File.WriteAllBytes(program, [.. File.ReadAllBytes(program), .. Encoding.Unicode.GetBytes(PreferNativeArm64)]);
        Assert.True(DesktopClr.RunsAsX64OnArm64(program));
    }

    [Fact]
    public void The_arm64_debugger_says_what_to_do_about_an_x64_program_and_nothing_elsewhere()
    {
        var anyCpu = Program("anycpu");
        var problem = DesktopClr.ArchitectureProblem(anyCpu, Architecture.Arm64, Architecture.Arm64);
        Assert.NotNull(problem);
        Assert.Contains("x64 under emulation", problem, StringComparison.Ordinal);
        Assert.Contains("<PreferNativeArm64>true</PreferNativeArm64>", problem, StringComparison.Ordinal);

        Assert.Null(DesktopClr.ArchitectureProblem(anyCpu, Architecture.X64, Architecture.Arm64)); // the x64 debugger debugs it
        Assert.Null(DesktopClr.ArchitectureProblem(anyCpu, Architecture.X64, Architecture.X64)); // not Windows on Arm
        Assert.Null(DesktopClr.ArchitectureProblem(anyCpu, Architecture.Arm64, Architecture.X64));
        Assert.NotNull(DesktopClr.ArchitectureProblem(Program("native", manifest: PreferNativeArm64), Architecture.X64, Architecture.Arm64));
    }

    /// <summary>A managed executable with no code: its machine, its CLI flags and, if given, a manifest resource.</summary>
    private string Program(string name, Machine machine = Machine.I386, CorFlags flags = CorFlags.ILOnly, string? manifest = null, Encoding? encoding = null)
    {
        var metadata = new MetadataBuilder();
        metadata.AddModule(0, metadata.GetOrAddString(name + ".exe"), metadata.GetOrAddGuid(Guid.NewGuid()), default, default);
        metadata.AddAssembly(metadata.GetOrAddString(name), new Version(1, 0), default, default, default, AssemblyHashAlgorithm.None);
        metadata.AddTypeDefinition(default, default, metadata.GetOrAddString("<Module>"), default, MetadataTokens.FieldDefinitionHandle(1), MetadataTokens.MethodDefinitionHandle(1));
        var pe = new ManagedPEBuilder(
            new PEHeaderBuilder(machine: machine, imageCharacteristics: Characteristics.ExecutableImage),
            new MetadataRootBuilder(metadata),
            new BlobBuilder(),
            nativeResources: manifest is null ? null : new ManifestResource((encoding ?? Encoding.UTF8).GetBytes(manifest)),
            flags: flags);
        var image = new BlobBuilder();
        pe.Serialize(image);
        var path = Path.Combine(_folder, name + ".exe");
        File.WriteAllBytes(path, image.ToArray());
        return path;
    }

    /// <summary>A resource section with one RT_MANIFEST (24), id 1, English, as a linker writes it.</summary>
    private sealed class ManifestResource(byte[] manifest) : ResourceSectionBuilder
    {
        protected override void Serialize(BlobBuilder builder, SectionLocation location)
        {
            void Directory(int id, uint offset)
            {
                builder.WriteUInt32(0); // characteristics
                builder.WriteUInt32(0); // time stamp
                builder.WriteUInt32(0); // version
                builder.WriteUInt16(0); // named entries
                builder.WriteUInt16(1); // id entries
                builder.WriteUInt32((uint)id);
                builder.WriteUInt32(offset);
            }

            Directory(24, 0x8000_0000 | 24); // type → the names' directory at 24
            Directory(1, 0x8000_0000 | 48); // name → the languages' directory at 48
            Directory(0x409, 72); // language → the data entry at 72
            builder.WriteUInt32((uint)(location.RelativeVirtualAddress + 88));
            builder.WriteUInt32((uint)manifest.Length);
            builder.WriteUInt32(0); // code page
            builder.WriteUInt32(0);
            builder.WriteBytes(manifest);
        }
    }
}
