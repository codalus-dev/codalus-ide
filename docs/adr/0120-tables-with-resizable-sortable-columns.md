# 0120. Tables with resizable, sortable columns

- **Status:** accepted (2026-12-09; the maintainer's report that the Error List's columns neither resize nor sort on Linux, then "do the same for all similar windows, that should be grids")
- **Date:** 2026-12-09
- **Deciders:** maintainer
- **Builds on:** ADR 0017 (the References window's columns: `ColumnsPanel` and its splitters)

## Context

The shell's tables were drawn by hand: a header `Grid` of titles above a `ListBox` whose row template repeated the header's `ColumnDefinitions`. Nothing tied the two together, so no column could be resized, and only Git Changes' list sorted (by Name or Path, with buttons of its own). The References window alone had splitters, through `ColumnsPanel`, whose first column takes what the others leave. In the classic IDE every such window (Error List, Modules, Threads, Processes…) resizes its columns from the header and sorts by a click on a title, the window remembering both.

No Avalonia `DataGrid` or `TreeDataGrid` is used: each is a package to keep in step with Avalonia, renders rows its own way (the lists' virtualization, selection, keyboard and theming were tuned in M34–M56), and neither fits rows that indent inside their first column or span a group header across the row.

## Decision

**One header control, `TableHeader`** (`src/Codalus.Shell/Controls/TableHeader.cs`), declared in a view's XAML with a `TableColumn` per column: its title, its width in pixels (none: the fill column, which takes what the others leave), a `SortKey` when it sorts, `IsFixed` for an icon or check-box column without a splitter, `AlignRight` for numbers.

- **Resizing.** Each column but a fixed one has a splitter at its right edge (the fill column's moves the next column's edge). The edge follows the pointer and the columns after it move with it (`ColumnsPanel.Resize`, shared with the References window): left of the fill column, the fill column takes the difference; right of it, where narrowing the fill column would leave the edge where it was and slide the columns before it, the row's end gives the width, the last column first, and takes back what a narrowed column gives. So the last column has no splitter when the fill column is before it: its right edge is the row's. The widths go to the header's `Target`, the list, as `ColumnsPanel.Widths`, which every row's `ColumnsPanel` inherits, so a column resizes in every row as the splitter moves. `ColumnsPanel` now fills any column, the first whose width is `NaN` (the References window's, the first, still works). The header lines up with the first row's `ColumnsPanel`, whatever inset the list and the theme give its rows (Classic's 3 px, a tree's indentation). A table that scrolls sideways binds its `MinWidth` to the header's `TableWidth` (the fixed columns and 200 for the fill column).
- **Sorting.** A click on a sortable title sorts ascending, a second click descending, with ▲ or ▼ after the title; until then the rows keep the window's own order. Either the header sorts the rows itself, from its `ItemsSource` (the view model's collection) into a `SortedItems` view that re-sorts when the collection changes, by each row's `ISortableRow.SortValue(key)`; or the window sorts them from the header's `SortKey`/`SortDescending`, bound two-way, when it already builds its rows elsewhere (the Error List, off the UI thread and grouped; Git Changes). `TableSort` orders values: numbers by value, text case-insensitively with numbers in it by value (`Item2` before `Item10`), empty values last both ways, ties in the window's order.
- **What sorts.** Lists whose order means nothing beyond the data sort. Lists with an order of their own resize only: trees and grouped results (Find Results, Code Coverage, Code Metrics, the WCF Test Client's request), history and logs (Git History, Device Log), the start order of Startup Projects, and database rows (sorting one page of a table on the client would pass for the table's order).
- **Remembered.** Widths and the sort are kept by the header's `Id`, the window's kind, in the state file (`state.json`'s `Tables`, `TableStates`), so every window of that kind opens as the last was left, in this session and the next; a table whose columns change in a later version starts from its defaults. They're state, not settings: the Error List's widths aren't something to type, sync or put in a profile. The References window keeps its `references.columnWidths` setting.
- **Look.** A title is flat on the header (`Border.gridHeader`), the pointer-over tint on a sorting one; its template is the header's own, as the themes' buttons' face and padding took precedence over the header's style. A row's text cell is `TextBlock.tableCell`, inset as its title.

## Consequences

- A new table declares a `TableHeader` and lays its rows out with `ColumnsPanel`; it sorts by implementing `ISortableRow` on its row type.
- `SortedItems` re-sorts when the collection changes, not when a row's own value does (a thread flagged while the list is sorted by Flag moves at the next refresh).
- The References window still has its own header (its filter buttons), the Locals, Autos and Watch windows their `VariableRowList` (Name and Value resize; the tree's order is the object's), and lists without a title row (Call Stack, Breakpoints, Task List, Memory) keep theirs.
