using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;
using Codalus.Data.Protocol;
using Codalus.Shell.Docking;
using Codalus.Shell.Infrastructure;
using Codalus.Workbench.Data;
using Codalus.Workbench.Localization;

namespace Codalus.Shell.ViewModels;

// ------------------------------------------------------------------ the Database Explorer

/// <summary>Kinds of Database Explorer nodes (the <c>dataNodeKind</c> context key).</summary>
public static class DbNodeKinds
{
    public const string Group = "group";
    public const string Connection = "connection";
    public const string Database = "database";

    /// <summary>A Redis database: its keys open in a Keys page.</summary>
    public const string Keys = "keys";
    public const string Folder = "folder";
    public const string Table = "table";
    public const string View = "view";
    public const string Procedure = "procedure";
    public const string Function = "function";
    public const string Column = "column";
    public const string Key = "key";
    public const string Index = "index";
    public const string Message = "message";
}

/// <summary>A Database Explorer node. Children load when it is first expanded (<see cref="Loader"/>).</summary>
public sealed class DbNodeViewModel : ObservableObject
{
    private bool _isExpanded;
    private bool _loaded;
    private string _label;
    private string? _description;

    public DbNodeViewModel(string kind, string label, string icon, Func<DbNodeViewModel, Task>? loader = null)
    {
        Kind = kind;
        _label = label;
        Icon = icon;
        Loader = loader;
        if (loader is not null)
        {
            Children.Add(Placeholder(Localizer.Get("msg.data.loading", "Loading…")));
        }
    }

    public string Kind { get; }

    public string Label
    {
        get => _label;
        set
        {
            if (SetField(ref _label, value))
            {
                OnPropertyChanged(nameof(AccessibleName));
            }
        }
    }

    public string Icon { get; }

    public string? Description
    {
        get => _description;
        set
        {
            if (SetField(ref _description, value))
            {
                OnPropertyChanged(nameof(HasDescription));
            }
        }
    }

    public bool HasDescription => _description is { Length: > 0 };

    public string? Tooltip { get; init; }

    public string AccessibleName => _description is { Length: > 0 } d ? $"{_label}, {d}" : _label;

    public bool IsPlaceholder => Kind == DbNodeKinds.Message;

    public string? ConnectionId { get; init; }

    public string? Database { get; init; }

    /// <summary>For tables, views and routines: the object.</summary>
    public DbObjectInfo? Object { get; init; }

    public DbTableRef? Table => Object is { Kind: DbObjectKinds.Table or DbObjectKinds.View } o ? new DbTableRef(o.Schema, o.Name) : null;

    public Func<DbNodeViewModel, Task>? Loader { get; set; }

    public ObservableCollection<DbNodeViewModel> Children { get; } = [];

    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (SetField(ref _isExpanded, value) && value && !_loaded && Loader is not null)
            {
                _ = LoadAsync();
            }
        }
    }

    /// <summary>Loads (or reloads) the children.</summary>
    public async Task LoadAsync()
    {
        if (Loader is not { } loader)
        {
            return;
        }

        _loaded = true;
        try
        {
            await loader(this).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or Rpc.JsonRpcRemoteException or Rpc.JsonRpcConnectionLostException or OperationCanceledException or DataPasswordRequiredException)
        {
            Children.Clear();
            Children.Add(Placeholder(ex is OperationCanceledException ? Localizer.Get("msg.data.canceled", "Canceled.") : ex.Message));
            _loaded = false;
        }
    }

    /// <summary>Forgets the children; the next expansion loads them again.</summary>
    public void Reset()
    {
        _loaded = false;
        Children.Clear();
        if (Loader is not null)
        {
            Children.Add(Placeholder(Localizer.Get("msg.data.loading", "Loading…")));
        }

        if (_isExpanded)
        {
            _ = LoadAsync();
        }
    }

    public static DbNodeViewModel Placeholder(string text) => new(DbNodeKinds.Message, text, "info");
}

/// <summary>
/// The Database Explorer (ADR 0037): the user's connections and the solution's, each with its databases, schema folders,
/// tables, views, routines, columns, keys and indexes. The shell supplies the loaders and the commands.
/// </summary>
public sealed class DatabaseExplorerViewModel : ObservableObject
{
    public const string ToolWindowId = "data.explorer";

    private DbNodeViewModel? _selected;
    private string? _message;

    public DatabaseExplorerViewModel(Func<string, ICommand> command)
    {
        AddCommand = command("data.addConnection");
        RefreshCommand = command("data.refresh");
        NewQueryCommand = command("data.newQuery");
        ViewDataCommand = command("data.viewData");
    }

    public ObservableCollection<DbNodeViewModel> Roots { get; } = [];

    public DbNodeViewModel? Selected
    {
        get => _selected;
        set
        {
            if (SetField(ref _selected, value))
            {
                SelectionChanged?.Invoke(this, value);
            }
        }
    }

    public event EventHandler<DbNodeViewModel?>? SelectionChanged;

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

    public bool HasMessage => _message is not null;

    public ICommand AddCommand { get; }

    public ICommand RefreshCommand { get; }

    public ICommand NewQueryCommand { get; }

    public ICommand ViewDataCommand { get; }

    /// <summary>The connection node a node belongs to.</summary>
    public DbNodeViewModel? ConnectionOf(DbNodeViewModel? node)
    {
        if (node?.ConnectionId is not { } id)
        {
            return null;
        }

        return Roots.SelectMany(r => r.Kind == DbNodeKinds.Group ? r.Children : [r]).FirstOrDefault(c => c.Kind == DbNodeKinds.Connection && c.ConnectionId == id);
    }
}

// ------------------------------------------------------------------ grids

/// <summary>A row of a grid: its values now and as read (null is NULL), and what the user did to it.</summary>
public sealed class DataRowViewModel : ObservableObject
{
    private string _state;
    private string? _editedDocument;

    public DataRowViewModel(string?[] values, string state = DataRowStates.Unchanged)
    {
        Original = values;
        Values = [.. values];
        _state = state;
    }

    public string?[] Original { get; }

    public string?[] Values { get; }

    /// <summary>MongoDB: the row's whole document as read, in shell JSON (null: a table's row, or a new document).</summary>
    public string? Document { get; init; }

    /// <summary>MongoDB: the document as edited in the JSON pane; null when it wasn't (a commit then replaces the document).</summary>
    public string? EditedDocument
    {
        get => _editedDocument;
        set
        {
            if (!SetField(ref _editedDocument, value))
            {
                return;
            }

            if (_state == DataRowStates.Unchanged && IsDocumentEdited)
            {
                State = DataRowStates.Modified;
            }
            else if (_state == DataRowStates.Modified && !IsDocumentEdited && Enumerable.Range(0, Values.Length).All(i => !IsChanged(i)))
            {
                State = DataRowStates.Unchanged;
            }
        }
    }

    public bool IsDocumentEdited => _editedDocument is not null && !string.Equals(_editedDocument, Document, StringComparison.Ordinal);

    /// <summary>Some of the row's cells were edited (not its document).</summary>
    public bool HasCellEdits => _state == DataRowStates.Modified && Enumerable.Range(0, Values.Length).Any(IsChanged);

    public string State
    {
        get => _state;
        set
        {
            if (SetField(ref _state, value))
            {
                OnPropertyChanged(nameof(Marker));
            }
        }
    }

    /// <summary>The row header: <c>*</c> changed, <c>+</c> new, <c>−</c> deleted.</summary>
    public string Marker => _state switch
    {
        DataRowStates.Modified => "*",
        DataRowStates.Added => "+",
        DataRowStates.Deleted => "−",
        _ => string.Empty,
    };

    public bool IsChanged(int column) => _state == DataRowStates.Added || !string.Equals(Values[column], Original[column], StringComparison.Ordinal);

    public void Set(int column, string? value)
    {
        Values[column] = value;
        if (_state == DataRowStates.Unchanged && IsChanged(column))
        {
            State = DataRowStates.Modified;
        }
        else if (_state == DataRowStates.Modified && !IsDocumentEdited && Enumerable.Range(0, Values.Length).All(i => !IsChanged(i)))
        {
            State = DataRowStates.Unchanged;
        }

        OnPropertyChanged(nameof(HasCellEdits));
    }
}

public static class DataRowStates
{
    public const string Unchanged = "unchanged";
    public const string Modified = "modified";
    public const string Added = "added";
    public const string Deleted = "deleted";
}

/// <summary>A grid's columns and rows (a table page or a query result).</summary>
public sealed class DataGridModel(ResultColumn[] columns, bool editable)
{
    public ResultColumn[] Columns { get; } = columns;

    public bool Editable { get; } = editable;

    /// <summary>Columns shown but not edited in an editable grid (a Redis list's index); null: none.</summary>
    public bool[]? ReadOnlyColumns { get; init; }

    public bool IsEditable(int column) => Editable && (ReadOnlyColumns is null || !ReadOnlyColumns[column]);

    public ObservableCollection<DataRowViewModel> Rows { get; } = [];

    /// <summary>Column widths in pixels, from the header and the first rows' values.</summary>
    public double[] Widths { get; private set; } = [];

    public void Measure()
    {
        Widths = [.. Columns.Select((c, i) => Math.Clamp(Math.Max(c.Name.Length + 2, Rows.Take(50).Select(r => r.Values[i]?.Length ?? 4).DefaultIfEmpty(4).Max()) * 7.5 + 16, 60, 360))];
    }
}

// ------------------------------------------------------------------ table data

/// <summary>A table's data (ADR 0037): a page at a time, edits kept until Commit, export and import.</summary>
public sealed class TableDataViewModel : ObservableObject
{
    public const int DefaultPageSize = 200;

    private readonly DataService _data;
    private readonly Func<TableDataViewModel, string, Task> _act;
    private DataGridModel? _grid;
    private string? _message;
    private string? _status;
    private string _filter = string.Empty;
    private int _page;
    private long? _total;
    private bool _readOnly = true;
    private string[] _keys = [];
    private bool _isBusy;
    private bool _isDocuments;
    private DataRowViewModel? _selectedRow;

