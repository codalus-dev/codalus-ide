using Codalus.LanguageServices.Protocol;
using Codalus.Plugins.Protocol;
using Codalus.Rpc;
using Codalus.Shell.Infrastructure;
using Codalus.Shell.ViewModels;
using Codalus.Shell.Views;
using Codalus.Workbench.Localization;
using Codalus.Workbench.Projects;
using Range = Codalus.LanguageServices.Protocol.Range;

namespace Codalus.Shell;

/// <summary>
/// The Class Designer (M78c, D71, ADR 0142): <c>.cd</c> documents, View Class Diagram and Add to Class Diagram, the
/// Toolbox's Class Designer items, the new-type dialog, and Class Details. The C# language host draws the types
/// (<c>codalus/classDiagram</c>) and writes the changes to their code (<c>codalus/classDiagramEdit</c>), which the shell
/// applies as one undo across every file they touch (<see cref="ApplyWorkspaceTransactionAsync"/>).
/// </summary>
public sealed partial class ShellHost
{
    private ClassDiagramHost? _classDiagramHost;
    private CancellationTokenSource? _classDiagramRefresh;
    private ClassDetailsViewModel? _classDetails;
    private ClassDiagramDocument? _toolboxDiagram;

    internal ClassDiagramHost ClassDiagrams => _classDiagramHost ??= new ClassDiagramHost(this);

    /// <summary>The Class Details window (created with its first use).</summary>
    public ClassDetailsViewModel ClassDetails => _classDetails ??= new ClassDetailsViewModel();

    /// <summary>Opens a <c>.cd</c> file as a class diagram.</summary>
    public ClassDiagramDocument OpenClassDiagram(string path, bool preview = false, bool activate = true)
    {
        path = Path.GetFullPath(path);
        if (Layout.FindDocument<ClassDiagramDocument>(ClassDiagramDocument.IdFor(path)) is { } open)
        {
            Layout.OpenDocument(open, preview, focus: !preview, activate);
            return open;
        }

        var document = NewClassDiagram(path);
        document.Project = ProjectOf(path);
        Layout.OpenDocument(document, preview, focus: !preview, activate);
        _ = document.LoadAsync();
        return document;
    }

    /// <summary>Architecture ▸ New Class Diagram: an empty, untitled diagram.</summary>
    public ClassDiagramDocument NewEmptyClassDiagram()
    {
        var document = NewClassDiagram(null);
        Layout.OpenDocument(document, focus: true);
        return document;
    }

    /// <summary>The class diagram Add to Class Diagram adds to: the active one, else the last one opened.</summary>
    internal ClassDiagramDocument? CurrentClassDiagram =>
        Layout.ActiveDocument as ClassDiagramDocument ?? Layout.Documents.OfType<ClassDiagramDocument>().LastOrDefault();

