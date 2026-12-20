using System.Globalization;
using System.Text.Json;
using Avalonia.Controls;
using Codalus.Plugins.Protocol;
using Codalus.Shell.Controls;
using Codalus.Shell.Infrastructure;
using Codalus.Workbench.Commands;
using Codalus.Workbench.Components;
using Codalus.Workbench.Localization;
using Codalus.Workbench.Menus;
using Codalus.Workbench.Node;
using Codalus.Workbench.ToolWindows;

namespace Codalus.Shell;

/// <summary>
/// The Workloads and Components window (M22d, ADR 0140): the workloads this installation downloads, as check boxes (check
/// one to download it, clear it to remove it, then Apply Changes), and the other parts Codalus IDE downloads on demand,
/// with version, size and licence, to install ahead, remove, or carry to an air-gapped machine as an offline layout. A
/// declarative view.
/// </summary>
public sealed partial class ShellHost
{
    public const string ComponentsWindow = "components";

    private ComponentCatalog? _components;
    private IReadOnlyList<ComponentStatus> _componentStatus = [];
    private int _selectedComponent = -1;
    private string? _componentsMessage;
    private Action? _componentsChanged;

    /// <summary>The workloads' boxes the user changed and hasn't applied: the id, and whether it's wanted.</summary>
    private readonly Dictionary<string, bool> _workloadChanges = new(StringComparer.Ordinal);

    /// <summary>Part of the boxes' ids, raised when changes are applied, so the boxes show how the workloads stand again.</summary>
    private int _workloadBoxes;

    /// <summary>What Apply Changes did, under its button.</summary>
    private string? _workloadsMessage;

    public sealed class ComponentsContent
    {
        internal ComponentsContent(ShellHost shell) => Shell = shell;

        internal ShellHost Shell { get; }
    }

    private ComponentsContent? _componentsContent;

    private ComponentsContent ComponentsPage() => _componentsContent ??= new ComponentsContent(this);

    /// <summary>The catalog: the components under the node cache (<c>CODALUS_NODE_CACHE</c>, else the cache folder).</summary>
    internal ComponentCatalog Components => _components ??= CreateComponents();