    /// <param name="act">Actions that ask the user something: <c>export</c>, <c>import</c>.</param>
    /// <summary>
    /// Asks before saving on an engine without transactions, with the statements that will run in order; false keeps
    /// the edits unsaved. Null saves without asking.
    /// </summary>
    public Func<string[], Task<bool>>? ConfirmWithoutTransaction { get; init; }

    public TableDataViewModel(DataService data, string connectionId, string? database, DbTableRef table, string connectionLabel, Func<TableDataViewModel, string, Task> act)
    {
        _data = data;
        _act = act;
        ConnectionId = connectionId;
        Database = database;
        Table = table;
        ConnectionLabel = connectionLabel;
        RefreshCommand = new RelayCommand(() => _ = LoadAsync());
        FirstCommand = new RelayCommand(() => _ = GoAsync(0));
        PreviousCommand = new RelayCommand(() => _ = GoAsync(_page - 1));
        NextCommand = new RelayCommand(() => _ = GoAsync(_page + 1));
        LastCommand = new RelayCommand(() => _ = GoAsync(LastPage));
        CommitCommand = new RelayCommand(() => _ = CommitAsync());
        RevertCommand = new RelayCommand(Revert);
        AddRowCommand = new RelayCommand(AddRow);
        DeleteRowCommand = new RelayCommand(DeleteSelected);
        ExportCommand = new RelayCommand(() => _ = act(this, "export"));
        ImportCommand = new RelayCommand(() => _ = act(this, "import"));
    }

    public string ConnectionId { get; }

    public string? Database { get; }

    public DbTableRef Table { get; }

    public string ConnectionLabel { get; }

    public string Title => (Table.Schema is { Length: > 0 } s ? s + "." : string.Empty) + Table.Name;

    public int PageSize { get; set; } = DefaultPageSize;

    public DataGridModel? Grid
    {
        get => _grid;
        private set => SetField(ref _grid, value);
    }

    public DataRowViewModel? SelectedRow
    {
        get => _selectedRow;
        set
        {
            if (SetField(ref _selectedRow, value))
            {
                OnPropertyChanged(nameof(SelectedDocument));
                OnPropertyChanged(nameof(HasSelectedDocument));
            }
        }
    }

    /// <summary>MongoDB's collections: each row is a document, and the selected one shows whole in the JSON pane.</summary>
    public bool IsDocuments
    {
        get => _isDocuments;
        private set => SetField(ref _isDocuments, value);
    }

    public bool HasSelectedDocument => _isDocuments && _selectedRow is not null;

    /// <summary>
    /// The selected document can be edited in the pane: not while its cells are (a document is edited in one or the
    /// other), when the pane shows it as stored with <see cref="DocumentNote"/> (found by hand: the pane kept the old
    /// value beside an edited cell, and an edit there too made the commit refuse).
    /// </summary>
    public bool IsDocumentEditable => HasSelectedDocument && !IsReadOnly && _selectedRow is { HasCellEdits: false } row && row.State != DataRowStates.Deleted;

    /// <summary>Why the pane shows the document as stored: its cells were edited. Null otherwise.</summary>
    public string? DocumentNote => HasSelectedDocument && _selectedRow is { HasCellEdits: true }
        ? Localizer.Get("msg.dataViews.documentAsStored", "As stored: the cells' edits show here once they're committed. Revert them to edit the document here instead.")
        : null;

    /// <summary>The connection's engine (<see cref="DataEngines"/>), which says what the filter is written in.</summary>
    public string? Engine { get; init; }

    /// <summary>
    /// What the filter takes: a WHERE condition, MongoDB's query document, a Cosmos SQL condition on <c>c</c> or a PartiQL
    /// condition (Cosmos DB and DynamoDB showed MongoDB's query document, found by hand).
    /// </summary>
    public string FilterPlaceholder => Engine switch
    {
        DataEngines.CosmosDb => Localizer.Get("msg.dataViews.filterCosmosPlaceholder", "Filter: a condition on c such as c.status = \"active\", then Enter"),
        DataEngines.DynamoDb => Localizer.Get("msg.dataViews.filterPartiqlPlaceholder", "Filter: a PartiQL condition such as \"status\" = 'active', then Enter"),
        _ when _isDocuments => Localizer.Get("msg.dataViews.filterDocumentsPlaceholder", "Filter: a query document such as { status: \"active\" }, then Enter"),
        _ => Localizer.Get("msg.dataViews.filterPlaceholder", "Filter: a WHERE condition, then Enter"),
    };

    /// <summary>
    /// The selected row's document in shell JSON, as edited; a new row's starts as <c>{}</c>. Setting it edits the
    /// document: a commit replaces the stored one (or inserts it).
    /// </summary>
    public string? SelectedDocument
    {
        get => _selectedRow is { } row && _isDocuments ? row.EditedDocument ?? row.Document ?? "{}" : null;
        set
        {
            if (_selectedRow is not { } row || !_isDocuments || IsReadOnly || row.State == DataRowStates.Deleted || row.HasCellEdits || value == SelectedDocument)
            {
                return;
            }

            row.EditedDocument = value;
            OnPropertyChanged();
        }
    }

    public string Filter
    {
        get => _filter;
        set => SetField(ref _filter, value ?? string.Empty);
    }

    public bool IsReadOnly
    {
        get => _readOnly;
        private set
        {
            if (SetField(ref _readOnly, value))
            {
                OnPropertyChanged(nameof(IsEditable));
            }
        }
    }

    public bool IsEditable => !_readOnly;

    public bool IsBusy
    {
        get => _isBusy;
        private set => SetField(ref _isBusy, value);
    }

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

    public bool HasMessage => _message is not null;

    /// <summary>"Rows 1–200 of 1,000,000 · 12 ms".</summary>
    public string? Status
    {
        get => _status;
        private set => SetField(ref _status, value);
    }

    public int PendingChanges => _grid?.Rows.Count(r => r.State != DataRowStates.Unchanged) ?? 0;

    public bool HasPendingChanges => PendingChanges > 0;

    private int LastPage => _total is { } total ? (int)Math.Max(0, (total - 1) / PageSize) : _page;

    public ICommand RefreshCommand { get; }

    public ICommand FirstCommand { get; }

    public ICommand PreviousCommand { get; }

    public ICommand NextCommand { get; }

    public ICommand LastCommand { get; }

    public ICommand CommitCommand { get; }

    public ICommand RevertCommand { get; }

    public ICommand AddRowCommand { get; }

    public ICommand DeleteRowCommand { get; }

    public ICommand ExportCommand { get; }

    public ICommand ImportCommand { get; }

    /// <summary>The grid changed (a page loaded): the view rebuilds its columns.</summary>
    public event EventHandler? GridChanged;

    /// <summary>The time the last page took (benchmarks and tests).</summary>
    public double LastReadMilliseconds { get; private set; }

    public Task LoadAsync() => GoAsync(_page);

    public async Task GoAsync(int page)
    {
        if (HasPendingChanges)
        {
            Message = Localizer.Get("msg.data.commitOrRevertBeforeMoving", "Commit or revert the changes before moving to another page.");
            return;
        }

        page = Math.Max(0, Math.Min(page, LastPage + (_total is null ? 1 : 0)));
        IsBusy = true;
        try
        {
            var filter = _filter.Trim() is { Length: > 0 } f ? f : null;
            var read = await _data.ReadAsync(new ReadParams(ConnectionId, Database, Table, page * PageSize, PageSize, Filter: filter), CancellationToken.None).ConfigureAwait(true);
            LastReadMilliseconds = read.ElapsedMilliseconds;
            _page = page;
            _keys = read.KeyColumns;
            IsReadOnly = read.ReadOnly;
            IsDocuments = read.Documents is not null;
            var grid = new DataGridModel(read.Columns, !read.ReadOnly);
            for (var i = 0; i < read.Rows.Length; i++)
            {
                grid.Rows.Add(Track(new DataRowViewModel(read.Rows[i]) { Document = read.Documents?.ElementAtOrDefault(i) }));
            }

            SelectedRow = null;

            grid.Measure();
            Grid = grid;
            OnPropertyChanged(nameof(PendingChanges));
            OnPropertyChanged(nameof(HasPendingChanges));
            Message = read.ReadOnlyReason;
            UpdateStatus(read.Rows.Length, read.ElapsedMilliseconds);
            GridChanged?.Invoke(this, EventArgs.Empty);
            _total = (await _data.CountAsync(new CountParams(ConnectionId, Database, Table, filter), CancellationToken.None).ConfigureAwait(true)).Count;
            UpdateStatus(read.Rows.Length, read.ElapsedMilliseconds);
        }
        catch (Exception ex) when (ex is Rpc.JsonRpcRemoteException or InvalidOperationException or Rpc.JsonRpcConnectionLostException or DataPasswordRequiredException)
        {
            Message = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private DataRowViewModel Track(DataRowViewModel row)
    {
        row.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(DataRowViewModel.State) or nameof(DataRowViewModel.HasCellEdits))
            {
                OnPropertyChanged(nameof(PendingChanges));
                OnPropertyChanged(nameof(HasPendingChanges));
                if (ReferenceEquals(row, _selectedRow))
                {
                    OnPropertyChanged(nameof(IsDocumentEditable));
                    OnPropertyChanged(nameof(DocumentNote));
                }
            }
        };
        return row;
    }

    private void UpdateStatus(int rows, double milliseconds)
    {
        var first = (_page * PageSize) + 1;
        var last = (_page * PageSize) + rows;
        Status = (rows == 0, _total) switch
        {
            (true, { } t) => Localizer.Format("msg.data.noRowsOfTotal", "No rows of {0:N0} · {1:0} ms", t, milliseconds),
            (true, null) => Localizer.Format("msg.data.noRows", "No rows · {0:0} ms", milliseconds),
            (false, { } total) => Localizer.Format("msg.data.rowsOfTotal", "Rows {0:N0}–{1:N0} of {2:N0} · {3:0} ms", first, last, total, milliseconds),
            (false, null) => Localizer.Format("msg.data.rows", "Rows {0:N0}–{1:N0} · {2:0} ms", first, last, milliseconds),
        };
    }

