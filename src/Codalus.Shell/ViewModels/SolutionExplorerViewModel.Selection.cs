using Codalus.Shell.Infrastructure;
using Codalus.Workbench.Localization;
using Codalus.Workbench.Projects;

namespace Codalus.Shell.ViewModels;

/// <summary>
/// The Solution Explorer's selection (#1018): one row or several (Ctrl+click, Shift+click, Shift+arrows, Ctrl+A). Among
/// several, <see cref="Selected"/> is the one last clicked or moved to. Files and folders are opened, cut, copied,
/// deleted, excluded, included, ignored and dragged together, as in the classic IDE; every other command acts on one
/// item and isn't offered for several.
/// </summary>
public sealed partial class SolutionExplorerViewModel
{
    /// <summary><c>explorerItemKind</c> while several rows are selected.</summary>
    public const string MultipleKind = "multiple";

    /// <summary>Opening more files than this at once asks first.</summary>
    private const int ManyFiles = 20;

    /// <summary>How many of the files to delete the question names.</summary>
    private const int NamedFiles = 10;

    private IReadOnlyList<ExplorerRowViewModel> _selectedRows = [];
    private ExplorerRowViewModel? _selected;
    private int _changingRows;

    /// <summary>The selected row; among several, the one last clicked or moved to. Setting it selects that row only.</summary>
    public ExplorerRowViewModel? Selected
    {
        get => _selected;
        set => Select(value is null ? [] : [value], value);
    }

    /// <summary>The selected rows, in the tree's order.</summary>
    public IReadOnlyList<ExplorerRowViewModel> SelectedRows => _selectedRows;

    /// <summary>The selected row, when it's the only one: what a command that acts on one item takes.</summary>
    public ExplorerRowViewModel? SingleSelected => _selectedRows is [var only] ? only : null;

    /// <summary>The selected items' paths (those that have one), each once.</summary>
    public IReadOnlyList<string> SelectedPaths => [.. _selectedRows.Select(r => r.Node.Path).OfType<string>().Distinct(SolutionService.PathComparer)];

    /// <summary>
    /// Selects <paramref name="rows"/>, in the tree's order; <paramref name="primary"/>, when it's one of them, becomes
    /// <see cref="Selected"/> (else the one that was, or the last).
    /// </summary>
    public void Select(IReadOnlyList<ExplorerRowViewModel> rows, ExplorerRowViewModel? primary = null)
    {
        primary = rows.Count == 0 ? null
            : primary is not null && rows.Contains(primary) ? primary
            : _selected is not null && rows.Contains(_selected) ? _selected
            : rows[^1];
        var changed = !rows.SequenceEqual(_selectedRows);
        var primaryChanged = !ReferenceEquals(primary, _selected);
        if (!changed && !primaryChanged)
        {
            return;
        }

        _selectedRows = rows;
        _selected = primary;
        SetSelectionContext();
        if (primaryChanged)
        {
            OnPropertyChanged(nameof(Selected));
        }

        if (changed)
        {
            OnPropertyChanged(nameof(SelectedRows));
        }
    }

    /// <summary>
    /// The list's selection changed: the user's, unless the rows are changing, when the list drops those taken away and
    /// <see cref="ChangeRows"/> finds them again.
    /// </summary>
    internal void OnListSelection(IReadOnlyList<ExplorerRowViewModel> rows, ExplorerRowViewModel? focused)
    {
        if (_changingRows == 0)
        {
            Select(rows, focused);
        }
    }

    /// <summary>
    /// Selects the rows beside the selected one that the same commands act on (Ctrl+A): the files and folders of a file's
    /// or folder's folder, else the rows of its kind.
    /// </summary>
    public void SelectSiblings()
    {
        if (_selected is not { } selected || Rows.IndexOf(selected) is not (>= 0 and var at))
        {
            return;
        }

        var start = at;
        while (start > 0 && Rows[start - 1].Depth >= selected.Depth)
        {
            start--;
        }

        static bool IsFile(ExplorerRowViewModel row) => row.Node.Kind is ExplorerNodeKind.File or ExplorerNodeKind.Folder;
        var siblings = new List<ExplorerRowViewModel>();
        for (var i = start; i < Rows.Count && Rows[i].Depth >= selected.Depth; i++)
        {
            if (Rows[i].Depth == selected.Depth && (IsFile(selected) ? IsFile(Rows[i]) : Rows[i].Node.Kind == selected.Node.Kind))
            {
                siblings.Add(Rows[i]);
            }
        }

        Select(siblings, selected);
    }

