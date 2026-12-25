using Codalus.LanguageServices.Protocol;
using Codalus.Projects.Protocol;
using Codalus.Rpc;
using Codalus.Shell.ViewModels;
using Codalus.Shell.Views;
using Codalus.Workbench.CodeMaps;
using Codalus.Workbench.Localization;
using Codalus.Workbench.Projects;

namespace Codalus.Shell;

/// <summary>
/// Code maps (M78a, ADR 0142): <c>.dgml</c> documents, Generate Code Map for Solution and Show on Code Map. The C#
/// language host answers what the map shows (<c>codalus/codeMap</c>) and lays it out (<c>codalus/graphLayout</c>).
/// </summary>
public sealed partial class ShellHost
{
    private CodeMapHost? _codeMapHost;

    private CodeMapHost CodeMaps => _codeMapHost ??= new CodeMapHost(this);

    /// <summary>Opens a <c>.dgml</c> file as a code map.</summary>
    /// <param name="activate">False to add the tab behind the active one (files opened together, M56).</param>
    public CodeMapDocument OpenCodeMap(string path, bool preview = false, bool activate = true)
    {
        path = Path.GetFullPath(path);
        if (Layout.FindDocument<CodeMapDocument>(CodeMapDocument.IdFor(path)) is { } open)
        {
            Layout.OpenDocument(open, preview, focus: !preview, activate);
            return open;
        }

        var document = NewCodeMap(path);
        Layout.OpenDocument(document, preview, focus: !preview, activate);
        _ = document.LoadAsync();
        return document;
    }

    /// <summary>Architecture ▸ Generate Code Map for Solution: a new map of the solution's assemblies.</summary>
    public async Task GenerateCodeMapForSolutionAsync()
    {
        if (Solutions.Solution is null)
        {
            ShowMessage(Localizer.Get("msg.codeMap.openASolution", "Open a solution to map its code."));
            return;
        }

        var document = NewCodeMap(null);
        Layout.OpenDocument(document, focus: true);
        await document.GenerateForSolutionAsync().ConfigureAwait(true);
    }

    /// <summary>
    /// Show on Code Map: the symbol at the editor's caret (or the types of the file selected in Solution Explorer), added
    /// to the code map last used, or to a new one.
    /// </summary>
    public async Task ShowOnCodeMapAsync()
    {
        CodeMapPosition? position = null;
        // From the main menu or the palette nothing has the focus: the pane that had it last says what to show.
        var focused = Workbench.Context.GetValue("focusedView") as string ?? LastFocusedView;
        var explorerFocused = focused is "solutionExplorer";
        if (focused == SymbolBrowserViewModel.ClassViewId)
        {
            // Class View: its selected type or member, where it's declared.
            if (await ClassView.SelectedLocationAsync().ConfigureAwait(true) is { } location)
            {
                position = new CodeMapPosition(location.Uri, location.Range.Start.Line, location.Range.Start.Character);
            }
        }
        else if (!explorerFocused && ActiveEditor is { Controller: { } controller } editor)
        {
            var caret = editor.Model.PositionAt(controller.Editor.CaretOffset);
            position = new CodeMapPosition(editor.Model.Uri, caret.Line, caret.Character);
        }
        else if (Explorer.Selected?.Node is { Kind: ExplorerNodeKind.File, Path: { } file } && IsCodeFile(file))
        {
            position = new CodeMapPosition(DocumentUris.FromPath(file), 0, 0);
        }

        if (position is null)
        {
            ShowMessage(Localizer.Get("msg.codeMap.nothingToShow", "Put the caret on a type or member in C# or Visual Basic code, or select a code file or a Class View item, to show it on a code map."));
            return;
        }

        var document = Layout.ActiveDocument as CodeMapDocument
            ?? Layout.Documents.OfType<CodeMapDocument>().LastOrDefault()
            ?? NewCodeMap(null);
        Layout.OpenDocument(document, focus: true);
        await document.ShowAsync([position]).ConfigureAwait(true);
    }

    /// <summary>File ▸ New ▸ Code Map: an empty, untitled map.</summary>
    public void NewEmptyCodeMap() => Layout.OpenDocument(NewCodeMap(null), focus: true);

