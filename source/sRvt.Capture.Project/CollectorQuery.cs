using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace sRvt.Capture.Project;

/// <summary>
/// Selects elements with the calls of a <c>FilteredElementCollector</c>, written as in C#. The text is read here and
/// never compiled or run, so only <see cref="Supported"/> works. Revit-free.
/// </summary>
/// <remarks>
/// <c>new FilteredElementCollector(doc)</c> may be left out, and so may a <c>ToElements()</c> at the end. A class
/// selects the classes derived from it, as in Revit. Unlike in Revit, <c>OfClass</c> takes every class of element,
/// also those that Revit refuses because they exist in the API only, such as <c>Room</c>.
/// </remarks>
public static class CollectorQuery
{
    public const string Supported =
        "OfClass(typeof(…)), OfCategory(BuiltInCategory.OST_…), WhereElementIsNotElementType(), WhereElementIsElementType() "
        + "and UnionWith(…), after new FilteredElementCollector(doc) or (doc, doc.ActiveView.Id)";

    /// <summary>The UniqueIds of what the query selects, in the order of the inventory.</summary>
    /// <exception cref="FormatException">The text is not such a query. The message says why, for a person.</exception>
    public static IReadOnlyList<string> Select(string text, ModelInventory inventory)
    {
        var filter = new Parser(text, inventory).Whole();
        return inventory.Elements.Where(filter).Select(e => e.UniqueId).ToList();
    }

    private sealed class Parser
    {
        private static readonly Regex Token = new(@"\G\s*(?:([\p{L}_]\w*)|([().,;=])|(\S))", RegexOptions.CultureInvariant);

        private readonly List<string> _tokens = new();
        private readonly ModelInventory _inventory;
        private int _at;

        public Parser(string text, ModelInventory inventory)
        {
            _inventory = inventory;
            for (var match = Token.Match(text); match.Success; match = match.NextMatch())
            {
                if (match.Groups[3].Success)
                    throw new FormatException($"'{match.Groups[3].Value}' cannot be used here. A query can use {Supported}.");
                _tokens.Add(match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value);
            }
        }

        private string? Now => _at < _tokens.Count ? _tokens[_at] : null;

        public Func<InventoryElement, bool> Whole()
        {
            if (Now is null)
                throw new FormatException("Type a query.");

            // var walls = new ...
            if (_tokens.Count > 2 && _tokens[2] == "=")
                _at = 3;
            var filter = Collector();
            Take(";");
            if (Now is { } rest)
                throw new FormatException($"'{rest}' was not expected after the end of the query.");
            return filter;
        }

        private Func<InventoryElement, bool> Collector()
        {
            var filters = new List<Func<InventoryElement, bool>>();
            var first = true;
            if (Take("new"))
            {
                if (Name() is var name && Last(name) != "FilteredElementCollector")
                    throw new FormatException($"'{name}' is not FilteredElementCollector.");
                Expect("(");
                Name(); // the document, whatever it is called
                if (Take(","))
                    filters.Add(ActiveView(Name()));
                Expect(")");
                first = false;
            }

            while (first ? Now is not (null or ")" or ";") : Now == ".")
            {
                if (!Take(".") && !first)
                    break;
                first = false;
                var call = Identifier();
                Expect("(");
                switch (call)
                {
                    case "OfClass":
                        filters.Add(Class());
                        break;
                    case "OfCategory":
                        filters.Add(Category(Last(Name())));
                        break;
                    case "WhereElementIsNotElementType":
                        filters.Add(e => !e.IsElementType);
                        break;
                    case "WhereElementIsElementType":
                        filters.Add(e => e.IsElementType);
                        break;
                    case "UnionWith":
                        // With what was selected so far, not with what the calls after it leave.
                        var left = All(filters);
                        var right = Collector();
                        filters = new List<Func<InventoryElement, bool>> { e => left(e) || right(e) };
                        break;
                    case "ToElements" or "ToElementIds":
                        Expect(")");
                        return All(filters);
                    default:
                        throw new FormatException($"'{call}' is not supported. A query can use {Supported}.");
                }

                Expect(")");
            }

            return All(filters);
        }

        private static Func<InventoryElement, bool> All(List<Func<InventoryElement, bool>> filters)
        {
            // Revit refuses to go through a collector without a filter, too.
            if (filters.Count == 0)
                throw new FormatException("The query has no filter, such as OfClass(typeof(Wall)).");
            var all = filters.ToArray();
            return e => all.All(f => f(e));
        }

        private Func<InventoryElement, bool> Class()
        {
            if (!Take("typeof"))
                throw new FormatException("OfClass takes a class, as in OfClass(typeof(Wall)).");
            Expect("(");
            var name = Name();
            Expect(")");
            var found = _inventory.FindClass(name);
            if (found.Count == 0)
                throw new FormatException($"'{name}' is not a class of element in the Revit API. Upper and lower case matter.");
            if (found.Count > 1)
                throw new FormatException($"'{name}' can be {string.Join(" or ", found.Select(t => t.FullName))}. Type the full name.");
            var type = found[0];
            return e => ModelInventory.Bases(e.Type).Contains(type);
        }

        private Func<InventoryElement, bool> Category(string name)
        {
            var category = _inventory.FindCategory(name)
                           ?? throw new FormatException($"'{name}' is not a built-in category, such as BuiltInCategory.OST_Walls.");
            return e => e.Category == category;
        }

        private Func<InventoryElement, bool> ActiveView(string name)
        {
            if (name != "ActiveView.Id" && !name.EndsWith(".ActiveView.Id", StringComparison.Ordinal))
                throw new FormatException($"'{name}' cannot be used as the view. The only one is doc.ActiveView.Id.");
            var shown = _inventory.InActiveView() ?? throw new FormatException("The active view cannot say which elements it shows.");
            return e => shown.Contains(e.UniqueId);
        }

        /// <summary>Identifiers with dots between them.</summary>
        private string Name()
        {
            var name = Identifier();
            while (Take("."))
                name += "." + Identifier();
            return name;
        }

        private static string Last(string name) => name.Substring(name.LastIndexOf('.') + 1);

        private string Identifier()
        {
            if (Now is not { } token || "().,;=".Contains(token))
                throw new FormatException(Now is null ? "The query is not finished." : $"A name was expected before '{Now}'.");
            _at++;
            return token;
        }

        private bool Take(string token)
        {
            if (Now != token)
                return false;
            _at++;
            return true;
        }

        private void Expect(string token)
        {
            if (!Take(token))
                throw new FormatException(Now is null ? $"The query is not finished: '{token}' is missing." : $"'{token}' was expected before '{Now}'.");
        }
    }
}