    public void AddRow()
    {
        if (_grid is null || IsReadOnly)
        {
            return;
        }

        _grid.Rows.Add(Track(new DataRowViewModel(new string?[_grid.Columns.Length], DataRowStates.Added)));
        OnPropertyChanged(nameof(PendingChanges));
        OnPropertyChanged(nameof(HasPendingChanges));
    }

    public void DeleteSelected()
    {
        if (SelectedRow is not { } row || IsReadOnly || _grid is null)
        {
            return;
        }

        if (row.State == DataRowStates.Added)
        {
            _grid.Rows.Remove(row);
        }
        else
        {
            row.State = DataRowStates.Deleted;
        }

        OnPropertyChanged(nameof(PendingChanges));
        OnPropertyChanged(nameof(HasPendingChanges));
    }

    public void Revert()
    {
        if (_grid is null)
        {
            return;
        }

        foreach (var row in _grid.Rows.ToList())
        {
            if (row.State == DataRowStates.Added)
            {
                _grid.Rows.Remove(row);
            }
            else if (row.State != DataRowStates.Unchanged)
            {
                for (var i = 0; i < row.Values.Length; i++)
                {
                    row.Values[i] = row.Original[i];
                }

                row.EditedDocument = null;
                row.State = DataRowStates.Unchanged;
            }
        }

        if (_selectedRow is { State: DataRowStates.Added })
        {
            SelectedRow = null;
        }

        OnPropertyChanged(nameof(SelectedDocument));
        GridChanged?.Invoke(this, EventArgs.Empty);
        OnPropertyChanged(nameof(PendingChanges));
        OnPropertyChanged(nameof(HasPendingChanges));
    }

    /// <summary>The pending edits as row changes: by key for updates and deletes, the set columns for inserts.</summary>
    public RowChange[] Changes()
    {
        if (_grid is null)
        {
            return [];
        }

        var columns = _grid.Columns;
        Dictionary<string, string?> Key(DataRowViewModel row) => _keys.ToDictionary(k => k, k => row.Original[Array.FindIndex(columns, c => c.Name == k)], StringComparer.Ordinal);
        return [.. _grid.Rows.Where(r => r.State != DataRowStates.Unchanged).Select(row => row.State switch
        {
            // MongoDB: a document edited in the JSON pane is inserted or replaces the stored one whole.
            DataRowStates.Added when row.IsDocumentEdited => new RowChange(RowChangeKinds.Insert, Document: row.EditedDocument),
            DataRowStates.Modified when row.IsDocumentEdited => new RowChange(RowChangeKinds.Update, Key(row), Document: row.EditedDocument),
            DataRowStates.Added => new RowChange(RowChangeKinds.Insert, Values: Enumerable.Range(0, columns.Length).Where(i => row.Values[i] is not null).ToDictionary(i => columns[i].Name, i => row.Values[i], StringComparer.Ordinal)),
            DataRowStates.Deleted => new RowChange(RowChangeKinds.Delete, Key(row)),
            _ => new RowChange(RowChangeKinds.Update, Key(row), Enumerable.Range(0, columns.Length).Where(row.IsChanged).ToDictionary(i => columns[i].Name, i => row.Values[i], StringComparer.Ordinal)),
        })];
    }

    public async Task<bool> CommitAsync()
    {
        // A document edited both in its cells and in the JSON pane: which one is meant isn't for the commit to guess.
        if (_grid?.Rows.FirstOrDefault(r => r.IsDocumentEdited && r.HasCellEdits) is { } both)
        {
            SelectedRow = both;
            Message = Localizer.Get("msg.data.documentEditedTwice", "A document was edited both in its cells and in the JSON pane. Revert one of them (Revert discards every change), then commit.");
            return false;
        }

        var changes = Changes();
        if (changes.Length == 0)
        {
            return true;
        }

        IsBusy = true;
        try
        {
            var commit = new CommitParams(ConnectionId, Database, Table, changes);

            // An engine without transactions (Cassandra) shows the statements first: they apply one by one (D62).
            if (ConfirmWithoutTransaction is { } confirm && !DatabaseEngines.Transactional(_data.Find(ConnectionId)?.Engine))
            {
                var preview = await _data.CommitPreviewAsync(commit, CancellationToken.None).ConfigureAwait(true);
                if (!preview.Transactional && !await confirm(preview.Statements).ConfigureAwait(true))
                {
                    return false;
                }
            }

            var result = await _data.CommitAsync(commit, CancellationToken.None).ConfigureAwait(true);
            foreach (var row in _grid!.Rows)
            {
                row.State = DataRowStates.Unchanged;
            }

            IsBusy = false;
            await LoadAsync().ConfigureAwait(true);
            Message = result.Affected == 1 ? Localizer.Get("msg.data.savedOneRow", "Saved 1 row.") : Localizer.Format("msg.data.savedRows", "Saved {0} rows.", result.Affected);
            return true;
        }
        catch (Exception ex) when (ex is Rpc.JsonRpcRemoteException or InvalidOperationException or Rpc.JsonRpcConnectionLostException)
        {
            Message = ex.Message;
            return false;
        }
        finally
        {
            IsBusy = false;
        }
    }
}

public sealed class TableDataDocument : ShellDocument
{
    public TableDataDocument(TableDataViewModel viewModel)
    {
        ViewModel = viewModel;
        Id = $"data.table:{viewModel.ConnectionId}:{viewModel.Database}:{viewModel.Title}";
        Title = viewModel.Title + " (Data)";
        viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(TableDataViewModel.HasPendingChanges))
            {
                IsModified = viewModel.HasPendingChanges;
            }
        };
    }

    public override string Kind => "tableData";

    public TableDataViewModel ViewModel { get; }

    /// <summary>The editor's font, for MongoDB's JSON pane.</summary>
    public Infrastructure.EditorFont? Font { get; init; }
}

// ------------------------------------------------------------------ query results

/// <summary>A result set in the Query Results window.</summary>
public sealed class ResultSetViewModel(int index, ResultSetInfo set)
{
    public DataGridModel Grid { get; } = Build(set);

    public string Header { get; } = set.Truncated
        ? Localizer.Format("msg.data.resultSetHeaderTruncated", "Result {0} ({1}+)", index, set.Rows.Length.ToString("N0", CultureInfo.CurrentCulture))
        : Localizer.Format("msg.data.resultSetHeader", "Result {0} ({1})", index, set.Rows.Length.ToString("N0", CultureInfo.CurrentCulture));

    public bool Truncated { get; } = set.Truncated;

    private static DataGridModel Build(ResultSetInfo set)
    {
        var grid = new DataGridModel(set.Columns, editable: false);
        foreach (var row in set.Rows)
        {
            grid.Rows.Add(new DataRowViewModel(row));
        }

        grid.Measure();
        return grid;
    }
}

/// <summary>A plan operator in the plan tree.</summary>
public sealed class PlanNodeViewModel(PlanNode node)
{
    public string Operation { get; } = node.Operation;

    public string? Detail { get; } = node.Detail;

    public string Numbers { get; } = string.Join(" · ", new[]
    {
        node.CostPercent is { } p ? $"{p.ToString("0.#", CultureInfo.CurrentCulture)}%" : null,
        node.EstimatedRows is { } e ? Localizer.Format("msg.data.planEstimatedRows", "est. {0} rows", e.ToString("N0", CultureInfo.CurrentCulture)) : null,
        node.ActualRows is { } a ? Localizer.Format("msg.data.planActualRows", "actual {0}", a.ToString("N0", CultureInfo.CurrentCulture)) : null,
    }.Where(s => s is not null));

    public bool IsExpensive { get; } = node.CostPercent is >= 25;

    public IReadOnlyList<PlanNodeViewModel> Children { get; } = [.. node.Children.Select(c => new PlanNodeViewModel(c))];

    public bool IsExpanded { get; set; } = true;

    public string AccessibleName => $"{Operation} {Detail} {Numbers}";
}

public sealed class QueryHistoryRow(QueryHistoryEntry entry)
{
    public QueryHistoryEntry Entry { get; } = entry;

    public string Text { get; } = entry.Text.ReplaceLineEndings(" ").Trim() is { Length: > 140 } long_ ? long_[..140] + "…" : entry.Text.ReplaceLineEndings(" ").Trim();

    public string Detail { get; } = $"{entry.At.LocalDateTime.ToString("g", CultureInfo.CurrentCulture)} · {entry.Connection} · {(entry.Succeeded ? $"{entry.ElapsedMilliseconds:0} ms" : Localizer.Get("msg.data.historyFailed", "failed"))}";

    public string AccessibleName => Text + ", " + Detail;
}

/// <summary>
/// The Query Results window (ADR 0037): the active SQL editor's connection, its result sets, messages, plan and the
/// history; Execute, Execute Current Statement, Cancel and the plans act on the active editor.
/// </summary>
public sealed class QueryResultsViewModel : ObservableObject
{
    public const string ToolWindowId = "data.results";

    private string? _connectionLabel;
    private string? _status;
    private string _messages = string.Empty;
    private bool _isRunning;
    private int _selectedTab;
    private string? _planRaw;
    private bool _hasPlan;

    public QueryResultsViewModel(Func<string, ICommand> command, Action<QueryHistoryRow> openHistory)
    {
        ExecuteCommand = command("data.execute");
        ExecuteStatementCommand = command("data.executeStatement");
        CancelCommand = command("data.cancelQuery");
        EstimatedPlanCommand = command("data.estimatedPlan");
        ActualPlanCommand = command("data.actualPlan");
        ConnectionCommand = command("data.chooseConnection");
        OpenPlanCommand = command("data.openPlan");
        ClearHistoryCommand = command("data.clearHistory");
        OpenHistory = openHistory;
    }

    /// <summary>The editor font (messages and history).</summary>
    public EditorFont? Font { get; init; }

    public ObservableCollection<ResultSetViewModel> Results { get; } = [];

