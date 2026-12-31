using System.Text.Json;
using System.Text.RegularExpressions;
using Codalus.Platform;
using Codalus.Rpc;
using Codalus.Workbench.Localization;
using Codalus.Workbench.Node;
using Codalus.Workbench.Projects;
using Codalus.Workbench.Setup;

namespace Codalus.Workbench.FSharp;

/// <summary>
/// The F# tools (M36, ADR 0067): FsAutoComplete, the F# language server (D10), and Fantomas, the formatter it runs.
/// Both are .NET tools on NuGet, installed on first use with the user's own <c>dotnet tool install --tool-path</c> into
/// the cache folder at pinned versions: the user's NuGet sources and proxy apply, nuget.org's package signatures are
/// checked by the SDK, and the tool picks the newest of its frameworks the installed runtimes can run.
/// FsAutoComplete finds Fantomas through a local tool manifest, a global tool, or <c>PATH</c>, where we put ours last.
/// The versions an earlier Codalus IDE installed keep working until the user takes the update (M96, ADR 0153).
/// </summary>
public sealed class FSharpTools(string cacheFolder, string dotnet, ProcessRunner? run = null) : IDisposable
{
    public const string FsAutoCompleteVersion = "0.88.3";

    public const string FantomasVersion = "8.1.8";

    // dotnet tool install downloads the package: minutes on a slow connection, not the 30 seconds of a version check.
    private readonly ProcessRunner _run = run ?? ((program, arguments, directory, ct) => EnvironmentCheck.RunProcessAsync(program, arguments, directory, TimeSpan.FromMinutes(10), ct));
    private readonly SemaphoreSlim _install = new(1, 1);

    /// <summary>The .NET whose SDK FsAutoComplete needs: installed with an older one, it is only a placeholder that says so.</summary>
    public const int RequiredSdkMajor = 10;

    /// <summary>The pairs earlier versions of Codalus IDE installed, newest first.</summary>
    private static readonly Pair[] s_previous = [new("0.88.3", "8.1.4"), new("0.85.3", "7.0.3")];

    private static readonly Pair s_current = new(FsAutoCompleteVersion, FantomasVersion);

    private sealed record Pair(string FsAutoComplete, string Fantomas);

    /// <summary>The folder both tools install into (one subfolder per tool and version).</summary>
    public string Folder => Path.Combine(cacheFolder, "fsharp");

    /// <summary>The installed FsAutoComplete's folder, or the one it will install into.</summary>
    public string FsAutoCompleteFolder => FsAutoCompleteFolderOf(Used);

    /// <summary>The tool path with the <c>fantomas</c> command (it goes on FsAutoComplete's <c>PATH</c>).</summary>
    public string FantomasFolder => FantomasFolderOf(Used);

    /// <summary>The versions in use: the installed ones, or those that will be installed.</summary>
    public (string FsAutoComplete, string Fantomas) Versions => (Used.FsAutoComplete, Used.Fantomas);

    public bool IsInstalled => Installed() is not null;

    /// <summary>Whether this version's tools are the installed ones (not an earlier version's, which work too).</summary>
    public bool IsCurrent => IsComplete(s_current);

    /// <summary>Whether an earlier version's tools are in use and this version's can be installed here.</summary>
    public bool UpdateAvailable => !IsCurrent && IsInstalled && HasRequiredSdk;

    /// <summary>Whether both tools' install markers are there: <see cref="IsInstalled"/> without looking for the tool's files (the editor asks it as a file opens).</summary>
    public bool HasInstallMarkers => HasMarkers(s_current) || s_previous.Any(HasMarkers);

    /// <summary><c>fsautocomplete.dll</c> of the installed tool (of the framework <c>dotnet tool install</c> chose), or null.</summary>
    public string? FsAutoCompleteDll => Installed() is { } pair ? DllOf(pair) : null;

    private Pair Used => Installed() ?? s_current;

    private Pair? Installed() => IsComplete(s_current) ? s_current : s_previous.FirstOrDefault(IsComplete);

    private bool IsComplete(Pair pair) => HasMarkers(pair) && DllOf(pair) is not null;

    private bool HasMarkers(Pair pair) => File.Exists(Path.Combine(FsAutoCompleteFolderOf(pair), Marker)) && File.Exists(Path.Combine(FantomasFolderOf(pair), Marker));