    private ComponentCatalog CreateComponents()
    {
        var cache = ComponentsCache;
        string Relative(string folder) => Path.GetRelativePath(cache, folder);
        var components = new List<Component>
        {
            new()
            {
                Id = "node", Name = "Node.js", Version = NodeRuntime.Version, License = "MIT",
                Description = Localizer.Get("msg.components.nodeDescription", "Runs the web language servers, ESLint, Prettier and the browser debugger."),
                Folders = () => [Relative(Node.Folder)], IsInstalled = () => Node.IsInstalled, Install = Node.EnsureAsync,
            },
            new()
            {
                Id = "js-debug", Name = "vscode-js-debug", Version = JsDebug.Version, License = "MIT",
                Description = Localizer.Get("msg.components.jsDebugDescription", "Debugs JavaScript and Blazor WebAssembly in the browser."),
                Folders = () => [Relative(JsDebug.Folder)], IsInstalled = () => JsDebug.IsInstalled, Install = JsDebug.EnsureAsync,
            },
            new()
            {
                Id = "fsharp", Name = Localizer.Get("msg.components.fSharpLanguageService", "F# language service"), Version = $"{Codalus.Workbench.FSharp.FSharpTools.FsAutoCompleteVersion}, {Codalus.Workbench.FSharp.FSharpTools.FantomasVersion}", License = "Apache-2.0",
                Description = Localizer.Get("msg.components.fSharpDescription", "F# editing and formatting (FsAutoComplete and Fantomas, installed with dotnet tool install)."),
                Folders = () => [Relative(FSharp.FsAutoCompleteFolder), Relative(FSharp.FantomasFolder)], IsInstalled = () => FSharp.IsInstalled, Install = FSharp.EnsureAsync,
            },
            new()
            {
                Id = "netcoredbg-remote", Name = Localizer.Get("msg.components.netcoredbgForRemoteTargets", "netcoredbg for remote targets"), Version = Codalus.Workbench.Debugging.Remote.RemoteDebuggers.Version, License = "MIT",
                Description = Localizer.Get("msg.components.netcoredbgRemoteDescription", "Copied to SSH machines, containers and WSL to debug there (one download per platform, on first use)."),
                Folders = () => [Path.Combine("netcoredbg", Codalus.Workbench.Debugging.Remote.RemoteDebuggers.Version)],
                IsInstalled = () => Directory.Exists(Path.Combine(cache, "netcoredbg", Codalus.Workbench.Debugging.Remote.RemoteDebuggers.Version)),
            },
            new()
            {
                Id = "icon-themes", Name = Localizer.Get("msg.components.convertedIconThemes", "Converted icon themes"), License = Localizer.Get("msg.components.eachThemesOwn", "Each theme's own"),
                Description = Localizer.Get("msg.components.iconThemesDescription", "Plugins' SVG file icons, converted once into the IDE's vector drawings."),
                Folders = () => [Relative(Path.Combine(Paths.Cache, "icon-themes"))],
                IsInstalled = () => Directory.Exists(Path.Combine(Paths.Cache, "icon-themes")),
            },
        };

        // The parts the package names instead of carrying them (ADR 0119): the remote server and hosts for other
        // platforms, and the Codalus debugger's bundles (M58b, ADR 0094), each from this version's release.
        foreach (var asset in Downloads.Available)
        {
            var id = asset.Id;
            components.Add(new()
            {
                Id = "codalus-" + id, Name = ComponentTitle(id), Version = ShellInfo.Version, License = "MIT",
                Description = ComponentDescription(id),
                Folders = () => [ComponentDownloads.RelativeFolder(asset)],
                IsInstalled = () => Downloads.Installed(id) is not null,
                Install = async (progress, ct) => await Downloads.EnsureAsync(asset, progress, ct).ConfigureAwait(false),
            });
        }

        if (WebServers.IsAvailable)
        {
            components.Insert(1, new Component
            {
                Id = "web-language-servers", Name = Localizer.Get("msg.components.webLanguageServers", "Web language servers"), Version = Path.GetFileName(WebServers.Folder), License = "MIT and Apache-2.0",
                Description = Localizer.Get("msg.components.webLanguageServersDescription", "HTML, CSS, JavaScript and TypeScript editing, and ESLint (vscode-langservers-extracted, typescript-language-server)."),
                Folders = () => [Relative(WebServers.Folder)], IsInstalled = () => WebServers.IsInstalled, Install = WebServers.EnsureAsync,
            });
        }

        return new ComponentCatalog(cache, components);
    }

    /// <summary>On an Intel Mac the <c>osx-x64</c> bundle is for remote Intel Macs alone: this Mac's own debugger is x64.</summary>
    private static bool IntelMac => OperatingSystem.IsMacOS() && System.Runtime.InteropServices.RuntimeInformation.OSArchitecture == System.Runtime.InteropServices.Architecture.X64;

    /// <summary>A downloadable part's row in the Components window.</summary>
    private static string ComponentTitle(string id) =>
        Workloads.OfComponent(id) is { } workload ? Localizer.Format("msg.components.workload", "{0} workload", workload.Name)
        : id == ComponentIds.RemoteHosts ? Localizer.Get("msg.components.remoteHosts", "Hosts for remote machines of other platforms")
        : id.StartsWith("server-", StringComparison.Ordinal) ? Localizer.Format("msg.components.remoteServer", "Remote server for {0}", id["server-".Length..])
        : id == ComponentIds.Debugger(Codalus.Workbench.Debugging.DebuggerComponents.X64OnAppleSilicon) && !IntelMac ? Localizer.Get("msg.components.codalusDebuggerForX64", "Codalus debugger for x64 programs")
        : id == ComponentIds.Debugger(Codalus.Workbench.Debugging.DebuggerComponents.X86OnWindows) ? Localizer.Get("msg.components.codalusDebuggerForX86", "Codalus debugger for 32-bit .NET Framework programs")
        : id == ComponentIds.Debugger(Codalus.Workbench.Debugging.DebuggerComponents.X64OnWindowsArm) ? Localizer.Get("msg.components.codalusDebuggerForX64OnArm", "Codalus debugger for x64 .NET Framework programs")
        : id.StartsWith("debugger-", StringComparison.Ordinal) ? Localizer.Format("msg.components.codalusDebuggerFor", "Codalus debugger for {0}", id["debugger-".Length..])
        : id;