    public ObservableCollection<PlanNodeViewModel> Plan { get; } = [];

    public ObservableCollection<QueryHistoryRow> History { get; } = [];

    public Action<QueryHistoryRow> OpenHistory { get; }

    public string? ConnectionLabel
    {
        get => _connectionLabel;
        set => SetField(ref _connectionLabel, value);
    }

    public string? Status
    {
        get => _status;
        set => SetField(ref _status, value);
    }

    public string Messages
    {
        get => _messages;
        set => SetField(ref _messages, value);
    }

    public bool IsRunning
    {
        get => _isRunning;
        set
        {
            if (SetField(ref _isRunning, value))
            {
                OnPropertyChanged(nameof(IsIdle));
            }
        }
    }

    public bool IsIdle => !_isRunning;

    /// <summary>0: results, 1: messages, 2: plan, 3: history.</summary>
    public int SelectedTab
    {
        get => _selectedTab;
        set => SetField(ref _selectedTab, value);
    }

    public string? PlanRaw
    {
        get => _planRaw;
        set => SetField(ref _planRaw, value);
    }

    public bool HasPlan
    {
        get => _hasPlan;
        set => SetField(ref _hasPlan, value);
    }

    public ICommand ExecuteCommand { get; }

    public ICommand ExecuteStatementCommand { get; }

    public ICommand CancelCommand { get; }

    public ICommand EstimatedPlanCommand { get; }

    public ICommand ActualPlanCommand { get; }

    public ICommand ConnectionCommand { get; }

    public ICommand OpenPlanCommand { get; }

    public ICommand ClearHistoryCommand { get; }

    /// <summary>The results changed: the view rebuilds its result tabs.</summary>
    public event EventHandler? ResultsChanged;

    public void Show(ExecuteResult result)
    {
        Results.Clear();
        var index = 1;
        foreach (var set in result.ResultSets)
        {
            Results.Add(new ResultSetViewModel(index++, set));
        }

        Messages = string.Join(Environment.NewLine, result.Messages.Select(m =>
        {
            var text = m.Line is { } line ? Localizer.Format("msg.data.messageAtLine", "{0} (line {1})", m.Text, line) : m.Text;
            return m.Kind == "error" ? Localizer.Format("msg.data.errorMessage", "Error: {0}", text)
                : m.Kind == "warning" ? Localizer.Format("msg.data.warningMessage", "Warning: {0}", text)
                : text;
        }));
        Plan.Clear();
        foreach (var node in result.Plan?.Roots ?? [])
        {
            Plan.Add(new PlanNodeViewModel(node));
        }

        PlanRaw = result.Plan?.Raw;
        HasPlan = result.Plan is not null;
        var rows = result.ResultSets.Sum(r => r.Rows.Length);
        var errors = result.Messages.Count(m => m.Kind == "error");
        Status = errors > 0
            ? Localizer.Format("msg.data.queryStatusWithErrors", "{0} error(s) · {1} result set(s), {2:N0} row(s) · {3:0} ms", errors, result.ResultSets.Length, rows, result.ElapsedMilliseconds)
            : Localizer.Format("msg.data.queryStatus", "{0} result set(s), {1:N0} row(s) · {2:0} ms", result.ResultSets.Length, rows, result.ElapsedMilliseconds);
        SelectedTab = result.Plan is not null ? 2 : errors > 0 || result.ResultSets.Length == 0 ? 1 : 0;
        ResultsChanged?.Invoke(this, EventArgs.Empty);
    }

    public void ShowError(string message)
    {
        Results.Clear();
        Plan.Clear();
        HasPlan = false;
        Messages = message;
        Status = Localizer.Get("msg.data.failed", "Failed");
        SelectedTab = 1;
        ResultsChanged?.Invoke(this, EventArgs.Empty);
    }

    public void LoadHistory(IEnumerable<QueryHistoryEntry> entries)
    {
        History.Clear();
        foreach (var entry in entries)
        {
            History.Add(new QueryHistoryRow(entry));
        }
    }
}

// ------------------------------------------------------------------ connections

/// <summary>Add or edit a connection (ADR 0037): fields per engine, or a raw connection string; Test; Save.</summary>
public sealed class ConnectionFormViewModel : ObservableObject
{
    private readonly Func<ConnectionFormViewModel, Task<string>> _test;
    private readonly Func<ConnectionFormViewModel, Task> _save;
    private string _engine;
    private string _name = string.Empty;
    private string _host = "localhost";
    private string _port = string.Empty;
    private string _database = string.Empty;
    private string _file = string.Empty;
    private bool _integrated;
    private string _user = string.Empty;
    private string _password = string.Empty;
    private bool _savePassword;
    private string _options = string.Empty;
    private bool _useConnectionString;
    private string _connectionString = string.Empty;
    private string? _result;
    private bool _isBusy;
    private bool _keyPair;
    private string _keyFile = string.Empty;
    private string _warehouse = string.Empty;
    private string? _signIn;
    private string _profile = string.Empty;
    private string _tenant = string.Empty;
    private string _region = string.Empty;
    private string? _tunnelKind;
    private string _sshHost = string.Empty;
    private string _kubeContext = string.Empty;
    private string _kubeNamespace = string.Empty;
    private string _kubeResource = string.Empty;
    private string _sshKeyFile = string.Empty;
    private string _localPort = string.Empty;
    private readonly Func<ConnectionFormViewModel, Task>? _browseKubernetes;

    /// <param name="browseKubernetes">Lists the cluster's services and pods to pick <see cref="KubeResource"/> from (ADR 0121).</param>
    public ConnectionFormViewModel(string? id, Func<ConnectionFormViewModel, Task<string>> test, Func<ConnectionFormViewModel, Task> save, Func<ConnectionFormViewModel, Task>? browseKubernetes = null)
    {
        Id = id ?? Guid.NewGuid().ToString("N")[..12];
        IsNew = id is null;
        _engine = DataEngines.SqlServer;
        _test = test;
        _save = save;
        _browseKubernetes = browseKubernetes;
        TestCommand = new RelayCommand(() => _ = TestAsync());
        SaveCommand = new RelayCommand(() => _ = SaveAsync());
        BrowseKubernetesCommand = new RelayCommand(() => _ = BrowseKubernetesAsync());
        TunnelKinds = [TunnelKindName(null), TunnelKindName(DataTunnel.Ssh), TunnelKindName(DataTunnel.Kubernetes)];
    }

    public string Id { get; }

    public bool IsNew { get; }

    public IReadOnlyList<string> Engines { get; } = [.. DatabaseEngines.All.Select(DatabaseEngines.DisplayName)];