    private string FsAutoCompleteFolderOf(Pair pair) => Path.Combine(Folder, "fsautocomplete", pair.FsAutoComplete);

    private string FantomasFolderOf(Pair pair) => Path.Combine(Folder, "fantomas", pair.Fantomas);

    /// <summary>
    /// The build <c>dotnet tool install</c> chose: the package's others are on disk too (0.88.3 has <c>net10.0</c>'s and,
    /// for older SDKs, a <c>net8.0</c> placeholder), in whatever order the file system lists them, and the choice is in the
    /// install's <c>project.assets.json</c>. Taking the first one listed refused the tool as a placeholder on a machine
    /// with the .NET 10 SDK (Linux CI, run 51566646141).
    /// </summary>
    private string? DllOf(Pair pair)
    {
        var store = Path.Combine(FsAutoCompleteFolderOf(pair), ".store");
        if (!Directory.Exists(store))
        {
            return null;
        }

        var builds = Directory.GetFiles(store, "fsautocomplete.dll", SearchOption.AllDirectories);
        return builds.Length <= 1
            ? builds.FirstOrDefault()
            : builds.FirstOrDefault(ChosenBuilds(store).Contains) ?? builds.MaxBy(ToolMajor);
    }

    /// <summary>The tools' files an install uses, from its <c>project.assets.json</c>; none when there is none to read.</summary>
    private static HashSet<string> ChosenBuilds(string store)
    {
        var chosen = new HashSet<string>(OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase);
        foreach (var assets in Directory.EnumerateFiles(store, "project.assets.json", SearchOption.AllDirectories))
        {
            try
            {
                // {"targets": {"net11.0/linux-x64": {"fsautocomplete/0.88.3": {"tools": {"tools/net10.0/any/fsautocomplete.dll": {}}}}}}
                using var stream = File.OpenRead(assets);
                using var document = JsonDocument.Parse(stream);
                foreach (var package in document.RootElement.GetProperty("targets").EnumerateObject().SelectMany(t => t.Value.EnumerateObject()))
                {
                    if (package.Value.TryGetProperty("tools", out var tools))
                    {
                        chosen.UnionWith(tools.EnumerateObject().Select(f => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(assets)!, package.Name, f.Name))));
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException or InvalidOperationException)
            {
                // Not one NuGet wrote: the newest build it is.
            }
        }

        return chosen;
    }

    /// <summary>Whether the <c>dotnet</c> that installs the tools has the SDK they need (yes when its folder isn't known: the install says it then).</summary>
    public bool HasRequiredSdk => !Path.IsPathRooted(dotnet) || Path.GetDirectoryName(RealPath.Resolve(dotnet)) is not { } root || BuildHostRuntime.HasNewerSdk(root, RequiredSdkMajor - 1);

    private static string SdkNeeded =>
        Localizer.Format("msg.fsharpTools.sdkNeeded", "FsAutoComplete {0} needs the .NET {1} SDK. Install it, then try again; projects for older .NET versions keep working.", FsAutoCompleteVersion, RequiredSdkMajor);

    private const string Marker = ".installed";

    public void Dispose() => _install.Dispose();

