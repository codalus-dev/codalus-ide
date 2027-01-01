using System.Runtime.InteropServices;
using Codalus.Workbench.Localization;
using Codalus.Workbench.Mobile;
using Codalus.Workbench.Projects;

namespace Codalus.Workbench.Grpc;

/// <summary>The schema of a project's <c>.proto</c> files, or why there is none.</summary>
public sealed record ProtoCompilation(ProtoSchema? Schema, string? Error);

/// <summary>
/// Compiles <c>.proto</c> files to their descriptors with the <c>protoc</c> of the <c>Grpc.Tools</c> package that the
/// project was built with (M83, ADR 0167): the IDE brings none of its own, and what it reads is what the build reads.
/// </summary>
public static class ProtoCompiler
{
    /// <summary>
    /// Compiles <paramref name="files"/>; their imports are looked for in <paramref name="roots"/> in turn, then among
    /// protobuf's own.
    /// </summary>
    public static async Task<ProtoCompilation> CompileAsync(IReadOnlyList<string> files, IReadOnlyList<string> roots, string? packages, CancellationToken cancellationToken)
    {
        if (Find(packages ?? WindowsApps.PackagesRoot(Environment.GetEnvironmentVariable, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile))) is not { } tool)
        {
            return new(null, Localizer.Get("msg.grpc.noProtoc", "The .proto files can't be read: the Grpc.Tools package isn't restored. Add it to the project, or build it once."));
        }

        var output = Path.Combine(Path.GetTempPath(), "codalus-proto-" + Guid.NewGuid().ToString("N"));
        ToolCommand command = new(tool.Protoc,
        [
            "--include_imports", "--descriptor_set_out=" + output,
            .. roots.Append(tool.Include).Where(Directory.Exists).Select(r => "--proto_path=" + r), .. files,
        ])
        {
            WorkingDirectory = roots.Count > 0 ? roots[0] : Path.GetDirectoryName(files[0]),
        };
        try
        {
            var (code, said) = await ((ToolProcessRunner)ToolProcess.RunAsync).CaptureAsync(command, cancellationToken).ConfigureAwait(false);
            return code == 0
                ? new(ProtoSchema.Read(await File.ReadAllBytesAsync(output, cancellationToken).ConfigureAwait(false)), null)
                : new(null, said.Trim());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException or FormatException)
        {
            return new(null, ex.Message);
        }
        finally
        {
            try
            {
                File.Delete(output);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    /// <summary>The newest restored <c>Grpc.Tools</c>' compiler for this machine, and the folder of protobuf's own types.</summary>
    internal static (string Protoc, string Include)? Find(string packages) =>
        Find(packages, OperatingSystem.IsWindows() ? OSPlatform.Windows : OperatingSystem.IsMacOS() ? OSPlatform.OSX : OSPlatform.Linux);

    internal static (string Protoc, string Include)? Find(string packages, OSPlatform system)
    {
        var folder = Path.Combine(packages, "grpc.tools");
        if (!Directory.Exists(folder))
        {
            return null;
        }

        // Windows on Arm runs the x64 compiler through the system's emulation, as in a build. On macOS the package had one
        // for Intel, which Apple silicon runs through Rosetta, and has had one for both since 2.85 (nightly 53103858732).
        string[] platforms = system == OSPlatform.Windows ? [RuntimeInformation.OSArchitecture == Architecture.X86 ? "windows_x86" : "windows_x64"]
            : system == OSPlatform.OSX ? ["macosx_universal", "macosx_x64"]
            : [RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "linux_arm64" : "linux_x64"];
        var name = system == OSPlatform.Windows ? "protoc.exe" : "protoc";
        return Directory.EnumerateDirectories(folder)
            .OrderByDescending(d => Version.TryParse(Path.GetFileName(d).Split('-')[0], out var version) ? version : new Version(0, 0))
            .SelectMany(d => platforms.Select(p => (Protoc: Path.Combine(d, "tools", p, name), Include: Path.Combine(d, "build", "native", "include"))))
            .Where(t => File.Exists(t.Protoc))
            .Select(t => ((string, string)?)t)
            .FirstOrDefault();
    }
}
