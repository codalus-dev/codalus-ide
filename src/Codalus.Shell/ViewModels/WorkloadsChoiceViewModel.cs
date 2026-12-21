using Codalus.Shell.Infrastructure;
using Codalus.Workbench.Components;
using Codalus.Workbench.Localization;

namespace Codalus.Shell.ViewModels;

/// <summary>
/// The workloads' choice at the first start after an update from 1.4 (ADR 0140): 1.4 carried every workload, so each one
/// that isn't here is checked, and the user clears the ones they don't use. Download agrees to the checked ones, which
/// download in the background; Skip (or closing the window) agrees to none, so a feature that needs one asks for it the
/// first time. Either way the choice is recorded, and the window isn't shown again.
/// </summary>
public sealed class WorkloadsChoiceViewModel : ObservableObject
{
    public WorkloadsChoiceViewModel(IEnumerable<WorkloadCardState> states)
    {
        Picker.Load(states);
        foreach (var card in Picker.Cards.Where(c => c.CanChange))
        {
            card.IsChecked = true;
        }

        Picker.Changed += (_, _) => OnPropertyChanged(nameof(TotalText));
        DownloadCommand = new RelayCommand(() => Finish(download: true));
        SkipCommand = new RelayCommand(() => Finish(download: false));
    }

    /// <summary>The cards, every workload checked; one that's here (imported before the first start) can't be cleared here.</summary>
    public WorkloadPickerViewModel Picker { get; } = new(removable: false);

    public string Title => Localizer.Get("msg.workloadsChoice.title", "Choose Workloads");

    public string Heading => Localizer.Get("msg.workloadsChoice.heading", "Choose your workloads");

    public string Lead => Localizer.Get("msg.workloadsChoice.lead", "Codalus IDE now downloads some of its parts only for those who use them. Your earlier version had them all, so they're all checked: clear the ones you don't use, and the others download in the background.");

    /// <summary>"Downloads 81 MB in the background.", or that nothing is downloaded now.</summary>
    public string TotalText => Picker.DownloadSize > 0
        ? Localizer.Format("msg.workloadsChoice.total", "Downloads {0} in the background.", Workloads.SizeText(Picker.DownloadSize))
        : Localizer.Get("msg.firstRun.workloadsNone", "Nothing is downloaded now. A feature that needs a workload asks for it the first time.");

    public string DownloadTitle => Localizer.Get("msg.componentDownloads.download", "Download");

    public string SkipTitle => Localizer.Get("msg.workloadsChoice.skip", "Skip");

    public RelayCommand DownloadCommand { get; }

    public RelayCommand SkipCommand { get; }

    /// <summary>Whether it ended with Download, Skip or the window's close button.</summary>
    public bool IsFinished { get; private set; }

    /// <summary>The workloads agreed to: the checked ones that aren't here, after Download; none after Skip or a close.</summary>
    public IReadOnlyList<string> Chosen { get; private set; } = [];

    /// <summary>Raised once, when Download or Skip is pressed (the window closes).</summary>
    public event EventHandler? Finished;

    /// <summary>Ends the choice; a second call (a double click, then the close) changes nothing.</summary>
    public void Finish(bool download)
    {
        if (IsFinished)
        {
            return;
        }

        IsFinished = true;
        Chosen = download ? [.. Picker.Cards.Where(c => c.IsChecked && c.CanChange).Select(c => c.Id)] : [];
        Finished?.Invoke(this, EventArgs.Empty);
    }
}