    /// <summary>
    /// Changes <see cref="Rows"/> and keeps the selection: a selected row made again is found by its node's id, and one
    /// that is gone (or hidden) is no longer selected. Returns whether the selection changed.
    /// </summary>
    private bool ChangeRows(Action change)
    {
        var (before, primary) = (_selectedRows, _selected);
        _changingRows++;
        try
        {
            change();
        }
        finally
        {
            _changingRows--;
        }

        if (before.Count == 0)
        {
            return false;
        }

        // The rows that stayed, then those made again. (Two projects can share a folder, whose rows have the same id.)
        var selected = before.ToHashSet(ReferenceEqualityComparer.Instance);
        var ids = before.Select(r => r.Id).ToHashSet(StringComparer.Ordinal);
        ids.ExceptWith(Rows.Where(selected.Contains).Select(r => r.Id));
        List<ExplorerRowViewModel> rows = [.. Rows.Where(r => selected.Contains(r) || ids.Remove(r.Id))];
        Select(rows, rows.FirstOrDefault(r => ReferenceEquals(r, primary)) ?? rows.FirstOrDefault(r => r.Id == primary?.Id));
        return !ReferenceEquals(before, _selectedRows) || !ReferenceEquals(primary, _selected);
    }

    // ------------------------------------------------------------------ what several items have in common

    private void SetItemsContext()
    {
        var several = _selectedRows.Count > 1;
        _shell.Workbench.Context.Set("explorerItemsAreFiles", several && _selectedRows.All(r => IsEditableFile(r.Node)));
        _shell.Workbench.Context.Set("explorerItemsShareFolder", several && SharedFolder() is not null);
        _shell.Workbench.Context.Set("explorerItemsHavePath", several && _selectedRows.All(r => r.Node is { Path: not null } node && !IsPackage(node)));
        _shell.Workbench.Context.Set("explorerItemsInProject", several && !IsFolderView && _selectedRows.All(r => IsInProject(r.Node)));
        _shell.Workbench.Context.Set("explorerItemsExcluded", several && _selectedRows.All(r => r.Node is { IsExcluded: true, Path: not null, ProjectPath: not null }));
    }

    /// <summary>A file or folder of its own that can be cut, copied and deleted: not a linked file, whose file is elsewhere.</summary>
    private static bool IsEditableFile(ExplorerNode node) => node is { Kind: ExplorerNodeKind.File or ExplorerNodeKind.Folder, Path: not null, IsLinked: false };

    /// <summary>A file or folder that is part of its project (not the project's own file).</summary>
    private static bool IsInProject(ExplorerNode node) =>
        node is { Kind: ExplorerNodeKind.File or ExplorerNodeKind.Folder, Path: { } path, ProjectPath: not null, IsExcluded: false } && !SolutionTree.IsProjectFile(path);

    /// <summary>The folder every selected file and folder is in, when it's the same one.</summary>
    private string? SharedFolder()
    {
        if (_selectedRows.Count == 0 || !_selectedRows.All(r => IsEditableFile(r.Node)))
        {
            return null;
        }

        var folders = _selectedRows.Select(r => FolderOf(r.Node.Path!)).Distinct(SolutionService.PathComparer).Take(2).ToList();
        return folders is [{ } folder] ? folder : null;
    }

    private static string? FolderOf(string path) => System.IO.Path.GetDirectoryName(System.IO.Path.TrimEndingDirectorySeparator(path));

    /// <summary>
    /// The paths of the selected files and folders to cut, copy or delete, without those in a folder that is selected too
    /// (they go with it); none when something else is selected with them.
    /// </summary>
    private List<string> EditableFiles() =>
        _selectedRows.All(r => IsEditableFile(r.Node)) ? Topmost([.. _selectedRows.Select(r => r.Node)]).ConvertAll(n => n.Path!) : [];

    /// <summary><paramref name="nodes"/> without those in a folder among them, and each path once. A linked file isn't in the folder it shows in.</summary>
    internal static List<ExplorerNode> Topmost(IReadOnlyList<ExplorerNode> nodes)
    {
        var folders = nodes.Where(n => n is { Kind: ExplorerNodeKind.Folder, Path: not null }).Select(n => System.IO.Path.TrimEndingDirectorySeparator(n.Path!)).ToHashSet(SolutionService.PathComparer);
        bool InOne(string path)
        {
            for (var folder = FolderOf(path); folder is not null; folder = System.IO.Path.GetDirectoryName(folder))
            {
                if (folders.Contains(folder))
                {
                    return true;
                }
            }

            return false;
        }

        return [.. nodes.Where(n => n.Path is not null && (n.IsLinked || !InOne(n.Path))).DistinctBy(n => (n.Path!, n.IsLinked ? n.ProjectPath : null), s_pathAndLink)];
    }

