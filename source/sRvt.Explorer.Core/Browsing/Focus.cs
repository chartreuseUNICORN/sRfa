namespace sRvt.Explorer.Browsing;

/// <summary>Names one thing in a capture that can be shown. Two that are equal show the same.</summary>
internal abstract record Focus
{
    public sealed record Home : Focus;

    public sealed record Document : Focus;

    public sealed record Coverage : Focus;

    public sealed record Warnings : Focus;

    /// <param name="Name">The full name; the empty text for the objects without a class.</param>
    public sealed record Class(string Name) : Focus;

    public sealed record Object(string Key) : Focus;

    public sealed record Parameters(string Key) : Focus;

    /// <summary>What refers to an object or a built-in name.</summary>
    public sealed record UsedBy(string Key) : Focus;

    /// <summary>Every object with this value.</summary>
    public sealed record Same(ValueKey Wanted) : Focus;

    /// <summary>A value inside an object.</summary>
    public sealed record Value(string Key, ValueSteps Path) : Focus;

    /// <summary>The placed shapes of an object, or something in them.</summary>
    public sealed record Shapes(string Key, ValueSteps Path) : Focus;

    /// <summary>A shape by its hash, or something in it.</summary>
    public sealed record Shape(string Hash, ValueSteps Path) : Focus;
}

/// <summary>A value that can be searched for.</summary>
/// <param name="IsParameter">Otherwise a member.</param>
/// <param name="Name">The key of the parameter, or the path of the member as the index writes it.</param>
internal sealed record ValueKey(bool IsParameter, string Name, string Text);

/// <summary>Names of members and entries and numbers of items, from the outside in. Compared by what they are.</summary>
internal sealed class ValueSteps : IEquatable<ValueSteps>
{
    private readonly object[] _steps;

    private ValueSteps(object[] steps) => _steps = steps;

    public static ValueSteps None { get; } = new([]);

    /// <summary>Each is a string or an int.</summary>
    public IReadOnlyList<object> Steps => _steps;

    public ValueSteps Then(string name) => new([.. _steps, name]);

    public ValueSteps Then(int item) => new([.. _steps, item]);

    public bool Equals(ValueSteps? other) => other is not null && _steps.SequenceEqual(other._steps);

    public override bool Equals(object? obj) => Equals(obj as ValueSteps);

    public override int GetHashCode() => _steps.Aggregate(17, HashCode.Combine);

    public override string ToString() =>
        string.Concat(_steps.Select((step, i) => step is int ? $"[{step}]" : i == 0 ? step : "." + step));
}