    /// <summary>
    /// View Class Diagram, as the classic IDE's: a new diagram of the project selected in Solution Explorer (every type
    /// of it), or of the code file selected there or open in the editor (its types), saved in the project's folder as
    /// <c>ClassDiagram1.cd</c> (the next free number).
    /// </summary>
    public async Task ViewClassDiagramAsync()
    {
        var focused = Workbench.Context.GetValue("focusedView") as string ?? LastFocusedView;
        string? project = null;
        string? file = null;
        if (focused is "solutionExplorer" || ActiveEditor is null)
        {
            switch (Explorer.Selected?.Node)
            {
                case { Kind: ExplorerNodeKind.Project, ProjectPath: { } selected } when IsRoslynProject(selected):
                    project = selected;
                    break;
                case { Kind: ExplorerNodeKind.File, Path: { } selected } when IsCodeFile(selected):
                    file = selected;
                    break;
            }
        }

        if (project is null && file is null && ActiveEditor?.Model.Path is { } editing && IsCodeFile(editing))
        {
            file = editing;
        }

        if (project is null && file is null)
        {
            ShowMessage(Localizer.Get("msg.classDiagram.nothingToView", "Select a C# or Visual Basic project or code file in Solution Explorer, or open a code file, to view its class diagram."));
            return;
        }

        var owner = project ?? ProjectOf(file!);
        var document = NewClassDiagram(null);
        document.Project = owner;
        Layout.OpenDocument(document, focus: true);
        if (project is not null)
        {
            await document.AddProjectAsync(project).ConfigureAwait(true);
        }
        else
        {
            await document.AddSymbolsAsync([new CodeMapSymbol(new TextDocumentIdentifier(DocumentUris.FromPath(file!)), new Position(0, 0))]).ConfigureAwait(true);
        }

        if (owner is not null && Path.GetDirectoryName(owner) is { } folder)
        {
            try
            {
                await document.SaveAsAsync(Path.Combine(folder, NextClassDiagramName(folder))).ConfigureAwait(true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Workbench.Notifications.Warning(Localizer.Format("msg.classDiagram.notSaved", "The class diagram couldn't be saved in the project's folder: {0}", ex.Message));
            }
        }
    }

    /// <summary>ClassDiagram1.cd, or the first number free in the folder.</summary>
    internal static string NextClassDiagramName(string folder)
    {
        for (var i = 1; ; i++)
        {
            var name = $"ClassDiagram{i}.cd";
            if (!File.Exists(Path.Combine(folder, name)))
            {
                return name;
            }
        }
    }

    /// <summary>
    /// Add to Class Diagram: Class View's selected type, the type at the editor's caret, or the types of the file or
    /// project selected in Solution Explorer, added to the current class diagram (a new one when none is open).
    /// </summary>
    public async Task AddToClassDiagramAsync()
    {
        var focused = Workbench.Context.GetValue("focusedView") as string ?? LastFocusedView;
        CodeMapSymbol? symbol = null;
        string? project = null;
        if (focused == SymbolBrowserViewModel.ClassViewId)
        {
            if (await ClassView.SelectedLocationAsync().ConfigureAwait(true) is { } location)
            {
                symbol = new CodeMapSymbol(new TextDocumentIdentifier(location.Uri), location.Range.Start);
            }
        }
        else if (focused is not "solutionExplorer" && ActiveEditor is { Controller: { } controller } editor && IsCodeFile(editor.Model.Path ?? string.Empty))
        {
            symbol = new CodeMapSymbol(new TextDocumentIdentifier(editor.Model.Uri), editor.Model.PositionAt(controller.Editor.CaretOffset));
        }
        else
        {
            switch (Explorer.Selected?.Node)
            {
                case { Kind: ExplorerNodeKind.Project, ProjectPath: { } selected } when IsRoslynProject(selected):
                    project = selected;
                    break;
                case { Kind: ExplorerNodeKind.File, Path: { } selected } when IsCodeFile(selected):
                    symbol = new CodeMapSymbol(new TextDocumentIdentifier(DocumentUris.FromPath(selected)), new Position(0, 0));
                    break;
            }
        }

        if (symbol is null && project is null)
        {
            ShowMessage(Localizer.Get("msg.classDiagram.nothingToAdd", "Put the caret on a type in C# or Visual Basic code, or select a type in Class View or a code file or project in Solution Explorer, to add it to a class diagram."));
            return;
        }

        var document = CurrentClassDiagram ?? NewEmptyClassDiagram();
        Layout.OpenDocument(document, focus: true);
        if (project is not null)
        {
            document.Project ??= project;
            await document.AddProjectAsync(project).ConfigureAwait(true);
        }
        else
        {
            document.Project ??= DocumentUris.ToPath(symbol!.TextDocument.Uri) is { } path ? ProjectOf(path) : null;
            await document.AddSymbolsAsync([symbol!]).ConfigureAwait(true);
        }
    }

    /// <summary>View ▸ Class Details: the window, beside the diagram.</summary>
    public void ShowClassDetails() => Layout.ShowToolWindow(ClassDetailsViewModel.ToolWindowId, focus: true);

    /// <summary>The C# or Visual Basic project a file is in: the deepest project folder it's under.</summary>
    internal string? ProjectOf(string path)
    {
        var full = Path.GetFullPath(path);
        var comparison = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return Solutions.Projects.Values
            .Where(p => IsRoslynProject(p.Path) && full.StartsWith(Path.TrimEndingDirectorySeparator(Path.GetDirectoryName(p.Path)!) + Path.DirectorySeparatorChar, comparison))
            .OrderByDescending(p => p.Path.Length)
            .FirstOrDefault()?.Path;
    }

    private ClassDiagramDocument NewClassDiagram(string? path)
    {
        var document = new ClassDiagramDocument(path, ClassDiagrams, PickClassDiagramPathAsync);
        if (path is null)
        {
            // The first ClassDiagramN.cd no open document is called (QA: a second tab named ClassDiagram1.cd, next to the
            // one View Class Diagram had saved under that name).
            var i = 1;
            do
            {
                document.Title = Localizer.Format("classDiagram.untitled", "ClassDiagram{0}.cd", i++);
            }
            while (Layout.Documents.Any(d => string.Equals(d.Title, document.Title, StringComparison.OrdinalIgnoreCase)));
        }

        document.CloseRequested += (_, _) => _ = ConfirmCloseAsync(document);
        document.SavedAs += (_, saved) => _ = AddCodeMapToSolutionAsync(saved);
        return document;
    }

    private Task<string?> PickClassDiagramPathAsync(string suggestedName) =>
        Window?.SaveFileAsync(Localizer.Get("msg.classDiagram.saveAs", "Save Class Diagram As"), suggestedName, Localizer.Get("msg.classDiagram.fileType", "Class Diagram"), ["*.cd"], ClassDiagramFolder())
            ?? Task.FromResult<string?>(null);

    /// <summary>Where Save starts for an untitled class diagram: its project's folder, else the solution's.</summary>
    private string? ClassDiagramFolder() =>
        CurrentClassDiagram?.Project is { } project ? Path.GetDirectoryName(project) : CodeMapFolder;

    /// <summary>The Class Designer's hooks into the layout, the Toolbox and the C# service (once they exist).</summary>
    private void WireClassDiagrams()
    {
        Layout.ActiveDocumentChanged += (_, document) =>
        {
            var diagram = document as ClassDiagramDocument;
            if (_toolboxDiagram is not null)
            {
                _toolboxDiagram.ToolUsed -= OnClassDiagramToolUsed;
            }

            // The armed item used (or cancelled) on the diagram: the Toolbox goes back to the Pointer.
            _toolboxDiagram = diagram;
            if (diagram is not null)
            {
                diagram.ToolUsed += OnClassDiagramToolUsed;
            }

            Toolbox.ClassDesigner = diagram is not null;
            ClassDetails.Follow(diagram);
        };
        Toolbox.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ToolboxViewModel.Armed) && Layout.ActiveDocument is ClassDiagramDocument diagram)
            {
                diagram.ArmedTool = Toolbox.Armed is { IsClassDesigner: true } item ? item.Type[ToolboxViewModel.ClassDesignerPrefix.Length..] : null;
            }
        };

        // The Toolbox's double-click or Enter: a kind of type is made beside the shapes; a line is armed.
        Toolbox.ItemPicked += (_, item) =>
        {
            if (Layout.ActiveDocument is ClassDiagramDocument diagram && item.IsClassDesigner)
            {
                _ = diagram.UseToolboxItemAsync(item.Type[ToolboxViewModel.ClassDesignerPrefix.Length..], null);
            }
        };

        // The code changed (the C# service is ready after each pass over it): the open diagrams draw it again, once it settles.
        Languages.StatusChanged += (_, e) =>
        {
            if (e.LanguageId == CSharpLanguageId && e.Status.State == WorkspaceStates.Ready)
            {
                Ui.Post(ScheduleClassDiagramRefresh);
            }
        };
    }

    private void OnClassDiagramToolUsed(object? sender, EventArgs e) => Toolbox.Disarm();

    private void ScheduleClassDiagramRefresh()
    {
        if (!Layout.Documents.OfType<ClassDiagramDocument>().Any())
        {
            return;
        }

        _classDiagramRefresh?.Cancel();
        var cts = _classDiagramRefresh = new CancellationTokenSource();
        _ = RefreshLaterAsync(cts.Token);

        async Task RefreshLaterAsync(CancellationToken cancellationToken)
        {
            try
            {
                await Task.Delay(400, cancellationToken).ConfigureAwait(true);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            foreach (var document in Layout.Documents.OfType<ClassDiagramDocument>().Where(d => !d.IsBusy).ToList())
            {
                await document.RefreshAsync(fit: false).ConfigureAwait(true);
            }
        }
    }

    /// <summary>
    /// The new-type dialog, like the classic IDE's: the name, its access, the project and the file (a new one named
    /// after the type, or one of the project's code files). Null when cancelled.
    /// </summary>
    internal async Task<NewTypeChoice?> AskNewTypeAsync(string kind, string? project)
    {
        var projects = Solutions.Projects.Values.Where(p => IsRoslynProject(p.Path)).OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        if (projects.Count == 0)
        {
            Workbench.Notifications.Warning(Localizer.Get("msg.classDiagram.noProjects", "A new type needs a C# or Visual Basic project: open a solution that has one."));
            return null;
        }

        var chosen = projects.FirstOrDefault(p => string.Equals(p.Path, project, StringComparison.OrdinalIgnoreCase)) ?? projects[0];
        var names = ProjectLabels(projects);
        var newFile = Localizer.Get("msg.classDiagram.newFile", "Create new file");
        var files = new List<(string Label, string Path, string Project)>();
        foreach (var p in projects)
        {
            var folder = Path.GetDirectoryName(p.Path)!;
            files.AddRange(CodeFilesOf(folder).Select(f => ($"{names[p.Path]}: {Path.GetRelativePath(folder, f)}", f, p.Path)));
        }

        var kindText = ClassDiagramView.TypeKinds().FirstOrDefault(k => k.Kind == kind).Text ?? kind;
        var defaultName = DefaultTypeName(kind, chosen.Path);
        var access = new[] { "public", "internal" };
        ViewNodeDto Root(string? error) => new("stack")
        {
            Children =
            [
                Label(Localizer.Get("msg.classDiagram.typeName", "Name:")),
                new ViewNodeDto("textbox") { Id = "name", Value = defaultName },
                Label(Localizer.Get("msg.classDiagram.access", "Access:")),
                new ViewNodeDto("dropdown") { Id = "access", Options = access, Value = "public" },
                Label(Localizer.Get("msg.classDiagram.project", "Project:")),
                new ViewNodeDto("dropdown") { Id = "project", Options = [.. projects.Select(p => names[p.Path])], Value = names[chosen.Path] },
                Label(Localizer.Get("msg.classDiagram.file", "File name:")),
                new ViewNodeDto("dropdown") { Id = "file", Options = [newFile, .. files.Select(f => f.Label)], Value = newFile },
                new ViewNodeDto("textbox") { Id = "newFile", Placeholder = Localizer.Get("msg.classDiagram.newFileName", "The new file's name (the type's name when empty)") },
                .. error is null ? Array.Empty<ViewNodeDto>() : [new ViewNodeDto("text") { Text = error, Style = "error" }],
            ],
        };

        static ViewNodeDto Label(string text) => new("text") { Text = text };

        NewTypeChoice? choice = null;
        PluginDialogViewModel? dialog = null;
        Task<bool> Check(string button, Dictionary<string, string> values, CancellationToken cancellationToken)
        {
            var name = values.GetValueOrDefault("name")?.Trim() ?? string.Empty;
            var projectPath = projects.FirstOrDefault(p => names[p.Path] == values.GetValueOrDefault("project"))?.Path ?? chosen.Path;
            var picked = values.GetValueOrDefault("file") is { } label && label != newFile ? files.FirstOrDefault(f => f.Label == label) : default;
            var extension = projectPath.EndsWith(".vbproj", StringComparison.OrdinalIgnoreCase) ? ".vb" : ".cs";
            var typed = values.GetValueOrDefault("newFile")?.Trim() ?? string.Empty;
            string? error = null;
            string? file = null;
            if (!IsTypeName(name))
            {
                error = Localizer.Get("msg.classDiagram.badName", "Enter a name for the type: letters, digits and underscores, not starting with a digit.");
            }
            else if (picked.Path is not null)
            {
                file = picked.Path;
                if (!string.Equals(picked.Project, projectPath, StringComparison.OrdinalIgnoreCase))
                {
                    error = Localizer.Format("msg.classDiagram.fileInOtherProject", "{0} is in another project: pick one of {1}'s files, or create a new file.", Path.GetFileName(picked.Path), names[projectPath]);
                }
            }
            else
            {
                var fileName = typed.Length == 0 ? name + extension : Path.HasExtension(typed) ? typed : typed + extension;
                if (fileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                {
                    error = Localizer.Get("msg.classDiagram.badFileName", "The file name can't have path separators or characters a file name can't have.");
                }
                else
                {
                    file = Path.Combine(Path.GetDirectoryName(projectPath)!, fileName);
                    if (File.Exists(file))
                    {
                        error = Localizer.Format("msg.classDiagram.fileExists", "{0} already exists: pick it in the list to add the type to it, or enter another name.", fileName);
                    }
                }
            }

            if (error is not null)
            {
                dialog!.Root = Root(error);
                return Task.FromResult(false);
            }

            choice = new NewTypeChoice(name, values.GetValueOrDefault("access") ?? "public", projectPath, file);
            return Task.FromResult(true);
        }

        dialog = new PluginDialogViewModel(
            new ShowDialogParams(
                "codalus.classDesigner",
                "newType",
                Localizer.Format("msg.classDiagram.newTypeTitle", "New {0}", kindText),
                Root(null),
                [
                    new DialogButtonDto("ok", "OK", IsDefault: true, IsCancel: false, IsEnabled: true),
                    new DialogButtonDto("cancel", "Cancel", IsDefault: false, IsCancel: true, IsEnabled: true),
                ],
                480,
                AsksOnButton: true),
            Localizer.Get("msg.classDiagram.classDesigner", "Class Designer"),
            Check);
        var result = await PluginDialogs.ShowAsync(dialog).ConfigureAwait(true);
        return result.Button == "ok" ? choice : null;
    }

    /// <summary>Class1, Interface1… the first the project's folder has no file of.</summary>
    private static string DefaultTypeName(string kind, string project)
    {
        var stem = kind switch
        {
            "AbstractClass" => "Class",
            "Interface" => "Interface",
            _ => kind,
        };
        var folder = Path.GetDirectoryName(project)!;
        var extension = project.EndsWith(".vbproj", StringComparison.OrdinalIgnoreCase) ? ".vb" : ".cs";
        for (var i = 1; ; i++)
        {
            var name = stem + i;
            if (!File.Exists(Path.Combine(folder, name + extension)))
            {
                return name;
            }
        }
    }

    internal static bool IsTypeName(string name) =>
        name.Length > 0 && (char.IsLetter(name[0]) || name[0] == '_') && name.All(c => char.IsLetterOrDigit(c) || c == '_');

    /// <summary>The projects' names as the dialog lists them: a name two projects share gets its folder.</summary>
    private static Dictionary<string, string> ProjectLabels(IReadOnlyList<Codalus.Projects.Protocol.ProjectInfo> projects)
    {
        var shared = projects.GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return projects.ToDictionary(p => p.Path, p => shared.Contains(p.Name) ? $"{p.Name} ({Path.GetDirectoryName(p.Path)})" : p.Name, StringComparer.Ordinal);
    }

    /// <summary>A project's code files, without its build output (the first 300, for the dialog's list).</summary>
    private static IEnumerable<string> CodeFilesOf(string folder)
    {
        var bin = Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar;
        var obj = Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar;
        try
        {
            return [.. Directory.EnumerateFiles(folder, "*.*", SearchOption.AllDirectories)
                .Where(f => IsCodeFile(f) && !f.Contains(bin, StringComparison.Ordinal) && !f.Contains(obj, StringComparison.Ordinal) && !f.EndsWith(".Designer.cs", StringComparison.OrdinalIgnoreCase) && !f.EndsWith(".g.cs", StringComparison.OrdinalIgnoreCase))
                .Order(StringComparer.OrdinalIgnoreCase)
                .Take(300)];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>What a class diagram asks of the C# language host and the shell, in the protocol's records.</summary>
    internal sealed class ClassDiagramHost(ShellHost shell) : IClassDiagramHost
    {
        public async Task<ClassDiagramResult?> RequestAsync(ClassDiagramParams request, CancellationToken cancellationToken) =>
            shell.Languages.RunningClient(CSharpLanguageId) is { } client
                ? await client.ClassDiagramAsync(request, cancellationToken).ConfigureAwait(true)
                : null;

        public async Task<ClassDiagramEditResult?> EditAsync(ClassDiagramEditParams edit, CancellationToken cancellationToken)
        {
            if (shell.Languages.RunningClient(CSharpLanguageId) is not { } client)
            {
                return null;
            }

            // The code is written with the editor's indentation for the file it goes to (a new type's file: its project's language).
            var file = edit.File ?? (edit.Project is { } project ? Path.ChangeExtension(project, project.EndsWith(".vbproj", StringComparison.OrdinalIgnoreCase) ? ".vb" : ".cs") : "a.cs");
            return await client.ClassDiagramEditAsync(edit with { Options = edit.Options ?? shell.FormattingOptionsFor(file) }, cancellationToken).ConfigureAwait(true);
        }

        public Task<WorkspaceTransaction?> ApplyAsync(string title, WorkspaceEdit edit) => shell.ApplyWorkspaceTransactionAsync(title, edit);

        public Task<bool> UndoAsync(WorkspaceTransaction transaction, bool redo) => shell.UndoWorkspaceTransactionAsync(transaction, redo);

        public Task<NewTypeChoice?> AskNewTypeAsync(string kind, string? project) => shell.AskNewTypeAsync(kind, project);

        public void Open(string uri, Range range)
        {
            if (DocumentUris.ToPath(uri) is { } path)
            {
                _ = shell.OpenFileAsync(path, preview: false, range.Start);
            }
        }

        public async Task<CodeMapSymbol?> ClassViewSymbolAsync(string project, string id)
        {
            if (shell.Languages.RunningClient(CSharpLanguageId) is not { } client)
            {
                return null;
            }

            try
            {
                return (await client.DescribeAsync(project, id, CancellationToken.None).ConfigureAwait(true))?.Location is { } location
                    ? new CodeMapSymbol(new TextDocumentIdentifier(location.Uri), location.Range.Start)
                    : null;
            }
            catch (Exception ex) when (ex is JsonRpcRemoteException or JsonRpcConnectionLostException or IOException or InvalidOperationException)
            {
                return null;
            }
        }

        public void ShowError(string message) => shell.Workbench.Notifications.Warning(message);
    }
}
