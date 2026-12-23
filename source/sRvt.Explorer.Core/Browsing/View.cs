namespace sRvt.Explorer.Browsing;

/// <summary>One line of a view.</summary>
internal sealed record Row(string Name, string Text)
{
    /// <summary>What it opens. Null for a row that is shown where it stands.</summary>
    public Focus? Opens { get; init; }

    /// <summary>The name of the step that opening it makes. Null: <see cref="Name"/>.</summary>
    public string? Label { get; init; }

    /// <summary>Something more about the value, less important than it.</summary>
    public string? Hint { get; init; }

    /// <summary>The bar that the row stands under.</summary>
    public string? Section { get; init; }

    /// <summary>Set when every object with this value can be listed.</summary>
    public ValueKey? Same { get; init; }

    public RowTone Tone { get; init; }

    /// <summary>More about the value, for who asks: the row does not show it.</summary>
    public string? Detail { get; init; }

    /// <summary>One of <see cref="ValueKinds"/>, for the emphasis. Null when the text is not a value of the capture.</summary>
    public string? Kind { get; init; }

    /// <summary>The short name of the class of the value, for the emphasis. Null when it is not an object.</summary>
    public string? Class { get; init; }

    /// <summary>How deep the name stands in a tree.</summary>
    public int Depth { get; init; }
}

internal enum RowTone
{
    Plain,

    /// <summary>Nothing is there: an empty list, a null.</summary>
    Quiet,

    /// <summary>The capture says why it does not have the value.</summary>
    NotCaptured
}

/// <summary>What there is to see of a <see cref="Focus"/>.</summary>
internal sealed class View
{
    public required string Title { get; init; }

    public string? Subtitle { get; init; }

    public string? Note { get; init; }

    /// <summary>What to say when there are no rows.</summary>
    public string Empty { get; init; } = "Nothing here.";

    /// <summary>The name of the step, when it is better than that of the row that was opened.</summary>
    public string? Label { get; init; }

    /// <summary>The object that the view is of or in.</summary>
    public string? ObjectKey { get; init; }

    public Func<string?>? Json { get; init; }

    public required IReadOnlyList<Row> Rows { get; init; }
}

/// <summary>How an object is shown.</summary>
internal enum Mode
{
    Members,
    Parameters
}
