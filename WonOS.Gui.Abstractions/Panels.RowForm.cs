namespace WonOS.Gui.Panels;

// A row's values as a form: the default way of reading and changing a row. Whoever owns the row gives its values as fields; the form draws
// them (in the value reader, on a page, or as a dialog over the panel), hands back what they hold when Save is pressed, and stays as it is
// with the reason when Save throws InvalidOperationException.

// One pick of a list field: what it stands for, and what it is called.
public sealed record RowChoice(object? Value, string Text) {
	// False: a tick that can't be changed (Many only).
	public bool Enabled { get; init; } = true;
}

public sealed record RowField(string Key, string Label) {
	// What the row holds now: the box's text, or the Value of the picked choice.
	public object? Value { get; init; }

	// The picks of a list field; null: a text box.
	public IReadOnlyList<RowChoice>? Choices { get; init; }

	// With Choices: a tick for each instead of a list. Value is then the ticked choices' values, and so is what Save gets
	// (an IReadOnlyList<object?>).
	public bool Many { get; init; }

	public string Placeholder { get; init; } = "";

	// Shown, not changed.
	public bool ReadOnly { get; init; }

	// A text box's size: 1 is a single line (Enter saves); more takes new lines, and 4 or more starts out tall.
	public int Lines { get; init; } = 1;
}

public sealed class RowForm {
	public required string Title { get; init; }

	public required IReadOnlyList<RowField> Fields { get; init; }

	// Saves the values, by field key: a string from a text box, the picked choice's Value from a list. InvalidOperationException
	// keeps the form open with its message. Null: the values can only be read.
	public Func<IReadOnlyDictionary<string, object?>, Task>? Save { get; init; }

	public string Primary { get; init; } = "Save";

	// Said at the foot of the form when it opens (why it opened, say).
	public string? Message { get; init; }

	// The key of the field that gets the focus (the first one when empty or unknown).
	public string? Focus { get; init; }
}