    /// <summary>What a downloadable part is for.</summary>
    private static string ComponentDescription(string id) =>
        Workloads.OfComponent(id) is { } workload ? workload.Description
        : id == ComponentIds.RemoteHosts ? Localizer.Get("msg.components.remoteHostsDescription", "The build, C#, markup and plugin hosts built for any platform, copied to a remote machine that isn't this one's platform (a container, WSL or SSH from Windows; x64 to arm64). Downloaded from this version's release the first time one is opened.")
        : id.StartsWith("server-", StringComparison.Ordinal) ? Localizer.Format("msg.components.remoteServerDescription", "The Codalus server with its own .NET runtime, copied to {0} machines, containers and WSL so the terminal and files work without .NET there. Downloaded from this version's release the first time one is opened; without it, a machine that has .NET gets the server built for it.", id["server-".Length..])
        : id == ComponentIds.Debugger(Codalus.Workbench.Debugging.DebuggerComponents.X64OnAppleSilicon) && IntelMac ? Localizer.Get("msg.components.codalusDebuggerIntelMacDescription", "Copied to the Intel Macs you debug on over SSH, with its own .NET runtime. Downloaded from this version's release the first time one is debugged.")
        : id == ComponentIds.Debugger(Codalus.Workbench.Debugging.DebuggerComponents.X64OnAppleSilicon) ? Localizer.Get("msg.components.codalusDebuggerX64Description", "On Apple silicon, debugs the programs that run as x64 under Rosetta 2 (.NET 5 and earlier). Downloaded from this version's release the first time one is debugged.")
        : id == ComponentIds.Debugger(Codalus.Workbench.Debugging.DebuggerComponents.X86OnWindows) ? Localizer.Get("msg.components.codalusDebuggerX86Description", "On Windows, debugs .NET Framework programs built for x86 or with Prefer32Bit. Downloaded from this version's release the first time one is debugged.")
        : id == ComponentIds.Debugger(Codalus.Workbench.Debugging.DebuggerComponents.X64OnWindowsArm) ? Localizer.Get("msg.components.codalusDebuggerX64OnArmDescription", "On Windows on Arm, debugs .NET Framework programs that run as x64 under emulation: AnyCPU ones, unless they prefer Arm64, and those built for x64. Downloaded from this version's release the first time one is debugged.")
        : id.StartsWith("debugger-android-", StringComparison.Ordinal) ? Localizer.Format("msg.components.androidDebuggerDescription", "Copied into an app on an {0} Android device or emulator to debug it on CoreCLR. Downloaded from this version's release the first time one is debugged.", id["debugger-android-".Length..])
        : id.StartsWith("debugger-ios-", StringComparison.Ordinal) ? Localizer.Get("msg.components.iosDebuggerDescription", "The in-app debugger that F5 puts into a CoreCLR app on an iPhone or iPad. Downloaded from this version's release the first time one is debugged.")
        : Localizer.Format("msg.components.remoteDebuggerDescription", "Copied to {0} machines, containers and WSL to debug there, with its own .NET runtime. Downloaded from this version's release the first time one is debugged; without it, netcoredbg debugs there.", id["debugger-".Length..]);

    private void InitializeComponentsPage()
    {
        Workbench.ToolWindows.Register(new ToolWindowDescriptor(ComponentsWindow, "Workloads and Components", ToolWindowLocation.Document, ToolWindowKind.BuiltIn, ContributionSource.Shell) { Icon = "package" });
        Workbench.Commands.Register(
            new CommandDescriptor("components.show", "Workloads and Components…", ContributionSource.Shell) { Category = "Tools" },
            (_, _) =>
            {
                Ui.Post(() => Layout.ShowToolWindow(ComponentsWindow, focus: true));
                return Task.FromResult<JsonElement?>(null);
            });
        Workbench.Menus.Add([new MenuItemRule(MenuLocations.MenuBar("tools"), "components.show", ContributionSource.Shell) { Group = "plugins", Order = 101 }]);
        RemoveOlderComponents();
    }

