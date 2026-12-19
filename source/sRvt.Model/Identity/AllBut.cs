// Revit-FREE, like every file in this assembly (see FamilyModel.cs).
using System;
using System.Collections;
using System.Collections.Generic;

namespace sRvt.Identity;

/// <summary>
/// A list without one of its items, and without a copy: many nodes can share one key, and a copy for each
/// takes time and memory that grow with the square of their number.
/// </summary>
internal sealed class AllBut : IReadOnlyList<string>
{
    private readonly IReadOnlyList<string> _all;
    private readonly int _skipped;

    /// <param name="all">A list that does not change any more.</param>
    /// <param name="skipped">The index of the item to leave out.</param>
    public AllBut(IReadOnlyList<string> all, int skipped)
    {
        _all = all;
        _skipped = skipped;
    }

    public int Count => _all.Count - 1;

    public string this[int index] => index >= 0 && index < Count
        ? _all[index < _skipped ? index : index + 1]
        : throw new ArgumentOutOfRangeException(nameof(index));

    public IEnumerator<string> GetEnumerator()
    {
        for (var i = 0; i < Count; i++)
            yield return this[i];
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
