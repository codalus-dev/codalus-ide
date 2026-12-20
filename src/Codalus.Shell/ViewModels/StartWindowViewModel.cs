using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;
using Codalus.Shell.Controls;
using Codalus.Shell.Infrastructure;
using Codalus.Workbench.Localization;
using Codalus.Workbench.Projects;

namespace Codalus.Shell.ViewModels;

/// <summary>A row of the start window's list: a group's heading or a recent entry.</summary>
public abstract class StartRowViewModel : ObservableObject;

public sealed class StartGroupRowViewModel(string title) : StartRowViewModel
{
    public string Title { get; } = title;
}

public sealed class StartEntryRowViewModel(RecentEntry entry, RecentListViewModel owner, PathState? kind = null) : StartRowViewModel
{
    private PathState? _kind = kind;

    public RecentEntry Entry { get; } = entry;

    public string Name => Entry.Name;

    public string Folder => Path.GetDirectoryName(Entry.Path) ?? Entry.Path;

    /// <summary>
    /// What the entry is on disk once its probe has answered, null until then (M56: probed off the UI thread, never in a
    /// getter, as a share that is offline waits for the network's timeout). One that isn't there, or whose probe didn't
    /// answer in time, shows as not found.
    /// </summary>
    public PathState? Kind
    {
        get => _kind;
        internal set
        {
            if (SetField(ref _kind, value))
            {
                OnPropertyChanged(nameof(Icon));
                OnPropertyChanged(nameof(Exists));
                OnPropertyChanged(nameof(AccessibleName));
            }
        }
    }

    /// <summary>A folder's icon for a folder, else a file's (a missing entry's too); until the probe answers, what the name suggests.</summary>
    public string Icon => (_kind ?? PathProbe.Guess(Entry.Path)) == PathState.Folder ? FileIcons.ForFolder(Entry.Name, open: false) : FileIcons.ForFile(Entry.Name);

    /// <summary>When it was last opened, in the user's format; blank for entries from before M38 (no time kept).</summary>
    public string Opened => Entry.LastOpened == DateTimeOffset.MinValue ? string.Empty : Entry.LastOpened.ToLocalTime().ToString("g", CultureInfo.CurrentCulture);

    public bool Exists => _kind is null or PathState.File or PathState.Folder;

    public bool IsPinned => Entry.Pinned;

    public string PinTitle => Entry.Pinned ? Localizer.Get("msg.startWindow.unpin", "Unpin") : Localizer.Get("msg.startWindow.pin", "Pin");

    public string AccessibleName => Exists ? $"{Name}, {Folder}" : Localizer.Format("msg.startWindow.missingEntry", "{0}, not found", Name);

    public ICommand OpenCommand => new RelayCommand(() => owner.Open(this));

    public ICommand PinCommand => new RelayCommand(() => owner.SetPinned(this, !Entry.Pinned));

    public ICommand RemoveCommand => new RelayCommand(() => owner.Remove(this));

    public ICommand CopyPathCommand => new RelayCommand(() => owner.CopyPath(this));

    public ICommand OpenInNewWindowCommand => new RelayCommand(() => owner.OpenInNewWindow(this));
}

/// <summary>
/// Recent solutions, projects and folders in groups (Pinned, Today, Yesterday, This week, This month, Older), filtered by
/// the search box: the start window's list (M38) and the Start page's (1.5). Each row is probed off the UI thread once.
/// </summary>
public class RecentListViewModel : ObservableObject, IDisposable
{
    private readonly Func<DateTimeOffset> _clock;
    private readonly Dictionary<string, PathState> _kinds = new(StringComparer.Ordinal);
    private readonly HashSet<string> _probed = new(StringComparer.Ordinal);
    private readonly EventHandler _onRecentChanged;
    private string _search = string.Empty;
    private StartRowViewModel? _selected;

    public RecentListViewModel(ShellHost shell, Func<DateTimeOffset>? clock = null)
    {
        Shell = shell;
        _clock = clock ?? (() => DateTimeOffset.Now);
        _onRecentChanged = (_, _) => Ui.Post(Refresh);
        shell.Recent.Changed += _onRecentChanged;
        Refresh();
    }

    protected ShellHost Shell { get; }

    public ObservableCollection<StartRowViewModel> Rows { get; } = [];

    public string Search
    {
        get => _search;
        set
        {
            if (SetField(ref _search, value ?? string.Empty))
            {
                Refresh();
            }
        }
    }

    public StartRowViewModel? Selected
    {
        get => _selected;
        set => SetField(ref _selected, value);
    }

    public bool IsEmpty => !Rows.OfType<StartEntryRowViewModel>().Any();

    /// <summary>Whether the list has no entries at all, whatever the search (the Start page's empty state).</summary>
    public bool HasNoRecent => Shell.Recent.Entries.Count == 0;

    /// <summary>"No recent solutions yet", or nothing matching the search.</summary>
    public string EmptyText => _search.Length > 0
        ? Localizer.Get("msg.startWindow.noMatches", "Nothing recent matches the search.")
        : Localizer.Get("msg.startWindow.noRecents", "Solutions, projects and folders you open will be listed here.");