    /// <summary>
    /// Reads each component's state (folder sizes: off the UI thread), then redraws. The workloads have their boxes above
    /// the table, so they aren't rows of it.
    /// </summary>
    internal async Task RefreshComponentsAsync()
    {
        var catalog = Components;
        var status = await Task.Run(catalog.Status).ConfigureAwait(true);
        _componentStatus = [.. status.Where(s => !IsWorkloadRow(s.Component.Id))];
        _componentsChanged?.Invoke();
    }

    /// <summary>Whether a catalog row (<c>codalus-workload-data</c>) is a workload's.</summary>
    private static bool IsWorkloadRow(string componentId) =>
        componentId.StartsWith("codalus-", StringComparison.Ordinal) && Workloads.OfComponent(componentId["codalus-".Length..]) is not null;

    /// <summary>The window's Workloads section: a box per workload, what Apply Changes will do, and the button.</summary>
    private List<ViewNodeDto> WorkloadNodes()
    {
        var states = WorkloadStates();
        if (states.Count == 0)
        {
            return [];
        }

        var nodes = new List<ViewNodeDto>
        {
            new("text") { Text = Localizer.Get("msg.components.workloads", "Workloads"), Style = "heading" },
            new("text") { Text = Localizer.Get("msg.components.workloadsLead", "The parts of Codalus IDE that only some users need. Check a workload to download it, or clear it to remove it, then apply the changes. A feature whose workload isn't here asks for it the first time."), Style = "muted" },
        };
        foreach (var state in states)
        {
            var wanted = _workloadChanges.TryGetValue(state.Workload.Id, out var changed) ? changed : state.Installed || state.Downloading;
            var status = state.Downloading ? Localizer.Get("msg.components.workloadDownloading", "Downloading…")
                : state.Installed ? Localizer.Get("msg.components.workloadDownloaded", "Downloaded")
                : Localizer.Get("msg.components.workloadNotDownloaded", "Not downloaded");
            nodes.Add(new ViewNodeDto("checkbox")
            {
                Id = $"workload:{state.Workload.Id}:{_workloadBoxes}",
                Text = Localizer.Format("msg.components.workloadBox", "{0} ({1}): {2}", state.Workload.Name, Workloads.SizeText(state.Size), status),
                Checked = wanted,
                Disabled = state.Downloading,
            });
            nodes.Add(new ViewNodeDto("text") { Text = state.Workload.Description, Style = "muted" });
        }

        var (download, remove) = WorkloadChangesToApply(states);
        var parts = new List<string>();
        if (download.Count > 0)
        {
            parts.Add(Localizer.Format("msg.components.workloadsDownloads", "Downloads {0} ({1}).", string.Join(", ", download.Select(w => w.Workload.Name)), Workloads.SizeText(download.Sum(w => w.Size))));
        }

        if (remove.Count > 0)
        {
            parts.Add(Localizer.Format("msg.components.workloadsRemoves", "Removes {0}.", string.Join(", ", remove.Select(w => w.Workload.Name))));
        }

        nodes.Add(new ViewNodeDto("toolbar")
        {
            Children = [new ViewNodeDto("button") { Id = "applyWorkloads", Text = Localizer.Get("msg.components.applyChanges", "Apply Changes"), Disabled = parts.Count == 0 }],
        });
        if (parts.Count > 0)
        {
            nodes.Add(new ViewNodeDto("text") { Text = string.Join(" ", parts) });
        }
        else
        {
            // What the last Apply did, and the downloads still under way: read from the states each time, so the line
            // doesn't still say "Downloading" once the box says Downloaded.
            var result = new List<string>();
            if (_workloadsMessage is { Length: > 0 } done)
            {
                result.Add(done);
            }

            if (states.Where(s => s.Downloading).Select(s => s.Workload.Name).ToList() is { Count: > 0 } downloading)
            {
                result.Add(Localizer.Format("msg.components.workloadsDownloading", "Downloading {0} in the background.", string.Join(", ", downloading)));
            }

            if (result.Count > 0)
            {
                nodes.Add(new ViewNodeDto("text") { Text = string.Join(" ", result), Style = "muted" });
            }
        }

        nodes.Add(new ViewNodeDto("separator"));
        nodes.Add(new ViewNodeDto("text") { Text = Localizer.Get("msg.components.componentsHeading", "Components"), Style = "heading" });
        return nodes;
    }

