using System.Collections.ObjectModel;
using Codalus.Shell.Infrastructure;
using Codalus.Workbench.Localization;
using Codalus.Workbench.Tunnels;

namespace Codalus.Shell.ViewModels;

/// <summary>A row of the Tunnels window: a tunnel the user created, or under it an address that's open through it.</summary>
public sealed class TunnelRow(TunnelDefinition definition, OpenTunnel? open, bool isActive, bool isPublished = true)
{
    public TunnelDefinition Definition { get; } = definition;

    public OpenTunnel? Open { get; } = open;

    public bool IsDefinition => Open is null;

    public bool IsOpen => Open is not null;

    /// <summary>Connected, but its name isn't in DNS yet: nobody can open it.</summary>
    public bool IsWaiting { get; } = open is not null && !isPublished;

    /// <summary>Open, and it can be opened.</summary>
    public bool IsReady => IsOpen && !IsWaiting;

    /// <summary>The tunnel runs use.</summary>
    public bool IsActive { get; } = isActive;

    public bool IsActiveDefinition => IsDefinition && IsActive;

    public string Name => Open?.Name ?? Definition.Name;

    /// <summary>The public URL of an open one; who may open it and its service, of a tunnel.</summary>
    public string Detail => Open?.Public.ToString() ?? Localizer.Format("msg.tunnels.accessThrough", "{0}, through {1}", Access(Definition), TunnelProvider.Find(Definition.Provider)?.Name);

    /// <summary>The local address of an open one; whether runs use it, of a tunnel.</summary>
    public string State => Open is { } open
        ? IsWaiting ? Localizer.Get("msg.tunnels.waiting", "not published yet") : open.Local.GetLeftPart(UriPartial.Authority)
        : IsActive ? Localizer.Get("msg.tunnels.usedByRuns", "used when you start the app") : string.Empty;

    /// <summary>A tunnel anyone can open is marked with a warning.</summary>
    public bool WarnsOfAnyone => IsDefinition && Definition.IsOpenToAnyone;

    public string AccessibleName => IsReady
        ? Localizer.Format("msg.tunnels.openRowAccessibleName", "{0}, open at {1}, leads to {2}", Name, Detail, State)
        : string.Join(", ", new[] { Name, Detail, State }.Where(s => s.Length > 0));

    public static string Access(TunnelDefinition definition) => definition.IsOpenToAnyone
        ? Localizer.Get("msg.tunnels.anyone", "Anyone with the URL")
        : string.Join(", ", definition.Emails);
}

/// <summary>The Tunnels window (M102, ADR 0148): the solution's tunnels, what is open through them, and the actions on them.</summary>
public sealed class TunnelsViewModel(ShellHost shell) : ObservableObject
{
    public const string ToolWindowId = "codalus.tunnels";

    private TunnelRow? _selected;
    private string _status = string.Empty;

    public ObservableCollection<TunnelRow> Rows { get; } = [];

    public TunnelRow? Selected
    {
        get => _selected;
        set
        {
            if (SetField(ref _selected, value))
            {
                RaiseSelection();
            }
        }
    }

    public bool HasSelection => Selected is not null;

    public bool HasOpen => Selected is { IsOpen: true };

    public bool IsUsed => Selected is { IsActive: true };

    public bool CanCreate => shell.CanUseTunnels;

    public bool CanExpose => HasSelection && CanCreate;

    public bool IsEmpty => Rows.Count == 0;

    /// <summary>The empty window's New Tunnel button.</summary>
    public bool OffersFirst => IsEmpty && CanCreate;

    /// <summary>What to do while there's nothing to list, or what is opening.</summary>
    public string Status
    {
        get => _status;
        private set
        {
            if (SetField(ref _status, value))
            {
                OnPropertyChanged(nameof(HasStatus));
            }
        }
    }

    public bool HasStatus => Status.Length > 0;

    private void RaiseSelection()
    {
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(HasOpen));
        OnPropertyChanged(nameof(IsUsed));
        OnPropertyChanged(nameof(CanExpose));
    }

    /// <summary>Rebuilds the rows (UI thread), keeping the selection.</summary>
    public void Refresh()
    {
        var (name, id) = (Selected?.Definition.Name, Selected?.Open?.Id);
        Rows.Clear();
        foreach (var definition in shell.TunnelDefinitions)
        {
            var active = definition.Name == shell.ActiveTunnel?.Name;
            Rows.Add(new TunnelRow(definition, null, active));
            foreach (var open in shell.Tunnels.Open.Where(t => t.Definition.Name == definition.Name))
            {
                Rows.Add(new TunnelRow(definition, open, active, shell.Tunnels.IsPublished(open.Id)));
            }
        }

        Selected = Rows.FirstOrDefault(r => r.Definition.Name == name && r.Open?.Id == id) ?? Rows.FirstOrDefault(r => r.Definition.Name == name) ?? Rows.FirstOrDefault();
        Status = shell.OpeningTunnel is { } opening ? Localizer.Format("msg.tunnels.opening", "Opening a tunnel to {0}…", opening)
            : Rows.Count > 0 ? string.Empty
            : shell.WhyNoTunnels ?? Localizer.Get("msg.tunnels.empty", "No tunnels yet. A tunnel gives your running app a public URL, to try it on a phone, receive a webhook or show it to someone. Choose New Tunnel to create one.");
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(CanCreate));
        OnPropertyChanged(nameof(OffersFirst));
        RaiseSelection();
    }

    /// <summary>Selects a tunnel, such as the one just created, so the toolbar acts on it.</summary>
    public void Select(string name) => Selected = Rows.FirstOrDefault(r => r.IsDefinition && r.Definition.Name == name) ?? Selected;

    public Task CreateAsync() => shell.CreateTunnelAsync();

    /// <summary>Makes the selected tunnel the one runs use, or none.</summary>
    public void ToggleUse()
    {
        if (Selected is { } row)
        {
            shell.UseTunnel(row.IsActive ? null : row.Definition.Name);
        }
    }

    public Task ExposeAsync() => Selected is { } row ? shell.ExposePortAsync(row.Definition) : Task.CompletedTask;

    public Task ChooseServicesAsync() => Selected is { } row ? shell.ChooseTunnelServicesAsync(row.Definition) : Task.CompletedTask;

    public Task CopyAsync() => Selected?.Open is { } open ? shell.CopyTextAsync(open.Public.ToString()) : Task.CompletedTask;

    public void Browse()
    {
        if (Selected?.Open is { } open)
        {
            shell.BrowseTunnel(open);
        }
    }

    public void Stop()
    {
        if (Selected?.Open is { } open)
        {
            shell.Tunnels.Close(open.Id);
        }
    }

    public Task DeleteAsync() => Selected is { } row ? shell.DeleteTunnelAsync(row.Definition) : Task.CompletedTask;
}
