using System.Collections.ObjectModel;
using Codalus.Shell.Infrastructure;
using Codalus.Workbench.Components;
using Codalus.Workbench.Localization;

namespace Codalus.Shell.ViewModels;

/// <summary>
/// The workloads as cards (ADR 0140), on the setup's Workloads step and the Workloads tab of Tools → Workloads and
/// Components: grouped (apps and games, then tools), two to a row, each with its icon, name, size and what it brings, and
/// a check box. A pane beside them lists what the choices download and remove, and the total. The setup can only add
/// (a workload that's here stays); the window also removes one that's cleared.
/// </summary>
public sealed class WorkloadPickerViewModel : ObservableObject
{
    private string? _message;

    /// <param name="removable">Whether a workload that's here can be cleared to remove it (the window; not the setup).</param>
    public WorkloadPickerViewModel(bool removable) => Removable = removable;

    public bool Removable { get; }

    /// <summary>The groups with their cards, in <see cref="Workloads.All"/>'s order within each.</summary>
    public ObservableCollection<WorkloadGroup> Groups { get; } = [];

    /// <summary>Every card, group by group.</summary>
    public IEnumerable<WorkloadCard> Cards => Groups.SelectMany(g => g.Cards);

    /// <summary>The details pane: each workload checked (here, downloading, or to download), then each to remove.</summary>
    public ObservableCollection<WorkloadDetailRow> Details { get; } = [];

    public bool HasDetails => Details.Count > 0;

    /// <summary>"Total download: 6 MB", or that nothing is downloaded.</summary>
    public string TotalText => DownloadSize > 0
        ? Localizer.Format("msg.workloads.totalDownload", "Total download: {0}", Workloads.SizeText(DownloadSize))
        : Localizer.Get("msg.workloads.nothingToDownload", "Nothing to download");

    /// <summary>"Frees 75 MB", when the choices remove a workload.</summary>
    public string? FreesText => RemoveSize > 0 ? Localizer.Format("msg.workloads.frees", "Frees {0}", Workloads.SizeText(RemoveSize)) : null;

    public bool HasFrees => FreesText is not null;

    /// <summary>The download the checked workloads that aren't here make.</summary>
    public long DownloadSize => ToDownload.Sum(c => c.Size);

    /// <summary>The space the cleared workloads that are here free.</summary>
    public long RemoveSize => ToRemove.Sum(c => c.Size);

    /// <summary>The workloads checked that aren't here nor downloading.</summary>
    public IReadOnlyList<WorkloadCard> ToDownload => [.. Cards.Where(c => c.IsChecked && !c.IsHere && !c.IsDownloading)];

    /// <summary>The workloads here that are cleared (the window only).</summary>
    public IReadOnlyList<WorkloadCard> ToRemove => Removable ? [.. Cards.Where(c => c.IsHere && !c.IsChecked)] : [];

    public bool HasChanges => ToDownload.Count > 0 || ToRemove.Count > 0;

    /// <summary>What the last Apply Changes did, and the downloads under way (the window), beside its button.</summary>
    public string? Message
    {
        get => _message;
        set
        {
            if (SetField(ref _message, value))
            {
                OnPropertyChanged(nameof(HasMessage));
            }
        }
    }

    public bool HasMessage => !string.IsNullOrEmpty(Message);

    /// <summary>A card was checked or cleared, or the workloads' states changed.</summary>
    public event EventHandler? Changed;

    /// <summary>
    /// Shows <paramref name="states"/>. A card the user changed and hasn't applied keeps their choice; the others show how
    /// their workload stands (checked when it's here or downloading).
    /// </summary>
    public void Load(IEnumerable<WorkloadCardState> states)
    {
        var list = states.ToList();
        var existing = Cards.ToDictionary(c => c.Id, StringComparer.Ordinal);
        if (list.Count == existing.Count && list.All(s => existing.ContainsKey(s.Workload.Id)))
        {
            foreach (var state in list)
            {
                existing[state.Workload.Id].Update(state.IsHere, state.IsDownloading);
            }
        }
        else
        {
            foreach (var card in existing.Values)
            {
                card.PropertyChanged -= OnCardChanged;
            }

            Groups.Clear();
            foreach (var group in list.GroupBy(s => s.Workload.Group).OrderBy(g => g.Key == Workloads.AppsGroup ? 0 : 1))
            {
                var cards = group.Select(s => new WorkloadCard(s.Workload, s.Size, s.IsHere, s.IsDownloading, Removable) { IsNew = s.IsNew }).ToList();
                foreach (var card in cards)
                {
                    card.PropertyChanged += OnCardChanged;
                }

                Groups.Add(new WorkloadGroup(group.Key, cards));
            }
        }

        Recompute();
    }

    /// <summary>Puts every card back as its workload stands (after Apply Changes).</summary>
    public void Reset()
    {
        foreach (var card in Cards)
        {
            card.IsChecked = card.IsHere || card.IsDownloading;
        }

        Recompute();
    }