    /// <summary>Installs whichever tool of this version is missing (an update, when an earlier version's are there); another process installing into the same cache is waited for.</summary>
    public async Task EnsureAsync(IProgress<string>? progress, CancellationToken cancellationToken)
    {
        if (IsCurrent)
        {
            return;
        }

        if (!HasRequiredSdk)
        {
            throw new InvalidOperationException(SdkNeeded);
        }

        await _install.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            using var cacheLock = await CacheLock.AcquireAsync(Path.Combine(Folder, "install.lock"), cancellationToken).ConfigureAwait(false);
            await InstallAsync("fsautocomplete", FsAutoCompleteVersion, FsAutoCompleteFolderOf(s_current), progress, cancellationToken).ConfigureAwait(false);
            await InstallAsync("fantomas", FantomasVersion, FantomasFolderOf(s_current), progress, cancellationToken).ConfigureAwait(false);
            progress?.Report(Localizer.Get("msg.fsharpTools.ready", "The F# language service is ready."));
        }
        finally
        {
            _install.Release();
        }
    }

    private async Task InstallAsync(string tool, string version, string folder, IProgress<string>? progress, CancellationToken cancellationToken)
    {
        if (File.Exists(Path.Combine(folder, Marker)))
        {
            return;
        }

        if (Directory.Exists(folder))
        {
            Directory.Delete(folder, recursive: true); // an install that didn't finish
        }

        progress?.Report(Localizer.Format("msg.fsharpTools.installing", "Installing {0} {1}…", tool, version));
        // From the cache folder, so a solution's global.json or tool manifest doesn't apply.
        Directory.CreateDirectory(Folder);
        var (exitCode, output) = await _run(dotnet, ["tool", "install", tool, "--version", version, "--tool-path", folder], Folder, cancellationToken).ConfigureAwait(false);
        if (exitCode != 0)
        {
            throw new InvalidOperationException($"dotnet tool install {tool} {version} failed (exit code {exitCode}): {output.Trim()}");
        }

        if (tool == "fsautocomplete" && DllOf(s_current) is { } dll && ToolMajor(dll) < RequiredSdkMajor)
        {
            Directory.Delete(folder, recursive: true); // the placeholder an older SDK gets
            throw new InvalidOperationException(SdkNeeded);
        }

        await File.WriteAllTextAsync(Path.Combine(folder, Marker), version, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Deletes the tools of earlier versions once this version's are installed. Called when the IDE starts, before
    /// anything of its own runs them; what another window still uses is left for the next time. A tool whose version
    /// didn't change is in both pairs, and stays.
    /// </summary>
    public void RemovePrevious()
    {
        if (!Directory.Exists(Folder) || !IsCurrent)
        {
            return;
        }

        foreach (var folder in s_previous.SelectMany(p => new[] { FsAutoCompleteFolderOf(p), FantomasFolderOf(p) })
            .Except([FsAutoCompleteFolderOf(s_current), FantomasFolderOf(s_current)]).Where(Directory.Exists))
        {
            try
            {
                File.Delete(Path.Combine(folder, Marker)); // first: half a folder isn't an installed tool
                Directory.Delete(folder, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // In use (Windows), or not ours to delete: it only takes room.
            }
        }
    }

    /// <summary>
    /// How FsAutoComplete starts, or null while it isn't installed: with <c>dotnet</c>, Fantomas's tool path at the end
    /// of <c>PATH</c> (a local or global Fantomas wins), and <c>DOTNET_ROOT</c> so the Fantomas command finds the runtime.
    /// FsAutoComplete loads the MSBuild of the SDK its workspace resolves, which needs that SDK's runtime or a newer one.
    /// It rolls forward to the newest release runtime by itself; with the SDK of a newer .NET's preview or release
    /// candidate installed (M30b: .NET 11's, for its <c>net10.0</c> build), it rolls forward to previews too.
    /// </summary>
    public ProcessLaunchInfo? Launch()
    {
        if (!IsInstalled || FsAutoCompleteDll is not { } dll)
        {
            return null;
        }

        var environment = new Dictionary<string, string>
        {
            ["PATH"] = (Environment.GetEnvironmentVariable("PATH") is { Length: > 0 } path ? path + Path.PathSeparator : string.Empty) + FantomasFolder,
        };
        if (Path.IsPathRooted(dotnet) && Path.GetDirectoryName(dotnet) is { } root)
        {
            environment["DOTNET_ROOT"] = root;
        }

        if ((Path.IsPathRooted(dotnet) ? dotnet : BuildHostRuntime.DotnetExecutable()) is { } executable && Path.GetDirectoryName(executable) is { } dotnetRoot
            && ToolMajor(dll) is { } toolMajor && BuildHostRuntime.HasNewerSdk(dotnetRoot, toolMajor))
        {
            environment[BuildHostRuntime.RollForward] = "LatestMajor";
            environment[BuildHostRuntime.RollForwardToPrerelease] = "1";
        }

        return new ProcessLaunchInfo(dotnet, [dll]) { Environment = environment, ToolTelemetryOptOut = true }; // a tool the IDE starts (M59)
    }

    /// <summary>The .NET version of the tool's build that <c>dotnet tool install</c> chose (<c>tools/net10.0/any/</c> → 10).</summary>
    public static int? ToolMajor(string dll) =>
        Regex.Match(dll.Replace('\\', '/'), @"/tools/net(\d+)\.\d+/", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)) is { Success: true } match
            ? int.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture)
            : null;
}
