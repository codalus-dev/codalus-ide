using System.Collections.ObjectModel;
using System.Windows.Input;
using Codalus.Data.Protocol;
using Codalus.Shell.Docking;
using Codalus.Shell.Infrastructure;
using Codalus.Workbench.Data;
using Codalus.Workbench.Localization;

namespace Codalus.Shell.ViewModels;

/// <summary>A difference in a schema compare's list, checked when its statements go in the script.</summary>
public sealed class SchemaDifferenceRow(SchemaDifference difference) : ObservableObject
{
    private bool _isChecked = true;

    public SchemaDifference Difference { get; } = difference;

    public bool IsChecked
    {
        get => _isChecked;
        set => SetField(ref _isChecked, value);
    }

    public string Name => Difference.QualifiedName;

    public string Kind => SchemaCompareViewModel.KindText(Difference.Kind);

    public string Change => SchemaCompareViewModel.ChangeText(Difference.Change);

    /// <summary>What a reader of the list hears: "Create table dbo.Products".</summary>
    public string AccessibleName => $"{Change} {Kind} {Name}";
}

/// <summary>
/// A schema compare (M70d, ADR 0133): what differs between the source and the target, each difference checked to go
/// in the script; its details and both sides' definitions; and the script that brings the target to the source, which
/// opens in a query editor on the target to read, change and run. Across engines it's a report, with no script.
/// </summary>
public sealed class SchemaCompareViewModel : ObservableObject
{
    private readonly DataService _data;
    private SchemaCompareResult? _result;
    private SchemaDifferenceRow? _selected;
    private bool _isBusy;
    private string? _message;

    public SchemaCompareViewModel(DataService data, SchemaSide source, SchemaSide target, string sourceLabel, string targetLabel)
    {
        _data = data;
        Source = source;
        Target = target;
        SourceLabel = sourceLabel;
        TargetLabel = targetLabel;
        CompareCommand = new RelayCommand(() => _ = CompareAsync());
        GenerateScriptCommand = new RelayCommand(() => _ = GenerateScriptAsync(), () => CanScript);
        CompareDefinitionsCommand = new RelayCommand(() => _ = CompareDefinitionsAsync(), () => Selected?.Difference is { } d && (d.SourceDefinition is not null || d.TargetDefinition is not null));
        CheckAllCommand = new RelayCommand(() => Check(true));
        UncheckAllCommand = new RelayCommand(() => Check(false));
    }

    public SchemaSide Source { get; }

    public SchemaSide Target { get; }

    public string SourceLabel { get; }

    public string TargetLabel { get; }

    /// <summary>Opens a script in a query editor on the target's connection and database.</summary>
    public Func<string, Task>? OpenScript { get; init; }

    /// <summary>Opens a diff: the title, then the source's text and the target's.</summary>
    public Func<string, string, string, Task>? OpenDiff { get; init; }

    public ObservableCollection<SchemaDifferenceRow> Differences { get; } = [];

    public ICommand CompareCommand { get; }

    public RelayCommand GenerateScriptCommand { get; }

    public RelayCommand CompareDefinitionsCommand { get; }

    public ICommand CheckAllCommand { get; }

    public ICommand UncheckAllCommand { get; }

