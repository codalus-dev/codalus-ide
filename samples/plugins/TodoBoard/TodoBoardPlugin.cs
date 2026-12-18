using System.Text.Json;
using Codalus.Plugins;

namespace TodoBoard;

/// <summary>
/// A sample of declarative views (plugin API 1.0): <c>*.todos.json</c> files open in a board (a table of items, a check
/// box for the selected one, and a box to add one), and the Todo Summary tool window counts what's open. The plugin
/// ships no UI code: it describes its views, and the IDE renders them. Since API 1.4.0 the board's items have a row menu
/// (<c>view/row</c>): Mark Done, Mark Not Done and Remove, on one item or several selected together. Since API 1.7.0
/// Browse Boards opens a document of its own: the open boards in a tree whose items load when expanded, beside the
/// selected board's items in a table with resizable columns and icons, under a toolbar of icon buttons and a progress bar;
/// the summary has sections and a tile.
/// </summary>
public sealed class TodoBoardPlugin : ICodalusPlugin, ICustomEditorProvider
{
    private const string SummaryView = "todoboard.summary";
    private const string BrowserView = "todoboard.browser";
    private readonly Dictionary<string, Board> _boards = new(StringComparer.Ordinal);
    private readonly HashSet<string> _expanded = new(StringComparer.Ordinal);
    private IPluginContext _context = null!;
    private bool _browsing;
    private string? _browsed;
    private string? _loading;

    private sealed class Board(string path, List<Item> items)
    {
        public string Path { get; } = path;

        public List<Item> Items { get; } = items;

        public int Selected { get; set; } = -1;

        public List<int> SelectedRows { get; set; } = [];

        /// <summary>The text area's generation: a new one after each submit, so it starts empty.</summary>
        public int Bulk { get; set; }
    }

    private sealed record Item(string Title, bool Done);

    public Task ActivateAsync(IPluginContext context, CancellationToken cancellationToken)
    {
        _context = context;
        context.Subscriptions.Add(context.Window.RegisterCustomEditor("todoboard.board", this));

        // The items' row menu (view/row): the view's id, the table's id, and the chosen rows' ids (here, their indexes).
        context.Subscriptions.Add(context.Commands.Register("todoboard.markDone", (invocation, _) => OnRows(invocation, (board, rows) => Mark(board, rows, done: true))));
        context.Subscriptions.Add(context.Commands.Register("todoboard.markOpen", (invocation, _) => OnRows(invocation, (board, rows) => Mark(board, rows, done: false))));
        context.Subscriptions.Add(context.Commands.Register("todoboard.remove", (invocation, _) => OnRows(invocation, (board, rows) =>
        {
            foreach (var row in rows.OrderDescending())
            {
                board.Items.RemoveAt(row);
            }

            board.Selected = -1;
            board.SelectedRows = [];
        })));
        // Browse Boards (API 1.7.0): a document tab of a declarative view, filled and heard as a tool window is.
        context.Subscriptions.Add(context.Commands.Register("todoboard.browse", async (_, ct) =>
        {
            _browsing = true;
            RenderBrowser();
            await context.Window.ShowViewDocumentAsync(new ViewDocumentOptions(BrowserView, "Browse Boards") { Icon = "task-list" }, ct);
            return null;
        }));
        context.Subscriptions.Add(context.Window.OnViewEvent(BrowserView, (e, _) =>
        {
            OnBrowserEvent(e);
            return Task.CompletedTask;
        }));
        context.Subscriptions.Add(context.Window.OnViewEvent(SummaryView, async (e, ct) =>
        {
            if (e is { ElementId: "browse", Kind: "click" })
            {
                await context.Commands.ExecuteAsync("todoboard.browse", ct);
            }
        }));
        UpdateSummary();
        return Task.CompletedTask;
    }

    /// <summary>
    /// The browser's events (API 1.7.0): a board expanded in the tree loads its items (a progress bar while it does), a
    /// board selected shows its items in the table, Refresh reads them again, and closing the tab stops following it.
    /// </summary>
    private void OnBrowserEvent(ViewEvent e)
    {
        switch (e.ElementId, e.Kind)
        {
            case ("boards", "expand") when e.Value is { } board && _expanded.Add(board):
                _loading = board;
                RenderBrowser();
                _loading = null;
                break;
            case ("boards", "collapse") when e.Value is { } board:
                _expanded.Remove(board);
                return; // the IDE has collapsed it; nothing to draw
            case ("boards", "select") when e.Value is { } ids:
                // A board's id, or an item's (the board's, then #index).
                var first = ids.Split('\n')[0];
                lock (_boards)
                {
                    _browsed = _boards.ContainsKey(first) ? first : first[..Math.Max(0, first.LastIndexOf('#'))];
                }

                break;
            case ("refresh", "click"):
                _expanded.Clear();
                break;
            case (BrowserView, "close"):
                _browsing = false;
                _browsed = null;
                return;
            default:
                return;
        }

        RenderBrowser();
    }

