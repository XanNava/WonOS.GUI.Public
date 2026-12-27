using Microsoft.UI.Xaml;

namespace WonOS.Gui.Panels;

// The rows of a panel's table. A row hands over its cells, and, when it can be changed, its values as a form (RowForm). Double-clicking a
// row shows it in the value reader (the Values panel, PanelLogic.ShowRow). A PageRow is the special row: double-clicking it loads its pages
// over the whole screen instead. The table that draws them is the Panels project's TableView.

// One cell's text; muted shows it in the quiet colour; tip is its tooltip (a long text gets itself).
public readonly record struct TableCell(string Text, bool Muted = false, string? Tip = null) {
	public static implicit operator TableCell(string text) => new(text);
}

// What the table drawing a row keeps on it: whether it is open there.
public interface ITableRowView {
	bool IsOpen { get; }
}

// A row: its key, one cell per column, anything the owner wants to remember about it (Tag), and what its arrow says (OpenTip).
public class TableRow(object key, IReadOnlyList<TableCell> cells) {
	public object Key { get; } = key;
	public IReadOnlyList<TableCell> Cells { get; } = cells;
	public object? Tag { get; init; }
	public string? OpenTip { get; init; }

	// In an Expandable table: false leaves the arrow's place empty, so only some rows open (a group of tasks).
	public bool CanOpen { get; init; } = true;

	// The row's values as a form, given the key of the column asked about. Asked again before a save, so it has to read what the row
	// holds now; null: the row is gone, or has nothing to change (the value reader then shows the cells, read only).
	public Func<string, Task<RowForm?>>? Form { get; init; }

	// The table's own: set by whatever draws the row.
	public ITableRowView? Drawn { get; set; }

	// Open in its table (false once the table was filled again and this row replaced).
	public bool IsOpen => Drawn?.IsOpen ?? false;
}

// The special row: it has pages. Double-clicking it loads them all at once, over the whole screen.
public sealed class PageRow(object key, IReadOnlyList<TableCell> cells) : TableRow(key, cells) {
	// Null: nothing to show (the row is gone).
	public required Func<Task<PageSet?>> Load { get; init; }
}

// What a page row opens: a header, and groups side by side, each holding pages that are swiped through.
public sealed record PageSet(string Title, IReadOnlyList<PageGroup> Groups);

public sealed record PageGroup(IReadOnlyList<RowPage> Pages);

// One page: its tab's title, and what is on it - a row's form, or anything the panel draws.
public sealed record RowPage(string Title) {
	public Func<Task<RowForm?>>? Form { get; init; }

	public Func<FrameworkElement>? Visual { get; init; }
}

// What PanelLogic.ShowRow hands to the value reader (SharedKeys.Row). Read gives the row as it is now; null once it is gone.
public sealed class ShownRow(Func<Task<RowForm?>> read) {
	public Func<Task<RowForm?>> Read { get; } = read;
}