    /// <summary>The workloads the boxes say to download (checked, not here) and to remove (cleared, here).</summary>
    private (List<WorkloadState> Download, List<WorkloadState> Remove) WorkloadChangesToApply(IReadOnlyList<WorkloadState> states) =>
        ([.. states.Where(s => !s.Installed && !s.Downloading && _workloadChanges.GetValueOrDefault(s.Workload.Id))],
         [.. states.Where(s => s.Installed && _workloadChanges.TryGetValue(s.Workload.Id, out var wanted) && !wanted)]);

    /// <summary>
    /// Apply Changes: removes the cleared workloads after one confirmation, and downloads the checked ones in the
    /// background (the status bar's tasks show them). The boxes then show how the workloads stand.
    /// </summary>
    private async Task ApplyWorkloadChangesAsync()
    {
        var (download, remove) = WorkloadChangesToApply(WorkloadStates());
        if (remove.Count > 0)
        {
            var names = string.Join(", ", remove.Select(w => w.Workload.Name));
            if (!await Dialogs.ConfirmAsync(
                    Localizer.Format("msg.components.removeWorkloads", "Remove {0}?", names),
                    remove.Count == 1
                        ? Localizer.Get("msg.components.removeWorkloadDetail", "Its features ask to download it again when they need it.")
                        : Localizer.Get("msg.components.removeWorkloadsDetail", "Their features ask to download them again when they need them."),
                    Localizer.Get("msg.components.removeAction", "Remove"),
                    danger: true).ConfigureAwait(true))
            {
                return;
            }
        }

        var messages = new List<string>();
        foreach (var workload in remove)
        {
            try
            {
                await Task.Run(() => RemoveWorkload(workload.Workload.Id)).ConfigureAwait(true);
                messages.Add(Localizer.Format("msg.components.isRemoved", "{0} is removed.", workload.Workload.Name));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                messages.Add(Localizer.Format("msg.components.isInUse", "{0} is in use: {1}", workload.Workload.Name, ex.Message));
            }
        }

        foreach (var workload in download)
        {
            AgreeToWorkload(workload.Workload.Id);
            _ = DownloadWorkloadAsync(workload.Workload.Id);
        }

        _workloadChanges.Clear();
        _workloadBoxes++;
        _workloadsMessage = string.Join(" ", messages);
        await RefreshComponentsAsync().ConfigureAwait(true);
    }

