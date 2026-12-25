using System;
using System.Collections.Generic;
using System.Linq;

namespace sRvt.Capture.Project;

/// <summary>The cells of one section of a table, row by row. Revit-free, so it is tested without Revit.</summary>
internal static class TableCells
{
    /// <summary>
    /// A list of rows, each a list of the texts of its cells. Merged cells have one text, at the first row and column
    /// of the merge; the others that it covers are null, so an empty text is a cell of its own.
    /// </summary>
    /// <param name="rows">The number of the first row and of the last.</param>
    /// <param name="columns">The number of the first column and of the last.</param>
    /// <param name="mergeStart">The first row and column of the merge that a cell is part of; the cell itself when it is not merged.</param>
    /// <param name="text">The text of a cell. One that throws is an error in its place.</param>
    public static ValueNode Read((int First, int Last) rows, (int First, int Last) columns,
        Func<int, int, (int Row, int Column)> mergeStart, Func<int, int, string?> text)
    {
        var table = new List<ValueNode>();
        for (var r = rows.First; r <= rows.Last; r++)
        {
            var row = r;
            table.Add(ValueNode.FromList(Enumerable.Range(columns.First, Math.Max(0, columns.Last - columns.First + 1))
                .Select(column => ReadyMade.Guarded(() => mergeStart(row, column) == (row, column)
                    ? ValueNode.FromString(text(row, column) ?? "")
                    : ValueNode.Null())).ToList(), ordered: true));
        }

        return ValueNode.FromList(table, ordered: true);
    }
}
