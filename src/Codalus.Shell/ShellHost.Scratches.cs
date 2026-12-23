using Codalus.LanguageServices.Protocol;
using Codalus.Shell.Editor;
using Codalus.Shell.Infrastructure;
using Codalus.Shell.ViewModels;
using Codalus.Workbench.Build;
using Codalus.Workbench.Localization;
using Codalus.Workbench.Scratches;
using Codalus.Workbench.Setup;

namespace Codalus.Shell;

/// <summary>
/// Scratch files (M85, ADR 0145): New Scratch File, the Scratches node, and running a scratch. A C# scratch is a
/// file-based app: open, the SDK's design-time build of it gives the language service its project (packages from its
/// <c>#:package</c> directives too); Start Without Debugging runs <c>dotnet run</c> on it in the terminal, and Start
/// Debugging builds it and debugs the program. A SQL scratch runs on its connection (kept between sessions) and an HTTP
/// scratch sends as any <c>.http</c> file does.
/// </summary>
public partial class ShellHost
{
    private ScratchStore? _scratches;
    private FileBasedApps? _fileBasedApps;
    private FileSystemWatcher? _scratchWatcher;

    // A C# scratch's design-time build at a time, the newest wanted: each scratch's directives as last built.
    private readonly Dictionary<string, CancellationTokenSource> _scratchBuilds = new(SolutionPaths.Comparer);
    private readonly Dictionary<string, string> _scratchDirectives = new(SolutionPaths.Comparer);

    /// <summary>The user's scratch files, in <c>scratches</c> in the user data folder (D78).</summary>
    public ScratchStore Scratches
    {
        get
        {
            if (_scratches is null)
            {
                _scratches = new ScratchStore(Path.Combine(Paths.Data, "scratches"));
                _scratches.Changed += (_, _) => Ui.Post(OnScratchesChanged);
            }

            return _scratches;
        }
    }

    private FileBasedApps FileBasedApps => _fileBasedApps ??= new FileBasedApps(() => EnvironmentCheck.FindDotnet() ?? "dotnet");

    /// <summary>The scratches' output: the design-time builds' and builds' errors.</summary>
    public Workbench.Output.OutputChannel ScratchLog => Workbench.Output.GetOrCreate("codalus.scratches", Localizer.Get("msg.scratches.channel", "Scratches"));

    /// <summary>Whether the active editor shows a scratch file.</summary>
    public bool IsScratch(string? path) => Scratches.Contains(path);

    private void OnScratchesChanged()
    {
        WatchScratches();
        Explorer?.OnScratchesChanged();
    }

    /// <summary>Lists the scratches again when another program adds, renames or deletes one (once the folder exists).</summary>
    private void WatchScratches()
    {
        if (_scratchWatcher is not null || !Directory.Exists(Scratches.Folder))
        {
            return;
        }

        try
        {
            var watcher = new FileSystemWatcher(Scratches.Folder) { NotifyFilter = NotifyFilters.FileName, IncludeSubdirectories = false };
            void Changed(object? sender, FileSystemEventArgs e) => Ui.Post(() => Explorer?.OnScratchesChanged());
            watcher.Created += Changed;
            watcher.Deleted += Changed;
            watcher.Renamed += (s, e) => Changed(s, e);
            watcher.EnableRaisingEvents = true;
            _scratchWatcher = watcher;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or PlatformNotSupportedException or UnauthorizedAccessException)
        {
            // Not watched: the list follows the IDE's own changes only.
        }
    }

    /// <summary>The languages New Scratch File offers first; the rest of the registry's follow.</summary>
    private static readonly string[] s_scratchFirst = ["csharp", "json", "xml", "sql", "http", "markdown", "plaintext"];