    private void OnCardChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(WorkloadCard.IsChecked))
        {
            Recompute();
        }
    }

    private void Recompute()
    {
        Details.Clear();
        foreach (var card in Cards.Where(c => c.IsChecked))
        {
            Details.Add(new WorkloadDetailRow(card.Title, card.SizeText, card.IconKind,
                card.IsDownloading ? Localizer.Get("msg.workloads.statusDownloading", "Downloading…")
                : card.IsHere ? Localizer.Get("msg.workloads.statusHere", "Downloaded")
                : Localizer.Get("msg.workloads.statusToDownload", "To download"),
                IsRemoval: false));
        }

        foreach (var card in ToRemove)
        {
            Details.Add(new WorkloadDetailRow(card.Title, card.SizeText, card.IconKind, Localizer.Get("msg.workloads.statusToRemove", "To remove"), IsRemoval: true));
        }

        OnPropertyChanged(nameof(HasDetails));
        OnPropertyChanged(nameof(TotalText));
        OnPropertyChanged(nameof(FreesText));
        OnPropertyChanged(nameof(HasFrees));
        OnPropertyChanged(nameof(HasChanges));
        Changed?.Invoke(this, EventArgs.Empty);
    }
}

/// <summary>A workload as the picker shows it: whether it's here, whether its download is under way, and whether it's new to the user.</summary>
public sealed record WorkloadCardState(Workload Workload, long Size, bool IsHere, bool IsDownloading, bool IsNew = false);

/// <summary>A group of cards under its heading, "Apps and games (3)".</summary>
public sealed class WorkloadGroup(string id, IReadOnlyList<WorkloadCard> cards)
{
    public string Id { get; } = id;

    public IReadOnlyList<WorkloadCard> Cards { get; } = cards;

    public string Title => Id == Workloads.AppsGroup
        ? Localizer.Format("msg.workloads.appsGroup", "Apps and games ({0})", Cards.Count)
        : Localizer.Format("msg.workloads.toolsGroup", "Data and tools ({0})", Cards.Count);
}

/// <summary>A row of the details pane: a workload, its size and what happens to it.</summary>
public sealed record WorkloadDetailRow(string Title, string SizeText, string IconKind, string Status, bool IsRemoval);

/// <summary>A workload's card: checked to have it, cleared not to.</summary>
public sealed class WorkloadCard : ObservableObject
{
    private readonly Workload _workload;
    private readonly bool _removable;
    private bool _isChecked;
    private bool _isHere;
    private bool _isDownloading;

    public WorkloadCard(Workload workload, long size, bool isHere, bool isDownloading, bool removable)
    {
        _workload = workload;
        _removable = removable;
        Size = size;
        _isHere = isHere;
        _isDownloading = isDownloading;
        _isChecked = isHere || isDownloading;
    }

    public Workload Workload => _workload;

    public string Id => _workload.Id;

    public string Title => _workload.Name;

    public string Description => _workload.Description;

    public string IconKind => _workload.IconKind;

    public long Size { get; }

    /// <summary>A workload a newer version added, which the user hasn't been offered (Choose Workloads marks it New).</summary>
    public bool IsNew { get; init; }

    /// <summary>"New", on its badge.</summary>
    public string NewText => Localizer.Get("msg.workloads.new", "New");

    /// <summary>"75 MB".</summary>
    public string SizeText => Workloads.SizeText(Size);

    public bool IsHere => _isHere;

    public bool IsDownloading => _isDownloading;

    /// <summary>
    /// Whether it can be checked or cleared: not while it downloads, and, on the setup, not once it's here (the window
    /// removes it).
    /// </summary>
    public bool CanChange => !IsDownloading && (_removable || !IsHere);

    /// <summary>"Downloaded" or "Downloading…", beside its size.</summary>
    public string? Note => IsDownloading ? Localizer.Get("msg.workloads.statusDownloading", "Downloading…")
        : IsHere ? Localizer.Get("msg.workloads.statusHere", "Downloaded")
        : null;

    public bool HasNote => Note is not null;

    /// <summary>The name, size and state, as the card reads to a screen reader.</summary>
    public string AccessibleName => string.Join(", ", new[] { Title, SizeText, IsNew ? NewText : null, Note }.Where(p => p is not null));

    public bool IsChecked
    {
        get => _isChecked;
        set
        {
            // A card that can't change stays as it is: the toggle's write is undone, so it shows the state again.
            if (!CanChange)
            {
                OnPropertyChanged();
                return;
            }

            SetField(ref _isChecked, value);
        }
    }

    /// <summary>The workload's state changed (a download began or ended, it was removed): an unchanged card follows it.</summary>
    internal void Update(bool isHere, bool isDownloading)
    {
        var wasUnchanged = _isChecked == (_isHere || _isDownloading);
        var changed = _isHere != isHere || _isDownloading != isDownloading;
        _isHere = isHere;
        _isDownloading = isDownloading;
        if (wasUnchanged || isDownloading)
        {
            SetField(ref _isChecked, isHere || isDownloading, nameof(IsChecked));
        }

        if (changed)
        {
            OnPropertyChanged(nameof(IsHere));
            OnPropertyChanged(nameof(IsDownloading));
            OnPropertyChanged(nameof(CanChange));
            OnPropertyChanged(nameof(Note));
            OnPropertyChanged(nameof(HasNote));
            OnPropertyChanged(nameof(AccessibleName));
        }
    }
}