    public SchemaCompareResult? Result
    {
        get => _result;
        private set
        {
            if (SetField(ref _result, value))
            {
                OnPropertyChanged(nameof(Summary));
                OnPropertyChanged(nameof(Notes));
                OnPropertyChanged(nameof(CanScript));
                GenerateScriptCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public SchemaDifferenceRow? Selected
    {
        get => _selected;
        set
        {
            if (SetField(ref _selected, value))
            {
                OnPropertyChanged(nameof(DetailsText));
                CompareDefinitionsCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set => SetField(ref _isBusy, value);
    }

    public string? Message
    {
        get => _message;
        private set => SetField(ref _message, value);
    }

    /// <summary>Whether a script can be written: same engine, a database target, and differences to bring.</summary>
    public bool CanScript => Result is { Scripted: true, Differences.Length: > 0 };

    public string Title => Localizer.Format("msg.schemaCompare.title", "{0} → {1}", SourceLabel, TargetLabel);

    /// <summary>"3 differences: 1 to create, 1 to change, 1 to drop", or that the schemas are the same.</summary>
    public string Summary => Result is not { } result
        ? string.Empty
        : result.Differences.Length == 0
            ? Localizer.Get("msg.schemaCompare.same", "The schemas are the same.")
            : Localizer.Format(
                "msg.schemaCompare.summary",
                "{0} difference(s): {1} to create, {2} to change, {3} to drop.",
                result.Differences.Length,
                result.Differences.Count(d => d.Change == SchemaChanges.Create),
                result.Differences.Count(d => d.Change == SchemaChanges.Change),
                result.Differences.Count(d => d.Change == SchemaChanges.Drop));

    /// <summary>What to know before running a script, and what couldn't be read (a project's file that didn't parse).</summary>
    public string Notes
    {
        get
        {
            if (Result is not { } result)
            {
                return string.Empty;
            }

            var notes = new List<string>();
            if (result.SourceEngine != result.TargetEngine)
            {
                notes.Add(Localizer.Format("msg.schemaCompare.acrossEngines", "{0} and {1} are different engines: this is a report of the structure, with types compared by kind (text, integer, date and time), and no script.", DatabaseEngines.DisplayName(result.SourceEngine), DatabaseEngines.DisplayName(result.TargetEngine)));
            }
            else if (!result.Scripted)
            {
                notes.Add(Target.Project is not null
                    ? Localizer.Get("msg.schemaCompare.projectTarget", "The target is a database project: this is a report, with no script.")
                    : Localizer.Format("msg.schemaCompare.noScript", "Codalus writes no script for {0}: this is a report.", DatabaseEngines.DisplayName(result.TargetEngine)));
            }
            else if (result.TargetEngine == DataEngines.MySql)
            {
                notes.Add(Localizer.Get("msg.schemaCompare.mySqlNoTransaction", "MySQL commits each statement that changes the schema by itself: if one fails, the ones before it stay done."));
            }

            notes.AddRange(result.Warnings.Select(w => Localizer.Format("msg.schemaCompare.notRead", "Not read: {0}", w)));
            return string.Join("\n", notes);
        }
    }

    /// <summary>The selected difference in words: what it does, then each part of a table that differs.</summary>
    public string DetailsText
    {
        get
        {
            if (Selected?.Difference is not { } difference)
            {
                return Localizer.Get("msg.schemaCompare.selectADifference", "Select a difference to see what differs.");
            }

            var lines = new List<string> { $"{ChangeText(difference.Change)} {KindText(difference.Kind)} {difference.QualifiedName}" };
            foreach (var detail in difference.Details)
            {
                lines.Add("  " + DetailText(detail));
            }

            if (difference is { Change: SchemaChanges.Change, Details.Length: 0 })
            {
                lines.Add("  " + Localizer.Get("msg.schemaCompare.definitionDiffers", "Its definition differs: Compare Definitions shows how."));
            }

            if (Result is { Scripted: true })
            {
                lines.Add(string.Empty);
                lines.Add(Localizer.Get("msg.schemaCompare.statements", "Statements:"));
                lines.AddRange(difference.Script.OrderBy(s => s.Phase).Select(s => s.Text));
            }

            return string.Join("\n", lines);
        }
    }

    public static string KindText(string kind) => kind switch
    {
        DbObjectKinds.Table => Localizer.Get("msg.schemaCompare.kind.table", "table"),
        DbObjectKinds.View => Localizer.Get("msg.schemaCompare.kind.view", "view"),
        DbObjectKinds.Procedure => Localizer.Get("msg.schemaCompare.kind.procedure", "procedure"),
        _ => Localizer.Get("msg.schemaCompare.kind.function", "function"),
    };

    public static string ChangeText(string change) => change switch
    {
        SchemaChanges.Create => Localizer.Get("msg.schemaCompare.create", "Create"),
        SchemaChanges.Drop => Localizer.Get("msg.schemaCompare.drop", "Drop"),
        _ => Localizer.Get("msg.schemaCompare.change", "Change"),
    };

    public static string DetailText(SchemaDetail detail)
    {
        var part = detail.Part switch
        {
            SchemaParts.Column => Localizer.Format("msg.schemaCompare.part.column", "Column {0}", detail.Name),
            SchemaParts.PrimaryKey => Localizer.Get("msg.schemaCompare.part.primaryKey", "Primary key"),
            SchemaParts.UniqueKey => Localizer.Format("msg.schemaCompare.part.uniqueKey", "Unique key {0}", detail.Name),
            SchemaParts.ForeignKey => Localizer.Format("msg.schemaCompare.part.foreignKey", "Foreign key {0}", detail.Name),
            _ => Localizer.Format("msg.schemaCompare.part.index", "Index {0}", detail.Name),
        };
        return detail.Change switch
        {
            SchemaChanges.Create => Localizer.Format("msg.schemaCompare.detail.create", "{0}: add {1}", part, detail.Source),
            SchemaChanges.Drop => Localizer.Format("msg.schemaCompare.detail.drop", "{0}: drop {1}", part, detail.Target),
            _ => Localizer.Format("msg.schemaCompare.detail.change", "{0}: {1} → {2}", part, detail.Target, detail.Source),
        };
    }

    public async Task CompareAsync()
    {
        IsBusy = true;
        Message = Localizer.Get("msg.schemaCompare.comparing", "Comparing…");
        try
        {
            var result = await _data.SchemaCompareAsync(Source, Target, CancellationToken.None).ConfigureAwait(true);
            Differences.Clear();
            Result = result;
            foreach (var difference in result.Differences)
            {
                Differences.Add(new SchemaDifferenceRow(difference));
            }

            Selected = Differences.FirstOrDefault();
            Message = null;
        }
        catch (Exception ex) when (ex is Rpc.JsonRpcRemoteException or InvalidOperationException or Rpc.JsonRpcConnectionLostException or IOException)
        {
            Message = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>The checked differences' script; it opens in a query editor on the target, where nothing runs until it's run.</summary>
    public string Script() =>
        Result is { } result ? SchemaScripts.Assemble(result, Differences.Where(d => d.IsChecked).Select(d => d.Difference)) : string.Empty;

    private async Task GenerateScriptAsync()
    {
        if (!CanScript || OpenScript is null)
        {
            return;
        }

        if (!Differences.Any(d => d.IsChecked))
        {
            Message = Localizer.Get("msg.schemaCompare.nothingChecked", "Check the differences the script should bring to the target.");
            return;
        }

        await OpenScript(Script()).ConfigureAwait(true);
    }

    private async Task CompareDefinitionsAsync()
    {
        if (Selected?.Difference is not { } difference || OpenDiff is null)
        {
            return;
        }

        await OpenDiff(difference.QualifiedName, difference.SourceDefinition ?? string.Empty, difference.TargetDefinition ?? string.Empty).ConfigureAwait(true);
    }

    private void Check(bool value)
    {
        foreach (var row in Differences)
        {
            row.IsChecked = value;
        }
    }
}

public sealed class SchemaCompareDocument : ShellDocument
{
    public SchemaCompareDocument(SchemaCompareViewModel viewModel)
    {
        ViewModel = viewModel;
        Id = "data.schemaCompare:" + Guid.NewGuid().ToString("N");
        Title = viewModel.Title;
    }

    public override string Kind => "schemaCompare";

    public SchemaCompareViewModel ViewModel { get; }

    public Infrastructure.EditorFont? Font { get; init; }
}