    private void RenderBrowser()
    {
        if (!_browsing)
        {
            return;
        }

        List<(string ViewId, string Name, List<Item> Items)> boards;
        lock (_boards)
        {
            boards = [.. _boards.Select(b => (b.Key, System.IO.Path.GetFileName(b.Value.Path), b.Value.Items.ToList()))];
        }

        var browsed = boards.FirstOrDefault(b => b.ViewId == _browsed);
        List<ViewNode> top = [ViewNode.Toolbar(ViewNode.IconButton("refresh", "refresh", "Refresh"))];
        if (_loading is { } loading)
        {
            top.Add(ViewNode.Progress($"Reading {boards.FirstOrDefault(b => b.ViewId == loading).Name}…"));
        }

        // A board's items aren't listed until it's expanded: HasChildren gives it an expander, and expand asks for them.
        var tree = ViewNode.Tree("boards", [.. boards.Select(b => ViewNode.TreeItem(b.ViewId, b.Name, _expanded.Contains(b.ViewId)
            ? [.. b.Items.Select((item, i) => ViewNode.TreeItem($"{b.ViewId}#{i}", item.Title) with { Icon = item.Done ? "check" : "circle" })]
            : []) with { Icon = "file:" + b.Name, HasChildren = b.Items.Count > 0, Expanded = _expanded.Contains(b.ViewId) })]) with
        {
            Fill = true,
            Value = _browsed,
        };
        var items = browsed.Items ?? [];
        var table = ViewNode.Table("browsed", ["Item", "Done"], [.. items.Select(i => (IReadOnlyList<string>)[i.Title, i.Done ? "yes" : ""])]) with
        {
            Fill = true,
            ColumnWidths = [0, 80],
            RowIcons = [.. items.Select(i => i.Done ? "check" : "circle")],
        };
        _context.Window.SetView(BrowserView, ViewNode.Stack(
        [
            .. top,
            ViewNode.Split(
                "panes",
                ViewNode.Stack(ViewNode.Label("Boards", "muted"), tree),
                ViewNode.Stack(ViewNode.Label(browsed.Name ?? "Select a board.", "muted"), table),
                firstWidth: 220),
        ]));
    }

    public Task OpenAsync(CustomEditorDocument document, CancellationToken cancellationToken)
    {
        var board = new Board(document.Path, Parse(document.Text));
        lock (_boards)
        {
            _boards[document.ViewId] = board;
        }

        _context.Subscriptions.Add(_context.Window.OnViewEvent(document.ViewId, (e, _) =>
        {
            OnEvent(document.ViewId, board, e);
            return Task.CompletedTask;
        }));
        Render(document.ViewId, board);
        UpdateSummary();
        return Task.CompletedTask;
    }

    public Task CloseAsync(string viewId, CancellationToken cancellationToken)
    {
        lock (_boards)
        {
            _boards.Remove(viewId);
        }

        UpdateSummary();
        return Task.CompletedTask;
    }

    /// <summary>
    /// A row menu's command: changes the chosen items, and returns how many. A board's rows are its items' indexes; the
    /// summary's tree items are <c>&lt;board's view id&gt;#&lt;index&gt;</c> (API 1.5.0).
    /// </summary>
    private Task<object?> OnRows(CommandInvocation invocation, Action<Board, List<int>> change)
    {
        var viewId = invocation.Arg<string>(0);
        var chosen = (invocation.Arg<string[]>(2) ?? [])
            .Select(id => id.LastIndexOf('#') is >= 0 and var hash ? (Board: id[..hash], Row: id[(hash + 1)..]) : (Board: viewId ?? string.Empty, Row: id))
            .Select(x => (x.Board, Row: int.TryParse(x.Row, out var row) ? row : -1));
        var count = 0;
        foreach (var group in chosen.GroupBy(x => x.Board))
        {
            Board? board;
            lock (_boards)
            {
                board = _boards.GetValueOrDefault(group.Key);
            }

            var rows = group.Select(x => x.Row).Where(r => r >= 0 && board is not null && r < board.Items.Count).Distinct().ToList();
            if (board is null || rows.Count == 0)
            {
                continue;
            }

            change(board, rows);
            Changed(group.Key, board);
            Render(group.Key, board);
            count += rows.Count;
        }

        return Task.FromResult<object?>(count);
    }

    private static void Mark(Board board, List<int> rows, bool done)
    {
        foreach (var row in rows)
        {
            board.Items[row] = board.Items[row] with { Done = done };
        }
    }