    private static readonly IEqualityComparer<(string Path, string? Project)> s_pathAndLink = EqualityComparer<(string Path, string? Project)>.Create(
        (a, b) => SolutionService.PathComparer.Equals(a.Path, b.Path) && SolutionService.PathComparer.Equals(a.Project, b.Project),
        x => SolutionService.PathComparer.GetHashCode(x.Path));

    // ------------------------------------------------------------------ operations on several items

    /// <summary>
    /// The nodes a drag that starts on <paramref name="node"/> takes: every selected one when it's among them, else itself.
    /// None when one of them can't be dragged: only files and folders can.
    /// </summary>
    public IReadOnlyList<ExplorerNode> DraggedWith(ExplorerNode node)
    {
        IReadOnlyList<ExplorerNode> nodes = _selectedRows.Any(r => r.Id == node.Id) ? [.. _selectedRows.Select(r => r.Node)] : [node];
        return nodes.All(n => n is { Kind: ExplorerNodeKind.File or ExplorerNodeKind.Folder, Path: not null }) ? Topmost(nodes) : [];
    }

    /// <summary>Enter: opens the selected item (<see cref="ActivateAsync"/>), or every selected file. Many are asked about first.</summary>
    public async Task ActivateSelectedAsync()
    {
        if (SingleSelected is { } only)
        {
            await ActivateAsync(only).ConfigureAwait(true);
            return;
        }

        var files = _selectedRows.Where(r => r.Node is { Kind: ExplorerNodeKind.File or ExplorerNodeKind.SolutionItem or ExplorerNodeKind.Scratch or ExplorerNodeKind.AgentRule, Path: not null })
            .Select(r => r.Node.Path!).Distinct(SolutionService.PathComparer).ToList();
        if (files.Count > ManyFiles && !await _shell.Dialogs.ConfirmAsync(
            Localizer.Get("msg.solutionExplorerViewModel.openFiles", "Open Files"),
            Localizer.Format("msg.solutionExplorerViewModel.openAllFiles", "Open all {0} selected files?", files.Count),
            Localizer.Get("msg.solutionExplorerViewModel.open", "Open")).ConfigureAwait(true))
        {
            return;
        }

        foreach (var file in files)
        {
            await _shell.OpenFileAsync(file).ConfigureAwait(true);
        }
    }

    /// <summary>Delete with several files and folders selected: one question that names them, and one move to the trash.</summary>
    private async Task DeleteSelectedFilesAsync()
    {
        if (EditableFiles() is not { Count: > 0 } paths)
        {
            return;
        }

        var names = string.Join('\n', paths.Take(NamedFiles).Select(Display));
        if (paths.Count > NamedFiles)
        {
            names += "\n" + Localizer.Format("msg.solutionExplorerViewModel.andMore", "and {0} more", paths.Count - NamedFiles);
        }

        var question = paths is [var one]
            ? Localizer.Format("msg.solutionExplorerViewModel.moveToThe", "Move '{0}' to the {1}?", System.IO.Path.GetFileName(System.IO.Path.TrimEndingDirectorySeparator(one)), TrashName)
            : Localizer.Format("msg.solutionExplorerViewModel.moveItemsToThe", "Move these {0} items to the {1}?", paths.Count, TrashName) + "\n\n" + names;
        var title = Localizer.Get("msg.solutionExplorerViewModel.delete", "Delete");
        if (await _shell.Dialogs.ConfirmAsync(title, question, title, danger: true).ConfigureAwait(true))
        {
            await TryAsync(() => _shell.Solutions.DeleteAsync(paths, CancellationToken.None)).ConfigureAwait(true);
        }
    }

    /// <summary>The selected files and folders of each project that Exclude From Project takes out (a linked file loses its link).</summary>
    public IReadOnlyList<IGrouping<string, string>> ItemsToExclude() =>
        !IsFolderView && _selectedRows.All(r => IsInProject(r.Node)) ? ByProject() : [];

    /// <summary>The selected files and folders on disk that Include In Project adds to each project.</summary>
    public IReadOnlyList<IGrouping<string, string>> ItemsToInclude() =>
        _selectedRows.All(r => r.Node is { IsExcluded: true, Path: not null, ProjectPath: not null }) ? ByProject() : [];

    private List<IGrouping<string, string>> ByProject() =>
        [.. _selectedRows.GroupBy(r => r.Node.ProjectPath!, SolutionService.PathComparer)
            .SelectMany(g => Topmost([.. g.Select(r => r.Node)]).Select(n => (Project: g.Key, Path: n.Path!)))
            .GroupBy(x => x.Project, x => x.Path, SolutionService.PathComparer)];
}
