using System.Collections.ObjectModel;
using Avalonia;
using Codalus.Projects.Protocol;
using Codalus.Rpc;
using Codalus.Shell.Infrastructure;
using Codalus.Workbench.Git;
using Codalus.Workbench.Projects;
using Codalus.Workbench.Localization;

namespace Codalus.Shell.ViewModels;

/// <summary>One visible line of the Solution Explorer (the tree is flattened so the list can virtualize).</summary>
public sealed class ExplorerRowViewModel(ExplorerNode node, int depth, bool expanded, Func<string, ProjectInfo?>? project = null, Func<string, GitFileState>? git = null) : ObservableObject, ITreeRow
{
    private readonly Func<string, ProjectInfo?> _project = project ?? (_ => null);
    private readonly Func<string, GitFileState>? _git = git;
    private ExplorerNode _node = node;
    private bool _isExpanded = expanded;
    private bool _isStartup;
    private GitFileState _gitState = GitStateOf(node, git);

    public ExplorerNode Node
    {
        get => _node;
        set
        {
            if (SetField(ref _node, value))
            {
                _gitState = GitStateOf(value, _git);
                OnPropertyChanged(nameof(GitState));
                OnPropertyChanged(nameof(GitGlyph));
                OnPropertyChanged(nameof(Name));
                OnPropertyChanged(nameof(Detail));
                OnPropertyChanged(nameof(HasDetail));
                OnPropertyChanged(nameof(Source));
                OnPropertyChanged(nameof(HasSource));
                OnPropertyChanged(nameof(ToolTip));
                OnPropertyChanged(nameof(Icon));
                OnPropertyChanged(nameof(IsWarning));
                OnPropertyChanged(nameof(IsLinked));
                OnPropertyChanged(nameof(IsExcluded));
                OnPropertyChanged(nameof(IsDimmed));
                OnPropertyChanged(nameof(HasChildren));
                OnPropertyChanged(nameof(Chevron));
                OnPropertyChanged(nameof(AccessibleName));
            }
        }
    }

    public string Id => _node.Id;

    public int Depth { get; } = depth;

    public Thickness Indent => new(4 + (Depth * TreeMetrics.IndentPerLevel), 0, 0, 0);

    public string Name => _node.Name;

    public string? Detail => _node.Detail;

    public bool HasDetail => _node.Detail is not null;

    /// <summary>What brings a transitive package in, at the row's right edge.</summary>
    public string? Source => _node.Source;

    public bool HasSource => _node.Source is not null;

    /// <summary>
    /// The row's tooltip: the node's own text, the path, or for a message (a project's reason it can't build, M43a) its whole text, which
    /// trims in a narrow pane (M34g). A file with a source control glyph says what it means on a second line (#357).
    /// </summary>
    public string? ToolTip => _node.Tip ?? (_node.Path is { } path
        ? string.Join('\n', new[] { path, GitDescription(_gitState), AgentMarkTip }.OfType<string>())
        : _node.Kind == ExplorerNodeKind.Message ? _node.Name : null);

    /// <summary>
    /// The source control state of the row's file (#357): a file's or solution item's, a project's project file and the
    /// solution's file. Folders, dependencies and members have none.
    /// </summary>
    public GitFileState GitState => _gitState;

    /// <summary>
    /// The classic IDE's source control glyph, left of the row's icon (#357): a lock on a committed file, a check mark on
    /// a changed one, a plus on a new one and an exclamation mark on a conflict; none outside a repository or when ignored.
    /// </summary>
    public string? GitGlyph => _gitState switch
    {
        GitFileState.Unchanged => "git-unchanged",
        GitFileState.Modified => "git-modified",
        GitFileState.Added => "git-added",
        GitFileState.Conflict => "git-conflict",
        _ => null,
    };

    /// <summary>Reads the row's source control state again (the repository's status changed).</summary>
    public void RefreshGit()
    {
        var state = GitStateOf(_node, _git);
        if (state != _gitState)
        {
            _gitState = state;
            OnPropertyChanged(nameof(GitState));
            OnPropertyChanged(nameof(GitGlyph));
            OnPropertyChanged(nameof(ToolTip));
            OnPropertyChanged(nameof(AccessibleName));
        }
    }

    private Codalus.Workbench.Ai.Activity.AgentFileMark? _agentMark;

    /// <summary>
    /// What a running agent did to the row's file (M91); a collapsed folder's or project's is the strongest of the files
    /// in it, so an agent's work shows without opening every folder.
    /// </summary>
    public Codalus.Workbench.Ai.Activity.AgentFileMark? AgentMark
    {
        get => _agentMark;
        set
        {
            if (SetField(ref _agentMark, value))
            {
                OnPropertyChanged(nameof(AgentMarkIcon));
                OnPropertyChanged(nameof(ToolTip));
                OnPropertyChanged(nameof(AccessibleName));
            }
        }
    }

    public string? AgentMarkIcon => Controls.AgentMarks.Icon(_agentMark);

    private string? AgentMarkTip => Controls.AgentMarks.Describe(_agentMark);

    private static GitFileState GitStateOf(ExplorerNode node, Func<string, GitFileState>? git) =>
        git is not null && node is { Path: { } path, Kind: ExplorerNodeKind.File or ExplorerNodeKind.SolutionItem or ExplorerNodeKind.AgentRule or ExplorerNodeKind.Project or ExplorerNodeKind.Solution }
            && !(node.Kind == ExplorerNodeKind.Solution && !IsSolutionFile(path))
            ? git(path)
            : GitFileState.None;

    /// <summary>A solution's file: in folder mode the solution's path is its folder, which has no glyph.</summary>
    private static bool IsSolutionFile(string path) =>
        System.IO.Path.GetExtension(path) is { Length: > 0 } extension
        && (extension.Equals(".sln", StringComparison.OrdinalIgnoreCase) || extension.Equals(".slnx", StringComparison.OrdinalIgnoreCase) || extension.Equals(".slnf", StringComparison.OrdinalIgnoreCase));

    private static string? GitDescription(GitFileState state) => state switch
    {
        GitFileState.Unchanged => Localizer.Get("msg.solutionExplorerViewModel.gitUnchanged", "Committed, unchanged"),
        GitFileState.Modified => Localizer.Get("msg.solutionExplorerViewModel.gitModified", "Changed"),
        GitFileState.Added => Localizer.Get("msg.solutionExplorerViewModel.gitAdded", "New, not committed"),
        GitFileState.Conflict => Localizer.Get("msg.solutionExplorerViewModel.gitConflict", "Conflict"),
        _ => null,
    };

    /// <summary>File-type, folder and project icons (M34a, <see cref="Controls.FileIcons"/>); folders open when expanded.</summary>
    public string Icon => Controls.FileIcons.ForNode(_node, _isExpanded, _project);

    public bool IsWarning => _node.IsWarning;

    public bool IsLinked => _node.IsLinked;

    public bool IsUnloaded => _node.IsUnloaded;

    /// <summary>Show All Files: on disk, not in the project (ADR 0033).</summary>
    public bool IsExcluded => _node.IsExcluded;

    /// <summary>
    /// Shown dimmed: an unloaded project, a file that isn't in the project, or in the folder view and Show All Files a folder
    /// listed only when it's expanded (node_modules, .vs, .idea) with what is in it, and a listing's cut row (M57).
    /// </summary>
    public bool IsDimmed => _node.IsUnloaded || _node.IsExcluded || _node.IsMuted;

    public bool HasChildren => _node.Children.Count > 0;

    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (SetField(ref _isExpanded, value))
            {
                OnPropertyChanged(nameof(Icon));
                OnPropertyChanged(nameof(Chevron));
            }
        }
    }

    /// <summary>The startup project's row (shown in bold).</summary>
    public bool IsStartup
    {
        get => _isStartup;
        set => SetField(ref _isStartup, value);
    }

    public string? Chevron => HasChildren ? (_isExpanded ? "chevron-down" : "chevron-right") : null;

    /// <summary>
    /// The row's name for a screen reader: its expansion, level and place are its tree item's (<see cref="Views.TreeRowsList"/>,
    /// M57), not words in its name.
    /// </summary>
    public string AccessibleName
    {
        get
        {
            var detail = (_node.Detail is { } d ? " " + d : string.Empty) + (_node.Source is { } source ? ", " + Localizer.Format("packageOrigins.from", "from {0}", source) : string.Empty);
            var warning = _node.IsWarning ? ", " + Localizer.Get("msg.solutionExplorerViewModel.nameWarning", "warning") : string.Empty;
            var excluded = _node.IsExcluded ? ", " + Localizer.Get("msg.solutionExplorerViewModel.nameNotInProject", "not in the project") : string.Empty;
            var git = GitDescription(_gitState) is { } state ? ", " + state : string.Empty;
            return $"{_node.Name}{detail}{warning}{excluded}{git}{(AgentMarkTip is { } agent ? ", " + agent : string.Empty)}";
        }
    }
}