    private void OnEvent(string viewId, Board board, ViewEvent e)
    {
        switch (e.ElementId, e.Kind)
        {
            case ("items", "select"):
                board.Selected = e.Row ?? -1;
                board.SelectedRows = [.. (e.Value ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse)];
                break;
            case ("done", "change") when board.Selected >= 0 && board.Selected < board.Items.Count:
                board.Items[board.Selected] = board.Items[board.Selected] with { Done = e.Value == "true" };
                Changed(viewId, board);
                break;
            case ("new", "change") when !string.IsNullOrWhiteSpace(e.Value):
                board.Items.Add(new Item(e.Value!.Trim(), false));
                Changed(viewId, board);
                break;
            case ("clear" or "clearDone", "click"):
                board.Items.RemoveAll(i => i.Done);
                board.Selected = -1;
                Changed(viewId, board);
                break;
            case ("markAllDone", "click"): // the Actions menu button (API 1.5.0)
                for (var i = 0; i < board.Items.Count; i++)
                {
                    board.Items[i] = board.Items[i] with { Done = true };
                }

                Changed(viewId, board);
                break;
            case (var area, "submit") when area.StartsWith("bulk:", StringComparison.Ordinal) && !string.IsNullOrWhiteSpace(e.Value): // the text area's Ctrl+Enter (API 1.5.0)
                board.Items.AddRange(e.Value!.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(t => new Item(t, false)));
                board.Bulk++;
                Changed(viewId, board);
                break;
            default:
                return;
        }

        Render(viewId, board);
    }

    /// <summary>The file's new text goes to the IDE, which marks it modified until the user saves.</summary>
    private void Changed(string viewId, Board board)
    {
        _context.Window.SetCustomEditorText(viewId, JsonSerializer.Serialize(board.Items.Select(i => new Dictionary<string, object> { ["title"] = i.Title, ["done"] = i.Done }), new JsonSerializerOptions { WriteIndented = true }) + "\n");
        UpdateSummary();
        RenderBrowser();
    }

    private void Render(string viewId, Board board)
    {
        var selected = board.Selected >= 0 && board.Selected < board.Items.Count ? board.Items[board.Selected] : null;
        _context.Window.SetView(viewId, ViewNode.Stack(
            ViewNode.Heading(System.IO.Path.GetFileName(board.Path)),
            ViewNode.Label($"{board.Items.Count(i => i.Done)} of {board.Items.Count} done", "muted"),
            ViewNode.Table("items", ["Item", "Done"], [.. board.Items.Select(i => (IReadOnlyList<string>)[i.Title, i.Done ? "yes" : ""])]) with
            {
                MultiSelect = true,
                Value = string.Join(',', board.SelectedRows.Where(r => r < board.Items.Count)),
                RowIds = [.. board.Items.Select((_, i) => i.ToString(System.Globalization.CultureInfo.InvariantCulture))],
                RowContexts = [.. board.Items.Select(i => i.Done ? "done" : "open")],
            },
            ViewNode.CheckBox("done", selected is null ? "Done (select an item)" : $"Done: {selected.Title}", selected?.Done == true) with { Disabled = selected is null },
            ViewNode.Separator(),
            ViewNode.Row(
                ViewNode.TextBox("new", placeholder: "New item (Enter adds it)"),
                ViewNode.MenuButton("actions", "Actions", ViewNode.Button("markAllDone", "Mark All Done"), ViewNode.Separator(), ViewNode.Button("clear", "Remove Done Items")),
                ViewNode.Link("clearDone", "Remove done items")),
            ViewNode.TextArea($"bulk:{board.Bulk}", placeholder: "Several items, one per line (Ctrl+Enter adds them)")));
    }

    private void UpdateSummary()
    {
        List<(string ViewId, string Name, List<Item> Items)> boards;
        lock (_boards)
        {
            boards = [.. _boards.Select(b => (b.Key, System.IO.Path.GetFileName(b.Value.Path), b.Value.Items.ToList()))];
        }

        // A tree (API 1.5.0): each board with its file's icon, its items under it; an item's row menu marks it. A tile
        // and sections (API 1.7.0).
        var browse = ViewNode.Row(ViewNode.Tile("browse", "Browse Boards", "task-list"));
        _context.Window.SetView(SummaryView, boards.Count == 0
            ? ViewNode.Stack(ViewNode.Heading("Todo boards"), ViewNode.Label("Open a *.todos.json file to see it here.", "muted"), browse)
            : ViewNode.Stack(
                ViewNode.Heading("Todo boards"),
                ViewNode.Section("actions", "Actions", browse),
                ViewNode.Section("open", "Open boards", ViewNode.Tree("boards", [.. boards.Select(b => ViewNode.TreeItem(b.ViewId, b.Name, [.. b.Items.Select((item, i) =>
                    ViewNode.TreeItem($"{b.ViewId}#{i}", item.Title) with { Icon = item.Done ? "check" : "circle", Context = item.Done ? "done" : "open" })]) with
                {
                    Icon = "file:" + b.Name,
                    Description = $"{b.Items.Count(i => i.Done)}/{b.Items.Count} done",
                    Context = "board",
                })]) with { MultiSelect = true })));
    }

    private static List<Item> Parse(string text)
    {
        try
        {
            using var document = JsonDocument.Parse(text.Length == 0 ? "[]" : text);
            return [.. document.RootElement.EnumerateArray().Select(e => new Item(
                e.TryGetProperty("title", out var title) ? title.GetString() ?? string.Empty : string.Empty,
                e.TryGetProperty("done", out var done) && done.ValueKind == JsonValueKind.True))];
        }
        catch (JsonException)
        {
            return [];
        }
    }
}
