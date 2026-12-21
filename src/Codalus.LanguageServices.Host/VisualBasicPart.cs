using System.Reflection;
using System.Runtime.Loader;

namespace Codalus.LanguageServices.Host;

/// <summary>
/// Roslyn's Visual Basic, the Visual Basic workload's (ADR 0140): the host compiles against it, but its assemblies aren't
/// in <c>lshost/</c>. They're in <c>lshost-vb/</c> (<c>Codalus.LanguageServices.VisualBasic</c>): the folder
/// <c>CODALUS_LSHOST_VB</c> names (the shell's, for a downloaded workload), else the one next to <c>lshost/</c> (a build
/// that carries it, a remote server's bundle). Without them the host serves C# only: a Visual Basic project isn't loaded
/// and a .vb file gets nothing, so code that names a Visual Basic type runs only once <see cref="IsAvailable"/> says so,
/// in methods of its own (the JIT loads every type a method names when it compiles it, C#'s path too).
/// </summary>
internal static class VisualBasicPart
{
    public const string EnvironmentVariable = "CODALUS_LSHOST_VB";

    /// <summary>The prefix of the assemblies it has (and their resources').</summary>
    private const string Prefix = "Microsoft.CodeAnalysis.VisualBasic";

    private static readonly Lazy<bool> s_available = new(() =>
    {
        try
        {
            Assembly.Load(Prefix);
            return true;
        }
        catch (Exception ex) when (ex is FileNotFoundException or FileLoadException or BadImageFormatException)
        {
            return false;
        }
    });

    private static string? s_folder;
    private static int s_used;

    /// <summary>Where its assemblies are, or null when neither folder is there.</summary>
    public static string? Folder => s_folder;

    /// <summary>Whether Visual Basic can be loaded: its assemblies are in the host's folder (a test's) or the workload's.</summary>
    public static bool IsAvailable
    {
        get
        {
            Use();
            return s_available.Value;
        }
    }

    /// <summary>Finds the folder and loads Visual Basic's assemblies from it when they're asked for (once; at the host's start).</summary>
    public static void Use()
    {
        if (Interlocked.Exchange(ref s_used, 1) == 1)
        {
            return;
        }

        s_folder = FindFolder(Environment.GetEnvironmentVariable(EnvironmentVariable), AppContext.BaseDirectory);
        AssemblyLoadContext.Default.Resolving += Resolve;
    }

    /// <summary>The folder <paramref name="fromEnvironment"/> names when it is there, else <c>lshost-vb/</c> next to <paramref name="hostFolder"/>'s, or null.</summary>
    internal static string? FindFolder(string? fromEnvironment, string hostFolder)
    {
        if (fromEnvironment is { Length: > 0 } && Directory.Exists(fromEnvironment))
        {
            return fromEnvironment;
        }

        var beside = Path.GetFullPath(Path.Combine(hostFolder, "..", "lshost-vb"));
        return Directory.Exists(beside) ? beside : null;
    }

    private static Assembly? Resolve(AssemblyLoadContext context, AssemblyName name)
    {
        if (s_folder is not { } folder || name.Name is not { } simple || !simple.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return null;
        }

        // A resource assembly (Roslyn's messages in the IDE's languages) is in its culture's folder.
        var path = string.IsNullOrEmpty(name.CultureName)
            ? Path.Combine(folder, simple + ".dll")
            : Path.Combine(folder, name.CultureName, simple + ".dll");
        return File.Exists(path) ? context.LoadFromAssemblyPath(path) : null;
    }
}