    public string EngineName
    {
        get => DatabaseEngines.DisplayName(_engine);
        set
        {
            var engine = DatabaseEngines.All.FirstOrDefault(e => DatabaseEngines.DisplayName(e) == value) ?? DataEngines.SqlServer;
            if (SetField(ref _engine, engine, nameof(Engine)))
            {
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsFile));
                OnPropertyChanged(nameof(IsServer));
                OnPropertyChanged(nameof(IsSqlServer));
                OnPropertyChanged(nameof(OptionsPlaceholder));
                OnPropertyChanged(nameof(IsSnowflake));
                OnPropertyChanged(nameof(UsesKeyPair));
                OnPropertyChanged(nameof(ShowsPort));
                OnPropertyChanged(nameof(ServerLabel));
                OnPropertyChanged(nameof(DatabaseLabel));
                OnPropertyChanged(nameof(PasswordLabel));
                OnPropertyChanged(nameof(SavePasswordLabel));
                OnPropertyChanged(nameof(FilePatterns));
                OnPropertyChanged(nameof(SupportsTunnel));
                OnPropertyChanged(nameof(UsesPassword));
                OnPropertyChanged(nameof(ShowsSavePassword));
                if (_signIn is not null && !Methods(engine).Contains(_signIn))
                {
                    _signIn = null;
                }

                // The default server isn't a region, an account or an endpoint (DynamoDB's form said "localhost" as its
                // region, found by hand), and comes back for a server's engine; a host typed in stays.
                if (_host is "localhost" or "")
                {
                    Host = ShowsPort ? "localhost" : string.Empty;
                }

                OnPropertyChanged(nameof(Authentications));
                OnSignInChanged();
                OnTunnelChanged();
            }
        }
    }

    public string Engine
    {
        get => _engine;
        set => EngineName = DatabaseEngines.DisplayName(value);
    }

    /// <summary>A database in a file (SQLite, DuckDB): the file row instead of the server's.</summary>
    public bool IsFile => DatabaseEngines.IsFile(_engine);

    public bool IsServer => !IsFile;

    public bool IsSqlServer => _engine == DataEngines.SqlServer;

    /// <summary>The options box's hint: SQL Server's example keyword only for SQL Server (a DuckDB form offered it).</summary>
    public string OptionsPlaceholder => IsSqlServer
        ? Localizer.Get("connection.moreKeywordsSuchAsTrustservercertificateTrue", "More keywords, such as TrustServerCertificate=true")
        : Localizer.Get("connection.moreKeywordsForTheConnectionString", "More keywords for the connection string");

    public bool IsSnowflake => _engine == DataEngines.Snowflake;

    /// <summary>Snowflake's key pair (its connector's <c>snowflake_jwt</c>): a private key file, and its passphrase in the password box.</summary>
    public bool KeyPair
    {
        get => _keyPair;
        set
        {
            if (SetField(ref _keyPair, value))
            {
                OnPropertyChanged(nameof(UsesKeyPair));
                OnPropertyChanged(nameof(PasswordLabel));
                OnPropertyChanged(nameof(SavePasswordLabel));
            }
        }
    }

    public bool UsesKeyPair => IsSnowflake && _keyPair;

    /// <summary>The private key file (PKCS#8 PEM) of Snowflake's key pair.</summary>
    public string KeyFile { get => _keyFile; set => SetField(ref _keyFile, value ?? string.Empty); }

    /// <summary>Snowflake's warehouse; empty: the user's default one.</summary>
    public string Warehouse { get => _warehouse; set => SetField(ref _warehouse, value ?? string.Empty); }

    /// <summary>Snowflake, Cosmos DB and DynamoDB are reached by an account, an endpoint or a region over HTTPS: no port.</summary>
    public bool ShowsPort => _engine is not (DataEngines.Snowflake or DataEngines.CosmosDb or DataEngines.DynamoDb);

    /// <summary>DynamoDB's tables are the region's: no database.</summary>
    public bool ShowsDatabase => IsServer && _engine != DataEngines.DynamoDb;

    public string ServerLabel => _engine switch
    {
        DataEngines.Snowflake => Localizer.Get("msg.data.formAccount", "Account"),
        DataEngines.CosmosDb => Localizer.Get("msg.data.formAccountEndpoint", "Account endpoint"),
        DataEngines.DynamoDb => Localizer.Get("msg.data.formRegion", "Region"),
        DataEngines.Cassandra => Localizer.Get("msg.data.formContactPoints", "Contact points"),
        _ => Localizer.Get("msg.data.formServer", "Server"),
    };

    public string DatabaseLabel => _engine switch
    {
        DataEngines.Cassandra => Localizer.Get("msg.data.formKeyspace", "Keyspace"),
        DataEngines.Redis => Localizer.Get("msg.data.formDatabaseNumber", "Database (0–15)"),
        _ => Localizer.Get("msg.data.formDatabase", "Database"),
    };

    public string PasswordLabel => UsesKeyPair ? Localizer.Get("msg.data.formPassphrase", "Passphrase")
        : _engine == DataEngines.CosmosDb ? Localizer.Get("msg.data.formAccountKey", "Account key")
        : _engine == DataEngines.DynamoDb ? Localizer.Get("msg.data.formSecretAccessKey", "Secret access key")
        : Localizer.Get("msg.data.formPassword", "Password");

    /// <summary>The save box names the secret the form asks for (it said "the password" for a key, found by hand).</summary>
    public string SavePasswordLabel => UsesKeyPair ? Localizer.Get("connection.saveThePassphraseInTheOperating", "Save the passphrase in the operating system's credential store")
        : _engine == DataEngines.CosmosDb ? Localizer.Get("connection.saveTheAccountKeyInTheOperating", "Save the account key in the operating system's credential store")
        : _engine == DataEngines.DynamoDb ? Localizer.Get("connection.saveTheSecretAccessKeyInTheOperating", "Save the secret access key in the operating system's credential store")
        : Localizer.Get("connection.saveThePasswordInTheOperating", "Save the password in the operating system's credential store");

    public string UserLabel => _engine == DataEngines.DynamoDb ? Localizer.Get("msg.data.formAccessKeyId", "Access key ID") : Localizer.Get("msg.data.formUser", "User");

    // ------------------------------------------------------------------ the sign-in (M70c)

    /// <summary>Snowflake's browser sign-in (its connector's <c>externalbrowser</c>): its own, not a token of Azure's or AWS's.</summary>
    public const string SnowflakeBrowser = "snowflakeBrowser";

    /// <summary>The sign-ins an engine takes besides its own password (or key): Entra ID for Azure's, AWS IAM for AWS's.</summary>
    private static IReadOnlyList<string> Methods(string engine) => engine switch
    {
        DataEngines.SqlServer or DataEngines.CosmosDb => [SignInMethods.AzureCli, SignInMethods.AzureBrowser, SignInMethods.AzureEnvironment],
        DataEngines.PostgreSql or DataEngines.MySql => [SignInMethods.AzureCli, SignInMethods.AzureBrowser, SignInMethods.AzureEnvironment, SignInMethods.AwsProfile, SignInMethods.AwsEnvironment],
        DataEngines.Redshift or DataEngines.DynamoDb => [SignInMethods.AwsProfile, SignInMethods.AwsEnvironment],
        DataEngines.Snowflake => [SnowflakeBrowser],
        _ => [],
    };

    private string MethodName(string? method) => method switch
    {
        SignInMethods.AzureCli => Localizer.Get("msg.data.signInAzureCli", "Azure CLI account (az login)"),
        SignInMethods.AzureBrowser => Localizer.Get("msg.data.signInAzureBrowser", "Entra ID in the browser"),
        SignInMethods.AzureEnvironment => Localizer.Get("msg.data.signInAzureEnvironment", "Azure environment or managed identity"),
        SignInMethods.AwsProfile => Localizer.Get("msg.data.signInAwsProfile", "AWS CLI profile (keys, SSO or a role)"),
        SignInMethods.AwsEnvironment => Localizer.Get("msg.data.signInAwsEnvironment", "AWS environment credentials or role"),
        SnowflakeBrowser => Localizer.Get("msg.data.signInSnowflakeBrowser", "Browser sign-in (SSO)"),
        _ => _engine switch
        {
            DataEngines.CosmosDb => Localizer.Get("msg.data.signInAccountKey", "Account key"),
            DataEngines.DynamoDb => Localizer.Get("msg.data.signInAccessKey", "Access key"),
            _ => Localizer.Get("msg.data.signInPassword", "User and password"),
        },
    };

    /// <summary>The Authentication box's choices: the engine's own first, then its sign-ins.</summary>
    /// <remarks>
    /// The same list until the engine changes: a new one for each sign-in chosen replaced the box's items under its
    /// selection, which the box then cleared or moved.
    /// </remarks>
    public IReadOnlyList<string> Authentications =>
        _authentications is { Engine: var engine, Names: var names } && engine == _engine
            ? names
            : (_authentications = (_engine, [MethodName(null), .. Methods(_engine).Select(MethodName)])).Value.Names;

    private (string Engine, IReadOnlyList<string> Names)? _authentications;

    /// <summary>Whether the engine takes a sign-in of the cloud's (or a browser's) besides its own.</summary>
    public bool ShowsAuthentication => Methods(_engine).Count > 0;

    public string AuthenticationDisplay
    {
        get => MethodName(_signIn);
        set
        {
            if (value is null)
            {
                // The box cleared its selection as another engine replaced its items: the method stays (ConnectionView
                // shows it again), rather than falling back to the engine's own.
                return;
            }

            SignInMethod = Methods(_engine).FirstOrDefault(m => MethodName(m) == value);
        }
    }

    /// <summary>A <see cref="SignInMethods"/> method, <see cref="SnowflakeBrowser"/>, or null for the engine's own password or key.</summary>
    public string? SignInMethod
    {
        get => _signIn;
        set
        {
            if (SetField(ref _signIn, value is not null && Methods(_engine).Contains(value) ? value : null))
            {
                OnSignInChanged();
            }
        }
    }

    private void OnSignInChanged()
    {
        OnPropertyChanged(nameof(AuthenticationDisplay));
        OnPropertyChanged(nameof(ShowsAuthentication));
        OnPropertyChanged(nameof(SignInMethod));
        OnPropertyChanged(nameof(IsAzureSignIn));
        OnPropertyChanged(nameof(IsAwsProfile));
        OnPropertyChanged(nameof(ShowsRegion));
        OnPropertyChanged(nameof(ShowsUser));
        OnPropertyChanged(nameof(UsesPassword));
        OnPropertyChanged(nameof(ShowsSavePassword));
        OnPropertyChanged(nameof(ShowsIntegrated));
        OnPropertyChanged(nameof(ShowsDatabase));
        OnPropertyChanged(nameof(ShowsPort));
        OnPropertyChanged(nameof(UserLabel));
        OnPropertyChanged(nameof(PasswordLabel));
        OnPropertyChanged(nameof(SupportsTunnel));
        OnPropertyChanged(nameof(SignInHint));
        OnTunnelChanged();
    }

    private bool IsCloudSignIn => _signIn is not null && _signIn != SnowflakeBrowser;

    public bool IsAzureSignIn => _signIn is not null && SignInMethods.IsAzure(_signIn);

    public bool IsAwsProfile => _signIn == SignInMethods.AwsProfile;

    /// <summary>An AWS sign-in's region (RDS's token is signed for it); DynamoDB's is its server row.</summary>
    public bool ShowsRegion => _signIn is not null && SignInMethods.IsAws(_signIn) && _engine != DataEngines.DynamoDb;

    /// <summary>The AWS CLI's profile; empty: its default one.</summary>
    public string Profile { get => _profile; set => SetField(ref _profile, value ?? string.Empty); }

    /// <summary>The Entra ID tenant; empty: the account's own.</summary>
    public string Tenant { get => _tenant; set => SetField(ref _tenant, value ?? string.Empty); }

    /// <summary>The AWS region; empty: the profile's, or the environment's.</summary>
    public string Region { get => _region; set => SetField(ref _region, value ?? string.Empty); }

    public string? SignInHint => _signIn switch
    {
        null => null,
        SnowflakeBrowser => Localizer.Get("msg.data.signInSnowflakeHint", "Snowflake's connector opens your browser to your identity provider when the connection opens; nothing is stored."),
        _ when SignInMethods.IsAzure(_signIn) => Localizer.Get("msg.data.signInAzureHint", "A token is fetched before each connection, from the method chosen, and kept in memory only. The database must accept the account's Entra ID sign-in (PostgreSQL and MySQL: as the user above)."),
        _ => Localizer.Get("msg.data.signInAwsHint", "A token is fetched before each connection from your AWS credentials, and kept in memory only. RDS and Aurora need IAM database authentication on, and the user above granted it (rds_iam)."),
    };

    /// <summary>The sign-in the connection uses; null for the engine's own password or key, and for Snowflake's browser sign-in (a keyword of its connection string).</summary>
    public DataSignIn? BuildSignIn()
    {
        if (!IsCloudSignIn)
        {
            return null;
        }

        var region = _engine == DataEngines.DynamoDb ? Empty(_host) : Empty(_region);
        return SignInMethods.IsAzure(_signIn!)
            ? new DataSignIn(_signIn!, Tenant: Empty(_tenant))
            : new DataSignIn(_signIn!, Profile: _signIn == SignInMethods.AwsProfile ? Empty(_profile) : null, Region: region);
    }

    /// <summary>Fills the sign-in's fields from a stored connection's (after <see cref="LoadConnectionString"/>).</summary>
    public void SetSignIn(DataSignIn? signIn)
    {
        if (signIn is null)
        {
            return;
        }

        SignInMethod = signIn.Method;
        Profile = signIn.Profile ?? string.Empty;
        Tenant = signIn.Tenant ?? string.Empty;
        Region = _engine == DataEngines.DynamoDb ? string.Empty : signIn.Region ?? string.Empty;
    }

    public string FilePatterns => _engine == DataEngines.DuckDb ? "*.duckdb;*.ddb;*.db" : "*.db;*.sqlite;*.sqlite3;*.db3";

    /// <summary>
    /// Through SSH or Kubernetes: not a file, not a cloud service reached by its name over HTTPS (Snowflake, Cosmos DB,
    /// DynamoDB), and not with a cloud sign-in (an RDS token is signed for the server's own name).
    /// </summary>
    public bool SupportsTunnel => IsServer && _engine is not (DataEngines.Snowflake or DataEngines.CosmosDb or DataEngines.DynamoDb) && !IsCloudSignIn;

    /// <summary>ClickHouse and Cassandra sign in without a user when the server allows it (ClickHouse's <c>default</c>).</summary>
    private bool UserOptional => _engine is DataEngines.ClickHouse or DataEngines.Cassandra or DataEngines.MongoDb or DataEngines.Redis or DataEngines.CosmosDb or DataEngines.DynamoDb;

    public bool UsesPassword => IsServer && !(IsSqlServer && _integrated) && _signIn is null;

    /// <summary>The user row: not for Windows authentication or SQL Server's token, Cosmos DB, or an AWS sign-in to Redshift or DynamoDB (the IAM identity is the user).</summary>
    public bool ShowsUser => IsServer && !(IsSqlServer && (_integrated || IsCloudSignIn)) && _engine != DataEngines.CosmosDb
                             && !(_engine is DataEngines.Redshift or DataEngines.DynamoDb && IsCloudSignIn);

    /// <summary>SQL Server's Windows authentication, unless it signs in with an Entra ID token.</summary>
    public bool ShowsIntegrated => IsSqlServer && !IsCloudSignIn;

    /// <summary>Save the password: for the password box, or a connection string's password.</summary>
    public bool ShowsSavePassword => _useConnectionString || UsesPassword;

    public string Name { get => _name; set => SetField(ref _name, value ?? string.Empty); }

    public string Host { get => _host; set => SetField(ref _host, value ?? string.Empty); }

    public string Port { get => _port; set => SetField(ref _port, value ?? string.Empty); }

    public string Database { get => _database; set => SetField(ref _database, value ?? string.Empty); }

    public string File { get => _file; set => SetField(ref _file, value ?? string.Empty); }

    public bool Integrated
    {
        get => _integrated;
        set
        {
            if (SetField(ref _integrated, value))
            {
                OnPropertyChanged(nameof(UsesPassword));
                OnPropertyChanged(nameof(ShowsUser));
                OnPropertyChanged(nameof(ShowsSavePassword));
            }
        }
    }

    public string User { get => _user; set => SetField(ref _user, value ?? string.Empty); }

    public string Password { get => _password; set => SetField(ref _password, value ?? string.Empty); }

    /// <summary>
    /// The edited connection's password is in <see cref="Password"/> (or it has none): an empty box then removes it.
    /// Until then, and for a new connection, an empty box keeps whatever the connection has.
    /// </summary>
    public bool PasswordIsLoaded { get; set; }

    public bool SavePassword { get => _savePassword; set => SetField(ref _savePassword, value); }

    /// <summary>Extra keywords appended to the connection string (<c>TrustServerCertificate=true</c>).</summary>
    public string Options { get => _options; set => SetField(ref _options, value ?? string.Empty); }

    public bool UseConnectionString
    {
        get => _useConnectionString;
        set
        {
            if (SetField(ref _useConnectionString, value))
            {
                OnPropertyChanged(nameof(UseFields));
                OnPropertyChanged(nameof(ShowsSavePassword));
            }
        }
    }

    public bool UseFields => !_useConnectionString;

    public string ConnectionString { get => _connectionString; set => SetField(ref _connectionString, value ?? string.Empty); }

    public string? Result
    {
        get => _result;
        set
        {
            if (SetField(ref _result, value))
            {
                OnPropertyChanged(nameof(HasResult));
            }
        }
    }

    public bool HasResult => _result is not null;

    // ------------------------------------------------------------------ the tunnel (ADR 0121)

    /// <summary>"Directly", "Through an SSH host", "Through Kubernetes (kubectl port-forward)".</summary>
    public IReadOnlyList<string> TunnelKinds { get; }

    private static string TunnelKindName(string? kind) => kind switch
    {
        DataTunnel.Ssh => Localizer.Get("msg.data.tunnelSsh", "Through an SSH host (ssh -L)"),
        DataTunnel.Kubernetes => Localizer.Get("msg.data.tunnelKubernetes", "Into a Kubernetes cluster (kubectl port-forward)"),
        _ => Localizer.Get("msg.data.tunnelNone", "Directly"),
    };

    public string TunnelKindDisplay
    {
        get => TunnelKindName(_tunnelKind);
        set => TunnelKind = value == TunnelKindName(DataTunnel.Ssh) ? DataTunnel.Ssh : value == TunnelKindName(DataTunnel.Kubernetes) ? DataTunnel.Kubernetes : null;
    }

    /// <summary>Null (directly), <see cref="DataTunnel.Ssh"/> or <see cref="DataTunnel.Kubernetes"/>.</summary>
    public string? TunnelKind
    {
        get => _tunnelKind;
        set
        {
            if (SetField(ref _tunnelKind, value is DataTunnel.Ssh or DataTunnel.Kubernetes ? value : null))
            {
                OnPropertyChanged(nameof(TunnelKindDisplay));
                OnTunnelChanged();
            }
        }
    }

    private void OnTunnelChanged()
    {
        OnPropertyChanged(nameof(IsSshTunnel));
        OnPropertyChanged(nameof(IsKubernetesTunnel));
        OnPropertyChanged(nameof(UsesTunnel));
        OnPropertyChanged(nameof(ShowsServerName));
        OnPropertyChanged(nameof(TunnelHint));
    }

    /// <summary>A server database (SQLite files don't go through a tunnel) with an SSH tunnel.</summary>
    public bool IsSshTunnel => SupportsTunnel && _tunnelKind == DataTunnel.Ssh;

    public bool IsKubernetesTunnel => SupportsTunnel && _tunnelKind == DataTunnel.Kubernetes;

    public bool UsesTunnel => IsSshTunnel || IsKubernetesTunnel;

    /// <summary>The server row: a SQLite database is a file, and a Kubernetes tunnel reaches its resource (only the port counts).</summary>
    public bool ShowsServerName => IsServer && !IsKubernetesTunnel;

    public string? TunnelHint => IsSshTunnel
        ? Localizer.Get("msg.data.tunnelSshHint", "Your ssh signs in with the key file, or else with its keys, agent and config; a passphrase or a new host key is asked here and never stored. The server and port above are the database's address as the SSH host sees it (localhost for one on that host).")
        : IsKubernetesTunnel
            ? Localizer.Get("msg.data.tunnelKubernetesHint", "Your kubectl and its kubeconfig are used; empty context and namespace mean kubectl's current ones. The port is the database's port in the service or pod.")
            : null;

    /// <summary><c>user@host</c>, <c>host:port</c> or a name from <c>~/.ssh/config</c>.</summary>
    public string SshHost { get => _sshHost; set => SetField(ref _sshHost, value ?? string.Empty); }

    public string KubeContext { get => _kubeContext; set => SetField(ref _kubeContext, value ?? string.Empty); }

    public string KubeNamespace { get => _kubeNamespace; set => SetField(ref _kubeNamespace, value ?? string.Empty); }

    /// <summary><c>svc/postgres</c>, <c>pod/db-0</c>, <c>deployment/db</c>.</summary>
    public string KubeResource { get => _kubeResource; set => SetField(ref _kubeResource, value ?? string.Empty); }

    /// <summary>A private key of the tunnel's own; empty: ssh's config and agent decide.</summary>
    public string SshKeyFile { get => _sshKeyFile; set => SetField(ref _sshKeyFile, value ?? string.Empty); }

    /// <summary>The tunnel's port on this machine; empty: any free one.</summary>
    public string LocalPort { get => _localPort; set => SetField(ref _localPort, value ?? string.Empty); }

    private int? ParsedLocalPort => int.TryParse(_localPort.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var port) ? port : null;

    public ICommand BrowseKubernetesCommand { get; }

    public bool CanBrowseKubernetes => _browseKubernetes is not null;

    /// <summary>The tunnel the connection goes through; null when it connects directly (or is a SQLite file).</summary>
    public DataTunnel? BuildTunnel() => !SupportsTunnel ? null : _tunnelKind switch
    {
        DataTunnel.Ssh => new DataTunnel(DataTunnel.Ssh, SshHost: _sshHost.Trim(), KeyFile: Empty(_sshKeyFile), LocalPort: ParsedLocalPort),
        DataTunnel.Kubernetes => new DataTunnel(DataTunnel.Kubernetes, Context: Empty(_kubeContext), Namespace: Empty(_kubeNamespace), Resource: _kubeResource.Trim(), LocalPort: ParsedLocalPort),
        _ => null,
    };

    private static string? Empty(string value) => value.Trim() is { Length: > 0 } trimmed ? trimmed : null;

    /// <summary>Fills the tunnel's fields from a stored connection's.</summary>
    public void SetTunnel(DataTunnel? tunnel)
    {
        TunnelKind = tunnel?.Kind;
        SshHost = tunnel?.SshHost ?? string.Empty;
        KubeContext = tunnel?.Context ?? string.Empty;
        KubeNamespace = tunnel?.Namespace ?? string.Empty;
        KubeResource = tunnel?.Resource ?? string.Empty;
        SshKeyFile = tunnel?.KeyFile ?? string.Empty;
        LocalPort = tunnel?.LocalPort?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
    }

    private async Task BrowseKubernetesAsync()
    {
        if (_browseKubernetes is null)
        {
            return;
        }

        IsBusy = true;
        try
        {
            await _browseKubernetes(this).ConfigureAwait(true);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private string? ValidateTunnel()
    {
        if (BuildTunnel() is not { } tunnel)
        {
            return null;
        }

        if (_localPort.Trim().Length > 0 && ParsedLocalPort is not (>= 1 and <= 65535))
        {
            return Localizer.Get("msg.data.localPortNumber", "The local port must be a number from 1 to 65535, or empty for any free port.");
        }

        if (tunnel.Validate() is null)
        {
            return null;
        }

        return tunnel.Kind == DataTunnel.Ssh
            ? Localizer.Get("msg.data.enterTheSshHost", "Enter the SSH host: user@host, host:port or a name from your SSH config.")
            : Localizer.Get("msg.data.enterTheKubernetesResource", "Enter the Kubernetes resource to forward to, such as svc/postgres or pod/db-0 (and a context and namespace without spaces).");
    }

    /// <summary>
    /// Shows a stored connection string (without its password) in the form: in the fields when they make the same
    /// connection again (its server, port, database and user in theirs, every other keyword kept as it is written in
    /// <see cref="Options"/>), otherwise as the connection string. Call after setting <see cref="Engine"/>.
    /// </summary>
    public void LoadConnectionString(string connectionString)
    {
        ConnectionString = connectionString;
        var fields = ReadFields(_engine, connectionString);
        UseConnectionString = fields is null;
        if (fields is not { } f)
        {
            return;
        }

        File = f.File ?? string.Empty;
        Host = f.Host ?? (IsFile ? "localhost" : string.Empty);
        Port = f.Port ?? string.Empty;
        Database = f.Database ?? string.Empty;
        User = f.User ?? string.Empty;
        Integrated = f.Integrated;
        Warehouse = f.Warehouse ?? string.Empty;
        KeyFile = f.KeyFile ?? string.Empty;
        KeyPair = f.KeyFile is not null;
        Options = f.Options;
        if (f.Browser)
        {
            SignInMethod = SnowflakeBrowser;
        }
    }

    private readonly record struct ConnectionFields(string? File, string? Host, string? Port, string? Database, string? User, bool Integrated, string Options, string? Warehouse = null, string? KeyFile = null, bool Browser = false);

    /// <summary>
    /// The fields <paramref name="connectionString"/> fills, or null when <see cref="BuildConnectionString"/> couldn't
    /// write it again: a keyword twice, a password, a value that needs quotes, SQL Server's <c>tcp:</c>, instances and
    /// LocalDB, several hosts or a socket, or a server database without a user (or Windows authentication).
    /// </summary>
    private static ConnectionFields? ReadFields(string engine, string connectionString)
    {
        if (engine == DataEngines.MongoDb)
        {
            return ReadMongoUrl(connectionString);
        }

        if (Segments(connectionString) is not { } segments)
        {
            return null;
        }

        string[] host, port, database, user, integrated, file;
        string[] warehouse = [], keyFile = [], authenticator = [];
        switch (engine)
        {
            case DataEngines.Sqlite or DataEngines.DuckDb:
                (file, host, port, database, user, integrated) = (["data source", "datasource", "filename"], [], [], [], [], []);
                break;
            case DataEngines.Snowflake:
                (file, host, port, database, user, integrated) = ([], ["account"], [], ["db"], ["user"], []);
                (warehouse, keyFile, authenticator) = (["warehouse"], ["private_key_file"], ["authenticator"]);
                break;
            case DataEngines.Cassandra:
                (file, host, port, database, user, integrated) = ([], ["contact points", "host"], ["port"], ["keyspace"], ["username", "user"], []);
                break;
            case DataEngines.ClickHouse:
                (file, host, port, database, user, integrated) = ([], ["host", "server"], ["port"], ["database"], ["username", "user"], []);
                break;
            case DataEngines.Redis:
                (file, host, port, database, user, integrated) = ([], ["host", "server"], ["port"], ["database"], ["user", "username", "user id"], []);
                break;
            case DataEngines.CosmosDb:
                (file, host, port, database, user, integrated) = ([], ["accountendpoint"], [], ["database"], [], []);
                break;
            case DataEngines.DynamoDb:
                (file, host, port, database, user, integrated) = ([], ["region"], [], [], ["accesskeyid"], []);
                break;
            case DataEngines.SqlServer:
                (file, host, port, database, user, integrated) = ([], ["server", "data source", "address", "addr", "network address"], [], ["database", "initial catalog"], ["user id", "uid", "user"], ["integrated security", "trusted_connection"]);
                break;
            case DataEngines.PostgreSql or DataEngines.Redshift:
                (file, host, port, database, user, integrated) = ([], ["host", "server"], ["port"], ["database", "db"], ["username", "user name", "user id", "userid", "user"], []);
                break;
            default:
                (file, host, port, database, user, integrated) = ([], ["server", "host", "data source", "datasource", "address", "addr", "network address"], ["port"], ["database", "initial catalog"], ["user id", "userid", "uid", "username", "user name", "user"], []);
                break;
        }

        string[] password = ["password", "pwd", "private_key_pwd", "accountkey"];
        var values = new Dictionary<string[], string>();
        var options = new List<string>();
        foreach (var (key, value, text) in segments)
        {
            if (password.Contains(key))
            {
                return null;
            }

            if (new[] { file, host, port, database, user, integrated, warehouse, keyFile, authenticator }.FirstOrDefault(names => names.Contains(key)) is not { } field)
            {
                options.Add(text);
                continue;
            }

            // A value the form would write without quotes, and once.
            if (value.Length == 0 || value.IndexOfAny([';', '\'', '"']) >= 0 || value.Trim() != value || !values.TryAdd(field, value))
            {
                return null;
            }
        }

        var server = values.GetValueOrDefault(host);
        var serverPort = values.GetValueOrDefault(port);
        var isIntegrated = false;
        if (values.GetValueOrDefault(integrated) is { } trusted)
        {
            switch (trusted.ToLowerInvariant())
            {
                case "true" or "yes" or "sspi":
                    isIntegrated = true;
                    break;
                case "false" or "no":
                    break;
                default:
                    return null;
            }
        }

        if (DatabaseEngines.IsFile(engine))
        {
            return values.GetValueOrDefault(file) is { } path ? new ConnectionFields(path, null, null, null, null, false, string.Join(';', options)) : null;
        }

        // Snowflake: a key pair when the authenticator is snowflake_jwt with a key file; any other authenticator is
        // one the fields don't write.
        var privateKey = values.GetValueOrDefault(keyFile);
        var browser = values.GetValueOrDefault(authenticator) is { } external && external.Equals("externalbrowser", StringComparison.OrdinalIgnoreCase) && privateKey is null;
        if (values.GetValueOrDefault(authenticator) is { } signIn && !browser && (!signIn.Equals("snowflake_jwt", StringComparison.OrdinalIgnoreCase) || privateKey is null))
        {
            return null;
        }

        if (privateKey is not null && values.GetValueOrDefault(authenticator) is null)
        {
            return null;
        }

        if (engine == DataEngines.SqlServer && server is not null)
        {
            // server,port; never tcp:, np:, an instance or LocalDB, which the fields don't write.
            if (server.Contains(':', StringComparison.Ordinal) || server.Contains('\\', StringComparison.Ordinal) || server.StartsWith('(') || server.Count(c => c == ',') > 1)
            {
                return null;
            }

            if (server.IndexOf(',', StringComparison.Ordinal) is var comma and >= 0)
            {
                (server, serverPort) = (server[..comma].Trim(), server[(comma + 1)..].Trim());
            }
        }
        else if (server is not null && engine != DataEngines.CosmosDb && (server.IndexOfAny([',', '/', ':']) >= 0))
        {
            // Several hosts, a socket, or host:port in the host.
            return null;
        }

        var userName = values.GetValueOrDefault(user);
        var optional = engine is DataEngines.ClickHouse or DataEngines.Cassandra or DataEngines.Redis or DataEngines.CosmosDb or DataEngines.DynamoDb;
        if (server is null || (isIntegrated ? userName is not null : userName is null && !optional))
        {
            return null;
        }

        return new ConnectionFields(null, server, serverPort, values.GetValueOrDefault(database), userName, isIntegrated, string.Join(';', options), values.GetValueOrDefault(warehouse), privateKey, browser);
    }

    /// <summary>
    /// A MongoDB URL the fields write again: <c>mongodb://[user@]host[:port][/database][?options]</c>, with one host,
    /// no password (that's the password box) and no <c>mongodb+srv://</c> (its hosts come from DNS).
    /// </summary>
    private static ConnectionFields? ReadMongoUrl(string url)
    {
        const string Scheme = "mongodb://";
        if (!url.StartsWith(Scheme, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var rest = url[Scheme.Length..];
        var options = string.Empty;
        if (rest.IndexOf('?', StringComparison.Ordinal) is var question and >= 0)
        {
            (rest, options) = (rest[..question], rest[(question + 1)..]);
        }

        var database = string.Empty;
        if (rest.IndexOf('/', StringComparison.Ordinal) is var slash and >= 0)
        {
            (rest, database) = (rest[..slash], Uri.UnescapeDataString(rest[(slash + 1)..]));
        }

        string? user = null;
        if (rest.LastIndexOf('@') is var at and >= 0)
        {
            var info = rest[..at];
            if (info.Contains(':', StringComparison.Ordinal))
            {
                return null;
            }

            (user, rest) = (Uri.UnescapeDataString(info), rest[(at + 1)..]);
        }

        string? port = null;
        if (rest.LastIndexOf(':') is var colon and >= 0)
        {
            (rest, port) = (rest[..colon], rest[(colon + 1)..]);
            if (port.Length == 0 || !port.All(char.IsAsciiDigit))
            {
                return null;
            }
        }

        // Several hosts, a socket (%2F) or brackets (IPv6) the fields don't write.
        if (rest.Length == 0 || rest.IndexOfAny([',', '%', '[', ']', '/']) >= 0 || database.IndexOfAny(['/', '?']) >= 0)
        {
            return null;
        }

        return new ConnectionFields(null, rest, port, database.Length == 0 ? null : database, user, false, options);
    }

    /// <summary>
    /// A connection string's <c>key=value</c> pairs as ADO.NET reads them (<c>==</c> in a key, values in single or
    /// double quotes with the quote doubled inside), each with its key in lower case and its text as written; null
    /// when it can't be read.
    /// </summary>
    private static List<(string Key, string Value, string Text)>? Segments(string connectionString)
    {
        var segments = new List<(string, string, string)>();
        var s = connectionString;
        var i = 0;
        while (true)
        {
            while (i < s.Length && (char.IsWhiteSpace(s[i]) || s[i] == ';'))
            {
                i++;
            }

            if (i >= s.Length)
            {
                return segments;
            }

            var start = i;
            var key = new System.Text.StringBuilder();
            while (true)
            {
                if (i >= s.Length)
                {
                    return null;
                }

                if (s[i] == '=')
                {
                    if (i + 1 < s.Length && s[i + 1] == '=')
                    {
                        key.Append('=');
                        i += 2;
                        continue;
                    }

                    i++;
                    break;
                }

                key.Append(s[i++]);
            }

            while (i < s.Length && s[i] != ';' && char.IsWhiteSpace(s[i]))
            {
                i++;
            }

            string value;
            if (i < s.Length && s[i] is '\'' or '"')
            {
                var quote = s[i++];
                var quoted = new System.Text.StringBuilder();
                while (true)
                {
                    if (i >= s.Length)
                    {
                        return null;
                    }

                    if (s[i] == quote)
                    {
                        if (i + 1 < s.Length && s[i + 1] == quote)
                        {
                            quoted.Append(quote);
                            i += 2;
                            continue;
                        }

                        i++;
                        break;
                    }

                    quoted.Append(s[i++]);
                }

                while (i < s.Length && char.IsWhiteSpace(s[i]))
                {
                    i++;
                }

                if (i < s.Length && s[i] != ';')
                {
                    return null;
                }

                // Quotes kept: the form writes no quotes, so a quoted value in a field is refused by its quote.
                value = quote + quoted.ToString() + quote;
            }
            else
            {
                var valueStart = i;
                while (i < s.Length && s[i] != ';')
                {
                    i++;
                }

                value = s[valueStart..i].Trim();
            }

            var name = string.Join(' ', key.ToString().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToLowerInvariant();
            if (name.Length == 0)
            {
                return null;
            }

            segments.Add((name, value, s[start..i].Trim()));
        }
    }

    public bool IsBusy { get => _isBusy; set => SetField(ref _isBusy, value); }

    public ICommand TestCommand { get; }

    public ICommand SaveCommand { get; }

    /// <summary>The connection string without the password (which is <see cref="Password"/>).</summary>
    public string BuildConnectionString()
    {
        if (_useConnectionString)
        {
            return _connectionString.Trim();
        }

        var parts = new List<string>();
        string Port(string separator) => _port.Trim() is { Length: > 0 } port ? separator + port : string.Empty;
        // Through Kubernetes the resource is the server; the string keeps a name of its own all the same.
        var host = _host.Trim() is { Length: > 0 } h ? h : IsKubernetesTunnel ? "localhost" : string.Empty;
        void Add(string keyword, string value)
        {
            if (value.Trim() is { Length: > 0 } trimmed)
            {
                parts.Add(keyword + "=" + trimmed);
            }
        }

        switch (_engine)
        {
            case DataEngines.MongoDb:
                // A URL; the password goes into it when the connection opens (DataService).
                return "mongodb://" + (_user.Trim() is { Length: > 0 } mongoUser ? Uri.EscapeDataString(mongoUser) + "@" : string.Empty)
                    + host + Port(":") + "/" + Uri.EscapeDataString(_database.Trim())
                    + (_options.Trim().TrimStart('?') is { Length: > 0 } query ? "?" + query : string.Empty);
            case DataEngines.Sqlite or DataEngines.DuckDb:
                parts.Add("Data Source=" + _file.Trim());
                break;
            case DataEngines.Redis:
                parts.Add("Host=" + host);
                Add("Port", _port);
                Add("Database", _database);
                Add("User", _user);
                break;
            case DataEngines.Snowflake:
                parts.Add("Account=" + host);
                Add("Db", _database);
                parts.Add("User=" + _user.Trim());
                Add("Warehouse", _warehouse);
                if (_signIn == SnowflakeBrowser)
                {
                    parts.Add("Authenticator=externalbrowser");
                }
                else if (_keyPair)
                {
                    parts.Add("Authenticator=snowflake_jwt");
                    parts.Add("Private_Key_File=" + _keyFile.Trim());
                }

                break;
            case DataEngines.CosmosDb:
                parts.Add("AccountEndpoint=" + host);
                Add("Database", _database);
                break;
            case DataEngines.DynamoDb:
                parts.Add("Region=" + host);
                if (!IsCloudSignIn)
                {
                    Add("AccessKeyId", _user);
                }

                break;
            case DataEngines.Cassandra:
                parts.Add("Contact Points=" + host);
                Add("Port", _port);
                Add("Keyspace", _database);
                Add("Username", _user);
                break;
            case DataEngines.ClickHouse:
                parts.Add("Host=" + host);
                Add("Port", _port);
                Add("Database", _database);
                Add("Username", _user);
                break;
            case DataEngines.SqlServer:
                parts.Add("Server=" + host + Port(","));
                if (_database.Trim() is { Length: > 0 } db)
                {
                    parts.Add("Database=" + db);
                }

                if (!IsCloudSignIn)
                {
                    parts.Add(_integrated ? "Integrated Security=true" : "User ID=" + _user.Trim());
                }

                break;
            case DataEngines.PostgreSql or DataEngines.Redshift:
                parts.Add("Host=" + host);
                if (_port.Trim() is { Length: > 0 } pgPort)
                {
                    parts.Add("Port=" + pgPort);
                }

                if (_database.Trim() is { Length: > 0 } pgDb)
                {
                    parts.Add("Database=" + pgDb);
                }

                if (ShowsUser)
                {
                    parts.Add("Username=" + _user.Trim());
                }

                break;
            default:
                parts.Add("Server=" + host);
                if (_port.Trim() is { Length: > 0 } myPort)
                {
                    parts.Add("Port=" + myPort);
                }

                if (_database.Trim() is { Length: > 0 } myDb)
                {
                    parts.Add("Database=" + myDb);
                }

                parts.Add("User ID=" + _user.Trim());
                break;
        }

        if (_options.Trim().Trim(';') is { Length: > 0 } extra)
        {
            parts.Add(extra);
        }

        return string.Join(';', parts);
    }

    public string DefaultName() => _name.Trim() is { Length: > 0 } name ? name
        : IsFile ? Path.GetFileName(_file.Trim())
        : $"{_database.Trim() switch { { Length: > 0 } d => d + " on ", _ => string.Empty }}{(IsKubernetesTunnel ? _kubeResource.Trim() : HostName(_host.Trim()))}";

    /// <summary>An endpoint's host (Cosmos DB's is a URL): "shop on contoso.documents.azure.com", not the whole URL (found by hand).</summary>
    private static string HostName(string host) =>
        host.Contains("://", StringComparison.Ordinal) && Uri.TryCreate(host, UriKind.Absolute, out var uri) ? (uri.IsDefaultPort ? uri.Host : uri.Authority) : host;

    public string? Validate() =>
        _useConnectionString ? (_connectionString.Trim().Length == 0 ? Localizer.Get("msg.data.enterAConnectionString", "Enter a connection string.") : ValidateTunnel())
        : IsFile ? (_file.Trim().Length == 0 ? Localizer.Get("msg.data.chooseTheDatabaseFile", "Choose the database file.") : null)
        : _host.Trim().Length == 0 && !IsKubernetesTunnel ? _engine switch
        {
            DataEngines.Snowflake => Localizer.Get("msg.data.enterTheAccount", "Enter the account: its identifier, such as myorg-account1."),
            DataEngines.CosmosDb => Localizer.Get("msg.data.enterTheAccountEndpoint", "Enter the account's endpoint, such as https://contoso.documents.azure.com:443/."),
            DataEngines.DynamoDb => Localizer.Get("msg.data.enterTheRegion", "Enter the region, such as eu-west-1."),
            _ => Localizer.Get("msg.data.enterTheServer", "Enter the server."),
        }
        : ShowsUser && (UsesPassword || _signIn is not null) && !UserOptional && _user.Trim().Length == 0 ? Localizer.Get("msg.data.enterTheUserName", "Enter the user name.")
        : UsesKeyPair && _keyFile.Trim().Length == 0 ? Localizer.Get("msg.data.chooseThePrivateKeyFile", "Choose the key pair's private key file (.p8).")
        : ValidateTunnel();

    public async Task TestAsync()
    {
        if (Validate() is { } error)
        {
            Result = error;
            return;
        }

        IsBusy = true;
        try
        {
            Result = await _test(this).ConfigureAwait(true);
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task SaveAsync()
    {
        if (Validate() is { } error)
        {
            Result = error;
            return;
        }

        IsBusy = true;
        try
        {
            await _save(this).ConfigureAwait(true);
        }
        finally
        {
            IsBusy = false;
        }
    }
}

public sealed class ConnectionFormDocument : ShellDocument
{
    public ConnectionFormDocument(ConnectionFormViewModel viewModel)
    {
        ViewModel = viewModel;
        Id = "data.connection:" + viewModel.Id;
        Title = viewModel.IsNew ? Localizer.Get("msg.data.addConnectionTitle", "Add Connection") : Localizer.Get("msg.data.editConnectionTitle", "Edit Connection");
    }

    public override string Kind => "dataConnection";

    public ConnectionFormViewModel ViewModel { get; }
}