    /// <summary>
    /// File → New → Scratch File (<c>Ctrl+Alt+Shift+Insert</c>): a language picked from the registry, and a new scratch
    /// of it, open in the editor.
    /// </summary>
    public async Task NewScratchFileAsync(string? languageId = null)
    {
        var languages = Workbench.LanguageDefinitions.Languages.Where(l => l.Extensions.Count > 0 || l.Id == Codalus.Workbench.Languages.LanguageRegistry.PlainText).ToList();
        var language = languageId is not null ? languages.FirstOrDefault(l => l.Id == languageId) : null;
        if (language is null)
        {
            var ordered = languages.Where(l => s_scratchFirst.Contains(l.Id)).OrderBy(l => Array.IndexOf(s_scratchFirst, l.Id))
                .Concat(languages.Where(l => !s_scratchFirst.Contains(l.Id)).OrderBy(l => l.Name, StringComparer.CurrentCultureIgnoreCase));
            var items = ordered.Select(l => new QuickPickItem(l.Name)
            {
                Detail = string.Join(' ', l.Extensions.Take(3)) is { Length: > 0 } extensions ? extensions : ".txt",
                Tag = l,
            }).ToList();
            if (await Palette.ShowAsync(items, Localizer.Get("msg.scratches.pickTheLanguage", "New scratch file: pick its language")).ConfigureAwait(true) is not { Tag: Codalus.Workbench.Languages.LanguageDefinition picked })
            {
                return;
            }

            language = picked;
        }

        var extension = language.Extensions.Count > 0 ? language.Extensions[0] : ".txt";
        ScratchFile scratch;
        try
        {
            scratch = Scratches.Create(extension, ScratchTemplate(ScratchStore.KindOf(extension)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Workbench.Notifications.Error(Localizer.Format("msg.scratches.couldNotCreate", "Could not create the scratch file: {0}", ex.Message));
            return;
        }

        Explorer?.ExpandScratches();
        await OpenFileAsync(scratch.Path).ConfigureAwait(true);
    }

    /// <summary>A new scratch's text: a C# scratch starts as a program that runs.</summary>
    internal static string ScratchTemplate(ScratchKind kind) => kind switch
    {
        ScratchKind.CSharp => "Console.WriteLine(\"Hello, World!\");\n",
        ScratchKind.Http => "GET https://localhost:5001/\n",
        _ => string.Empty,
    };

    /// <summary>The scratch a command acts on: its argument, the selected one in Solution Explorer, or the active editor's.</summary>
    private string? ScratchFor(string? argument)
    {
        if (argument is not null)
        {
            return Scratches.Contains(argument) ? Path.GetFullPath(argument) : null;
        }

        if ((Workbench.Context.GetValue("focusedView") as string ?? LastFocusedView) == SolutionExplorerViewModel.ToolWindowId && Explorer.SelectedScratch is { } selected)
        {
            return selected;
        }

        return Scratches.Contains(ActiveEditor?.Model.Path) ? ActiveEditor!.Model.Path : Explorer.SelectedScratch;
    }

    public async Task RenameScratchAsync(string? argument = null)
    {
        if (ScratchFor(argument) is not { } path)
        {
            return;
        }

        var current = Path.GetFileName(path);
        var stem = Path.GetFileNameWithoutExtension(current).Length;
        var name = await Dialogs.InputAsync(
            Localizer.Get("msg.scratches.rename", "Rename Scratch File"),
            Localizer.Format("msg.scratches.newNameFor", "New name for '{0}':", current),
            current,
            n => ValidateScratchName(path, n),
            (0, stem == 0 ? current.Length : stem)).ConfigureAwait(true);
        if (name is null || name == current)
        {
            return;
        }

        try
        {
            ForgetScratchProject(path);
            var renamed = Scratches.Rename(path, name);
            await FollowMovedFilesAsync([(path, renamed)]).ConfigureAwait(true); // its tab follows, with unsaved changes
            if (Editors.FirstOrDefault(e => SolutionPaths.Comparer.Equals(e.Model.Path, renamed)) is { } editor)
            {
                OnOpenedForScratch(editor.Model); // a C# scratch's project under its new name; a SQL scratch's connection
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Workbench.Notifications.Error(Localizer.Format("msg.scratches.couldNotRename", "Could not rename '{0}': {1}", current, ex.Message));
        }
    }

    /// <summary>Null when <paramref name="name"/> can be the scratch's new name, or what's wrong with it.</summary>
    internal string? ValidateScratchName(string path, string name)
    {
        name = name.Trim();
        if (name.Length == 0)
        {
            return Localizer.Get("msg.scratches.enterAName", "Enter a name.");
        }

        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.IndexOfAny(['/', '\\']) >= 0 || name.StartsWith('.')
            || ScratchStore.IsolationFiles.Contains(name, StringComparer.OrdinalIgnoreCase))
        {
            return Localizer.Get("msg.scratches.notAFileName", "Enter a file name, without a folder, that doesn't start with a dot.");
        }

        var target = Path.Combine(Scratches.Folder, name);
        return !string.Equals(target, path, StringComparison.OrdinalIgnoreCase) && File.Exists(target)
            ? Localizer.Format("msg.scratches.nameTaken", "A scratch named '{0}' already exists.", name)
            : null;
    }

    public async Task DeleteScratchAsync(string? argument = null)
    {
        if (ScratchFor(argument) is not { } path)
        {
            return;
        }

        var name = Path.GetFileName(path);
        if (!await Dialogs.ConfirmAsync(
                Localizer.Get("msg.scratches.delete", "Delete Scratch File"),
                Localizer.Format("msg.scratches.deleteForGood", "Delete '{0}'? It isn't moved to the {1}: it's gone for good.", name, OperatingSystem.IsWindows() ? Localizer.Get("msg.solutionExplorerViewModel.recycleBin", "Recycle Bin") : Localizer.Get("msg.solutionExplorerViewModel.trash", "Trash")),
                Localizer.Get("msg.solutionExplorerViewModel.delete", "Delete"),
                danger: true).ConfigureAwait(true))
        {
            return;
        }

        // Deleted: its tabs close without asking to save.
        Layout.CloseDocuments([.. Editors.Where(e => SolutionPaths.Comparer.Equals(e.Model.Path, path))]);

        try
        {
            ForgetScratchProject(path);
            Scratches.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Workbench.Notifications.Error(Localizer.Format("msg.scratches.couldNotDelete", "Could not delete '{0}': {1}", name, ex.Message));
        }
    }

    /// <summary>Copy to Project: the scratch's text as a new file in a project of the open solution, opened there.</summary>
    public async Task CopyScratchToProjectAsync(string? argument = null)
    {
        if (ScratchFor(argument) is not { } path)
        {
            return;
        }

        var projects = Solutions.Solution?.Projects.Where(p => File.Exists(p.Path)).ToList() ?? [];
        if (projects.Count == 0)
        {
            ShowMessage(Localizer.Get("msg.scratches.openASolution", "Open a solution to copy the scratch into one of its projects."));
            return;
        }

        var items = projects.Select(p => new QuickPickItem(p.Name) { Detail = p.Path, Tag = p.Path }).ToList();
        if (await Palette.ShowAsync(items, Localizer.Format("msg.scratches.copyToWhichProject", "Copy '{0}' to which project?", Path.GetFileName(path))).ConfigureAwait(true) is not { Tag: string project })
        {
            return;
        }

        var directory = Path.GetDirectoryName(project)!;
        var name = Path.GetFileName(path);
        var target = Path.Combine(directory, name);
        for (var i = 1; File.Exists(target); i++)
        {
            target = Path.Combine(directory, $"{Path.GetFileNameWithoutExtension(name)}_{i}{Path.GetExtension(name)}");
        }

        var editor = Editors.FirstOrDefault(e => SolutionPaths.Comparer.Equals(e.Model.Path, path));
        string text;
        try
        {
            text = editor?.Model.Text.Text ?? await File.ReadAllTextAsync(path).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Workbench.Notifications.Error(Localizer.Format("msg.scratches.couldNotRead", "Could not read '{0}': {1}", name, ex.Message));
            return;
        }

        try
        {
            var result = await Solutions.CreateFileAsync(target, text, CancellationToken.None).ConfigureAwait(true);
            await OpenFileAsync(result.CreatedPaths.FirstOrDefault() ?? target).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or Codalus.Rpc.JsonRpcRemoteException or Codalus.Rpc.JsonRpcConnectionLostException)
        {
            Workbench.Notifications.Error(Localizer.Format("msg.scratches.couldNotCopy", "Could not copy '{0}' to the project: {1}", name, ex.Message));
        }
    }

    /// <summary>The scratches folder in the file manager.</summary>
    public void RevealScratches()
    {
        try
        {
            Directory.CreateDirectory(Scratches.Folder);
            var scratches = Scratches.List();
            RevealPath(scratches.Count > 0 ? scratches[0].Path : Scratches.Folder);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            Workbench.Notifications.Error(Localizer.Format("msg.editor.couldNotOpenTheFileManager", "Could not open the file manager: {0}", ex.Message));
        }
    }

    // ------------------------------------------------------------------ C# scratches: the language service

    /// <summary>A file opened in an editor: a C# scratch gets its project; a SQL scratch its connection.</summary>
    private void OnOpenedForScratch(CodeDocument model)
    {
        if (!Scratches.Contains(model.Path))
        {
            return;
        }

        switch (ScratchStore.KindOf(model.Path))
        {
            case ScratchKind.CSharp:
                _scratchDirectives[model.Path] = Directives(model.Text.Text);
                _ = LoadScratchProjectAsync(model.Path);
                break;
            case ScratchKind.Sql when Scratches.ConnectionOf(model.Path) is { } kept && Data.Find(kept.Connection) is not null:
                _queryConnections[model.Path] = kept;
                break;
        }
    }

    /// <summary>A C# scratch saved with other directives (<c>#:package</c>, <c>#:sdk</c>, <c>#:property</c>): built again.</summary>
    private void OnSavedForScratch(CodeDocument model)
    {
        if (ScratchStore.KindOf(model.Path) != ScratchKind.CSharp || !Scratches.Contains(model.Path))
        {
            return;
        }

        var directives = Directives(model.Text.Text);
        if (_scratchDirectives.TryGetValue(model.Path, out var built) && built == directives)
        {
            return;
        }

        _scratchDirectives[model.Path] = directives;
        _ = LoadScratchProjectAsync(model.Path);
    }

    /// <summary>A C# scratch's editor closed: its project leaves the language service.</summary>
    private void OnClosedForScratch(string? path)
    {
        if (path is not null && ScratchStore.KindOf(path) == ScratchKind.CSharp && Scratches.Contains(path)
            && !Editors.Any(e => SolutionPaths.Comparer.Equals(e.Model.Path, path)))
        {
            ForgetScratchProject(path);
        }
    }

    private void ForgetScratchProject(string path)
    {
        if (_scratchBuilds.Remove(path, out var build))
        {
            build.Cancel();
            build.Dispose();
        }

        _scratchDirectives.Remove(path);
        Languages.RemoveStandaloneProject(path + ".csproj");
    }

    /// <summary>The file-based app directives of a C# file (its <c>#:</c> lines), which decide what its project is.</summary>
    internal static string Directives(string text) =>
        string.Join('\n', text.Split('\n').Select(l => l.Trim()).Where(l => l.StartsWith("#:", StringComparison.Ordinal) || l.StartsWith("#!", StringComparison.Ordinal)));

    /// <summary>The SDK's design-time build of a C# scratch, its compiler command line given to the language service.</summary>
    private async Task LoadScratchProjectAsync(string path)
    {
        if (_scratchBuilds.Remove(path, out var previous))
        {
            await previous.CancelAsync().ConfigureAwait(true);
            previous.Dispose();
        }

        var cancellation = new CancellationTokenSource();
        _scratchBuilds[path] = cancellation;
        try
        {
            Scratches.EnsureFolder(); // also for scratches from before the isolation files, or put there by hand
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ScratchLog.AppendLine(ex.Message);
        }

        var name = Path.GetFileName(path);
        StatusBar.ShowMessage(Localizer.Format("msg.scratches.loading", "Loading {0} as a file-based app…", name), TimeSpan.FromSeconds(4));
        try
        {
            var inputs = await FileBasedApps.DesignTimeBuildAsync(path, cancellation.Token).ConfigureAwait(true);
            if (cancellation.IsCancellationRequested)
            {
                return;
            }

            Languages.SetStandaloneProject(new ProjectData(inputs.ProjectPath, Path.GetFileNameWithoutExtension(path), "C#", inputs.TargetFramework, [.. inputs.Arguments], inputs.OutputPath, inputs.OutputRefPath));
        }
        catch (OperationCanceledException)
        {
        }
        catch (FileBasedAppException ex)
        {
            ScratchLog.AppendLine(Localizer.Format("msg.scratches.loadFailed", "{0}: the SDK couldn't load it as a file-based app:", name));
            ScratchLog.AppendLine(ex.Message);
            var show = Localizer.Get("msg.scratches.showOutput", "Show Output");
            if (await Workbench.Notifications.Warning(Localizer.Format("msg.scratches.loadFailedNotification", "{0} has only basic C# editing: the SDK couldn't load it as a file-based app (a .NET 10 SDK or later is needed, and its #: directives must be valid).", name), show).Result.ConfigureAwait(true) == show)
            {
                Workbench.Output.Show(ScratchLog);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or IOException)
        {
            ScratchLog.AppendLine($"{name}: {ex.Message}");
        }
        finally
        {
            if (_scratchBuilds.TryGetValue(path, out var current) && ReferenceEquals(current, cancellation))
            {
                _scratchBuilds.Remove(path);
            }

            cancellation.Dispose();
        }
    }

    // ------------------------------------------------------------------ running a scratch

    /// <summary>
    /// Start (<paramref name="debug"/>) or Start Without Debugging with no solution open and a C# scratch in the active
    /// editor: the scratch runs. False when that doesn't apply.
    /// </summary>
    private async Task<bool> StartActiveScratchAsync(bool debug)
    {
        if (Solutions.IsOpen || ActiveEditor?.Model.Path is not { } path || !Scratches.Contains(path) || ScratchStore.KindOf(path) != ScratchKind.CSharp)
        {
            return false;
        }

        await RunScratchAsync(path, debug).ConfigureAwait(true);
        return true;
    }

    /// <summary>Run Scratch (<paramref name="debug"/>: Debug Scratch) on a C# scratch: the command's own way in.</summary>
    public async Task RunScratchCommandAsync(string? argument, bool debug)
    {
        if (ScratchFor(argument) is not { } path)
        {
            ShowMessage(Localizer.Get("msg.scratches.openACSharpScratch", "Open a C# scratch file to run it."));
            return;
        }

        if (ScratchStore.KindOf(path) != ScratchKind.CSharp)
        {
            ShowMessage(Localizer.Get("msg.scratches.onlyCSharpRuns", "Only C# scratches run: a SQL scratch runs with Execute, and an HTTP scratch sends with Send Request."));
            return;
        }

        await RunScratchAsync(path, debug).ConfigureAwait(true);
    }

    /// <summary>
    /// Runs a C# scratch: without the debugger, <c>dotnet run</c> on it in the integrated terminal (it can read input
    /// there); with it, <c>dotnet build</c> on it, then the program it built in a debug session.
    /// </summary>
    private async Task RunScratchAsync(string path, bool debug)
    {
        if (Editors.FirstOrDefault(e => SolutionPaths.Comparer.Equals(e.Model.Path, path)) is { Model.IsModified: true } editor)
        {
            await SaveAsync(editor.Model).ConfigureAwait(true);
        }

        var dotnet = EnvironmentCheck.FindDotnet() ?? "dotnet";
        var name = Path.GetFileName(path);
        try
        {
            Scratches.EnsureFolder();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ScratchLog.AppendLine(ex.Message);
        }

        if (!debug)
        {
            try
            {
                var session = Terminals.Run(name, dotnet, ["run", path], Scratches.Folder, null);
                Layout.ShowToolWindow(TerminalViewModel.ToolWindowId);
                TerminalWindow.Show(session);
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException)
            {
                Workbench.Notifications.Error(Localizer.Format("msg.terminal.couldNotRunInTheTerminal", "Could not run {0} in the terminal: {1}", name, ex.Message));
            }

            return;
        }

        StatusBar.ShowMessage(Localizer.Format("msg.scratches.building", "Building {0}…", name), TimeSpan.FromSeconds(10));
        FileBasedAppInputs inputs;
        try
        {
            var (exitCode, output) = await EnvironmentCheck.RunProcessAsync(dotnet, ["build", path, "-nologo", "-v:q", "-clp:NoSummary"], Scratches.Folder, TimeSpan.FromMinutes(5), CancellationToken.None).ConfigureAwait(true);
            if (exitCode != 0)
            {
                ScratchLog.AppendLine($"> dotnet build {path}");
                ScratchLog.AppendLine(output.TrimEnd());
                Workbench.Output.Show(ScratchLog);
                Workbench.Notifications.Warning(Localizer.Format("msg.scratches.buildFailed", "{0} didn't build: its errors are in the Output window.", name));
                return;
            }

            inputs = await FileBasedApps.DesignTimeBuildAsync(path, CancellationToken.None).ConfigureAwait(true);
        }
        catch (FileBasedAppException ex)
        {
            ScratchLog.AppendLine(ex.Message);
            Workbench.Output.Show(ScratchLog);
            return;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or IOException)
        {
            Workbench.Notifications.Error(Localizer.Format("msg.scratches.couldNotBuild", "Could not build {0}: {1}", name, ex.Message));
            return;
        }

        if (inputs.TargetPath is not { } program || !File.Exists(program))
        {
            Workbench.Notifications.Error(Localizer.Format("msg.scratches.noProgram", "{0} built, but its program wasn't found.", name));
            return;
        }

        var plan = new LaunchPlan(dotnet, Quote(program), Scratches.Folder, new Dictionary<string, string>(), null);
        try
        {
            ClearDebugLogForNewSession();
            DebugLog.AppendLine($"> {plan.FileName} {plan.Arguments}   ({name})");
            Debugger.JustMyCode = Workbench.Settings.GetBoolean(JustMyCodeSetting, true);
            Layout.ShowToolWindow(DebugConsoleViewModel.ToolWindowId, focus: false);
            await Debugger.LaunchAsync(plan, CancellationToken.None).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or Codalus.Rpc.JsonRpcRemoteException or Codalus.Rpc.JsonRpcConnectionLostException or IOException)
        {
            Workbench.Notifications.Error(Localizer.Format("msg.folder.couldNotStart", "Could not start '{0}': {1}", name, ex.Message));
        }
    }
}