    /// <summary>How many entries there are, or how many match the search ("2 of 9").</summary>
    public string CountText
    {
        get
        {
            var total = Shell.Recent.Entries.Count;
            var shown = Rows.OfType<StartEntryRowViewModel>().Count();
            return total == 0 ? string.Empty
                : _search.Length > 0 ? Localizer.Format("msg.startWindow.matchCount", "{0} of {1}", shown, total)
                : total == 1 ? Localizer.Get("msg.startWindow.oneEntry", "1 entry")
                : Localizer.Format("msg.startWindow.entryCount", "{0} entries", total);
        }
    }

    public void Refresh()
    {
        var keep = (_selected as StartEntryRowViewModel)?.Entry.Path;
        Rows.Clear();
        var entries = Shell.Recent.Entries.Where(e => _search.Length == 0
            || e.Name.Contains(_search, StringComparison.CurrentCultureIgnoreCase)
            || e.Path.Contains(_search, StringComparison.CurrentCultureIgnoreCase));
        foreach (var (group, items) in RecentSolutions.Group(entries, _clock()))
        {
            Rows.Add(new StartGroupRowViewModel(GroupTitle(group)));
            foreach (var entry in items)
            {
                Rows.Add(new StartEntryRowViewModel(entry, this, _kinds.TryGetValue(entry.Path, out var kind) ? kind : null));
                if (_probed.Add(entry.Path))
                {
                    _ = ProbeAsync(entry.Path);
                }
            }
        }

        Selected = Rows.OfType<StartEntryRowViewModel>().FirstOrDefault(r => r.Entry.Path == keep);
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(HasNoRecent));
        OnPropertyChanged(nameof(EmptyText));
        OnPropertyChanged(nameof(CountText));
    }

    /// <summary>Whether an entry is there, checked once per list, off the UI thread; its rows show the answer.</summary>
    private async Task ProbeAsync(string path)
    {
        var kind = await Shell.RecentProbe.KindAsync(path).ConfigureAwait(true);
        _kinds[path] = kind;
        foreach (var row in Rows.OfType<StartEntryRowViewModel>().Where(r => r.Entry.Path == path))
        {
            row.Kind = kind;
        }
    }

    /// <summary>The first entry (Enter in the search box opens it).</summary>
    public StartEntryRowViewModel? FirstEntry => Rows.OfType<StartEntryRowViewModel>().FirstOrDefault();

    /// <summary>
    /// Before an entry opens, in this window or another: the search is done with (the Start page, which stays, shows
    /// the whole list when it's next seen); the start window closes.
    /// </summary>
    protected virtual void OnLeaving() => Search = string.Empty;

    internal void Open(StartEntryRowViewModel row)
    {
        OnLeaving();
        _ = Shell.OpenRecentEntryAsync(row.Entry.Path);
    }

    internal void SetPinned(StartEntryRowViewModel row, bool pinned) => Shell.Recent.SetPinned(row.Entry.Path, pinned);

    internal void Remove(StartEntryRowViewModel row) => Shell.Recent.Remove(row.Entry.Path);

    internal void CopyPath(StartEntryRowViewModel row)
    {
        if (Shell.Window?.Clipboard is { } clipboard)
        {
            _ = Codalus.Shell.Infrastructure.SafeClipboard.TrySetTextAsync(clipboard, row.Entry.Path);
        }
    }

    internal void OpenInNewWindow(StartEntryRowViewModel row)
    {
        OnLeaving();
        Shell.OpenRecentInNewWindow(row.Entry.Path);
    }

    /// <summary>Stops following the recent list (the window or the page closed).</summary>
    public void Dispose()
    {
        Shell.Recent.Changed -= _onRecentChanged;
        GC.SuppressFinalize(this);
    }

    private static string GroupTitle(string group) => group switch
    {
        "Pinned" => Localizer.Get("msg.startWindow.pinned", "Pinned"),
        "Today" => Localizer.Get("msg.startWindow.today", "Today"),
        "Yesterday" => Localizer.Get("msg.startWindow.yesterday", "Yesterday"),
        "This week" => Localizer.Get("msg.startWindow.thisWeek", "This week"),
        "This month" => Localizer.Get("msg.startWindow.thisMonth", "This month"),
        _ => Localizer.Get("msg.startWindow.older", "Older"),
    };
}

/// <summary>
/// The start window (M38): the recent list and the ways to start. Choosing anything closes the window, then does it.
/// </summary>
public sealed class StartWindowViewModel : RecentListViewModel
{
    public StartWindowViewModel(ShellHost shell, Func<DateTimeOffset>? clock = null)
        : base(shell, clock)
    {
        // The command, so its enablement applies; with fromStartWindow, Back on New Project's first page comes back here.
        CreateProjectCommand = Action("templates.newProject", BuiltIns.FromStartWindowArgument());
        OpenSolutionCommand = Action("workbench.openSolution");
        OpenFolderCommand = Action("workbench.openFolder");
        CloneCommand = Action("git.clone");
        ContinueCommand = new RelayCommand(() => CloseRequested?.Invoke(this, EventArgs.Empty));
    }

    public event EventHandler? CloseRequested;

    public ICommand CreateProjectCommand { get; }

    public ICommand OpenSolutionCommand { get; }

    public ICommand OpenFolderCommand { get; }

    public ICommand CloneCommand { get; }

    public ICommand ContinueCommand { get; }

    protected override void OnLeaving() => CloseRequested?.Invoke(this, EventArgs.Empty);

    private RelayCommand Action(string command, params System.Text.Json.JsonElement[] args) => new(() =>
    {
        CloseRequested?.Invoke(this, EventArgs.Empty);
        Shell.Run(command, args);
    });
}