    private static bool IsCodeFile(string path) =>
        path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".vb", StringComparison.OrdinalIgnoreCase);

    private CodeMapDocument NewCodeMap(string? path, string? title = null)
    {
        var document = new CodeMapDocument(path, CodeMaps, PickCodeMapPathAsync, Dependencies, title);
        document.CloseRequested += (_, _) => _ = ConfirmCloseAsync(document);
        document.SavedAs += (_, saved) => _ = AddCodeMapToSolutionAsync(saved);
        return document;
    }

    private Task<string?> PickCodeMapPathAsync(string suggestedName) =>
        Window?.SaveFileAsync(Localizer.Get("msg.codeMap.saveAs", "Save Code Map As"), suggestedName, Localizer.Get("msg.codeMap.dgml", "Code Map (DGML)"), ["*.dgml"], CodeMapFolder)
            ?? Task.FromResult<string?>(null);

    /// <summary>
    /// A new map saved in the solution's folder joins its Solution Items, as in the classic IDE, so Solution Explorer
    /// shows it and opens it again. Not in folder mode (the explorer shows every file) or under a project's folder (the
    /// project shows it); a solution that can't be edited keeps the map as a file on its own.
    /// </summary>
    internal async Task AddCodeMapToSolutionAsync(string path)
    {
        if (Solutions.Solution is not { Format: SolutionFormats.Sln or SolutionFormats.Slnx } solution
            || !IsUnder(path, solution.Directory)
            || Solutions.Projects.Values.Any(p => IsUnder(path, Path.GetDirectoryName(p.Path)!)))
        {
            return;
        }

        try
        {
            await Solutions.AddSolutionFileAsync(path, "/Solution Items/", CancellationToken.None).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is JsonRpcRemoteException or InvalidOperationException or JsonRpcConnectionLostException or IOException or OperationCanceledException)
        {
            Workbench.Log.AppendLine($"[codemap] not added to the solution: {ex.Message}");
        }

        static bool IsUnder(string file, string folder) =>
            Path.GetFullPath(file).StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)) + Path.DirectorySeparatorChar, OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    }

    /// <summary>Where Save starts for an untitled code map: the solution's folder, as the classic IDE does.</summary>
    internal string? CodeMapFolder => Solutions.Solution?.Directory;

    /// <summary>What a code map asks of the C# language host, in the protocol's records.</summary>
    private sealed class CodeMapHost(ShellHost shell) : ICodeMapHost
    {
        public async Task<CodeMapAnswer?> RequestAsync(string request, string? nodeId, string? relation, IReadOnlyList<CodeMapPosition>? positions, CancellationToken cancellationToken)
        {
            if (shell.Languages.RunningClient(CSharpLanguageId) is not { } client)
            {
                return null;
            }

            var symbols = positions?.Select(p => new CodeMapSymbol(new TextDocumentIdentifier(p.Uri), new Position(p.Line, p.Character))).ToArray();
            if (await client.CodeMapAsync(new CodeMapParams(request, nodeId, symbols, relation), cancellationToken).ConfigureAwait(true) is not { } result)
            {
                return null;
            }

            var nodes = result.Nodes.Select(n => new MapNode(n.Id, n.Label, n.Category)
            {
                Parent = n.Parent,
                HasChildren = n.HasChildren,
                External = n.External,
                Uri = n.Uri,
                Line = n.Range?.Start.Line ?? 0,
                Character = n.Range?.Start.Character ?? 0,
            }).ToList();
            var links = result.Links.Select(l => new MapLink(l.Source, l.TargetPath is { Length: > 0 } path ? path : [l.Target], l.Category, Math.Max(1, l.Count))).ToList();
            return new CodeMapAnswer(nodes, links);
        }

        public async Task<LayoutResult?> LayoutAsync(LayoutRequest request, CancellationToken cancellationToken)
        {
            if (shell.Languages.RunningClient(CSharpLanguageId) is not { } client)
            {
                return null;
            }

            var p = new GraphLayoutParams(
                [.. request.Nodes.Select(n => new GraphLayoutNode(n.Id, n.Width, n.Height, n.Parent))],
                [.. request.Links.Select(l => new GraphLayoutLink(l.Source, l.Target))],
                request.Direction);
            if (await client.GraphLayoutAsync(p, cancellationToken).ConfigureAwait(true) is not { } result)
            {
                return null;
            }

            var boxes = result.Nodes.ToDictionary(n => n.Id, n => new DgmlBounds(n.X, n.Y, n.Width, n.Height), StringComparer.Ordinal);
            var routes = new IReadOnlyList<(double X, double Y)>[request.Links.Count];
            Array.Fill(routes, []);
            foreach (var link in result.Links.Where(l => l.Index >= 0 && l.Index < routes.Length))
            {
                routes[link.Index] = [.. link.Points.Select(point => (point.X, point.Y))];
            }

            return new LayoutResult(boxes, routes);
        }

        public void OpenDeclaration(MapNode node)
        {
            if (node.Uri is { } uri && DocumentUris.ToPath(uri) is { } path)
            {
                _ = shell.OpenFileAsync(path, preview: false, new Position(node.Line, node.Character));
            }
        }
    }
}
