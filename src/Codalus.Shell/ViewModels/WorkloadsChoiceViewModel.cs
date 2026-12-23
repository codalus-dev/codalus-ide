using Codalus.Shell.Infrastructure;
using Codalus.Workbench.Components;
using Codalus.Workbench.Localization;

namespace Codalus.Shell.ViewModels;

/// <summary>
/// Choose Workloads (ADR 0140), at a start before the start window, in one of two cases:
/// <list type="bullet">
/// <item>After an update from 1.4, which carried every workload: each one that isn't here is checked, and the user clears
/// the ones they don't use.</item>
/// <item>When a version adds workloads the user hasn't been offered: those marked New, clear, and the ones agreed to
/// before checked.</item>
/// </list>
/// Download agrees to the checked ones, which download in the background; Skip (or closing the window) leaves what was
/// agreed to, so a feature that needs another asks for it the first time. "Don't show this again" turns off the offer of
/// new workloads.
/// </summary>
public sealed class WorkloadsChoiceViewModel : ObservableObject
{
    private bool _dontShowAgain;

    /// <param name="states">Every workload this installation downloads.</param>
    /// <param name="newWorkloads">The workloads new to the user; none after an update from 1.4, which offers them all.</param>
    /// <param name="agreed">The workloads agreed to before (checked when new ones are offered).</param>
    public WorkloadsChoiceViewModel(IEnumerable<WorkloadCardState> states, IReadOnlyCollection<string>? newWorkloads = null, IReadOnlyCollection<string>? agreed = null)
    {
        NewWorkloads = newWorkloads ?? [];
        Picker.Load(states);
        foreach (var card in Picker.Cards.Where(c => c.CanChange))
        {
            card.IsChecked = OffersNew ? agreed?.Contains(card.Id) == true : true;
        }

        Picker.Changed += (_, _) => OnPropertyChanged(nameof(TotalText));
        DownloadCommand = new RelayCommand(() => Finish(download: true));
        SkipCommand = new RelayCommand(() => Finish(download: false));
    }

    /// <summary>The cards; one that's here (imported before) can't be cleared here.</summary>
    public WorkloadPickerViewModel Picker { get; } = new(removable: false);

    /// <summary>The workloads new to the user, marked New on their cards.</summary>
    public IReadOnlyCollection<string> NewWorkloads { get; }

    /// <summary>Whether this offers workloads a version added (else: every workload, after an update from 1.4).</summary>
    public bool OffersNew => NewWorkloads.Count > 0;

    public string Title => Localizer.Get("msg.workloadsChoice.title", "Choose Workloads");

    public string Heading => OffersNew
        ? Localizer.Get("msg.workloadsChoice.newHeading", "New workloads")
        : Localizer.Get("msg.workloadsChoice.heading", "Choose your workloads");

    public string Lead => OffersNew
        ? Localizer.Get("msg.workloadsChoice.newLead", "This version of Codalus IDE adds workloads, marked New. Check the ones you'll use, and they download in the background. A feature that needs one you leave asks for it the first time.")
        : Localizer.Get("msg.workloadsChoice.lead", "Codalus IDE now downloads some of its parts only for those who use them. Your earlier version had them all, so they're all checked: clear the ones you don't use, and the others download in the background.");

    /// <summary>"Downloads 81 MB in the background.", or that nothing is downloaded now.</summary>
    public string TotalText => Picker.DownloadSize > 0
        ? Localizer.Format("msg.workloadsChoice.total", "Downloads {0} in the background.", Workloads.SizeText(Picker.DownloadSize))
        : Localizer.Get("msg.firstRun.workloadsNone", "Nothing is downloaded now. A feature that needs a workload asks for it the first time.");

    public string DownloadTitle => Localizer.Get("msg.componentDownloads.download", "Download");

    public string SkipTitle => Localizer.Get("msg.workloadsChoice.skip", "Skip");

    public string DontShowAgainTitle => Localizer.Get("msg.workloadsChoice.dontShowAgain", "Don't show this again");

    public string DontShowAgainTip => Localizer.Get("msg.workloadsChoice.dontShowAgainTip", "When a new version adds workloads, don't offer them here: a feature that needs one asks for it the first time. Tools → Options → Environment → Components turns it back on.");

    /// <summary>"Don't show this again": a version that adds workloads doesn't show this window (the setting <c>workloads.offerNew</c>).</summary>
    public bool DontShowAgain
    {
        get => _dontShowAgain;
        set => SetField(ref _dontShowAgain, value);
    }

    public RelayCommand DownloadCommand { get; }

    public RelayCommand SkipCommand { get; }

    /// <summary>Whether it ended with Download, Skip or the window's close button.</summary>
    public bool IsFinished { get; private set; }

    /// <summary>Whether it ended with Download (else Skip or a close: nothing agreed to changes).</summary>
    public bool Downloaded { get; private set; }

    /// <summary>The workloads checked when Download was pressed (those that aren't here); none after Skip or a close.</summary>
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
        Downloaded = download;
        Chosen = download ? [.. Picker.Cards.Where(c => c.IsChecked && c.CanChange).Select(c => c.Id)] : [];
        Finished?.Invoke(this, EventArgs.Empty);
    }
}