/// <summary>
/// The Solution Explorer. The tree is rebuilt from the build host's model (<see cref="SolutionTree"/>) and shown as
/// a flattened list; expansion and selection survive rebuilds by node id. Operations act on the selected rows: several
/// files and folders are opened, cut, copied, deleted, excluded, included or dragged together
/// (SolutionExplorerViewModel.Selection.cs); the rest act on one item.
/// Show All Files adds the files on disk that aren't items (ADR 0033), and in folder mode the folder view shows the
/// folder as it is on disk, each folder listed once it's expanded (M57). (Open documents whose files were deleted are flagged in their tabs.)
/// </summary>
#pragma warning disable CA1001 // The disk listings' token sources are only cancelled (a newer listing, Show All Files off, the solution closed), never waited on: no handle to free.
public sealed partial class SolutionExplorerViewModel : ObservableObject
#pragma warning restore CA1001
{
    public const string ToolWindowId = "solutionExplorer";

    private readonly ShellHost _shell;
    private readonly HashSet<string> _expanded = new(StringComparer.Ordinal);
    private readonly HashSet<string> _seen = new(StringComparer.Ordinal);
    private ExplorerNode? _root;
    private int _refreshQueued; // set from the model's events, which come on any thread
    private string? _pendingReveal;
    private (IReadOnlyList<string> Paths, bool Cut)? _clipboard;
    private string? _startupProject;
    private string _filter = string.Empty;
    private bool _showAllFiles;
    private string? _folderViewOf; // the solution (or folder) shown in its File System view: another one opened starts in its own

    // Both listings of the disk below start from one posted job (QueueDiskLoad).
    private bool _diskQueued;

    // Show All Files: each loaded project's files on disk, down to the folders its listing went into (see LoadProjectsAsync).
    private readonly Dictionary<string, IReadOnlyList<DirectoryEntry>> _disk = new(SolutionService.PathComparer);
    private readonly Dictionary<string, IReadOnlySet<string>> _diskFolders = new(SolutionService.PathComparer);
    private readonly HashSet<string> _diskQueue = new(SolutionService.PathComparer);
    private bool _diskQueueAll;
    private HashSet<string>? _diskBatch; // the projects of the batch on its way: one at a time, the queue waits for it
    private int _diskGeneration; // Show All Files went off or the solution closed: the batch on its way is stale
    private CancellationTokenSource _diskCancellation = new();
    private string? _syncWhenListed; // Sync with Active Document's file, once the listings that can bring it have come

    // The folder view (see LoadFoldersAsync): each listed folder's own listing, one level, by folder. The workspace folder
    // and the expanded folders are listed; a collapsed folder keeps its last listing until the workspace closes.
    private readonly Dictionary<string, FolderListing> _folders = new(SolutionService.PathComparer);

    /// <summary>Changes with every write of <see cref="_folders"/>: the folder view's tree is built again only then.</summary>
    private int _foldersVersion;

    /// <summary>The folder view's last tree, with the solution, listings and language it was built from.</summary>
    private (SolutionInfo Solution, int Folders, string Language, ExplorerNode Root)? _folderViewMemo;
    private readonly HashSet<string> _folderQueue = new(SolutionService.PathComparer);
    private HashSet<string>? _folderBatch; // the folders of the batch on its way: one at a time, the queue waits for it
    private int _folderGeneration; // the workspace closed or the solution view shown: the batch on its way is stale
    private CancellationTokenSource _folderCancellation = new();
    private string? _folderRoot; // the workspace folder the listings are of
    private readonly HashSet<FolderListing> _folderStandIns = new(ReferenceEqualityComparer.Instance); // a failed listing's empty one
    private bool _rootIsFolderView;

    // The search box's listing of the whole workspace folder, kept while the box has text (see LoadFolderSearchAsync).
    private Dictionary<string, FolderListing>? _folderSearch;
    private int _folderSearchGeneration;
    private bool _folderSearchLoading;

    // The search's rows (every match with its folders) while they're shown, and the folders collapsed in them: every one
    // starts expanded, and what the user collapses or expands there is dropped as the search changes, so clearing it puts
    // the tree back as it was, as in the branch picker. A collapse searched again and showed every folder expanded.
    private List<(ExplorerNode Node, int Depth)>? _searchRows;
    private string? _searchRowsFor;
    private readonly HashSet<string> _searchCollapsed = new(StringComparer.Ordinal);

    /// <summary>What the build host knows about a project (its icon: test, web, library…).</summary>
    private ProjectInfo? ProjectInfoOf(string path) => _shell.Solutions?.Projects.GetValueOrDefault(path);

    // The source control glyphs' states (#357), once the shell's git has started; a change refreshes the rows, once per post.
    private GitFileStates? _gitStates;
    private int _gitRefreshQueued;

    private GitFileState GitStateOf(string path) => _gitStates?.StateOf(path) ?? GitFileState.None;

    /// <summary>
    /// Shows the classic IDE's source control glyphs left of the rows' icons (#357) from <paramref name="states"/>, and
    /// refreshes them as the repository's status changes.
    /// </summary>
    internal void AttachGit(GitFileStates states)
    {
        _gitStates = states;
        states.Changed += (_, _) =>
        {
            if (Interlocked.Exchange(ref _gitRefreshQueued, 1) == 0)
            {
                Avalonia.Threading.Dispatcher.UIThread.Post(RefreshGit);
            }
        };
        RefreshGit();
    }

    private bool _showsGitGlyphs;

    /// <summary>
    /// Whether the rows keep a column for the source control glyphs left of their icons (#357): while the workspace is
    /// in a repository and the glyphs are on, for every row, so a folder's icon lines up with its files', as the classic
    /// IDE's state column does.
    /// </summary>
    public bool ShowsGitGlyphs
    {
        get => _showsGitGlyphs;
        private set => SetField(ref _showsGitGlyphs, value);
    }

    private void RefreshGit()
    {
        Volatile.Write(ref _gitRefreshQueued, 0);
        ShowsGitGlyphs = _gitStates?.HasRepositories == true;
        foreach (var row in Rows)
        {
            row.RefreshGit();
        }
    }

    // The files the running agents read and changed (M91), and whether a row shows one of them.
    private IReadOnlyDictionary<string, Codalus.Workbench.Ai.Activity.AgentFileMark> _agentMarks = new Dictionary<string, Codalus.Workbench.Ai.Activity.AgentFileMark>();
    private bool _marksRows;

    /// <summary>Marks the rows of the files running agents read and changed.</summary>
    internal void ShowAgentMarks(IReadOnlyDictionary<string, Codalus.Workbench.Ai.Activity.AgentFileMark> marks)
    {
        _agentMarks = marks;
        MarkAgentRows();
    }

    private void MarkAgentRows()
    {
        if (_agentMarks.Count == 0 && !_marksRows)
        {
            return;
        }

        _marksRows = _agentMarks.Count > 0;
        foreach (var row in Rows)
        {
            row.AgentMark = AgentMarkOf(row);
        }
    }

    private Codalus.Workbench.Ai.Activity.AgentFileMark? AgentMarkOf(ExplorerRowViewModel row)
    {
        if (row.Node.Path is not { } path || _agentMarks.Count == 0 || row.Node.Kind is ExplorerNodeKind.Member or ExplorerNodeKind.GeneratedFile)
        {
            return null;
        }

        if (_agentMarks.TryGetValue(path, out var own))
        {
            return own;
        }

        // A collapsed row that holds files: a folder's path, or its project's or solution's folder.
        if (row.IsExpanded || !row.HasChildren || row.Node.Kind is not (ExplorerNodeKind.Folder or ExplorerNodeKind.Project or ExplorerNodeKind.Solution))
        {
            return null;
        }

        var folder = System.IO.Path.TrimEndingDirectorySeparator(row.Node.Kind == ExplorerNodeKind.Folder || Directory.Exists(path) ? path : System.IO.Path.GetDirectoryName(path) ?? path) + System.IO.Path.DirectorySeparatorChar;
        Codalus.Workbench.Ai.Activity.AgentFileMark? strongest = null;
        var comparison = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        foreach (var (file, mark) in _agentMarks)
        {
            if (file.StartsWith(folder, comparison) && (strongest is null || mark > strongest))
            {
                strongest = mark;
            }
        }

        return strongest;
    }

    public SolutionExplorerViewModel(ShellHost shell)
    {
        _shell = shell;
        Rows.CollectionChanged += (_, _) => MarkAgentRows();
        var solutions = shell.Solutions;
        solutions.SolutionChanged += (_, _) => QueueRefresh();
        solutions.ProjectChanged += (_, _) => QueueRefresh();
        shell.Workbench.Settings.Changed += (_, e) =>
        {
            if (e.Affects(ShowMembersSetting))
            {
                Avalonia.Threading.Dispatcher.UIThread.Post(Refresh);
            }

            if (e.Affects(TrackActiveItemSetting))
            {
                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    OnPropertyChanged(nameof(TrackActiveItem));
                    OnActiveDocumentChanged();
                });
            }
        };
        solutions.CompilerInputsChanged += (_, inputs) =>
        {
            QueueRefresh();
            Avalonia.Threading.Dispatcher.UIThread.Post(() => OnFrameworkInputsOutdated(inputs));
        };
        solutions.SolutionChanged += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(OnSolutionChangedForDisk);
        solutions.HostRestarted += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(OnHostRestarted);
        solutions.ProjectChanged += (_, project) => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            // An evaluation can change the folders that hold the project's items: its folder is listed again (and only its).
            if (_showAllFiles)
            {
                QueueDiskRefresh([project.Path]);
            }
        });
        ShowAllFilesCommand = new RelayCommand(() => ShowAllFiles = !ShowAllFiles);
        OpenSolutionCommand = new RelayCommand(() => shell.Run("workbench.openSolution"));
        HomeCommand = new RelayCommand(Home);
        SyncCommand = new RelayCommand(SyncWithActiveDocument);
        CollapseAllCommand = new RelayCommand(CollapseAll);
        PropertiesCommand = new RelayCommand(() => shell.Run("project.properties"));
        Refresh();
    }

    /// <summary>The visible rows. Changes are applied as ranges, one event each (see <see cref="Apply"/>).</summary>
    public ResettableCollection<ExplorerRowViewModel> Rows { get; } = [];

    public RelayCommand OpenSolutionCommand { get; }

    public RelayCommand HomeCommand { get; }

    public RelayCommand SyncCommand { get; }

    public RelayCommand CollapseAllCommand { get; }

    public RelayCommand PropertiesCommand { get; }

    public RelayCommand ShowAllFilesCommand { get; }

    /// <summary>
    /// Show All Files: files and folders on disk that aren't in their project show dimmed (ADR 0033). A folder that isn't in
    /// its project shows at once, and what is in it once it's expanded, as the classic IDE's does (M56).
    /// </summary>
    public bool ShowAllFiles
    {
        get => _showAllFiles;
        set
        {
            if (SetField(ref _showAllFiles, value))
            {
                _shell.Workbench.Context.Set("explorerShowAllFiles", value);
                if (value)
                {
                    QueueDiskRefresh(projects: null);
                }
                else
                {
                    ForgetListings();
                    Refresh();
                }
            }
        }
    }

    /// <summary>
    /// The File System view (the folder view: the files on disk in the workspace folder), as opposed to the Solution view
    /// (the projects); of an open solution as of an opened folder (ADR 0033).
    /// </summary>
    public bool IsFolderView => _folderViewOf is { } of && _shell.Solutions.Solution is { } solution && SolutionService.PathComparer.Equals(solution.Path, of);

    /// <summary>The toolbar's switch: 0 the Solution view, 1 the File System view.</summary>
    public int ViewIndex
    {
        get => IsFolderView ? 1 : 0;
        set
        {
            if (value is 0 or 1 && value != ViewIndex)
            {
                SetFolderView(value == 1);
            }
        }
    }

    public void SetFolderView(bool folderView)
    {
        _folderViewOf = folderView ? _shell.Solutions.Solution?.Path : null;
        _shell.Workbench.Context.Set("explorerFolderView", IsFolderView);
        OnPropertyChanged(nameof(IsFolderView));
        OnPropertyChanged(nameof(ViewIndex));
        if (IsFolderView)
        {
            QueueShownFolders();
        }
        else
        {
            StopFolderListings(); // what the batch on its way brings is stale; the listings stay for the folder view's return
            Refresh();
        }

        OnActiveDocumentChanged(); // Track Active Item: the document's row in the view now shown
    }

    private void OnSolutionChangedForDisk()
    {
        OnPropertyChanged(nameof(IsFolderView));
        OnPropertyChanged(nameof(ViewIndex));
        _shell.Workbench.Context.Set("folderMode", _shell.Solutions.Solution?.IsFolder == true);
        _shell.Workbench.Context.Set("explorerFolderView", IsFolderView);
        if (_shell.Solutions.Solution is not { } solution)
        {
            ForgetListings();
            ForgetFolderListings();
            _folderViewOf = null;
            _analyzersFound.Clear();
            ForgetFrameworks(null);
            return;
        }

        // The projects the solution lost lose their listings (and what a batch on its way brings for them); the ones it
        // gained are listed once they've loaded.
        var projects = solution.Projects.Select(p => p.Path).ToHashSet(SolutionService.PathComparer);
        ForgetFrameworks(projects);
        foreach (var gone in _diskFolders.Keys.Where(p => !projects.Contains(p)).ToList())
        {
            _disk.Remove(gone);
            _diskFolders.Remove(gone);
        }

        // The folder view lists nothing again for a new set of projects (Load Project), whose marks come with the tree's
        // build the solution's change queues; another workspace folder starts over.
        if (IsFolderView && !SolutionService.PathComparer.Equals(_folderRoot, System.IO.Path.TrimEndingDirectorySeparator(solution.Directory)))
        {
            QueueShownFolders();
        }
    }

    /// <summary>
    /// The build host restarted and opened the workspace folder again: the same folder, so its change lists nothing. What
    /// changed on disk while the build host was down went unseen, and a listing that failed meanwhile left its folder empty,
    /// with no chevron to expand it again by. The failed listings' stand-ins go (their folders show "Loading…" and are
    /// listed once they're shown), and every folder listed and shown is listed again, as for a rescan. Nothing listed the
    /// folder view again until a file changed in the folder concerned (M57). (Show All Files lists each project again as it
    /// loads.)
    /// </summary>
    private void OnHostRestarted()
    {
        foreach (var folder in _folders.Where(f => _folderStandIns.Contains(f.Value)).Select(f => f.Key).ToList())
        {
            _folders.Remove(folder);
            _foldersVersion++;
        }

        _folderStandIns.Clear();
        if (IsFolderView)
        {
            QueueFolderListings([.. _folders.Keys.Where(IsShownFolder)]);
            QueueShownFolders();
        }
    }

    /// <summary>
    /// Folders changed on disk (the build host's watcher, which leaves out bin and obj): the folder view lists again the
    /// folders listed and shown among them, and Show All Files the projects whose folders hold them; with
    /// <paramref name="rescan"/> (the watcher dropped events, and reports only the folders it watches), every folder listed
    /// and shown, and every project.
    /// </summary>
    public void OnFilesChanged(IReadOnlyList<string> directories, bool rescan = false)
    {
        if (IsFolderView)
        {
            // A folder not listed, or collapsed, isn't listed again: it is once it's expanded. One whose first listing is on
            // its way is, with the next batch: that listing may be older than the change (M57).
            QueueFolderListings(rescan
                ? [.. ListedOrListingFolders().Where(IsShownFolder)]
                : [.. directories.Select(System.IO.Path.TrimEndingDirectorySeparator).Where(d => (_folders.ContainsKey(d) || IsFolderListing(d)) && IsShownFolder(d))]);
        }

        if (_showAllFiles)
        {
            QueueDiskRefresh(rescan ? null : ProjectsHolding(_shell.Solutions.Projects.Keys, directories));
        }
    }

    /// <summary>
    /// A build finished (of <paramref name="project"/> and the projects it references; null: of the solution): Show All
    /// Files lists them again, and the analyzers the build host marked missing are looked for again.
    /// </summary>
    public void OnBuildFinished(string? project)
    {
        RefreshDisk(project);
        FindMissingAnalyzers();
        RefreshFrameworksAfterBuild();
    }

    /// <summary>
    /// Lists the disk again, when Show All Files or the folder view needs it, after a build of <paramref name="project"/>
    /// (with the projects it references, built first; null: of every project). The folder view lists again the folders
    /// listed and shown that the watcher leaves out (bin, obj, .vs, .idea, .codalus, and what is in them) and the built
    /// projects' folders, which a build's new bin or obj changes unseen, as Show All Files lists the projects (M57).
    /// TODO(issue): a build outside the IDE (a terminal's, a task's) lists none of them again, here as in Show All Files.
    /// </summary>
    public void RefreshDisk(string? project = null)
    {
        if (IsFolderView)
        {
            IEnumerable<string> projects = project is null ? _shell.Solutions.Projects.Keys : WithReferences(_shell.Solutions.Projects, project);
            var built = projects.Select(p => System.IO.Path.GetDirectoryName(p)!).ToHashSet(SolutionService.PathComparer);
            QueueFolderListings([.. ListedOrListingFolders().Where(f => IsShownFolder(f) && (built.Contains(f) || IsUnwatched(f)))]);
        }

        if (_showAllFiles)
        {
            QueueDiskRefresh(project is null ? null : WithReferences(_shell.Solutions.Projects, project));
        }
    }

    /// <summary>The projects whose folders hold any of <paramref name="directories"/>.</summary>
    internal static HashSet<string> ProjectsHolding(IEnumerable<string> projects, IReadOnlyList<string> directories)
    {
        var byFolder = projects.ToLookup(p => System.IO.Path.GetDirectoryName(p)!, SolutionService.PathComparer);
        var holding = new HashSet<string>(SolutionService.PathComparer);
        foreach (var directory in directories)
        {
            for (var folder = System.IO.Path.TrimEndingDirectorySeparator(directory); !string.IsNullOrEmpty(folder); folder = System.IO.Path.GetDirectoryName(folder))
            {
                holding.UnionWith(byFolder[folder]);
            }
        }

        return holding;
    }

    /// <summary><paramref name="project"/> and the projects it references, directly or not.</summary>
    internal static HashSet<string> WithReferences(IReadOnlyDictionary<string, ProjectInfo> projects, string project)
    {
        var built = new HashSet<string>(SolutionService.PathComparer);
        var pending = new Stack<string>([project]);
        while (pending.TryPop(out var next))
        {
            if (built.Add(next) && projects.TryGetValue(next, out var info))
            {
                foreach (var reference in info.References)
                {
                    if (reference is { Kind: ReferenceKinds.Project, Path: { } path })
                    {
                        pending.Push(path);
                    }
                }
            }
        }

        return built;
    }

    /// <summary>Queues listings of the projects' folders (null: every loaded project's).</summary>
    private void QueueDiskRefresh(IEnumerable<string>? projects)
    {
        if (projects is null)
        {
            _diskQueueAll = true;
        }
        else
        {
            _diskQueue.UnionWith(projects);
        }

        QueueDiskLoad();
    }

    /// <summary>Queues listings of folders (the folder view).</summary>
    private void QueueFolderListings(IReadOnlyCollection<string> folders)
    {
        var queued = false;
        foreach (var folder in folders)
        {
            queued |= _folderQueue.Add(folder);
        }

        if (queued)
        {
            QueueDiskLoad();
        }
    }

    /// <summary>
    /// Queues listings of the folders shown (the folder view's open, its return from the solution view): the workspace
    /// folder and the expanded folders whose parents are shown, so the expansion restored with the folder is listed in the
    /// first batch, with one build of the tree.
    /// </summary>
    private void QueueShownFolders()
    {
        if (_shell.Solutions.Solution is not { } solution)
        {
            return;
        }

        EnsureFolderRoot(solution);
        var shown = new List<string> { _folderRoot! };
        foreach (var id in _expanded)
        {
            if (id.StartsWith("d:", StringComparison.Ordinal) && IsShownFolder(id[2..]))
            {
                shown.Add(id[2..]);
            }
        }

        QueueFolderListings(shown);
    }

    /// <summary>The listings are of <paramref name="solution"/>'s folder: another one's are dropped.</summary>
    private void EnsureFolderRoot(SolutionInfo solution)
    {
        var root = System.IO.Path.TrimEndingDirectorySeparator(solution.Directory);
        if (!SolutionService.PathComparer.Equals(root, _folderRoot))
        {
            ForgetFolderListings();
            _folderRoot = root;
        }
    }

    /// <summary>Whether <paramref name="folder"/> shows in the folder view: the workspace folder, or expanded with its parents.</summary>
    private bool IsShownFolder(string folder)
    {
        if (_folderRoot is not { } root)
        {
            return false;
        }

        for (var up = folder; up is not null; up = System.IO.Path.GetDirectoryName(up))
        {
            if (SolutionService.PathComparer.Equals(up, root))
            {
                return true;
            }

            if (up.Length <= root.Length || !_expanded.Contains("d:" + up))
            {
                return false;
            }
        }

        return false;
    }

    /// <summary>
    /// A folder whose changes the build host's watcher leaves out (<c>ProjectWatcher.IsBuildOutput</c>; .git isn't listed):
    /// it, or a folder it's in below the workspace folder, is bin, obj, .vs, .idea, .codalus or Godot's .godot.
    /// </summary>
    private bool IsUnwatched(string folder)
    {
        if (_folderRoot is not { } root || folder.Length <= root.Length)
        {
            return false;
        }

        foreach (var segment in folder[root.Length..].Split(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar))
        {
            if (segment.Equals("bin", StringComparison.OrdinalIgnoreCase) || segment.Equals("obj", StringComparison.OrdinalIgnoreCase)
                || segment is ".vs" or ".idea" or ".codalus" or ".godot")
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Stops the folder view's batch on its way (what it brings is stale) and drops the search box's listing.</summary>
    private void StopFolderListings()
    {
        _folderCancellation.Cancel();
        _folderCancellation.Dispose();
        _folderCancellation = new CancellationTokenSource();
        _folderGeneration++;
        _folderBatch = null;
        _folderQueue.Clear();
        DropFolderSearch();
    }

    /// <summary>Drops the folder view's listings (the workspace closed, or another opened).</summary>
    private void ForgetFolderListings()
    {
        StopFolderListings();
        _folders.Clear();
        _foldersVersion++;
        _folderStandIns.Clear();
        _folderRoot = null;
    }

    private void DropFolderSearch()
    {
        _folderSearch = null;
        _folderSearchGeneration++;
        _folderSearchLoading = false;
    }

    private void QueueDiskLoad()
    {
        if (_diskQueued)
        {
            return;
        }

        _diskQueued = true;
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            _diskQueued = false;
            _ = LoadDiskAsync();
        }, Avalonia.Threading.DispatcherPriority.Background);
    }

    /// <summary>Lists what is queued, through the build host: the folder view's folders and projects' folders (Show All Files).</summary>
    public Task LoadDiskAsync() => Task.WhenAll(LoadFoldersAsync(), LoadProjectsAsync());

    /// <summary>Drops Show All Files' listings, and stops the batch on its way: what it brings is stale.</summary>
    private void ForgetListings()
    {
        _diskCancellation.Cancel();
        _diskCancellation.Dispose();
        _diskCancellation = new CancellationTokenSource();
        _diskGeneration++;
        _diskBatch = null;
        _disk.Clear();
        _diskFolders.Clear();
        _diskQueue.Clear();
        _diskQueueAll = false;
        _syncWhenListed = null;
    }

    /// <summary>Whether a listing of <paramref name="project"/> is queued or on its way.</summary>
    private bool IsListing(string project) => _diskQueueAll || _diskQueue.Contains(project) || _diskBatch?.Contains(project) == true;

    /// <summary>Whether a listing of the disk is queued or on its way (tests).</summary>
    internal bool IsListingDisk => _diskQueued || _folderQueue.Count > 0 || _folderBatch is not null || _folderSearchLoading
                                   || _diskQueueAll || _diskQueue.Count > 0 || _diskBatch is not null;

    /// <summary>Whether a listing of <paramref name="folder"/> is queued or on its way (the folder view).</summary>
    private bool IsFolderListing(string folder) => _folderQueue.Contains(folder) || _folderBatch?.Contains(folder) == true;

    /// <summary>
    /// The folders listed, and those whose first listing is on its way: a change of one of those, or a build, lists it again
    /// with the next batch. Dropped, the batch kept a listing that could be older than the change, and nothing listed the
    /// folder again until its next change (M57).
    /// </summary>
    private IEnumerable<string> ListedOrListingFolders() =>
        _folderBatch is { } batch ? _folders.Keys.Union(batch, SolutionService.PathComparer) : _folders.Keys;

    /// <summary>
    /// The folder view's listings of the queued folders, through the build host and off the UI thread, each folder alone,
    /// one level (M57): one batch at a time, four listings at a time in it, and what is queued meanwhile goes with the next
    /// batch. A listing equal to the folder's last keeps its instance; the tree is built again once, with the refreshes
    /// queued meanwhile, if any changed. A folder gone from its parent's listing loses its own. The whole workspace folder,
    /// up to 20,000 entries, was listed again for every change of any folder, every build and every change of the loaded
    /// projects, and its whole tree built on the UI thread; past 20,000 entries the rest showed as empty folders.
    /// </summary>
    private async Task LoadFoldersAsync()
    {
        if (_folderBatch is not null)
        {
            return; // the batch on its way starts the next one when it ends
        }

        if (!IsFolderView || _shell.Solutions.Solution is not { } solution)
        {
            _folderQueue.Clear();
            return;
        }

        EnsureFolderRoot(solution);
        var requests = _folderQueue
            .Where(f => IsInFolder(f, _folderRoot!))
            .Select(f => (Folder: f, Old: _folders.GetValueOrDefault(f)))
            .ToList();
        _folderQueue.Clear();
        if (requests.Count == 0)
        {
            ResolveSyncWhenListed(); // nothing on its way can bring it
            return;
        }

        var generation = _folderGeneration;
        _folderBatch = requests.Select(r => r.Folder).ToHashSet(SolutionService.PathComparer);
        var listings = new System.Collections.Concurrent.ConcurrentBag<(string Folder, FolderListing? Listing, string? Error)>();
        try
        {
            FolderListingsOnTheirWay = Parallel.ForEachAsync(requests, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = _folderCancellation.Token }, async (r, cancellationToken) =>
                listings.Add(await ListFolderAsync(r.Folder, r.Old, cancellationToken).ConfigureAwait(false)));
            await FolderListingsOnTheirWay.ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            // The solution view shown, or the workspace closed: the generation tells.
        }

        if (generation != _folderGeneration)
        {
            return; // stale: a batch since has the queue
        }

        _folderBatch = null;
        var changed = false;
        var failed = new List<string>();
        foreach (var (folder, listing, error) in listings)
        {
            FolderListings++;
            RecentFolderListings.Enqueue(folder);
            if (RecentFolderListings.Count > 32)
            {
                RecentFolderListings.Dequeue();
            }

            if (error is not null)
            {
                // The build host restarting, its two minutes up: the folder keeps its last listing, or counts as listed with
                // nothing, so no "Loading…" stays for good. Empty, it has no chevron: it's listed again by a change in it,
                // a rescan, its parent's next expansion, the folder view's return (the workspace folder) or the restart.
                failed.Add(error);
                var standIn = new FolderListing([], false);
                if (_folders.TryAdd(folder, standIn))
                {
                    _foldersVersion++;
                    _folderStandIns.Add(standIn); // listed again once the build host restarts (OnHostRestarted)
                    changed = true;
                }
            }
            else if (!_folders.TryGetValue(folder, out var old) || !ReferenceEquals(old, listing))
            {
                if (old is not null)
                {
                    _folderStandIns.Remove(old);
                }

                _folders[folder] = listing!;
                _foldersVersion++;
                changed = true;
            }
        }

        if (changed)
        {
            PruneFolders();
        }

        if (failed.Count > 0)
        {
            // One line for the batch, as Show All Files' (M56).
            _shell.Workbench.Log.AppendLine($"[explorer] Could not list {failed.Count} folder(s) on disk: {failed[0]}");
        }

        DiskLoaded?.Invoke(this, EventArgs.Empty);
        if (_folderQueue.Count > 0)
        {
            QueueDiskLoad(); // what was queued meanwhile, as the next batch
        }

        if (changed || !_rootIsFolderView)
        {
            QueueRefresh(); // with the refreshes queued meanwhile, one build of the tree
        }
        else
        {
            ResolveSyncWhenListed(); // the tree is as it was
        }
    }

    /// <summary>One folder's listing, one level (off the UI thread); equal to the last one, that one.</summary>
    private async Task<(string Folder, FolderListing? Listing, string? Error)> ListFolderAsync(string folder, FolderListing? old, CancellationToken cancellationToken)
    {
        try
        {
            var tree = await _shell.ProjectItems.ListTreeAsync(folder, cancellationToken, folders: []).ConfigureAwait(false);
            return (folder, old is not null && old.Truncated == tree.Truncated && old.Entries.SequenceEqual(tree.Entries) ? old : new FolderListing(tree.Entries, tree.Truncated), null);
        }
        catch (Exception ex) when (ex is JsonRpcRemoteException or InvalidOperationException or JsonRpcConnectionLostException
                                   || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            return (folder, null, ex.Message);
        }
    }

    /// <summary>Drops the listings of folders gone from their parents' listings (parents first).</summary>
    private void PruneFolders()
    {
        foreach (var folder in _folders.Keys.Where(f => !SolutionService.PathComparer.Equals(f, _folderRoot)).OrderBy(f => f.Length).ToList())
        {
            if (System.IO.Path.GetDirectoryName(folder) is not { } parent || !_folders.TryGetValue(parent, out var listing) || !listing.HasFolder(folder))
            {
                _folders.Remove(folder);
                _foldersVersion++;
            }
        }
    }

    /// <summary>The folder view's listings taken so far, failed ones too (tests).</summary>
    internal int FolderListings { get; private set; }

    /// <summary>The folders of the last 32 of <see cref="FolderListings"/>, oldest first (tests: which folder a count more was).</summary>
    internal Queue<string> RecentFolderListings { get; } = new();

    /// <summary>The folder view's last batch's listings, which end on the thread pool before the batch takes them (tests).</summary>
    internal Task? FolderListingsOnTheirWay { get; private set; }

    /// <summary>The search box's listing just started, before it's awaited (a test waits for it there).</summary>
    internal Action<Task>? FolderSearchListing { get; set; }

    /// <summary>
    /// The search box's listing of the whole workspace folder (the folder view), off the UI thread: the filter then finds
    /// files in folders not listed yet, as it did when the whole folder was listed. Kept while the box has text, with the
    /// folders' own listings over its own (it may stop at its limit before them, and goes into no node_modules); dropped
    /// when the box is cleared. TODO(issue): a
    /// name search in the build host without the listing's 20,000-entry limit (and Code Search indexing the folder's files
    /// in folder mode).
    /// </summary>
    private async Task LoadFolderSearchAsync()
    {
        if (_folderSearchLoading || _folderRoot is not { } root)
        {
            return;
        }

        _folderSearchLoading = true;
        var generation = _folderSearchGeneration;
        var cancellationToken = _folderCancellation.Token;
        var listed = new Dictionary<string, FolderListing>(_folders, SolutionService.PathComparer);
        Dictionary<string, FolderListing> whole;
        try
        {
            var listing = Task.Run(async () =>
            {
                var tree = await _shell.ProjectItems.ListTreeAsync(root, cancellationToken).ConfigureAwait(false);
                // A folder listed alone is complete, where the whole listing may have stopped before it (and goes into no
                // node_modules); the workspace folder's own entry keeps the whole listing's cut, if any.
                var byFolder = FolderListing.FromTree(root, tree.Entries, tree.Truncated);
                foreach (var (folder, listing) in listed)
                {
                    if (!SolutionService.PathComparer.Equals(folder, root))
                    {
                        byFolder[folder] = listing;
                    }
                }

                return byFolder;
            }, cancellationToken);
            FolderSearchListing?.Invoke(listing);
            whole = await listing.ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is JsonRpcRemoteException or InvalidOperationException or JsonRpcConnectionLostException or OperationCanceledException)
        {
            if (generation == _folderSearchGeneration)
            {
                _folderSearchLoading = false;
                _shell.Workbench.Log.AppendLine($"[explorer] Could not list the folder for the search: {ex.Message}");
            }

            return;
        }

        if (generation != _folderSearchGeneration)
        {
            return; // the box was cleared, or the workspace closed
        }

        _folderSearchLoading = false;
        if (_filter.Trim().Length > 0 && IsFolderView)
        {
            _folderSearch = whole;
            Refresh();
        }
    }

    /// <summary>
    /// Show All Files' listings of the queued projects' folders, through the build host and off the UI thread: one batch
    /// at a time, four listings at a time in it, and what is queued meanwhile goes with the next batch. Each goes into the
    /// folders that hold the project's items and the folders expanded: another folder (bin, obj) shows, without what is in
    /// it until it's expanded. A listing equal to the project's last keeps its instance, so the tree keeps the project's
    /// subtree; the tree is built again once, with the refreshes queued meanwhile, if any changed. Every project's whole
    /// folder, bin and obj with hundreds of files after a build, was listed again one project at a time for each change of
    /// any folder and each build, and every project's subtree built again on the UI thread (M56).
    /// </summary>
    private async Task LoadProjectsAsync()
    {
        if (_diskBatch is not null)
        {
            return; // the batch on its way starts the next one when it ends
        }

        var queued = _diskQueueAll ? [.. _shell.Solutions.Projects.Keys] : _diskQueue.ToList();
        _diskQueue.Clear();
        _diskQueueAll = false;
        var requests = new List<(string Project, ProjectInfo Info, IReadOnlyList<DirectoryEntry>? Old)>();
        foreach (var project in _showAllFiles ? queued : [])
        {
            if (_shell.Solutions.Projects.TryGetValue(project, out var info) && info.State == ProjectStates.Loaded)
            {
                requests.Add((project, info, _disk.GetValueOrDefault(project)));
            }
        }

        if (requests.Count == 0)
        {
            ResolveSyncWhenListed(); // nothing on its way can bring it
            return;
        }

        var generation = _diskGeneration;
        _diskBatch = requests.Select(r => r.Project).ToHashSet(SolutionService.PathComparer);
        var expanded = _expanded.Where(id => id.StartsWith("d:", StringComparison.Ordinal)).Select(id => id[2..]).ToList();
        var listings = new System.Collections.Concurrent.ConcurrentBag<ProjectListing>();
        try
        {
            ListingsOnTheirWay = Parallel.ForEachAsync(requests, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = _diskCancellation.Token }, async (r, cancellationToken) =>
                listings.Add(await ListProjectAsync(r.Project, r.Info, r.Old, expanded, cancellationToken).ConfigureAwait(false)));
            await ListingsOnTheirWay.ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            // Show All Files went off, or the solution closed: the generation tells.
        }

        if (generation != _diskGeneration)
        {
            return; // stale: Show All Files went off or the solution closed meanwhile, and a batch since has the queue
        }

        _diskBatch = null;
        var changed = false;
        var failed = new List<string>();
        var inSolution = _shell.Solutions.Solution?.Projects.Select(p => p.Path).ToHashSet(SolutionService.PathComparer) ?? [];
        foreach (var listing in listings.Where(l => inSolution.Contains(l.Project))) // not the projects the solution lost meanwhile
        {
            // The folders listed decide which folders have a "Loading…" row, so they count too. A listing that failed (the
            // build host restarting, its two minutes up) brings nothing new, and the folders it was to go into count as
            // listed: the expanded ones showed "Loading…" until the project's next listing, if any came.
            var entries = _disk.GetValueOrDefault(listing.Project);
            var folders = _diskFolders.GetValueOrDefault(listing.Project);
            var listed = listing.Error is null || folders is null ? listing.Folders : folders.Union(listing.Folders, SolutionService.PathComparer).ToHashSet(SolutionService.PathComparer);
            if (listing.Error is { } error)
            {
                failed.Add(error);
            }

            changed |= (listing.Error is null && !ReferenceEquals(entries, listing.Entries)) || folders is null || !folders.SetEquals(listed);
            _disk[listing.Project] = listing.Error is null ? listing.Entries : entries ?? [];
            _diskFolders[listing.Project] = listed;
            Listings++;
        }

        if (failed.Count > 0)
        {
            // One line for the batch: with the build host down, each project's own line flooded the log after a build.
            _shell.Workbench.Log.AppendLine($"[explorer] Could not list the files on disk of {failed.Count} project(s): {failed[0]}");
        }

        DiskLoaded?.Invoke(this, EventArgs.Empty);
        if (_diskQueueAll || _diskQueue.Count > 0)
        {
            QueueDiskLoad(); // what was queued meanwhile, as the next batch
        }

        if (changed)
        {
            QueueRefresh(); // with the refreshes queued meanwhile (evaluations', expansions'), one build of the tree
        }
        else
        {
            ResolveSyncWhenListed(); // the tree is as it was
        }
    }

    private sealed record ProjectListing(string Project, IReadOnlyList<DirectoryEntry> Entries, IReadOnlySet<string> Folders, string? Error = null);

    /// <summary>
    /// A project's folder, going into the folders that hold its items and the expanded ones (off the UI thread); into
    /// node_modules, .vs and .idea only once they're expanded, items or not: a plain SDK project's default globs take all of
    /// node_modules, and each listing went through its thousands of files, up to the limit, after which the project's other
    /// files went missing (M57).
    /// </summary>
    private async Task<ProjectListing> ListProjectAsync(string project, ProjectInfo info, IReadOnlyList<DirectoryEntry>? old, IReadOnlyList<string> expanded, CancellationToken cancellationToken)
    {
        var directory = System.IO.Path.GetDirectoryName(project)!;
        var below = System.IO.Path.TrimEndingDirectorySeparator(directory) + System.IO.Path.DirectorySeparatorChar;
        var comparison = SolutionService.PathComparer == StringComparer.Ordinal ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        var folders = new HashSet<string>(SolutionTree.ItemFolders(project, info).Where(f => !SolutionTree.IsInOnDemandFolder(f, directory)), SolutionService.PathComparer);
        folders.UnionWith(expanded.Where(f => f.StartsWith(below, comparison)));
        try
        {
            var tree = await _shell.ProjectItems.ListTreeAsync(directory, cancellationToken, folders: folders).ConfigureAwait(false);
            return new ProjectListing(project, old is not null && old.SequenceEqual(tree.Entries) ? old : tree.Entries, folders);
        }
        catch (Exception ex) when (ex is JsonRpcRemoteException or InvalidOperationException or JsonRpcConnectionLostException
                                   || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            return new ProjectListing(project, [], folders, ex.Message);
        }
    }

    /// <summary>The projects' listings taken so far, failed ones too (tests).</summary>
    internal int Listings { get; private set; }

    /// <summary>The last batch's listings, which end on the thread pool before the batch takes them (tests).</summary>
    internal Task? ListingsOnTheirWay { get; private set; }

    /// <summary>
    /// Show All Files: a folder that isn't in its project, or is or is in node_modules, .vs or .idea (M57), whose contents
    /// on disk aren't listed until it's expanded (it has a "Loading…" row, so it can be). Not in the folder view, which
    /// Show All Files can stay on in: its folders carry their projects too, and its node_modules had a "Loading…" row
    /// after its packages, and listed its project when expanded (M57).
    /// </summary>
    private bool IsUnlisted(ExplorerNode node) =>
        !_rootIsFolderView && node is { Kind: ExplorerNodeKind.Folder, Path: { } path, ProjectPath: { } project }
        && _diskFolders.TryGetValue(project, out var folders) && !folders.Contains(path)
        && (node.IsExcluded || SolutionTree.IsInOnDemandFolder(path, System.IO.Path.GetDirectoryName(project)!));

    /// <summary>A disk listing arrived (tests wait for it).</summary>
    public event EventHandler? DiskLoaded;

    /// <summary>
    /// Filters the tree to the items whose names contain the text, with their parents (the search box, M29). The matches
    /// are found off the UI thread once typing pauses: in a large solution a short filter matches tens of thousands of
    /// nodes, and each keystroke walked every node and applied the rows one at a time on the UI thread (M56). Clearing it
    /// shows the tree again at once.
    /// </summary>
    public string Filter
    {
        get => _filter;
        set
        {
            if (SetField(ref _filter, value ?? string.Empty))
            {
                if (_filter.Trim().Length == 0)
                {
                    CancelFilter();
                    Refresh();
                }
                else
                {
                    (_filterDebounce ??= _shell.Debouncer(Refresh, TimeSpan.FromMilliseconds(200), TimeSpan.FromMilliseconds(600))).Request();
                }
            }
        }
    }

    private UiDebouncer? _filterDebounce;
    private int _filterGeneration; // a newer filter, tree or clear makes the matches being found stale
    private bool _filtering;
    private readonly Queue<string> _filterTrace = new(); // the last searches, each with its tree and how it ended (FolderSearchState)

    /// <summary>What to say above the tree, whose root alone is left, when a search found nothing; empty otherwise.</summary>
    public string NoMatches
    {
        get => _noMatches;
        private set
        {
            if (SetField(ref _noMatches, value))
            {
                OnPropertyChanged(nameof(HasNoMatches));
            }
        }
    }

    public bool HasNoMatches => _noMatches.Length > 0;

    private string _noMatches = string.Empty;

    /// <summary>Whether a filter's matches are still being found, or the folder view's listing for it is on its way (tests).</summary>
    internal bool IsFiltering => _filterDebounce?.IsPending == true || _filtering || _folderSearchLoading;

    /// <summary>
    /// The search box's listing of the folder (none, on its way, or the folders it has, each with its number of entries and
    /// a * where the folder view's own listing of it replaced the whole folder's) and its search's rows, for a test's failure
    /// message. A search that matched nothing with its listing come (local run for #829, and again for the CLI trust fix,
    /// 2026-12-20) shows whether a folder's entries were missing from it, and where they came from.
    /// </summary>
    internal string FolderSearchState =>
        $"filtering {IsFiltering}, folder search listing {(_folderSearchLoading ? "on its way" : _folderSearch is { } whole ? $"of {whole.Count} folders ({SearchListingFolders(whole)})" : "none")}, generation {_folderSearchGeneration}; "
        + $"filter '{_filter}', rows of the search '{_searchRowsFor}' ({_searchRows?.Count.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "none"}), filter generation {Volatile.Read(ref _filterGeneration)}; searches: {string.Join(", ", _filterTrace)}";

    private string SearchListingFolders(Dictionary<string, FolderListing> whole) => string.Join(", ", whole
        .OrderBy(f => f.Key, StringComparer.Ordinal)
        .Select(f => (_folderRoot is { } root ? System.IO.Path.GetRelativePath(root, f.Key) : f.Key)
                     + "=" + f.Value.Entries.Count.ToString(System.Globalization.CultureInfo.InvariantCulture)
                     + (_folders.TryGetValue(f.Key, out var own) && ReferenceEquals(own, f.Value) ? "*" : string.Empty)));

    /// <summary>The filter is cleared (or there's no tree to filter): its matches being found are stale, and the folder view's listing for it goes.</summary>
    private void CancelFilter()
    {
        Interlocked.Increment(ref _filterGeneration);
        _filtering = false;
        NoMatches = string.Empty;
        _searchRows = null;
        _searchRowsFor = null;
        _searchCollapsed.Clear();
        DropFolderSearch();
    }

    /// <summary>Clears the search box and shows the whole tree now (Sync, Track Active Item, Home).</summary>
    private void ClearFilter()
    {
        if (_filter.Length > 0)
        {
            _filter = string.Empty;
            OnPropertyChanged(nameof(Filter));
            CancelFilter();
            Refresh();
        }
    }

    /// <summary>Raised to focus the search box (Ctrl+;).</summary>
    public event EventHandler? SearchRequested;

    public void RequestSearch() => SearchRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>Home: back to the solution node, collapsed to its projects.</summary>
    public void Home()
    {
        _syncWhenListed = null;
        ClearFilter();
        CollapseAll();
        Selected = Rows.FirstOrDefault();
        if (Selected is { } top)
        {
            RevealRequested?.Invoke(this, top); // the list only scrolls for reveals
        }
    }

    /// <summary>Sync with Active Document: selects the active document's file in the tree, at once.</summary>
    public void SyncWithActiveDocument()
    {
        _syncWhenListed = null; // before the refresh below, which would reveal an earlier Sync's file first
        RefreshIfQueued(); // a project that just loaded is in the tree to find
        if (_shell.ActiveEditor?.Model.Path is not { } path)
        {
            ShowNotInSolution();
            return;
        }

        if (FindByPath(path) is not null)
        {
            // The folder view's search box shows the whole folder (M57): the tree it goes back to may not have it listed yet.
            ClearFilter();
            if (FindByPath(path) is { } node)
            {
                Reveal(node.Id);
                return;
            }
        }

        if (ListDownTo(path))
        {
            ClearFilter();
            _syncWhenListed = path; // revealed once the listings that can bring it have come (ResolveSyncWhenListed)
            return;
        }

        ShowNotInSolution(path);
    }

    /// <summary>
    /// The active document (<paramref name="path"/>, if any) isn't in the tree: the folder's in the File System view; the
    /// solution's; in folder mode, which has no solution (M57), the folder's for a file outside it, else the loaded projects'.
    /// </summary>
    private void ShowNotInSolution(string? path = null)
    {
        var solution = _shell.Solutions.Solution;
        var message = !IsFolderView && solution is not { IsFolder: true }
            ? Localizer.Get("msg.solutionExplorerViewModel.theActiveDocumentIsntInThe", "The active document isn't in the solution.")
            : IsFolderView || path is null || !IsInFolder(path, System.IO.Path.TrimEndingDirectorySeparator(solution!.Directory))
                ? Localizer.Get("msg.solutionExplorerViewModel.theActiveDocumentIsntInTheFolder", "The active document isn't in the folder.")
                : Localizer.Get("msg.solutionExplorerViewModel.theActiveDocumentIsntInALoadedProject", "The active document isn't in a loaded project.");
        _shell.StatusBar.ShowMessage(message, TimeSpan.FromSeconds(4));
    }

    /// <summary>
    /// Show All Files: a file in a folder that isn't in its project shows once the folder is expanded and listed. This
    /// expands the folders down to <paramref name="path"/> in the project whose folder holds it most closely, and queues
    /// listings of every project whose folder holds it (two projects can share a folder); true while a listing of one of
    /// them is queued or on its way, the file may come with it.
    /// </summary>
    private bool ListDownTo(string path)
    {
        if (IsFolderView)
        {
            return ListFolderDownTo(path);
        }

        if (!_showAllFiles || System.IO.Path.GetDirectoryName(path) is not { } folder
            || ProjectsHolding(_shell.Solutions.Projects.Keys, [folder]) is not { Count: > 0 } projects)
        {
            return false;
        }

        var directory = System.IO.Path.GetDirectoryName(projects.MaxBy(p => System.IO.Path.GetDirectoryName(p)!.Length))!;
        var expanded = false;
        for (var down = folder; down.Length > directory.Length; down = System.IO.Path.GetDirectoryName(down)!)
        {
            expanded |= _expanded.Add("d:" + down);
        }

        if (expanded)
        {
            QueueDiskRefresh(projects);
        }

        return projects.Any(IsListing);
    }

    /// <summary>
    /// The folder view (M57): a file in a folder not listed yet shows once its folder and the folders above it are listed.
    /// This expands the folders from the workspace folder down to <paramref name="path"/>'s and queues listings of those not
    /// listed or just expanded, in one batch; true while one of them is queued or on its way. A file outside the workspace
    /// folder has none.
    /// </summary>
    private bool ListFolderDownTo(string path)
    {
        if (_folderRoot is not { } root || System.IO.Path.GetDirectoryName(path) is not { } folder || !IsInFolder(folder, root))
        {
            return false;
        }

        var chain = new List<string>();
        for (var down = folder; down.Length > root.Length; down = System.IO.Path.GetDirectoryName(down)!)
        {
            if (_expanded.Add("d:" + down) || !_folders.ContainsKey(down))
            {
                chain.Add(down);
            }
        }

        QueueFolderListings(chain);
        return IsListingFolderOf(path);
    }

    /// <summary>Whether <paramref name="path"/> is <paramref name="root"/> or below it (a drive's root ends with its separator).</summary>
    internal static bool IsInFolder(string path, string root) =>
        SolutionService.PathComparer.Equals(path, root)
        || (path.Length > root.Length && (System.IO.Path.EndsInDirectorySeparator(root) || path[root.Length] == System.IO.Path.DirectorySeparatorChar) && SolutionService.PathComparer.Equals(path[..root.Length], root));

    /// <summary>Whether a listing that can bring <paramref name="path"/> is queued or on its way: its folder's, or one above it.</summary>
    private bool IsListingFolderOf(string path)
    {
        for (var up = System.IO.Path.GetDirectoryName(path); up is not null && _folderRoot is { } root && up.Length >= root.Length; up = System.IO.Path.GetDirectoryName(up))
        {
            if (IsFolderListing(up))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Whether a listing that can bring <paramref name="path"/> into the tree is queued or on its way.</summary>
    private bool IsListingFor(string path) => IsFolderView
        ? IsListingFolderOf(path)
        : System.IO.Path.GetDirectoryName(path) is { } folder && ProjectsHolding(_shell.Solutions.Projects.Keys, [folder]).Any(IsListing);

    /// <summary>
    /// Sync with Active Document's file, once a listing brought it: selected as soon as it's in the tree, else the usual
    /// message once no listing that can bring it is queued or on its way. It waited as a node id, which never came for a
    /// file no listing has (in a folder the build host leaves out, a listing cut short or failed), with no message, and a
    /// refresh minutes later could jump to it (M56). Dropped once another document is active, or another reveal, Home or
    /// Collapse All came meanwhile: the user moved on.
    /// </summary>
    private void ResolveSyncWhenListed()
    {
        if (_syncWhenListed is not { } path)
        {
            return;
        }

        if (!SolutionService.PathComparer.Equals(_shell.ActiveEditor?.Model.Path, path))
        {
            _syncWhenListed = null;
        }
        else if (FindByPath(path) is { } node)
        {
            Reveal(node.Id); // (which drops it)
        }
        else if (Volatile.Read(ref _refreshQueued) == 1)
        {
            // The tree isn't built yet with the listings that came: its build looks again. Another folder's batch, started
            // in between, found it nowhere in the old tree and said it wasn't in the folder (M57).
        }
        else if (!IsListingFor(path))
        {
            _syncWhenListed = null;
            ShowNotInSolution(path);
        }
    }

    /// <summary>
    /// Track Active Item (M50, the classic IDE's): Solution Explorer selects each document as it becomes active. Off by
    /// default; the toolbar's toggle and <see cref="TrackActiveItemSetting"/> turn it on.
    /// </summary>
    public const string TrackActiveItemSetting = "solutionExplorer.trackActiveItem";

    public bool TrackActiveItem
    {
        get => _shell.Workbench.Settings.GetBoolean(TrackActiveItemSetting, false);
        set
        {
            if (value != TrackActiveItem)
            {
                _ = _shell.Workbench.Settings.SetAsync(TrackActiveItemSetting, value, Codalus.Workbench.Settings.SettingScope.User, CancellationToken.None);
            }
        }
    }

    /// <summary>
    /// The active document changed: with Track Active Item on, its file is selected, without a message when it isn't in
    /// the solution, and the search box's filter kept when the file is among its matches. One reveal for a burst of
    /// activations (Ctrl+Tab held, Close All, opening many files, debugger steps), after the new editor's first frame and
    /// any queued refresh, and none while the explorer isn't shown: it catches up when shown (M56). Each reveal used to
    /// run inside the activation, so every tab passed through was revealed, and its folders expanded, before the next.
    /// </summary>
    public void OnActiveDocumentChanged()
    {
        if (!TrackActiveItem || _trackQueued)
        {
            return;
        }

        _trackQueued = true;
        Avalonia.Threading.Dispatcher.UIThread.Post(TrackActiveDocument, Avalonia.Threading.DispatcherPriority.Background);
    }

    private bool _trackQueued;
    private bool _trackWhenShown;
    private string? _trackWhenFound;
    private readonly ShownViews _views = new();

    private void TrackActiveDocument()
    {
        _trackQueued = false;
        _trackWhenFound = null;
        if (!TrackActiveItem || _shell.ActiveEditor?.Model.Path is not { } path)
        {
            return;
        }

        if (!_views.Any)
        {
            _trackWhenShown = true;
            return;
        }

        _trackWhenShown = false;
        if (_rootIsFolderView != IsFolderView || FindByPath(path) is not { } node)
        {
            // Its project, or its folder, may not be in the tree yet, or the tree is still the other view's: tried again after
            // the next refresh.
            _trackWhenFound = path;
            ListDownTo(path);
            return;
        }

        if (_filter.Length > 0 && !(_searchRows?.Any(r => r.Node.Id == node.Id) ?? Rows.Any(r => r.Id == node.Id)))
        {
            ClearFilter();
            if (FindByPath(path) is not { } listed)
            {
                // The folder view's search box showed the whole folder; the tree it went back to hasn't the file listed (M57).
                _trackWhenFound = path;
                ListDownTo(path);
                return;
            }

            node = listed;
        }

        // One of several selected already: they stay selected (a file clicked and shown while the next was Ctrl+clicked, or
        // several opened together).
        if (_selectedRows.Count > 1 && _selectedRows.Any(r => r.Id == node.Id))
        {
            return;
        }

        Reveal(node.Id);
    }

    /// <summary>Whether a view said the explorer is shown (tests).</summary>
    internal bool IsViewShown => _views.Any;

    /// <summary>
    /// A view tells whether it shows the explorer (attached and visible): Track Active Item does nothing while none does,
    /// and reveals the active document when one does again.
    /// </summary>
    public void SetViewShown(object view, bool shown)
    {
        if (_views.Set(view, shown) && shown && _trackWhenShown)
        {
            _trackWhenShown = false;
            OnActiveDocumentChanged();
        }
    }

    /// <summary>Raised when a row was revealed: the view scrolls it into view at once, selected or not before.</summary>
    public event EventHandler<ExplorerRowViewModel>? RevealRequested;

    // ------------------------------------------------------------------ the tree's index

    // The tree's nodes by id (with their parents) and its files, folders and projects by path, built on the first lookup
    // after a refresh: Track and Sync walked the whole tree twice for each activation, dependencies first (M56).
    private Dictionary<string, (ExplorerNode Node, ExplorerNode? Parent)>? _byId;
    private Dictionary<string, ExplorerNode>? _byPath;

    /// <summary>
    /// Whether <paramref name="after"/> holds <paramref name="before"/>'s subtrees: the same nodes, or a solution
    /// folder (or the solution) made again around them, in the same order. <paramref name="relinked"/> gets each node
    /// whose parent is new.
    /// </summary>
    private static bool SameSubtrees(ExplorerNode before, ExplorerNode after, List<(ExplorerNode Node, ExplorerNode Parent)> relinked)
    {
        if (before.Id != after.Id || before.Kind != after.Kind || before.Kind is not (ExplorerNodeKind.Solution or ExplorerNodeKind.SolutionFolder)
            || before.Children.Count != after.Children.Count)
        {
            return false;
        }

        for (var i = 0; i < after.Children.Count; i++)
        {
            var (old, now) = (before.Children[i], after.Children[i]);
            relinked.Add((now, after));
            if (ReferenceEquals(old, now))
            {
                continue;
            }

            // A solution item is made again with its folder; it has no children.
            if (old.Kind == ExplorerNodeKind.SolutionItem && now == old)
            {
                continue;
            }

            if (!SameSubtrees(old, now, relinked))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>How many builds kept the index of the last one (tests).</summary>
    internal int IndexReused { get; private set; }

    private void EnsureIndex()
    {
        if (_byId is not null || _root is null)
        {
            return;
        }

        var byId = new Dictionary<string, (ExplorerNode, ExplorerNode?)>(StringComparer.Ordinal);
        var byPath = new Dictionary<string, ExplorerNode>(SolutionService.PathComparer);
        var stack = new Stack<(ExplorerNode Node, ExplorerNode? Parent)>();
        stack.Push((_root, null));
        while (stack.Count > 0)
        {
            var (node, parent) = stack.Pop();
            byId.TryAdd(node.Id, (node, parent));

            // A project's file is its node (the classic IDE's); its dependencies are never revealed by path, and a
            // project reference carries the referenced project's path.
            if (node is { Kind: ExplorerNodeKind.Project or ExplorerNodeKind.File or ExplorerNodeKind.Folder or ExplorerNodeKind.SolutionItem, Path: { } path })
            {
                byPath.TryAdd(path, node);
            }

            if (node.Kind == ExplorerNodeKind.Dependencies)
            {
                continue; // thousands of transitive packages per project: found by walking their project's when asked for
            }

            for (var i = node.Children.Count - 1; i >= 0; i--)
            {
                stack.Push((node.Children[i], node)); // tree order, so the first node with a path wins
            }
        }

        _byId = byId;
        _byPath = byPath;
    }

    /// <summary>The file's, folder's or project's node with <paramref name="path"/>, or null.</summary>
    private ExplorerNode? FindByPath(string path)
    {
        EnsureIndex();
        return _byPath?.GetValueOrDefault(path);
    }

    /// <summary>The nodes from the root down to the node with <paramref name="id"/>, or null.</summary>
    private List<ExplorerNode>? PathTo(string id)
    {
        EnsureIndex();
        if (_byId is null)
        {
            return null;
        }

        if (!_byId.TryGetValue(id, out var entry))
        {
            // Under a project's dependencies ("deps:<project>|…", not indexed): walk the Dependencies node it starts
            // with, the only one that can hold it. Any other id not in the index isn't in the tree; walking every
            // project's dependencies for each was the cost of a reveal that missed.
            if (!id.StartsWith("deps:", StringComparison.Ordinal))
            {
                return null;
            }

            foreach (var (_, (node, _)) in _byId)
            {
                if (node.Kind == ExplorerNodeKind.Dependencies && id.Length > node.Id.Length && id[node.Id.Length] == '|'
                    && id.StartsWith(node.Id, StringComparison.Ordinal) && Path(node, id) is { } below)
                {
                    var path = PathTo(node.Id)!;
                    path.AddRange(below.Skip(1));
                    return path;
                }
            }

            return null;
        }

        var chain = new List<ExplorerNode> { entry.Node };
        for (var parent = entry.Parent; parent is not null; parent = _byId[parent.Id].Parent)
        {
            chain.Insert(0, parent);
        }

        return chain;
    }

    public bool HasSolution => _shell.Solutions.IsOpen;

    private bool _hasScratches;

    /// <summary>Whether the user has scratch files (M85): their node shows, with or without a solution.</summary>
    public bool HasScratches
    {
        get => _hasScratches;
        private set
        {
            if (SetField(ref _hasScratches, value))
            {
                OnPropertyChanged(nameof(ShowsTree));
            }
        }
    }

    /// <summary>Whether the tree shows: a solution is open, or there are scratches (M85).</summary>
    public bool ShowsTree => HasSolution || HasScratches;

    /// <summary>The Scratches node (M85) with the scratches listed now, or null while there are none.</summary>
    private ExplorerNode? ScratchesRoot()
    {
        var scratches = _shell.Scratches.List();
        HasScratches = scratches.Count > 0;
        if (scratches.Count == 0)
        {
            return null;
        }

        if (_seen.Add(SolutionTree.ScratchesId) && !HasSolution)
        {
            _expanded.Add(SolutionTree.ScratchesId); // alone in the tree: open, so its files show
        }

        return SolutionTree.Scratches(Localizer.Get("msg.solutionExplorerViewModel.scratches", "Scratches"), _shell.Scratches.Folder, scratches.OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase).Select(f => (f.Path, f.Name)));
    }

    /// <summary>The Agent Rules node (M93), or null while there are no rules files (or no solution).</summary>
    private ExplorerNode? AgentRulesRoot() =>
        HasSolution && _shell.AgentRules is { Count: > 0 } rules && _shell.AgentRulesRoot is { } root
            ? SolutionTree.AgentRules(Localizer.Get("msg.solutionExplorerViewModel.agentRules", "Agent Rules"), root, rules.Select(f => (f.Path, f.RelativePath)))
            : null;

    /// <summary>The rules files changed (M93): the tree is built again.</summary>
    internal void OnAgentRulesChanged() => QueueRefresh();

    /// <summary>The scratches changed (M85): the tree is built again.</summary>
    internal void OnScratchesChanged() => QueueRefresh();

    /// <summary>A new scratch (M85): the Scratches node opens, so it shows.</summary>
    internal void ExpandScratches()
    {
        _seen.Add(SolutionTree.ScratchesId);
        if (_expanded.Add(SolutionTree.ScratchesId))
        {
            QueueRefresh();
        }
    }

    /// <summary>
    /// The context keys that describe the selected item, which commands' enablement and the context menu read. With several
    /// selected none describes an item, so a command that acts on one isn't offered for them (a plugin's neither):
    /// <c>explorerItemKind</c> is <c>multiple</c>, and the <c>explorerItems…</c> keys say what they have in common.
    /// </summary>
    private void SetSelectionContext()
    {
        var value = SingleSelected;
        _shell.Workbench.Context.Set("explorerItemKind", value is not null ? KindKey(value.Node.Kind) : _selectedRows.Count > 1 ? MultipleKind : null);
        SetItemsContext();
        _shell.Workbench.Context.Set("explorerItemIsProjectReference", value?.Node is { Kind: ExplorerNodeKind.Dependency } n && n.Id.Contains("|project|", StringComparison.Ordinal));
        _shell.Workbench.Context.Set("explorerItemIsPackage", value is not null && IsPackage(value.Node));
        _shell.Workbench.Context.Set("explorerProjectUnloaded", value?.Node.IsUnloaded == true);
        _shell.Workbench.Context.Set("explorerProjectNonSdkStyle", value?.Node is { Kind: ExplorerNodeKind.Project, ProjectPath: { } nonSdk } && _shell.Solutions.Projects.TryGetValue(nonSdk, out var nonSdkInfo) && nonSdkInfo.IsNonSdkStyle);
        // A C# or Visual Basic project: its code can be linked to a layer diagram (M78b).
        _shell.Workbench.Context.Set("explorerProjectRoslyn", value?.Node is { Kind: ExplorerNodeKind.Project, ProjectPath: { } code } && (code.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase) || code.EndsWith(".vbproj", StringComparison.OrdinalIgnoreCase)));
        _shell.Workbench.Context.Set("explorerProjectShared", value?.Node is { Kind: ExplorerNodeKind.Project, ProjectPath: { } shared } && _shell.Solutions.Projects.TryGetValue(shared, out var sharedInfo) && sharedInfo.IsSharedProject);
        _shell.Workbench.Context.Set("explorerItemName", value?.Node is { Kind: ExplorerNodeKind.File or ExplorerNodeKind.Scratch, Path: { } file } ? System.IO.Path.GetFileName(file) : null);
        // A Helm chart (its folder, Chart.yaml or a values file) or a kustomization: Render (M79b).
        _shell.Workbench.Context.Set("explorerItemKubernetesRender", value?.Node is { Kind: ExplorerNodeKind.File or ExplorerNodeKind.Folder, Path: { } rendered } && Codalus.Workbench.Kubernetes.KubeRender.TargetFor(rendered) is not null);
        _shell.Workbench.Context.Set("explorerItemExcluded", value?.Node.IsExcluded == true);
        _shell.Workbench.Context.Set("explorerItemLinked", value?.Node.IsLinked == true);
        _shell.Workbench.Context.Set("explorerItemInProject", value?.Node is { Kind: ExplorerNodeKind.File or ExplorerNodeKind.Folder, ProjectPath: not null, IsExcluded: false } n2 && !SolutionTree.IsProjectFile(n2.Path ?? string.Empty) && !IsFolderView);
        _shell.Workbench.Context.Set("explorerItemOrdered", value?.Node is { Kind: ExplorerNodeKind.File, Path: { } ordered, ProjectPath: { } orderedProject } && SolutionTree.IsOrdered(orderedProject)
            && _shell.Solutions.Projects.TryGetValue(orderedProject, out var orderedInfo) && CompileOrder.Of(orderedInfo).Contains(ordered, SolutionService.PathComparer));
        _shell.Workbench.Context.Set("explorerItemIsProjectFile", value?.Node is { Kind: ExplorerNodeKind.File, Path: { } projectFile } && SolutionTree.IsProjectFile(projectFile));
        _shell.Workbench.Context.Set("explorerProjectLoaded", value?.Node is { Kind: ExplorerNodeKind.File, Path: { } loadedFile } && _shell.Solutions.Solution?.Projects.Any(p => SolutionService.PathComparer.Equals(p.Path, loadedFile)) == true);
        SetStartableContext(value);
        _shell.UpdateExplorerItemGitKey();
    }

    /// <summary>
    /// <c>explorerItemStartable</c> (#547, the Debug ▸ submenu): the selected project starts, as a program (OutputType
    /// Exe or WinExe) or through its launch profiles' Roslyn component profile (an analyzer or generator debugged on its
    /// target). A library's launch settings are read off the UI thread, and the key is set once they are, if it's still
    /// the selection.
    /// </summary>
    private void SetStartableContext(ExplorerRowViewModel? value)
    {
        var project = value?.Node is { Kind: ExplorerNodeKind.Project, IsUnloaded: false, ProjectPath: { } path } ? path : null;
        var executable = project is not null && _shell.Runs.IsExecutable(project);
        _shell.Workbench.Context.Set("explorerItemStartable", executable);
        if (project is null || executable || !_shell.Solutions.Projects.ContainsKey(project))
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            var folder = System.IO.Path.GetDirectoryName(project) ?? string.Empty;
            foreach (var settings in new[] { System.IO.Path.Combine(folder, "Properties", "launchSettings.json"), System.IO.Path.Combine(folder, "My Project", "launchSettings.json") })
            {
                var (profiles, _) = await Codalus.Workbench.Build.LaunchSettings.ReadAsync(settings, CancellationToken.None).ConfigureAwait(false);
                if (profiles.Any(p => p.CommandName == Codalus.Workbench.Build.LaunchProfile.RoslynComponent))
                {
                    Ui.Post(() =>
                    {
                        if (SingleSelected?.Node is { Kind: ExplorerNodeKind.Project, ProjectPath: { } selected } && SolutionService.PathComparer.Equals(selected, project))
                        {
                            _shell.Workbench.Context.Set("explorerItemStartable", true);
                        }
                    });
                    return;
                }
            }
        });
    }

    public ExplorerNode? Root => _root;

    /// <summary>Marks the startup project's row.</summary>
    public void SetStartupProject(string? projectPath)
    {
        _startupProject = projectPath;
        MarkStartupProject();
    }

    private void MarkStartupProject()
    {
        foreach (var row in Rows)
        {
            row.IsStartup = row.Node.Kind == ExplorerNodeKind.Project && _startupProject is not null
                            && SolutionService.PathComparer.Equals(row.Node.Path, _startupProject);
        }
    }

    /// <summary>Whether a node is a package: one a project references, one another package needs, or a transitive one with the steps to it.</summary>
    internal static bool IsPackage(ExplorerNode node) => node switch
    {
        { Kind: ExplorerNodeKind.TransitivePackage } => true,
        { Kind: ExplorerNodeKind.PackagePathStep, Path: null } => true,
        { Kind: ExplorerNodeKind.Dependency, ProjectPath: not null } => node.Id.Contains("|" + ReferenceKinds.Package + "|", StringComparison.Ordinal),
        _ => false,
    };

    public static string KindKey(ExplorerNodeKind kind) => kind switch
    {
        ExplorerNodeKind.SolutionFolder => "solutionFolder",
        ExplorerNodeKind.SolutionItem => "solutionItem",
        ExplorerNodeKind.DependencyGroup => "dependencyGroup",
        _ => kind.ToString().ToLowerInvariant(),
    };

    // ------------------------------------------------------------------ tree

    /// <summary>The projects' subtrees of the last refresh: a refresh builds again only the projects that changed.</summary>
    private readonly SolutionTreeCache _treeCache = new();

    /// <summary>The projects whose subtrees the last refresh reused (tests).</summary>
    internal int ReusedProjects => _treeCache.Reused;

    private void QueueRefresh()
    {
        if (Interlocked.Exchange(ref _refreshQueued, 1) == 1)
        {
            return;
        }

        Avalonia.Threading.Dispatcher.UIThread.Post(RefreshIfQueued, Avalonia.Threading.DispatcherPriority.Background);
    }

    /// <summary>Runs a queued refresh now (Sync looks for a file whose project just loaded); the queued job then does nothing.</summary>
    private void RefreshIfQueued()
    {
        if (Interlocked.Exchange(ref _refreshQueued, 0) == 1)
        {
            Refresh();
        }
    }

    /// <summary>
    /// The folder view's tree: built again only when the folder, a listing or the display language changed since the
    /// last one (each refresh, a project's change or a status read built the whole listed tree again).
    /// </summary>
    private ExplorerNode FolderViewRoot(SolutionInfo solution)
    {
        var language = System.Globalization.CultureInfo.CurrentUICulture.Name;
        if (_folderViewMemo is { } last && ReferenceEquals(last.Solution, solution) && last.Folders == _foldersVersion && last.Language == language)
        {
            return last.Root;
        }

        var root = SolutionTree.Build(solution, _shell.Solutions.Projects, null, new ExplorerOptions { FolderListings = _folders }, _treeCache);
        _folderViewMemo = (solution, _foldersVersion, language, root);
        return root;
    }

    /// <summary>The tree was built again (tests count them: an expansion or a reveal doesn't).</summary>
    internal int Builds { get; private set; }

    public void Refresh()
    {
        var solutions = _shell.Solutions;
        if (IsFolderView && solutions.Solution is { } folder)
        {
            EnsureFolderRoot(folder);
            if (_filter.Trim() is { Length: > 0 } search)
            {
                // The search box: the whole folder's tree, built and filtered off the UI thread (M57). Until its listing has
                // come, the folders listed are filtered.
                if (_folderSearch is { } whole)
                {
                    _ = FilterAsync(null, search, null, () => SolutionTree.FolderView(folder, whole));
                    return;
                }

                _ = LoadFolderSearchAsync();
                if (_folderSearch is not null)
                {
                    // The listing was there before it was awaited (a busy computer), so the search has already started
                    // over it. Going on would start one over the folders listed only, which made it stale: the box
                    // showed no match until its text changed.
                    return;
                }
            }
        }

        SetRoot(solutions.Solution is not { } solution ? null
            : IsFolderView ? FolderViewRoot(solution)
            : SolutionTree.Build(solution, solutions.Projects, WithAnalyzersFound(solutions.CompilerInputs), new ExplorerOptions
            {
                DiskEntries = _showAllFiles ? _disk : null,
                FrameworkInputs = _frameworkInputs,
            }, _treeCache));
        OnPropertyChanged(nameof(HasSolution));
        OnPropertyChanged(nameof(ShowsTree));
        var reveal = TakePendingReveal();
        if (_root is not null && _filter.Trim() is { Length: > 0 } filter)
        {
            _ = FilterAsync(_root, filter, reveal);
            return;
        }

        CancelFilter();
        var rows = new List<(ExplorerNode Node, int Depth)>();
        if (_root is not null)
        {
            Flatten(_root, 0, rows);
        }

        // The rules agents read (M93), then the user's own scratches.
        if (AgentRulesRoot() is { } rules)
        {
            Flatten(rules, 0, rows);
        }

        // The user's scratches (M85): a root of their own after the solution's, there with or without a solution.
        if (ScratchesRoot() is { } scratches)
        {
            Flatten(scratches, 0, rows);
        }

        Apply(rows);
        AfterRefresh(reveal);
    }

    private void SetRoot(ExplorerNode? root)
    {
        var previous = _root;
        var previousWasFolderView = _rootIsFolderView;
        _root = root;
        _rootIsFolderView = _root is not null && IsFolderView;
        Builds++;
        List<(ExplorerNode Node, ExplorerNode Parent)> relinked = [];
        if (_byId is not null && _byPath is not null && previous is not null && root is not null && !_rootIsFolderView && !previousWasFolderView
            && SameSubtrees(previous, root, relinked))
        {
            // The same projects' subtrees under a new solution node and new solution folders (the tree's cache kept
            // every project): the index stands, with the new nodes above them. Anything else is indexed again.
            _byId[root.Id] = (root, null);
            foreach (var (node, parent) in relinked)
            {
                _byId[node.Id] = (node, parent);
                if (node is { Kind: ExplorerNodeKind.SolutionItem, Path: { } item })
                {
                    _byPath[item] = node;
                }
            }

            IndexReused++;
        }
        else
        {
            _byId = null;
            _byPath = null;
        }

        if (_root is null)
        {
            _withMembers.Clear();
            _loadingRows.Clear();
        }
    }

    /// <summary>A reveal that waited for its node, now in the tree: its ancestors expand in this build's rows.</summary>
    private string? TakePendingReveal()
    {
        if (_pendingReveal is not { } pending || PathTo(pending) is not { } path)
        {
            return null;
        }

        _pendingReveal = null;
        foreach (var ancestor in path.SkipLast(1))
        {
            _expanded.Add(ancestor.Id);
        }

        return pending;
    }

    private void AfterRefresh(string? reveal)
    {
        if (reveal is not null && Rows.FirstOrDefault(r => r.Id == reveal) is { } row)
        {
            Selected = row;
            RevealRequested?.Invoke(this, row);
        }

        if (_trackWhenFound is { } path && SolutionService.PathComparer.Equals(_shell.ActiveEditor?.Model.Path, path) && FindByPath(path) is not null)
        {
            _trackWhenFound = null;
            OnActiveDocumentChanged();
        }

        ResolveSyncWhenListed();
    }

    /// <summary>
    /// A filter's matches, found off the UI thread and shown with one reset, unless the filter or the tree changed meanwhile.
    /// With <paramref name="build"/> (the folder view's search box), the tree is built there too, and taken with the matches.
    /// </summary>
    private async Task FilterAsync(ExplorerNode? root, string filter, string? reveal, Func<ExplorerNode>? build = null)
    {
        var generation = Interlocked.Increment(ref _filterGeneration);
        _filtering = true;
        void Trace(string what)
        {
            _filterTrace.Enqueue($"{generation} {(root is null ? "whole" : "listed")} {what}");
            while (_filterTrace.Count > 8)
            {
                _filterTrace.Dequeue();
            }
        }

        Trace("started");
        bool Stale() => Volatile.Read(ref _filterGeneration) != generation;
        ExplorerNode tree;
        List<(ExplorerNode Node, int Depth)> rows;
        try
        {
            (tree, rows) = await Task.Run(() =>
            {
                var built = root ?? build!();
                var matches = new List<(ExplorerNode, int)>();
                FlattenMatching(built, 0, filter, matches, Stale);
                return (built, matches);
            }).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            Trace("cancelled");
            return;
        }

        Trace($"found {rows.Count} (tree {tree.Children.Count} at its root{(Stale() ? ", stale" : string.Empty)})");
        if (Stale() || (root is not null && !ReferenceEquals(_root, root)) || _filter.Trim() != filter)
        {
            return;
        }

        if (root is null)
        {
            SetRoot(tree);
            reveal = TakePendingReveal();
        }

        _filtering = false;
        var sameSearch = _searchRowsFor == filter && _searchRows is not null;
        if (_searchRowsFor != filter)
        {
            _searchRowsFor = filter;
            _searchCollapsed.Clear(); // another search: its rows start expanded (the same one found again keeps them)
            _searchExpanded.Clear();
        }

        _searchRows = rows;
        // The root shows with any search, and so does a folder that wasn't searched.
        NoMatches = !rows.Exists(r => r.Node.Kind != ExplorerNodeKind.Message && r.Node.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)) ? Localizer.Format("msg.solutionExplorer.nothingMatches", "Nothing matches '{0}'.", filter) : string.Empty;
        if (reveal is not null)
        {
            ExpandSearchDownTo(reveal);
        }

        if (sameSearch)
        {
            // The same search found again (a project changed while it showed): the rows that stayed are patched in
            // place, not all made again.
            Apply(ShownSearchRows());
            AfterRefresh(reveal);
            return;
        }

        ChangeRows(() => Rows.Reset(ShownSearchRows().Select(r => new ExplorerRowViewModel(r.Node, r.Depth, ShowsExpanded(r.Node), ProjectInfoOf, GitStateOf))));
        MarkStartupProject();
        AfterRefresh(reveal);
    }

    private void Flatten(ExplorerNode node, int depth, List<(ExplorerNode, int)> rows)
    {
        if (_seen.Add(node.Id) && node.Kind is ExplorerNodeKind.Solution or ExplorerNodeKind.SolutionFolder)
        {
            _expanded.Add(node.Id);
        }

        node = WithMembers(node);

        rows.Add((node, depth));
        if (_expanded.Contains(node.Id))
        {
            foreach (var child in node.Children)
            {
                Flatten(child, depth + 1, rows);
            }
        }
    }

    /// <summary>The nodes whose names contain <paramref name="filter"/>, with their ancestors, all expanded.</summary>
    private static bool FlattenMatching(ExplorerNode node, int depth, string filter, List<(ExplorerNode, int)> rows, Func<bool> stale)
    {
        if (stale())
        {
            throw new OperationCanceledException();
        }

        var at = rows.Count;
        var any = false;
        if (!IsPackagePath(node)) // the way to a package isn't searched: a referenced project's name is on the way to each of its packages
        {
            foreach (var child in node.Children)
            {
                any |= FlattenMatching(child, depth + 1, filter, rows, stale);
            }
        }

        // A listing's cut row shows with the matches: what it cut wasn't searched (M57).
        if (any || depth == 0 || node.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)
            || (node.Kind == ExplorerNodeKind.Message && node.Id.EndsWith(SolutionTree.CutSuffix, StringComparison.Ordinal)))
        {
            rows.Insert(at, (node, depth));
            if (node is { Kind: ExplorerNodeKind.Folder, IsUnlisted: true })
            {
                // The folder view: a folder the search's listing didn't go into (node_modules, or one past its limit) has
                // nothing to show, and showed as an empty folder (M57).
                rows.Add((new ExplorerNode(node.Id + "|unsearched", ExplorerNodeKind.Message, Localizer.Get("msg.solutionExplorerViewModel.notSearched", "Not searched. Clear the search box and expand the folder to see what is in it.")) { Icon = "dot", IsMuted = true }, depth + 1));
            }

            return true;
        }

        return false;
    }

    /// <summary>The search's rows but those in the folders collapsed in it.</summary>
    private List<(ExplorerNode Node, int Depth)> ShownSearchRows()
    {
        var shown = new List<(ExplorerNode Node, int Depth)>(_searchRows!.Count);
        var hiddenBelow = int.MaxValue;
        foreach (var row in _searchRows)
        {
            if (row.Depth > hiddenBelow)
            {
                continue;
            }

            hiddenBelow = _searchCollapsed.Contains(row.Node.Id) ? row.Depth : int.MaxValue;
            shown.Add(row);
            if (IsPackagePath(row.Node))
            {
                AddPath(row.Node, row.Depth);
            }
        }

        return shown;

        void AddPath(ExplorerNode node, int depth)
        {
            if (_searchExpanded.Contains(node.Id))
            {
                foreach (var step in node.Children)
                {
                    shown.Add((step, depth + 1));
                    AddPath(step, depth + 1);
                }
            }
        }
    }

    /// <summary>A transitive package or a step to it: what is under it is the way from the project to the package.</summary>
    private static bool IsPackagePath(ExplorerNode node) => node.Kind is ExplorerNodeKind.TransitivePackage or ExplorerNodeKind.PackagePathStep;

    // In a search, the transitive packages found start collapsed, and so do the steps to them: the search didn't look there.
    private readonly HashSet<string> _searchExpanded = new(StringComparer.Ordinal);

    /// <summary>The most steps that open with a transitive package: a small graph's paths show whole, a large one's as they're opened.</summary>
    internal const int OpenedSteps = 100;

    /// <summary>A transitive package opens down to itself: a path is mostly one chain, with nothing to choose at each step.</summary>
    private static void OpenPath(ExplorerNode package, HashSet<string> expanded)
    {
        var pending = new Queue<ExplorerNode>(package.Children);
        for (var opened = 0; opened < OpenedSteps && pending.TryDequeue(out var step); opened++)
        {
            if (step.Children.Count == 0)
            {
                continue;
            }

            expanded.Add(step.Id);
            foreach (var next in step.Children)
            {
                pending.Enqueue(next);
            }
        }
    }

    /// <summary>The search's folders collapsed above the node with <paramref name="id"/> expand; whether one did.</summary>
    private bool ExpandSearchDownTo(string id)
    {
        var expanded = false;
        foreach (var ancestor in PathTo(id)?.SkipLast(1) ?? [])
        {
            expanded |= IsPackagePath(ancestor) ? _searchExpanded.Add(ancestor.Id) : _searchCollapsed.Remove(ancestor.Id);
        }

        return expanded;
    }

    /// <summary>A row shows expanded: in the search's rows unless collapsed there, else when it's in the expanded ones.</summary>
    private bool ShowsExpanded(ExplorerNode node) =>
        _searchRows is null ? _expanded.Contains(node.Id)
        : IsPackagePath(node) ? _searchExpanded.Contains(node.Id)
        : !_searchCollapsed.Contains(node.Id);

    /// <summary>
    /// Updates <see cref="Rows"/> in place: only the changed middle part is replaced, with one removal and one insertion,
    /// so scrolling is kept. Row by row, each insertion above the selected row made Avalonia queue a scroll to it: the
    /// list walked through every inserted row, a frame each, with input waiting (M56).
    /// </summary>
    private void Apply(List<(ExplorerNode Node, int Depth)> rows)
    {
        var prefix = 0;
        while (prefix < rows.Count && prefix < Rows.Count && Rows[prefix].Id == rows[prefix].Node.Id && Rows[prefix].Depth == rows[prefix].Depth)
        {
            Rows[prefix].Node = rows[prefix].Node;
            Rows[prefix].IsExpanded = ShowsExpanded(rows[prefix].Node);
            prefix++;
        }

        var suffix = 0;
        while (suffix < rows.Count - prefix && suffix < Rows.Count - prefix
               && Rows[Rows.Count - 1 - suffix].Id == rows[rows.Count - 1 - suffix].Node.Id
               && Rows[Rows.Count - 1 - suffix].Depth == rows[rows.Count - 1 - suffix].Depth)
        {
            var row = Rows[Rows.Count - 1 - suffix];
            row.Node = rows[rows.Count - 1 - suffix].Node;
            row.IsExpanded = ShowsExpanded(row.Node);
            suffix++;
        }

        // The same rows with new nodes (excluded or included under Show All Files, unloaded): their keys follow the nodes.
        if (!ChangeRows(() =>
        {
            Rows.RemoveRange(prefix, Rows.Count - suffix - prefix);
            Rows.InsertRange(prefix, rows.Skip(prefix).Take(rows.Count - suffix - prefix).Select(r => new ExplorerRowViewModel(r.Node, r.Depth, ShowsExpanded(r.Node), ProjectInfoOf, GitStateOf)).ToList());
        }) && _selectedRows.Count > 0)
        {
            SetSelectionContext();
        }

        MarkStartupProject();
    }

    public void SetExpanded(ExplorerRowViewModel row, bool expanded)
    {
        if (_searchRows is not null)
        {
            // The search's rows: only what is shown changes; the tree's own expansion, and its listings, stay as they were.
            if (IsPackagePath(row.Node))
            {
                if (row.HasChildren && (expanded ? _searchExpanded.Add(row.Id) : _searchExpanded.Remove(row.Id)))
                {
                    if (expanded && row.Node.Kind == ExplorerNodeKind.TransitivePackage)
                    {
                        OpenPath(row.Node, _searchExpanded);
                    }

                    Apply(ShownSearchRows());
                }

                return;
            }

            if (row.HasChildren && (expanded ? _searchCollapsed.Remove(row.Id) : _searchCollapsed.Add(row.Id)))
            {
                Apply(ShownSearchRows());
            }

            return;
        }

        if (expanded && row.Node is { Kind: ExplorerNodeKind.File, Path: { } file } && ShowsMembers(row.Node) && !_members.ContainsKey(file))
        {
            _ = LoadMembersAsync(file);
        }
        else if (expanded && IsAnalyzer(row.Node) && !_generated.ContainsKey(GeneratedKey(row.Node)))
        {
            _ = LoadGeneratedAsync(row.Node.ProjectPath!, row.Node.OtherFramework);
        }
        else if (expanded && IsOtherFrameworksAnalyzers(row.Node) && NeedsFramework(row.Node))
        {
            _ = LoadFrameworkAsync(row.Node.ProjectPath!, row.Node.OtherFramework!);
        }
        else if (expanded && IsUnlisted(row.Node))
        {
            // Its projects' listings go into it now (it's in the expanded ones by then): each project whose folder holds it
            // has it, under the same id, and expands with it (two projects can share a folder).
            QueueDiskRefresh(ProjectsHolding(_shell.Solutions.Projects.Keys, [row.Node.Path!]));
        }

        if (!row.HasChildren || (expanded ? !_expanded.Add(row.Id) : !_expanded.Remove(row.Id)))
        {
            return;
        }

        if (expanded && IsFolderView && (row.Node.Kind == ExplorerNodeKind.Solution ? _folderRoot : row.Node.Kind == ExplorerNodeKind.Folder ? row.Node.Path : null) is { } folder)
        {
            // The folder view (M57): the folder is listed now, and so are the listed folders shown again below it, whose
            // rows show at once from their last listings while the new ones come.
            QueueFolderListings([folder, .. _folders.Keys.Where(f => f.Length > folder.Length && IsInFolder(f, folder) && IsShownFolder(f))]);
        }

        if (expanded && row.Node.Kind == ExplorerNodeKind.TransitivePackage)
        {
            OpenPath(row.Node, _expanded);
        }

        // Only the row's own rows change: the tree isn't built again (unless a search's matches are still being found).
        if (_filter.Trim().Length > 0 || Rows.IndexOf(row) < 0)
        {
            Refresh();
        }
        else if (expanded)
        {
            ExpandRows(row);
        }
        else
        {
            CollapseRows(row);
        }
    }

    /// <summary>Shows an expanded row's descendants (with the expansion they had) right below it, with one insertion.</summary>
    private void ExpandRows(ExplorerRowViewModel row)
    {
        var rows = new List<(ExplorerNode Node, int Depth)>();
        foreach (var child in row.Node.Children)
        {
            Flatten(child, row.Depth + 1, rows);
        }

        row.IsExpanded = true;
        row.AgentMark = AgentMarkOf(row);
        Rows.InsertRange(Rows.IndexOf(row) + 1, rows.Select(r => new ExplorerRowViewModel(r.Node, r.Depth, _expanded.Contains(r.Node.Id), ProjectInfoOf, GitStateOf)).ToList());
        MarkStartupProject();
    }

    /// <summary>Hides a collapsed row's descendants, with one removal; a hidden row is no longer selected.</summary>
    private void CollapseRows(ExplorerRowViewModel row)
    {
        var index = Rows.IndexOf(row);
        var end = index + 1;
        while (end < Rows.Count && Rows[end].Depth > row.Depth)
        {
            end++;
        }

        row.IsExpanded = false;
        row.AgentMark = AgentMarkOf(row);
        ChangeRows(() => Rows.RemoveRange(index + 1, end - index - 1));
    }

    public void Toggle(ExplorerRowViewModel row) => SetExpanded(row, !ShowsExpanded(row.Node));

    /// <summary>
    /// Collapses every folder, project and solution folder. During a search, those in the search's rows, down to the top
    /// level: clearing the search puts the tree back as it was.
    /// </summary>
    public void CollapseAll()
    {
        _syncWhenListed = null;
        if (_searchRows is { } search)
        {
            _searchExpanded.Clear();
            _searchCollapsed.UnionWith(search.Where(r => r.Depth > 0 && r.Node.Children.Count > 0).Select(r => r.Node.Id));
            Apply(ShownSearchRows());
            return;
        }

        _expanded.RemoveWhere(id => id != "solution");
        Refresh();
    }

    /// <summary>
    /// The expansion to keep with the solution (ADR 0070): the expanded nodes, and the solution and solution folders
    /// the user collapsed (they start expanded). Node ids are stable across sessions: <c>p:</c>, <c>d:</c> and <c>f:</c>
    /// with the item's path, <c>sf:</c> with the solution folder's id in the solution file.
    /// </summary>
    public (IReadOnlyList<string> Expanded, IReadOnlyList<string> Collapsed) CaptureExpansion() =>
        ([.. _expanded.Order(StringComparer.Ordinal)],
         [.. _seen.Where(id => (id == "solution" || id.StartsWith("sf:", StringComparison.Ordinal)) && !_expanded.Contains(id)).Order(StringComparer.Ordinal)]);

    /// <summary>
    /// Restores the expansion kept with the solution (before its tree loads): nodes expand as they appear, so a
    /// project's folders expand once the project has loaded.
    /// </summary>
    public void LoadExpansion(IEnumerable<string>? expanded, IEnumerable<string>? collapsed)
    {
        _expanded.Clear();
        _seen.Clear();
        _expanded.UnionWith(expanded ?? []);
        _seen.UnionWith(collapsed ?? []);
        Refresh();
    }

    /// <summary>
    /// Reveals <paramref name="id"/> as soon as the node exists (it may come with the next model update). The File System
    /// view has no project nodes: a project's (<c>p:</c>) is its file there.
    /// </summary>
    public void RevealWhenAvailable(string id)
    {
        if (IsFolderView && id.StartsWith("p:", StringComparison.Ordinal))
        {
            id = "f:" + id[2..];
        }

        _pendingReveal = id;
        Reveal(id);
    }

    /// <summary>
    /// Selects a package that a project gets without referencing it, in its Transitive Packages; false when the project
    /// doesn't have it. The Solution view shows, without the search box's text, which could hide it.
    /// </summary>
    public bool RevealTransitivePackage(string project, string package)
    {
        if (ProjectInfoOf(project) is not { } info || SolutionTree.TransitivePackageId(info, package) is not { } id)
        {
            return false;
        }

        ClearFilter();
        if (IsFolderView)
        {
            SetFolderView(false);
        }

        RevealWhenAvailable(id);
        return true;
    }

    /// <summary>
    /// Selects (and reveals) the node with <paramref name="id"/>. Its collapsed ancestors expand: the topmost one's rows
    /// are inserted below it, with one insertion, instead of the tree being built again and every row compared (M56).
    /// </summary>
    public void Reveal(string id)
    {
        if (PathTo(id) is not { } path)
        {
            // The folder view (M57): a file or folder in a folder not listed yet is revealed once the folders down to it are.
            if (IsFolderView && id.Length > 2 && id[0] is 'f' or 'd' && id[1] == ':' && ListFolderDownTo(id[2..]))
            {
                _pendingReveal = id;
            }

            return;
        }

        _syncWhenListed = null; // a newer reveal (Track, a command, a new file) wins over a Sync still waiting for its listing
        if (_pendingReveal == id)
        {
            _pendingReveal = null;
        }

        ExplorerNode? topmost = null;
        var relisted = new List<string>();
        foreach (var ancestor in path.SkipLast(1))
        {
            if (_expanded.Add(ancestor.Id))
            {
                topmost ??= ancestor;
                if (IsFolderView && ancestor is { Kind: ExplorerNodeKind.Folder, IsUnlisted: false, Path: { } folder })
                {
                    relisted.Add(folder); // expanded again: its last listing shows at once, a new one refreshes it
                }
            }
        }

        QueueFolderListings(relisted);

        var top = topmost is null ? null : Rows.FirstOrDefault(r => r.Id == topmost.Id);
        if (_filter.Trim().Length > 0)
        {
            // The search's rows: the folders collapsed in them down to the node expand. The tree's own expansion above
            // shows once the search is cleared.
            if (_searchRows is not null && ExpandSearchDownTo(id))
            {
                Apply(ShownSearchRows());
            }
        }
        else if (top is { IsExpanded: false })
        {
            ExpandRows(top);
        }
        else if (topmost is not null || !Rows.Any(r => r.Id == id))
        {
            Refresh();
        }

        Selected = Rows.FirstOrDefault(r => r.Id == id);
        if (Selected is { } revealed && revealed.Id == id)
        {
            RevealRequested?.Invoke(this, revealed);
        }
    }

    private static List<ExplorerNode>? Path(ExplorerNode node, string id)
    {
        if (node.Id == id)
        {
            return [node];
        }

        if (IsPackagePath(node) && !id.StartsWith(node.Id + "|", StringComparison.Ordinal))
        {
            return null; // the steps to another package, made when they're asked for
        }

        foreach (var child in node.Children)
        {
            if (Path(child, id) is { } path)
            {
                path.Insert(0, node);
                return path;
            }
        }

        return null;
    }

    // ------------------------------------------------------------------ members under files (deferred from M12a)

    public const string ShowMembersSetting = "solutionExplorer.showMembers";

    private readonly Dictionary<string, IReadOnlyList<ExplorerNode>> _members = new(SolutionService.PathComparer);
    private readonly HashSet<string> _loadingMembers = new(SolutionService.PathComparer);

    /// <summary>A C# or VB file in a project: it expands into its types and members.</summary>
    private bool ShowsMembers(ExplorerNode node) =>
        node is { Kind: ExplorerNodeKind.File, Path: { } path, ProjectPath: not null, IsExcluded: false }
        && path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) | path.EndsWith(".vb", StringComparison.OrdinalIgnoreCase)
        && _shell.Workbench.Settings.GetBoolean(ShowMembersSetting, true);

    /// <summary>
    /// A code file's node with its members after its own children (files nested under it): the cached ones, else a
    /// "loading" row that asks for them when the file is expanded.
    /// </summary>
    private ExplorerNode WithMembers(ExplorerNode node)
    {
        if (IsAnalyzer(node))
        {
            return WithGeneratedFiles(node);
        }

        if (IsOtherFrameworksAnalyzers(node))
        {
            return WithFrameworkAnalyzers(node);
        }

        if (node.IsUnlisted)
        {
            // The folder view (M57): expanded (by the user, a reveal, the expansion restored) and not listed yet, it's
            // listed now. It shows "Loading…" until its listing comes.
            var folder = node.Kind == ExplorerNodeKind.Solution ? _folderRoot : node.Path;
            if (folder is not null && (node.Kind == ExplorerNodeKind.Solution || _expanded.Contains(node.Id)) && !IsFolderListing(folder) && IsShownFolder(folder))
            {
                QueueFolderListings([folder]);
            }

            return With(node, LoadingRow(node, "|listing"));
        }

        if (IsUnlisted(node))
        {
            if (_expanded.Contains(node.Id) && !IsListing(node.ProjectPath!))
            {
                // Expanded with another project's copy of a shared folder (one id for both), or by a reveal: its listing
                // goes into it now, as an expansion of this row would. It showed "Loading…" until something else listed it.
                QueueDiskRefresh([node.ProjectPath!]);
            }

            return With(node, LoadingRow(node, "|listing"));
        }

        if (!ShowsMembers(node))
        {
            return node;
        }

        var path = node.Path!;
        if (!_members.TryGetValue(path, out var members))
        {
            if (_expanded.Contains(node.Id))
            {
                _ = LoadMembersAsync(path);
            }

            members = LoadingRow(node, "|members-loading");
        }

        return members.Count == 0 && node.Children.Count == 0 ? node : With(node, members);
    }

    /// <summary>The node's "Loading…" row, the same one each time.</summary>
    private IReadOnlyList<ExplorerNode> LoadingRow(ExplorerNode node, string suffix)
    {
        if (!_loadingRows.TryGetValue(node.Id, out var row))
        {
            _loadingRows[node.Id] = row = [new ExplorerNode(node.Id + suffix, ExplorerNodeKind.Message, Localizer.Get("msg.solutionExplorer.loadingMembers", "Loading…")) { Icon = "dot", ProjectPath = node.ProjectPath }];
        }

        return row;
    }

    /// <summary>The node with <paramref name="members"/> after its own children.</summary>
    private ExplorerNode With(ExplorerNode node, IReadOnlyList<ExplorerNode> members)
    {
        // The same node and members give the same result, so an unchanged row keeps its node and a refresh raises nothing
        // for it: each refresh gave every code file's row a new node, and its thirteen property changes (M56).
        var path = node.Path!;
        if (_withMembers.TryGetValue(path, out var known) && ReferenceEquals(known.Node, node) && ReferenceEquals(known.Members, members))
        {
            return known.Result;
        }

        var result = node with { Children = [.. node.Children, .. members] };
        _withMembers[path] = (node, members, result);
        return result;
    }

    private readonly Dictionary<string, (ExplorerNode Node, IReadOnlyList<ExplorerNode> Members, ExplorerNode Result)> _withMembers = new(SolutionService.PathComparer);
    private readonly Dictionary<string, IReadOnlyList<ExplorerNode>> _loadingRows = new(StringComparer.Ordinal);

    /// <summary>The file's symbols from its language service, as member nodes; then the tree again.</summary>
    private async Task LoadMembersAsync(string path)
    {
        if (!_loadingMembers.Add(path))
        {
            return;
        }

        try
        {
            var language = path.EndsWith(".vb", StringComparison.OrdinalIgnoreCase) ? ShellHost.VisualBasicLanguageId : ShellHost.CSharpLanguageId;
            var client = _shell.Languages.RunningClient(language) ?? _shell.Languages.RunningClient(ShellHost.CSharpLanguageId);
            IReadOnlyList<LanguageServices.Protocol.DocumentSymbol> symbols = client is null
                ? []
                : await client.DocumentSymbolsAsync(LanguageServices.Protocol.DocumentUris.FromPath(path), CancellationToken.None).ConfigureAwait(true);
            _members[path] = MemberNodes(path, symbols);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or JsonRpcRemoteException or JsonRpcConnectionLostException or System.Text.Json.JsonException or OperationCanceledException)
        {
            _members[path] = [];
        }
        finally
        {
            _loadingMembers.Remove(path);
        }

        QueueRefresh();
    }

    /// <summary>Member nodes for a file's symbols: types and their members, namespaces left out (their types take their place).</summary>
    internal static IReadOnlyList<ExplorerNode> MemberNodes(string path, IReadOnlyList<LanguageServices.Protocol.DocumentSymbol> symbols)
    {
        var fileId = "member|" + path;
        IReadOnlyList<ExplorerNode> Nodes(IEnumerable<LanguageServices.Protocol.DocumentSymbol> level, string parent) =>
        [
            .. level.SelectMany(symbol => symbol.Kind is LanguageServices.Protocol.SymbolKind.Namespace or LanguageServices.Protocol.SymbolKind.Package or LanguageServices.Protocol.SymbolKind.Module
                ? Nodes(symbol.Children ?? [], parent)
                : [new ExplorerNode($"{parent}|{symbol.Name}@{symbol.SelectionRange.Start.Line}", ExplorerNodeKind.Member, symbol.Name)
                {
                    Path = path,
                    Icon = SymbolNodeViewModel.IconFor(symbol.Kind),
                    Detail = symbol.Detail,
                    Position = (symbol.SelectionRange.Start.Line, symbol.SelectionRange.Start.Character),
                    Children = Nodes(symbol.Children ?? [], $"{parent}|{symbol.Name}"),
                }]),
        ];

        return Nodes(symbols, fileId);
    }

    /// <summary>
    /// A file changed (an edit, a save, a change on disk): its members, and generated files, are read again when shown,
    /// once typing pauses. Each keystroke cleared them and built the tree again, twice with members or generated files
    /// shown (M56).
    /// </summary>
    public void OnFileChanged(string path)
    {
        _changedFiles.Add(path);
        (_fileChanges ??= _shell.Debouncer(ApplyFileChanges, TimeSpan.FromMilliseconds(500), TimeSpan.FromSeconds(2))).Request();
    }

    /// <summary>
    /// The projects or their source generators changed in the language service (a solution opened again, a build that made
    /// or changed a generator, #943): the generated files are read again when shown.
    /// </summary>
    public void OnGeneratedFilesChanged() =>
        (_fileChanges ??= _shell.Debouncer(ApplyFileChanges, TimeSpan.FromMilliseconds(500), TimeSpan.FromSeconds(2))).Request();

    private readonly HashSet<string> _changedFiles = new(SolutionService.PathComparer);
    private UiDebouncer? _fileChanges;

    private void ApplyFileChanges()
    {
        var generated = _generated.Count > 0;
        _generated.Clear();
        _generatedVersion++;
        var members = false;
        foreach (var path in _changedFiles)
        {
            members |= _members.Remove(path);
        }

        _changedFiles.Clear();
        if (members || generated || _loadingGenerated.Count > 0)
        {
            QueueRefresh();
        }
    }

    // ------------------------------------------------------------------ generated sources under analyzers (deferred from M12a)

    // By project, and for the analyzers of a framework the language service doesn't see, by project and framework.
    private readonly Dictionary<string, IReadOnlyList<LanguageServices.Protocol.GeneratedDocumentInfo>> _generated = new(SolutionService.PathComparer);
    private readonly HashSet<string> _loadingGenerated = new(SolutionService.PathComparer);
    private int _generatedVersion; // moves with each change, so an answer from before one isn't kept

    private static bool IsAnalyzer(ExplorerNode node) =>
        node is { Kind: ExplorerNodeKind.Dependency, ProjectPath: not null } && node.Id.Contains("|" + ReferenceKinds.Analyzer + "|", StringComparison.Ordinal);

    /// <summary>An analyzer with the files its generators made in the project (once known; "Loading…" until then).</summary>
    private ExplorerNode WithGeneratedFiles(ExplorerNode node)
    {
        var project = node.ProjectPath!;
        if (!_generated.TryGetValue(GeneratedKey(node), out var documents))
        {
            if (_expanded.Contains(node.Id))
            {
                _ = LoadGeneratedAsync(project, node.OtherFramework);
            }

            return node with { Children = [new ExplorerNode(node.Id + "|generated-loading", ExplorerNodeKind.Message, Localizer.Get("msg.solutionExplorer.loadingMembers", "Loading…")) { Icon = "dot", ProjectPath = project }] };
        }

        var files = documents.Where(d => string.Equals(d.Assembly, node.Name, StringComparison.OrdinalIgnoreCase)).ToList();
        return files.Count == 0 ? node : node with
        {
            Children = [.. files.Select(d => new ExplorerNode($"{node.Id}|{d.Generator}|{d.HintName}", ExplorerNodeKind.GeneratedFile, d.HintName)
            {
                Path = d.Uri,
                ProjectPath = project,
                Icon = Controls.FileIcons.ForFile(d.HintName),
                Detail = d.Generator.Split('.')[^1],
            })],
        };
    }

    private static string GeneratedKey(string project, string? framework) => framework is null ? project : project + "|" + framework;

    private static string GeneratedKey(ExplorerNode analyzer) => GeneratedKey(analyzer.ProjectPath!, analyzer.OtherFramework);

    private async Task LoadGeneratedAsync(string project, string? framework)
    {
        var key = GeneratedKey(project, framework);
        if (!_loadingGenerated.Add(key))
        {
            return;
        }

        var version = _generatedVersion;
        IReadOnlyList<LanguageServices.Protocol.GeneratedDocumentInfo> documents = [];
        try
        {
            var inputs = framework is null ? null : FrameworkInputs(project, framework);
            if (_shell.Languages.RunningClient(ShellHost.CSharpLanguageId) is { } client && (framework is null || inputs is not null))
            {
                documents = (await client.GeneratedDocumentsAsync(project, CancellationToken.None, inputs is null ? null : Codalus.Workbench.Languages.LanguageService.ProjectDataOf(inputs)).ConfigureAwait(true)).Documents;
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or JsonRpcRemoteException or JsonRpcConnectionLostException or System.Text.Json.JsonException or OperationCanceledException)
        {
            // No files, until the next change.
        }
        finally
        {
            _loadingGenerated.Remove(key);
        }

        if (version == _generatedVersion)
        {
            _generated[key] = documents;
        }

        QueueRefresh(); // and with an answer from before a change, the shown analyzers ask again
    }

    // ------------------------------------------------------------------ analyzers a build made

    // By project: the inputs the build host sent with analyzers marked missing (missingAnalyzers), and the same inputs
    // without the ones a build has made since, which the tree takes while the build host's are the project's.
    private readonly Dictionary<string, (CompilerInputsInfo Sent, CompilerInputsInfo Inputs)> _analyzersFound = new(SolutionService.PathComparer);

    /// <summary>
    /// After a build, the analyzers the build host marked missing are looked for again, off the UI thread and through the
    /// file system of the build host's paths. A build doesn't run design-time builds again, so a source generator built
    /// from the solution (on a fresh clone, an analyzer another project of it outputs) kept its warning until the project's
    /// next one (M56). Each look starts from the build host's list, not the last one's result, so a Clean that deletes what
    /// a build made shows it missing again.
    /// </summary>
    private void FindMissingAnalyzers()
    {
        var marked = _shell.Solutions.CompilerInputs.Values.Where(sent => sent.MissingAnalyzers is { Length: > 0 }).ToList();
        if (marked.Count > 0)
        {
            _ = FindMissingAnalyzersAsync(marked);
        }
    }

    private async Task FindMissingAnalyzersAsync(List<CompilerInputsInfo> marked)
    {
        var found = await Task.Run(async () =>
        {
            var results = new List<(CompilerInputsInfo Sent, string[]? Missing)>();
            foreach (var sent in marked)
            {
                var missing = new List<string>();
                foreach (var analyzer in sent.MissingAnalyzers!)
                {
                    // A relative path (an Analyzer item's own) is the project folder's, as the build host takes it; one that
                    // can't be looked at (a remote window's connection lost) stays missing.
                    try
                    {
                        var path = System.IO.Path.GetFullPath(analyzer, System.IO.Path.GetDirectoryName(sent.Path)!);
                        if (!await Codalus.Workbench.FileSystem.FileSystems.FileExistsAsync(path, CancellationToken.None).ConfigureAwait(false))
                        {
                            missing.Add(analyzer);
                        }
                    }
                    catch (Exception ex) when (ex is IOException or ArgumentException or InvalidOperationException or JsonRpcRemoteException or JsonRpcConnectionLostException)
                    {
                        missing.Add(analyzer);
                    }
                }

                results.Add((sent, missing.Count == 0 ? null : [.. missing]));
            }

            return results;
        }).ConfigureAwait(true);

        var changed = false;
        foreach (var (sent, missing) in found)
        {
            if (!ReferenceEquals(_shell.Solutions.CompilerInputs.GetValueOrDefault(sent.Path), sent))
            {
                continue; // the build host sent newer inputs meanwhile: it marked them itself
            }

            if (missing?.Length == sent.MissingAnalyzers!.Length)
            {
                changed |= _analyzersFound.Remove(sent.Path); // all still missing, or again: the build host's marks stand
            }
            else if (!_analyzersFound.TryGetValue(sent.Path, out var known) || !ReferenceEquals(known.Sent, sent)
                     || !(known.Inputs.MissingAnalyzers ?? []).SequenceEqual(missing ?? []))
            {
                _analyzersFound[sent.Path] = (sent, sent with { MissingAnalyzers = missing }); // a new instance only when it changed, for the tree's cache
                changed = true;
            }
        }

        if (changed)
        {
            QueueRefresh();
        }
    }

    /// <summary>The build host's inputs, with the analyzers a build made since unmarked (the same instances each time, for the tree's cache).</summary>
    private IReadOnlyDictionary<string, CompilerInputsInfo> WithAnalyzersFound(IReadOnlyDictionary<string, CompilerInputsInfo> sent)
    {
        if (_analyzersFound.Count == 0)
        {
            return sent;
        }

        var inputs = new Dictionary<string, CompilerInputsInfo>(sent, SolutionService.PathComparer);
        foreach (var (project, found) in _analyzersFound.ToList())
        {
            if (inputs.TryGetValue(project, out var current) && ReferenceEquals(current, found.Sent))
            {
                inputs[project] = found.Inputs;
            }
            else
            {
                _analyzersFound.Remove(project); // newer inputs, which the build host marked itself
            }
        }

        return inputs;
    }

    // ------------------------------------------------------------------ activation

    /// <summary>A single click on a file shows it in the preview tab, keeping focus here.</summary>
    public async Task PreviewAsync(ExplorerRowViewModel row)
    {
        if (row.Node is { Kind: ExplorerNodeKind.File or ExplorerNodeKind.SolutionItem or ExplorerNodeKind.Scratch or ExplorerNodeKind.AgentRule, Path: { } path } && File.Exists(path))
        {
            await _shell.OpenFileAsync(path, preview: true).ConfigureAwait(true);
        }
        else if (row.Node is { Kind: ExplorerNodeKind.Member, Path: { } member, Position: { } at })
        {
            await _shell.OpenFileAsync(member, preview: true, new LanguageServices.Protocol.Position(at.Line, at.Character)).ConfigureAwait(true);
        }
        else if (row.Node is { Kind: ExplorerNodeKind.GeneratedFile, Path: { } generated })
        {
            await _shell.OpenVirtualAsync(generated, null).ConfigureAwait(true);
        }
    }

    /// <summary>
    /// Enter or double-click: files open, an SDK-style project opens its project file (as in the classic IDE; a
    /// non-SDK-style one, or one that isn't loaded, expands or collapses), other containers expand or collapse, project
    /// references jump to the project. In the folder view a solution file opens the solution, as the classic IDE's does (the
    /// open solution's own file shows its Solution view).
    /// </summary>
    public async Task ActivateAsync(ExplorerRowViewModel row)
    {
        switch (row.Node)
        {
            case { Kind: ExplorerNodeKind.File, Path: { } own } when IsFolderView && _shell.Solutions.Solution is { FilterPath: null } open && SolutionService.PathComparer.Equals(open.Path, own) && SolutionTree.IsSolutionFile(own):
                SetFolderView(false);
                break;
            case { Kind: ExplorerNodeKind.File, Path: { } solution } when IsFolderView && SolutionTree.IsSolutionFile(solution):
                await _shell.OpenSolutionAsync(solution).ConfigureAwait(true);
                break;
            case { Kind: ExplorerNodeKind.Project, Path: { } project } when _shell.Solutions.Projects.TryGetValue(project, out var info)
                && info is { State: ProjectStates.Loaded, IsNonSdkStyle: false } && File.Exists(project):
                await _shell.OpenFileAsync(project).ConfigureAwait(true);
                break;
            case { Kind: ExplorerNodeKind.File or ExplorerNodeKind.SolutionItem or ExplorerNodeKind.Scratch or ExplorerNodeKind.AgentRule, Path: { } path }:
                await _shell.OpenFileAsync(path).ConfigureAwait(true);
                break;
            case { Kind: ExplorerNodeKind.GeneratedFile, Path: { } generated }:
                await _shell.OpenVirtualAsync(generated, null).ConfigureAwait(true);
                break;
            case { Kind: ExplorerNodeKind.Member, Path: { } member, Position: { } at }:
                await _shell.OpenFileAsync(member, preview: false, new LanguageServices.Protocol.Position(at.Line, at.Character)).ConfigureAwait(true);
                break;
            case { Kind: ExplorerNodeKind.Dependency, Path: { } target } when target.EndsWith("proj", StringComparison.OrdinalIgnoreCase):
                Reveal("p:" + target);
                break;
            default:
                Toggle(row);
                break;
        }
    }

    // ------------------------------------------------------------------ operations

    private ExplorerNode? Node => Selected?.Node;

    /// <summary>The selected scratch file (M85), for its commands.</summary>
    public string? SelectedScratch => Node is { Kind: ExplorerNodeKind.Scratch, Path: { } path } ? path : null;

    /// <summary>The folder new items go into: the selected folder or project, or the selected file's folder.</summary>
    private string? TargetDirectory => Node switch
    {
        { Kind: ExplorerNodeKind.Solution, Path: { } root } when IsFolderView || _shell.Solutions.Solution?.IsFolder == true => root,
        { Kind: ExplorerNodeKind.Folder, Path: { } folder } => folder,
        { Kind: ExplorerNodeKind.Project, Path: { } project } => System.IO.Path.GetDirectoryName(project),
        { Kind: ExplorerNodeKind.File, Path: { } file } => System.IO.Path.GetDirectoryName(file),
        _ => null,
    };

    public async Task NewFileAsync()
    {
        if (TargetDirectory is not { } directory)
        {
            return;
        }

        var name = await _shell.Dialogs.InputAsync(Localizer.Get("msg.solutionExplorerViewModel.newFile", "New File"), Localizer.Format("msg.solutionExplorerViewModel.createAFileIn", "Create a file in {0}.", Display(directory)), "NewFile.cs", n => ValidateName(directory, n), (0, 7)).ConfigureAwait(true);
        if (name is not null && await TryAsync(() => _shell.Solutions.CreateFileAsync(System.IO.Path.Combine(directory, name), Template(directory, name), CancellationToken.None)).ConfigureAwait(true) is { } result)
        {
            await _shell.OpenTextFileAsync(result.CreatedPaths[0], string.Empty).ConfigureAwait(true);
        }
    }

    public async Task NewFolderAsync()
    {
        if (TargetDirectory is not { } directory)
        {
            return;
        }

        var name = await _shell.Dialogs.InputAsync(Localizer.Get("msg.solutionExplorerViewModel.newFolder", "New Folder"), Localizer.Format("msg.solutionExplorerViewModel.createAFolderIn", "Create a folder in {0}.", Display(directory)), "NewFolder", n => ValidateName(directory, n)).ConfigureAwait(true);
        if (name is not null)
        {
            await TryAsync(() => _shell.Solutions.CreateFolderAsync(System.IO.Path.Combine(directory, name), CancellationToken.None)).ConfigureAwait(true);
        }
    }

    public async Task RenameAsync()
    {
        switch (SingleSelected?.Node)
        {
            case { Kind: ExplorerNodeKind.SolutionFolder, SolutionFolderId: { } id, Name: var current }:
            {
                var name = await _shell.Dialogs.InputAsync(Localizer.Get("msg.solutionExplorerViewModel.renameSolutionFolder", "Rename Solution Folder"), Localizer.Get("msg.solutionExplorerViewModel.newName", "New name:"), current, n => string.IsNullOrWhiteSpace(n) || n.IndexOfAny(['/', '\\']) >= 0 ? Localizer.Get("msg.solutionExplorerViewModel.enterANameWithoutSlashes", "Enter a name without slashes.") : null).ConfigureAwait(true);
                if (name is not null && name != current)
                {
                    await TryAsync(() => _shell.Solutions.RenameSolutionFolderAsync(id, name, CancellationToken.None)).ConfigureAwait(true);
                }

                break;
            }

            case { Kind: ExplorerNodeKind.File or ExplorerNodeKind.Folder or ExplorerNodeKind.Project, Path: { } path, IsLinked: false }:
                await RenamePathAsync(path, SingleSelected.Node.Kind).ConfigureAwait(true);
                break;
            case { Kind: ExplorerNodeKind.Scratch, Path: { } scratch }:
                await _shell.RenameScratchAsync(scratch).ConfigureAwait(true);
                break;
        }
    }

    /// <summary>
    /// Asks for a new name for a file, folder or project file, with its name (not its extension) selected, and renames
    /// it. Returns the new path, or null when it wasn't renamed.
    /// </summary>
    private async Task<string?> RenamePathAsync(string path, ExplorerNodeKind kind)
    {
        var directory = System.IO.Path.GetDirectoryName(path)!;
        var current = System.IO.Path.GetFileName(path);
        var stem = kind == ExplorerNodeKind.Folder ? current.Length : System.IO.Path.GetFileNameWithoutExtension(current).Length;
        var name = await _shell.Dialogs.InputAsync(
            kind == ExplorerNodeKind.Project ? Localizer.Get("msg.solutionExplorerViewModel.renameProjectFile", "Rename Project File") : Localizer.Get("msg.solutionExplorerViewModel.rename", "Rename"),
            Localizer.Format("msg.solutionExplorerViewModel.newNameFor", "New name for '{0}':", current),
            current,
            n => n == current ? null : ValidateName(directory, n, current),
            (0, stem == 0 ? current.Length : stem)).ConfigureAwait(true);
        if (name is null || name == current)
        {
            return null;
        }

        var renamed = System.IO.Path.Combine(directory, name);
        return await TryAsync(() => _shell.Solutions.RenameAsync(path, renamed, CancellationToken.None)).ConfigureAwait(true) is null ? null : renamed;
    }

    public async Task DeleteAsync()
    {
        if (_selectedRows.Count > 1)
        {
            await DeleteSelectedFilesAsync().ConfigureAwait(true);
            return;
        }

        switch (Node)
        {
            case { Kind: ExplorerNodeKind.SolutionFolder, SolutionFolderId: { } id, Name: var name }:
                if (await _shell.Dialogs.ConfirmAsync(Localizer.Get("msg.solutionExplorerViewModel.removeSolutionFolder", "Remove Solution Folder"), Localizer.Format("msg.solutionExplorerViewModel.removeTheSolutionFolderAndEverything", "Remove the solution folder '{0}' and everything in it from the solution? Projects stay on disk.", name), Localizer.Get("msg.solutionExplorerViewModel.remove", "Remove"), danger: true).ConfigureAwait(true))
                {
                    await TryAsync(() => _shell.Solutions.RemoveSolutionFolderAsync(id, CancellationToken.None)).ConfigureAwait(true);
                }

                break;
            case { Kind: ExplorerNodeKind.Project, Path: { } project }:
                await RemoveProjectAsync(project).ConfigureAwait(true);
                break;
            case { Kind: ExplorerNodeKind.Dependency, ProjectPath: { } owner, Path: { } target } when target.EndsWith("proj", StringComparison.OrdinalIgnoreCase):
                await TryAsync(() => _shell.Solutions.RemoveProjectReferenceAsync(owner, target, CancellationToken.None)).ConfigureAwait(true);
                break;
            case { Kind: ExplorerNodeKind.File or ExplorerNodeKind.Folder, Path: { } path, IsLinked: false, Name: var name }:
                if (await _shell.Dialogs.ConfirmAsync(Localizer.Get("msg.solutionExplorerViewModel.delete", "Delete"), Localizer.Format("msg.solutionExplorerViewModel.moveToThe", "Move '{0}' to the {1}?", name, TrashName), Localizer.Get("msg.solutionExplorerViewModel.delete", "Delete"), danger: true).ConfigureAwait(true))
                {
                    await TryAsync(() => _shell.Solutions.DeleteAsync([path], CancellationToken.None)).ConfigureAwait(true);
                }

                break;
            case { Kind: ExplorerNodeKind.Scratch, Path: { } scratch }:
                await _shell.DeleteScratchAsync(scratch).ConfigureAwait(true);
                break;
        }
    }

    public async Task RemoveProjectAsync(string project)
    {
        if (await _shell.Dialogs.ConfirmAsync(Localizer.Get("msg.solutionExplorerViewModel.removeProject", "Remove Project"), Localizer.Format("msg.solutionExplorerViewModel.removeFromTheSolutionItsFiles", "Remove '{0}' from the solution? Its files stay on disk.", System.IO.Path.GetFileNameWithoutExtension(project)), Localizer.Get("msg.solutionExplorerViewModel.remove", "Remove")).ConfigureAwait(true))
        {
            await TryAsync(() => _shell.Solutions.RemoveProjectAsync(project, CancellationToken.None)).ConfigureAwait(true);
        }
    }

    private static string TrashName => OperatingSystem.IsWindows() ? Localizer.Get("msg.solutionExplorerViewModel.recycleBin", "Recycle Bin") : Localizer.Get("msg.solutionExplorerViewModel.trash", "Trash");

    public void Cut() => _clipboard = EditableFiles() is { Count: > 0 } paths ? (paths, true) : _clipboard;

    public void Copy() => _clipboard = EditableFiles() is { Count: > 0 } paths ? (paths, false) : _clipboard;

    public bool CanPaste => _clipboard is not null;

    public async Task PasteAsync()
    {
        // Several selected files and folders: into the folder they are all in, beside them.
        if (_clipboard is not { } clip || (_selectedRows.Count > 1 ? SharedFolder() : TargetDirectory) is not { } directory)
        {
            return;
        }

        // A folder copied and pasted with itself selected is copied beside itself, as a file is, not into itself.
        if (!clip.Cut && _selectedRows.Count == 1 && clip.Paths is [var only] && Directory.Exists(only) && SolutionService.PathComparer.Equals(System.IO.Path.TrimEndingDirectorySeparator(only), System.IO.Path.TrimEndingDirectorySeparator(directory)))
        {
            directory = System.IO.Path.GetDirectoryName(System.IO.Path.TrimEndingDirectorySeparator(only))!;
        }

        if (await TryAsync(() => _shell.Solutions.MoveAsync(clip.Paths, directory, copy: !clip.Cut, CancellationToken.None)).ConfigureAwait(true) is not { } result)
        {
            return;
        }

        if (clip.Cut)
        {
            _clipboard = null;
            return;
        }

        // A copy pasted into its own folder is named "Order - Copy.cs" (#682): it's selected and Rename opens on it, as
        // in the classic IDE, so its name can be typed at once (Esc keeps the copy's name).
        if (clip.Paths is [var source] && result.CreatedPaths is [var created] && System.IO.Path.GetFileName(System.IO.Path.TrimEndingDirectorySeparator(source)) != System.IO.Path.GetFileName(created))
        {
            var prefix = Directory.Exists(created) ? "d:" : "f:";
            RevealWhenAvailable(prefix + created);
            if (await RenamePathAsync(created, prefix == "d:" ? ExplorerNodeKind.Folder : ExplorerNodeKind.File).ConfigureAwait(true) is { } renamed)
            {
                RevealWhenAvailable(prefix + renamed);
            }
        }
    }

    /// <summary>The nodes being dragged (a linked file moves its link, not a file).</summary>
    private IReadOnlyList<ExplorerNode> _dragSource = [];

    /// <summary>The view started dragging <paramref name="nodes"/>.</summary>
    public void BeginDrag(IReadOnlyList<ExplorerNode> nodes) => _dragSource = nodes;

    /// <summary>Whether <paramref name="target"/> is one of several nodes being dragged: dropped on themselves they stay where they are.</summary>
    public bool IsDragged(ExplorerNode target) => _dragSource.Count > 1 && _dragSource.Any(n => n.Id == target.Id);

    /// <summary>The drag ended, dropped here, elsewhere or nowhere.</summary>
    public void EndDrag() => _dragSource = [];

    private static string? DropDirectory(ExplorerNode target) => target switch
    {
        { Kind: ExplorerNodeKind.Folder, Path: { } folder } => folder,
        { Kind: ExplorerNodeKind.Project, Path: { } project } => System.IO.Path.GetDirectoryName(project),
        { Kind: ExplorerNodeKind.File, Path: { } file, IsLinked: false } => System.IO.Path.GetDirectoryName(file),
        { Kind: ExplorerNodeKind.Solution, Path: { } root } when Directory.Exists(root) => root,
        _ => null,
    };

    /// <summary>
    /// Drag and drop: moves (or with Ctrl, copies) <paramref name="paths"/> into the folder or project of
    /// <paramref name="target"/>. Into another project, the files' items go with them (ADR 0033); a linked file moves (or
    /// copies) its link instead.
    /// </summary>
    public async Task DropAsync(IReadOnlyList<string> paths, ExplorerNode target, bool copy)
    {
        var directory = DropDirectory(target);
        var sources = _dragSource;
        var onItself = IsDragged(target);
        _dragSource = [];
        if (directory is null || onItself)
        {
            return;
        }

        // The files first: when they can't all move, the links dragged with them stay too.
        var links = target.ProjectPath is null ? [] : sources.Where(s => s is { IsLinked: true, Path: { } linked, ProjectPath: not null } && paths.Contains(linked, SolutionService.PathComparer)).ToList();
        var moving = paths.Where(p => !SolutionService.PathComparer.Equals(System.IO.Path.GetDirectoryName(p), directory) && !links.Exists(l => SolutionService.PathComparer.Equals(l.Path, p))).ToList();
        if (moving.Count > 0 && await TryAsync(() => _shell.Solutions.MoveAsync(moving, directory, copy, CancellationToken.None)).ConfigureAwait(true) is null)
        {
            return;
        }

        foreach (var link in links)
        {
            if (!await TryAsync(() => DropLinkAsync(link.Path!, link.ProjectPath!, target.ProjectPath!, directory, copy)).ConfigureAwait(true))
            {
                return;
            }
        }
    }

    /// <summary>Moves (or copies) a linked file's link into <paramref name="directory"/> of the project <paramref name="to"/>.</summary>
    private async Task DropLinkAsync(string linked, string from, string to, string directory, bool copy)
    {
        if (SolutionService.PathComparer.Equals(from, to))
        {
            var relative = System.IO.Path.GetRelativePath(System.IO.Path.GetDirectoryName(to)!, directory);
            var link = (relative == "." ? string.Empty : relative.Replace('/', '\\') + "\\") + System.IO.Path.GetFileName(linked);
            await _shell.ProjectItems.SetAsync(to, linked, null, new Dictionary<string, string?> { [ItemMetadataNames.Link] = link }, CancellationToken.None).ConfigureAwait(true);
            return;
        }

        await _shell.ProjectItems.AddExistingAsync(to, directory, [linked], asLink: true, CancellationToken.None).ConfigureAwait(true);
        if (!copy)
        {
            await _shell.ProjectItems.ExcludeAsync(from, [linked], CancellationToken.None).ConfigureAwait(true);
        }
    }

    /// <summary>Files dropped from the file manager: copied into the folder (and made items of its project).</summary>
    public async Task DropExternalAsync(IReadOnlyList<string> paths, ExplorerNode target)
    {
        if (DropDirectory(target) is not { } directory)
        {
            return;
        }

        var files = paths.Where(File.Exists).ToList();
        var folders = paths.Where(Directory.Exists).ToList();
        if (target.ProjectPath is { } project && !IsFolderView && _shell.Solutions.Solution is { Trusted: true } && files.Count > 0)
        {
            await TryAsync(() => _shell.ProjectItems.AddExistingAsync(project, directory, files, asLink: false, CancellationToken.None)).ConfigureAwait(true);
            files.Clear();
        }

        if (files.Count + folders.Count > 0)
        {
            await TryAsync(() => _shell.Solutions.MoveAsync([.. files, .. folders], directory, copy: true, CancellationToken.None)).ConfigureAwait(true);
        }
    }

    public async Task AddSolutionFolderAsync()
    {
        var parent = Node is { Kind: ExplorerNodeKind.SolutionFolder, SolutionFolderId: { } id } ? id : null;
        var name = await _shell.Dialogs.InputAsync(Localizer.Get("msg.solutionExplorerViewModel.newSolutionFolder", "New Solution Folder"), Localizer.Get("msg.solutionExplorerViewModel.name", "Name:"), "New Folder", n => string.IsNullOrWhiteSpace(n) || n.IndexOfAny(['/', '\\']) >= 0 ? Localizer.Get("msg.solutionExplorerViewModel.enterANameWithoutSlashes", "Enter a name without slashes.") : null).ConfigureAwait(true);
        if (name is not null)
        {
            await TryAsync(() => _shell.Solutions.AddSolutionFolderAsync(name, parent, CancellationToken.None)).ConfigureAwait(true);
        }
    }

    public async Task AddProjectReferenceAsync()
    {
        if (Node?.ProjectPath is not { } project || _shell.Solutions.Solution is not { } solution || _shell.RefuseSharedProject(project))
        {
            return;
        }

        // (A shared project is imported, not referenced: it has no output to reference.)
        var existing = _shell.Solutions.Projects.GetValueOrDefault(project)?.References.Where(r => r.Kind == ReferenceKinds.Project).Select(r => r.Path).ToHashSet(SolutionService.PathComparer) ?? [];
        var candidates = solution.Projects
            .Where(p => !SolutionService.PathComparer.Equals(p.Path, project) && !existing.Contains(p.Path) && _shell.Solutions.Projects.GetValueOrDefault(p.Path)?.IsSharedProject != true)
            .Select(p => new QuickPickItem(p.Name) { Detail = Display(p.Path), Tag = p.Path })
            .ToList();
        if (candidates.Count == 0)
        {
            _shell.Workbench.Notifications.Info(Localizer.Get("msg.solutionExplorerViewModel.everyOtherProjectOfTheSolution", "Every other project of the solution is already referenced."));
            return;
        }

        if (await _shell.Palette.ShowAsync(candidates, Localizer.Format("msg.solutionExplorerViewModel.addAProjectReferenceTo", "Add a project reference to {0}", System.IO.Path.GetFileNameWithoutExtension(project))).ConfigureAwait(true) is { Tag: string reference })
        {
            await TryAsync(() => _shell.Solutions.AddProjectReferenceAsync(project, reference, CancellationToken.None)).ConfigureAwait(true);
        }
    }

    /// <summary>Copy Path: the selected item's, or each selected item's on a line of its own.</summary>
    public async Task CopyPathAsync()
    {
        if (SelectedPaths is { Count: > 0 } paths && _shell.Window?.Clipboard is { } clipboard)
        {
            await Codalus.Shell.Infrastructure.SafeClipboard.TrySetTextAsync(clipboard, string.Join(Environment.NewLine, paths)).ConfigureAwait(true);
        }
    }

    public void RevealInFileManager()
    {
        if (Node?.Path is { } path)
        {
            try
            {
                _shell.RevealPath(path);
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                _shell.Workbench.Notifications.Error(Localizer.Format("msg.solutionExplorerViewModel.couldNotOpenTheFileManager", "Could not open the file manager: {0}", ex.Message));
            }
        }
    }

    // ------------------------------------------------------------------ helpers

    private string Display(string path) =>
        _shell.Solutions.Solution is { } solution ? System.IO.Path.GetRelativePath(solution.Directory, path) : path;

    private static string? ValidateName(string directory, string name, string? current = null)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return Localizer.Get("msg.solutionExplorerViewModel.enterAName", "Enter a name.");
        }

        if (name.IndexOfAny(System.IO.Path.GetInvalidFileNameChars()) >= 0 || name.IndexOfAny(['/', '\\']) >= 0 || name is "." or "..")
        {
            return Localizer.Get("msg.solutionExplorerViewModel.nameHasInvalidCharacters", "The name contains characters that aren't allowed in file names.");
        }

        var target = System.IO.Path.Combine(directory, name);
        var caseOnlyRename = current is not null && string.Equals(current, name, StringComparison.OrdinalIgnoreCase);
        return !caseOnlyRename && (File.Exists(target) || Directory.Exists(target)) ? Localizer.Format("msg.solutionExplorerViewModel.alreadyExistsHere", "'{0}' already exists here.", name) : null;
    }

    /// <summary>
    /// A starting point for new C# files: a class named after the file, in the namespace the project name and the
    /// folder imply (as the classic IDE does). Other files start empty.
    /// </summary>
    private string? Template(string directory, string name)
    {
        var type = System.IO.Path.GetFileNameWithoutExtension(name);
        if (!name.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) || !System.Text.RegularExpressions.Regex.IsMatch(type, "^[A-Za-z_][A-Za-z0-9_]*$"))
        {
            return null;
        }

        var segments = new List<string>();
        if (Node?.ProjectPath is { } project)
        {
            segments.Add(System.IO.Path.GetFileNameWithoutExtension(project));
            var relative = System.IO.Path.GetRelativePath(System.IO.Path.GetDirectoryName(project)!, directory);
            if (relative != ".")
            {
                segments.AddRange(relative.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries));
            }
        }

        var ns = string.Join('.', segments.SelectMany(s => s.Split('.')).Select(Identifier));
        return ns.Length == 0
            ? $"public class {type}\n{{\n}}\n"
            : $"namespace {ns};\n\npublic class {type}\n{{\n}}\n";
    }

    private static string Identifier(string segment)
    {
        var chars = segment.Select(c => char.IsLetterOrDigit(c) || c == '_' ? c : '_').ToArray();
        var text = new string(chars);
        return text.Length > 0 && char.IsDigit(text[0]) ? "_" + text : text;
    }

    /// <summary>Runs an operation; failures become a notification with the host's message.</summary>
    private async Task<T?> TryAsync<T>(Func<Task<T>> operation)
        where T : class
    {
        try
        {
            return await operation().ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is JsonRpcRemoteException or InvalidOperationException or JsonRpcConnectionLostException or OperationCanceledException)
        {
            _shell.Workbench.Notifications.Error(ex.Message);
            return null;
        }
    }

    private async Task<bool> TryAsync(Func<Task> operation) => await TryAsync<object>(async () =>
    {
        await operation().ConfigureAwait(true);
        return new object();
    }).ConfigureAwait(true) is not null;
}