    internal ViewNodeDto ComponentsRoot()
    {
        static string Size(long bytes) => bytes == 0 ? "" : bytes >= 1 << 20 ? $"{bytes / (1024.0 * 1024):0.#} MB" : $"{Math.Max(1, bytes / 1024)} KB";
        var children = WorkloadNodes();
        children.AddRange(new List<ViewNodeDto>
        {
            new("text") { Text = Localizer.Format("msg.components.downloadedInto", "Downloaded when a feature first needs them, into {0}.", Components.CacheFolder), Style = "muted" },
            new("table")
            {
                Id = "components",
                Columns = [Localizer.Get("msg.components.component", "Component"), Localizer.Get("msg.components.version", "Version"), Localizer.Get("msg.components.status", "Status"), Localizer.Get("msg.components.size", "Size"), Localizer.Get("msg.components.licence", "Licence")],
                Rows = [.. _componentStatus.Select(s => new[]
                {
                    s.Component.Name, s.Component.Version ?? string.Empty, s.Installed ? Localizer.Get("msg.components.installed", "installed") : Localizer.Get("msg.components.notDownloaded", "not downloaded"), Size(s.Size), s.Component.License,
                })],
            },
        });
        if (_selectedComponent >= 0 && _selectedComponent < _componentStatus.Count)
        {
            var selected = _componentStatus[_selectedComponent];
            children.Add(new ViewNodeDto("text") { Text = selected.Component.Description });
            children.Add(new ViewNodeDto("toolbar")
            {
                Children =
                [
                    new ViewNodeDto("button") { Id = "install", Text = Localizer.Get("msg.components.downloadNow", "Download Now"), Disabled = selected.Installed || selected.Component.Install is null },
                    new ViewNodeDto("button") { Id = "remove", Text = Localizer.Get("msg.components.removeAction", "Remove"), Disabled = !selected.Installed },
                ],
            });
        }

        children.Add(new ViewNodeDto("separator"));
        children.Add(new ViewNodeDto("text") { Text = Localizer.Get("msg.components.offlineLayout", "Offline layout"), Style = "heading" });
        children.Add(new ViewNodeDto("text") { Text = Localizer.Get("msg.components.offlineLayoutDescription", "Export the downloaded components to a folder, and import it on a machine without internet access: features find them there and download nothing. A component downloaded by hand from this version's release page (a codalus-….tar.gz) is imported with Import Downloaded Component."), Style = "muted" });
        children.Add(new ViewNodeDto("toolbar")
        {
            Children =
            [
                new ViewNodeDto("button") { Id = "export", Text = Localizer.Get("msg.components.exportOfflineLayout", "Export Offline Layout…") },
                new ViewNodeDto("button") { Id = "import", Text = Localizer.Get("msg.components.importOfflineLayout", "Import Offline Layout…") },
                new ViewNodeDto("button") { Id = "importAsset", Text = Localizer.Get("msg.components.importDownloadedComponent", "Import Downloaded Component…"), Disabled = Downloads.Available.Count == 0 },
                new ViewNodeDto("button") { Id = "refresh", Text = Localizer.Get("msg.components.refresh", "Refresh") },
            ],
        });
        if (_componentsMessage is { } message)
        {
            children.Add(new ViewNodeDto("text") { Text = message, Style = "muted" });
        }

        return new ViewNodeDto("stack") { Children = [.. children] };
    }

    /// <summary>What the user did in the window. <paramref name="folder"/> stands in for the folder picker (tests).</summary>
    internal async Task OnComponentsEventAsync(string id, string kind, int? row, string? folder = null, string? value = null)
    {
        if (kind == "change" && id.StartsWith("workload:", StringComparison.Ordinal) && id.Split(':') is [_, var workload, _])
        {
            var state = WorkloadStates().FirstOrDefault(s => s.Workload.Id == workload);
            if (state is not null && value is "true" or "false")
            {
                // A box put back as the workload stands is no change.
                if ((value == "true") == (state.Installed || state.Downloading))
                {
                    _workloadChanges.Remove(workload);
                }
                else
                {
                    _workloadChanges[workload] = value == "true";
                }
            }

            _workloadsMessage = null;
            _componentsChanged?.Invoke();
            return;
        }

        switch (id, kind)
        {
            case ("applyWorkloads", "click"):
                await ApplyWorkloadChangesAsync().ConfigureAwait(true);
                return;
            case ("components", "select" or "activate"):
                _selectedComponent = row ?? -1;
                break;
            case ("install", "click") when _selectedComponent >= 0 && _selectedComponent < _componentStatus.Count && _componentStatus[_selectedComponent].Component.Install is { } install:
                var name = _componentStatus[_selectedComponent].Component.Name;
                var task = Workbench.Progress.Begin(Localizer.Format("msg.components.downloading", "Downloading {0}", name), "components");
                try
                {
                    await Task.Run(() => install(new Progress<string>(m => task.Report(m, null)), CancellationToken.None)).ConfigureAwait(true);
                    _componentsMessage = Localizer.Format("msg.components.isInstalled", "{0} is installed.", name);
                }
                catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidOperationException or InvalidDataException)
                {
                    _componentsMessage = Localizer.Format("msg.components.couldntBeDownloaded", "{0} couldn't be downloaded: {1}", name, ex.Message);
                }
                finally
                {
                    task.End();
                }

                await RefreshComponentsAsync().ConfigureAwait(true);
                return;
            case ("remove", "click") when _selectedComponent >= 0 && _selectedComponent < _componentStatus.Count:
                var component = _componentStatus[_selectedComponent].Component;
                if (!await Dialogs.ConfirmAsync(Localizer.Format("msg.components.remove", "Remove {0}?", component.Name), Localizer.Get("msg.components.itIsDownloadedAgainWhenNeeded", "It is downloaded again when a feature needs it."), Localizer.Get("msg.components.removeAction", "Remove"), danger: true).ConfigureAwait(true))
                {
                    return;
                }

                try
                {
                    Components.Remove(component);

                    _componentsMessage = Localizer.Format("msg.components.isRemoved", "{0} is removed.", component.Name);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    _componentsMessage = Localizer.Format("msg.components.isInUse", "{0} is in use: {1}", component.Name, ex.Message);
                }

                await RefreshComponentsAsync().ConfigureAwait(true);
                return;
            case ("export", "click"):
                if ((folder ?? (Window is { } exportWindow ? await exportWindow.PickFolderAsync(Localizer.Get("msg.components.exportAnOfflineLayout", "Export an Offline Layout")).ConfigureAwait(true) : null)) is { } target)
                {
                    var exported = await Task.Run(() => Components.Export(target)).ConfigureAwait(true);
                    _componentsMessage = exported.Count == 0 ? Localizer.Get("msg.components.nothingDownloadedLayoutEmpty", "Nothing is downloaded yet, so the layout is empty.") : Localizer.Format("msg.components.exportedTo", "Exported {0} to {1}.", string.Join(", ", exported.Select(e => e.Id)), target);
                }

                break;
            case ("import", "click"):
                if ((folder ?? (Window is { } importWindow ? await importWindow.PickFolderAsync(Localizer.Get("msg.components.importAnOfflineLayout", "Import an Offline Layout")).ConfigureAwait(true) : null)) is { } layout)
                {
                    try
                    {
                        var imported = await Task.Run(() => Components.Import(layout)).ConfigureAwait(true);
                        _componentsMessage = imported.Count == 0 ? Localizer.Get("msg.components.layoutHasNothingNeeded", "The layout has nothing this version needs that isn't here already.") : Localizer.Format("msg.components.imported", "Imported {0}.", string.Join(", ", imported));
                    }
                    catch (Exception ex) when (ex is InvalidDataException or IOException or JsonException)
                    {
                        _componentsMessage = ex.Message;
                    }

                    await RefreshComponentsAsync().ConfigureAwait(true);
                    return;
                }

                break;
            case ("importAsset", "click"):
                if ((folder ?? (Window is { } assetWindow ? await assetWindow.PickFileAsync(Localizer.Get("msg.components.importADownloadedComponent", "Import a Downloaded Component"), Localizer.Get("msg.components.releaseAssets", "Release assets"), ["*.tar.gz"]).ConfigureAwait(true) : null)) is { } file)
                {
                    try
                    {
                        var imported = await Task.Run(() => Downloads.ImportAsync(file, CancellationToken.None)).ConfigureAwait(true);
                        _componentsMessage = imported is null
                            ? Localizer.Format("msg.components.notThisVersionsComponent", "{0} isn't a component of this version ({1}): download it from this version's release page.", Path.GetFileName(file), ShellInfo.Version)
                            : Localizer.Format("msg.components.imported", "Imported {0}.", ComponentTitle(imported));
                        if (imported is not null && Workloads.OfComponent(imported) is { } importedWorkload)
                        {
                            AgreeToWorkload(importedWorkload.Id);
                        }
                    }
                    catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
                    {
                        _componentsMessage = ex.Message;
                    }

                    await RefreshComponentsAsync().ConfigureAwait(true);
                    return;
                }

                break;
            case ("refresh", "click"):
                await RefreshComponentsAsync().ConfigureAwait(true);
                return;
            default:
                return;
        }

        _componentsChanged?.Invoke();
    }

    internal sealed class ComponentsView : UserControl
    {
        private readonly DeclarativeView _view = new();

        public ComponentsView(ShellHost shell)
        {
            Content = new ScrollViewer { Content = _view };
            shell._componentsChanged = () => _view.Root = shell.ComponentsRoot();
            _view.Raised += (id, kind, value, row) => _ = shell.OnComponentsEventAsync(id, kind, row, value: value);
            _view.Root = shell.ComponentsRoot();
            _ = shell.RefreshComponentsAsync();
        }

        public DeclarativeView View => _view;
    }
}
