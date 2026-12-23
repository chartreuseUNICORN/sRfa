using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using sRvt.Index;
using sRvt.Serialization;

namespace sRvt.Explorer.Browsing;

/// <summary>Turns a focus into rows of text, for an interface that is not the page. The page has its own, in <c>web/views.js</c>.</summary>
/// <remarks>The texts are those of the capture, so they can hold anything, also control characters. Who draws them takes care of that.</remarks>
internal static partial class CaptureViews
{
    private const int LongestText = 2000;
    private const string Revit = "Autodesk.Revit.DB.";

    private static readonly CultureInfo Culture = CultureInfo.InvariantCulture;

    public static View Load(OpenCapture capture, Focus focus, Mode mode) => focus switch
    {
        Focus.Home => Home(capture),
        Focus.Document => Document(capture),
        Focus.Coverage => Coverage(capture),
        Focus.Warnings => new View
        {
            Title = "Warnings", Empty = "None.",
            Rows = capture.Envelope.Warnings.Select((text, i) => new Row((i + 1).ToString(Culture), text)).ToList()
        },
        Focus.Class at => ClassList(capture, at.Name),
        Focus.Object at => Object(capture, at.Key, mode),
        Focus.Parameters at => Parameters(capture, at.Key),
        Focus.Value at => Value(capture, at),
        Focus.Shapes at => Shapes(capture, at),
        Focus.Shape at => Shape(capture, at),
        Focus.UsedBy at => UsedBy(capture, at.Key),
        Focus.Same at => Same(capture, at.Wanted),
        _ => throw new ArgumentOutOfRangeException(nameof(focus))
    };

    // ---- texts ----

    public static string LabelOf(ObjectRow row) =>
        (row.Name is null or "" ? "(no name)" : row.Name) + (row.ElementId is { } id ? $" [{id}]" : "");

    /// <summary>A class name without the namespace that nearly all have.</summary>
    public static string ShortClass(string? name) => name is null or "" ? "No class" : name.StartsWith(Revit, StringComparison.Ordinal) ? name[Revit.Length..] : name;

    public static string FileName(string? path) => (path ?? "").Split('/', '\\')[^1];

    private static string ShortCategory(string? name) => name?.StartsWith("OST_", StringComparison.Ordinal) == true ? name[4..] : name ?? "";

    private static string Number(long number) => number.ToString("N0", Culture);

    private static string Plural(long count, string one, string? many = null) => $"{Number(count)} {(count == 1 ? one : many ?? one + "s")}";

    private static string Join(params string?[] parts) => string.Join(" · ", parts.Where(p => !string.IsNullOrEmpty(p)));

    private static string Clip(string text) => text.Length > LongestText ? $"{text[..LongestText]}… ({Number(text.Length)} letters)" : text;

    /// <summary>WALL_ATTR_WIDTH_PARAM: Wall attr width.</summary>
    private static string Tidy(string key)
    {
        if (!BuiltInName().IsMatch(key))
            return key;
        var name = key.EndsWith("_PARAM", StringComparison.Ordinal) ? key[..^6] : key;
        var words = Underscores().Replace(name, " ").Trim().ToLowerInvariant();
        return words == "" ? key : char.ToUpperInvariant(words[0]) + words[1..];
    }

    // ---- the capture as a whole ----

    private static View Home(OpenCapture capture)
    {
        var envelope = capture.Envelope;
        var stubs = capture.Classes.Sum(c => c.Stubs);
        var rows = new List<Row>
        {
            new("Document", envelope.Source is { Length: > 0 } source ? source : "project information, units, phases and settings") { Opens = new Focus.Document() }
        };
        if (envelope.RevitVersion is { Length: > 0 } version)
            rows.Add(new Row("Revit version", version));
        if (envelope.CapturedUtc is { } captured)
            rows.Add(new Row("Captured", captured.ToLocalTime().ToString("yyyy-MM-dd HH:mm", Culture)));
        rows.Add(new Row("Objects", $"{Number(capture.Count)} in {Plural(capture.Classes.Count, "class", "classes")}{(stubs > 0 ? $", {Number(stubs)} of them stubs" : "")}"));
        rows.Add(new Row("Coverage", "what was read, and what was not") { Opens = new Focus.Coverage() });
        rows.Add(envelope.Warnings.Count > 0
            ? new Row("Warnings", Number(envelope.Warnings.Count)) { Opens = new Focus.Warnings() }
            : Nothing("Warnings", "none"));
        rows.AddRange(ClassTree(capture));
        return new View { Title = FileName(envelope.Source is { Length: > 0 } name ? name : capture.Path), Rows = rows };
    }

    /// <summary>The classes, each under what it derives from, with how many objects it and those below it have.</summary>
    private static IEnumerable<Row> ClassTree(OpenCapture capture)
    {
        var below = capture.Hierarchy.ToLookup(c => c.Base, StringComparer.Ordinal);
        var totals = new Dictionary<string, int>(StringComparer.Ordinal);
        return below[null].SelectMany(c => Under(c, 0));

        int Total(ClassEntry entry)
        {
            if (!totals.TryGetValue(entry.Name, out var total))
                totals[entry.Name] = total = entry.Count - entry.Stubs + below[entry.Name].Sum(Total);
            return total;
        }

        IEnumerable<Row> Under(ClassEntry entry, int depth)
        {
            var own = entry.Count - entry.Stubs;
            var row = new Row(ShortClass(entry.Name), Number(Total(entry))) { Section = "Classes", Depth = depth };
            yield return entry.Count == 0 ? row with { Tone = RowTone.Quiet } : row with
            {
                Opens = new Focus.Class(entry.Name),
                Hint = Join(own != Total(entry) ? $"{Number(own)} of its own" : null, entry.Stubs > 0 ? Plural(entry.Stubs, "stub") : null)
            };
            foreach (var derived in below[entry.Name].OrderByDescending(Total).ThenBy(c => c.Name, StringComparer.Ordinal).SelectMany(c => Under(c, depth + 1)))
                yield return derived;
        }
    }

    /// <summary>Members of Revit's Document that a capture has as objects, and the class of those.</summary>
    private static readonly (string Name, string Class)[] InDocument =
    [
        ("ProjectInformation", "ProjectInfo"), ("GetUnits", "Units"), ("Phases", "Phase"), ("ProjectLocations", "ProjectLocation"),
        ("SiteLocation", "SiteLocation"), ("Settings.Categories", "Category")
    ];

    /// <summary>Those that no capture has, and what is in them.</summary>
    private static readonly (string Name, string Holds)[] NotInDocument =
    [
        ("ParameterBindings", "the categories of each project parameter, and whether it is on instances or types"),
        ("GetDefaultElementTypeId", "the type that each tool starts with"), ("GetDefaultFamilyTypeId", "the family type that each category starts with"),
        ("GetWarnings", "the warnings that Revit lists for the model"), ("GetWorksetTable", "the worksets and their names"),
        ("DisplayUnitSystem", "metric or imperial"), ("IsWorkshared", "whether the model has worksets")
    ];

    /// <summary>The document. A capture has no object for it, so this puts together the objects that belong to it and not to a place in the model.</summary>
    private static View Document(OpenCapture capture)
    {
        var groups = capture.Classes.ToDictionary(c => c.Name ?? "", StringComparer.Ordinal);
        var bases = capture.Hierarchy.ToDictionary(c => c.Name, c => c.Base, StringComparer.Ordinal);
        var own = InDocument.Select(d => Revit + d.Class).ToHashSet(StringComparer.Ordinal);
        var rest = capture.Classes.Where(c => c.Name is not (null or "") && !own.Contains(c.Name)).ToList();
        var settings = rest.Where(c => SettingsName().IsMatch(c.Name!)).ToList();
        var definitions = rest.Except(settings).Where(c => c.Name!.EndsWith("ParameterElement", StringComparison.Ordinal) || c.Name.EndsWith(".GlobalParameter", StringComparison.Ordinal)).ToList();
        // Without the bases of the classes nothing tells which are elements.
        var others = groups.Keys.Any(IsElement) ? rest.Except(settings).Except(definitions).Where(c => !IsElement(c.Name!)).ToList() : [];

        return new View
        {
            Title = "Document", Subtitle = capture.Envelope.Source,
            Rows = InDocument.Select(d => RowOf(d.Name, groups.GetValueOrDefault(Revit + d.Class), "Document"))
                .Concat(NotInDocument.Select(d => NotCaptured(d.Name, null, d.Holds) with { Section = "Document" }))
                .OrderBy(r => r.Name, StringComparer.Ordinal)
                .Concat(settings.Select(c => RowOf(ShortClass(c.Name), c, "Settings")))
                .Concat(definitions.Select(c => RowOf(ShortClass(c.Name), c, "Parameter definitions")))
                .Concat(others.Select(c => RowOf(ShortClass(c.Name), c, "Other objects that are not elements"))).ToList()
        };

        bool IsElement(string name)
        {
            for (var at = name; at is not null; at = bases.GetValueOrDefault(at))
            {
                if (at == Revit + "Element")
                    return true;
            }

            return false;
        }

        // The only object of a class opens at once, without a list of one.
        Row RowOf(string name, Group? group, string section)
        {
            if (group is null)
                return Nothing(name, "none in the capture") with { Section = section };
            return group.Count == 1 && capture.Find(new ObjectFilter { Class = group.Name }, 0, 1).Rows is [var only]
                ? new Row(name, LabelOf(only)) { Section = section, Opens = new Focus.Object(only.Key), Label = LabelOf(only) }
                : new Row(name, Plural(group.Count, "object")) { Section = section, Opens = new Focus.Class(group.Name ?? "") };
        }
    }

    private static View Coverage(OpenCapture capture)
    {
        var (scope, coverage) = (capture.Envelope.Scope, capture.Envelope.Coverage);
        var rows = new List<Row>
        {
            new("Asked to read", scope is null ? "not recorded"
                : (scope.AllElements ? "every element" : "project settings and types") + ", " + scope.Geometry switch
                {
                    GeometryLevels.Full => "full shapes", GeometryLevels.Summary => "sizes and positions only", GeometryLevels.None => "no shapes",
                    null or "" => "shapes not stated", var other => other
                } + (scope.Selection is null ? "" : ", narrowed to a selection") + (scope.Fetched is null ? "" : "; a slice of another capture")),
            new("File", $"{capture.Path} ({capture.Size / 1e6:0.0} MB)"), new("Search index", capture.IndexPath)
        };
        if (coverage is null)
            rows.Add(new Row("By class", "not recorded in this capture"));
        var held = capture.Classes.Select(c => c.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var (name, count) in (coverage?.Classes ?? []).OrderBy(c => c.Key, StringComparer.Ordinal))
        {
            rows.Add(new Row(ShortClass(name), Join($"{Number(count.Present)} in the document", Some(count.Captured, "read in full"), Some(count.GeometryOnly, "shape only"),
                Some(count.Stub, "stub"), Some(count.OutOfScope(), "not in this capture")))
            {
                Section = "By class", Opens = held.Contains(name) ? new Focus.Class(name) : null
            });
        }

        rows.AddRange((coverage?.NotCaptured ?? []).Select(a => new Row(a.Area ?? "", a.Reason ?? "") { Section = "Never captured", Hint = string.Join(", ", a.Members ?? []) }));
        return new View { Title = "Coverage", Subtitle = "What the capture was asked to read, what it has, and what it can never hold", Rows = rows };

        static string? Some(long count, string text) => count == 0 ? null : $"{Number(count)} {text}";
    }

    // ---- lists of objects ----

    private static View ClassList(OpenCapture capture, string name)
    {
        // Every row is in memory already; the interface draws only those that fit.
        var rows = capture.Find(new ObjectFilter { Class = name }, 0, int.MaxValue).Rows;
        return new View
        {
            Title = ShortClass(name), Subtitle = Join(name, Plural(rows.Count, "object")), Empty = "The capture has no objects of this class.",
            Rows = rows.OrderBy(r => r.Stub).Select(r => ObjectLine(r, Join(ShortCategory(r.Category), r.Stub ? "stub" : null))).ToList()
        };
    }

    private static View Same(OpenCapture capture, ValueKey value)
    {
        var test = value.IsParameter ? ValueTest.Parameter(value.Name) : ValueTest.Member(value.Name);
        test.EqualTo = value.Text;
        var rows = capture.Find(new ObjectFilter { Values = [test] }, 0, int.MaxValue).Rows;
        return new View
        {
            Title = $"{value.Name} = {Clip(value.Text)}", Subtitle = $"{Plural(rows.Count, "object")} with this value", Empty = "No object has this value.",
            Rows = rows.Select(r => ObjectLine(r, What(r))).ToList()
        };
    }

    private static View UsedBy(OpenCapture capture, string key)
    {
        var row = capture.Row(key);
        return new View
        {
            Title = $"What refers to {(row is null ? key : LabelOf(row))}", Subtitle = "and from where in it", ObjectKey = key,
            Json = row is null ? null : () => capture.ObjectJson(key), Empty = "Nothing in the capture refers to it.",
            Rows = capture.UsedBy(key, int.MaxValue).Items.Select(r => (Source: ObjectRow.Of(r.Source), r.Path)).Select(r => ObjectLine(r.Source, r.Path) with { Hint = What(r.Source) }).ToList()
        };
    }

    private static string What(ObjectRow row) => Join(ShortClass(row.Class), ShortCategory(row.Category), row.Stub ? "stub" : null);

    private static Row ObjectLine(ObjectRow row, string text) => new(LabelOf(row), text) { Opens = new Focus.Object(row.Key), Kind = ValueKinds.Ref, Class = ClassFor(row.Class) };

    private static string ClassFor(string? name) => name is null or "" ? "object" : ShortClass(name);

    // ---- one object ----

    private static View Object(OpenCapture capture, string key, Mode mode)
    {
        var count = capture.UsedBy(key, 1000) is var users && users.Items.Count > 0
            ? new Row("Referred to by", Plural(users.Items.Count, "place").Replace(" ", users.HasMore ? "+ " : " ")) { Opens = new Focus.UsedBy(key) }
            : Nothing("Referred to by", "nothing in the capture");
        if (capture.Row(key) is not { } row || capture.Node(key) is not { } node)
        {
            return new View
            {
                Title = key, ObjectKey = key, Rows = [count],
                Note = key.StartsWith("BuiltIn", StringComparison.Ordinal) && key.Contains('.')
                    ? "Built into Revit. The capture refers to it by name and holds nothing more about it." : "The capture has no object with this key."
            };
        }

        return new View
        {
            Title = LabelOf(row), Label = LabelOf(row), ObjectKey = key, Json = () => capture.ObjectJson(key),
            Subtitle = Join(ShortClass(row.Class), row.Category, key),
            Note = row.Stub ? "A stub: the capture did not read this object. It is here because another one refers to it." : null,
            Empty = mode == Mode.Parameters ? "This object has no parameters in the capture. Press m to see its members." : "Nothing here.",
            Rows = mode == Mode.Members ? Members(capture, key, row, node, count) : ParameterRows(capture, key, node, withType: true)
        };
    }

    private static List<Row> Members(OpenCapture capture, string key, ObjectRow row, Node node, Row usedBy)
    {
        // Members that a capture leaves out because it has them elsewhere open where they are.
        var parameters = node.Parameters is { Count: > 0 } all
            ? new Row("Parameters", Plural(all.Count, "parameter")) { Opens = new Focus.Parameters(key) } : Nothing("Parameters", "none");
        var instead = new Dictionary<string, Row>(StringComparer.Ordinal)
        {
            ["Parameters"] = parameters, ["ParametersMap"] = parameters with { Name = "ParametersMap" },
            ["Document"] = new Row("Document", FileName(capture.Envelope.Source) is { Length: > 0 } file ? file : "Document") { Opens = new Focus.Document() }
        };
        if (node.Geometry?.Box is { } box)
            instead.Add("BoundingBox", JsonRow(capture, "BoundingBox", JsonSerializer.Deserialize<JsonElement>(CanonicalJson.Serialize(box)), new Focus.Shapes(key, ValueSteps.None.Then("box"))) with { Hint = "of its shapes" });

        var members = node.Members ?? [];
        var declared = capture.Declared(node).GetValueOrDefault(row.Class ?? "");
        var rows = MemberRows(capture, members, declared, name => name, name => new Focus.Value(key, ValueSteps.None.Then(name)), instead);
        var added = declared is null ? null : "Added by the explorer";
        var geometry = node.Geometry;
        if (!members.ContainsKey("Parameters") && node.Parameters is { Count: > 0 })
            rows.Add(parameters with { Section = added });
        rows.Add((geometry is null ? Nothing("Shapes", "none recorded")
            : new Row("Shapes", Number(geometry.Shapes?.Count ?? 0)) { Opens = new Focus.Shapes(key, ValueSteps.None) }) with { Section = added });
        rows.Add(usedBy with { Section = added });
        return rows;
    }

    /// <summary>
    /// Members under a bar for each class that declares some, from the most general class to that of the object. Those that
    /// the capture does not hold stand among them.
    /// </summary>
    /// <param name="instead">Rows for members that the capture left out, or never has, because it has them elsewhere.</param>
    private static List<Row> MemberRows(OpenCapture capture, Dictionary<string, ValueNode> members, TypeMembers? declared,
        Func<string, string> at, Func<string, Focus> inside, Dictionary<string, Row>? instead = null)
    {
        var rows = (declared?.Absent ?? []).ToDictionary(a => a.Name, a => NotCaptured(a.Name, a.Area, a.Reason), StringComparer.Ordinal);
        foreach (var (name, value) in members)
            rows[name] = ValueRow(capture, name, value, at(name), inside(name));
        foreach (var (name, row) in instead ?? [])
        {
            if (rows.ContainsKey(name) && (!members.TryGetValue(name, out var value) || value is { Kind: ValueKinds.Denied, Reason: ValueReasons.Disabled }))
                rows[name] = row;
        }

        return declared is null
            ? rows.Values.OrderBy(r => r.Name, StringComparer.Ordinal).ToList()
            : declared.Groups.SelectMany(g => g.Members.Select(m => rows[m] with { Section = string.Join(" or ", g.Classes.Select(ShortClass)) })).ToList();
    }

    private static Row NotCaptured(string name, string? area, string? reason) =>
        new(name, "not captured" + (area is null ? "" : $" ({area})")) { Detail = reason, Tone = RowTone.NotCaptured };

    private static View Parameters(OpenCapture capture, string key)
    {
        if (capture.Row(key) is not { } row || capture.Node(key) is not { } node)
            return Gone("Parameters", "The capture has no object with this key.");
        return new View
        {
            Title = $"{LabelOf(row)}: Parameters", Subtitle = Plural(node.Parameters?.Count ?? 0, "parameter"), ObjectKey = key,
            Json = () => capture.ObjectJson(key), Empty = "This object has no parameters in the capture.", Rows = ParameterRows(capture, key, node, withType: false)
        };
    }

    private static List<Row> ParameterRows(OpenCapture capture, string key, Node node, bool withType)
    {
        var own = node.Parameters ?? [];
        var type = withType ? capture.TypeOf(key, node) : null;
        var ofType = type is null ? [] : capture.Node(type.Key)?.Parameters ?? [];
        var names = capture.SharedNames(own.Concat(ofType));
        return Rows(own, ofType.Count > 0 ? "Instance parameters" : null).Concat(Rows(ofType, type is null ? null : $"Type parameters · {LabelOf(type)}")).ToList();

        IEnumerable<Row> Rows(IEnumerable<ParameterEntry> entries, string? section) => entries.Select(entry =>
        {
            var id = entry.Key ?? "";
            var value = entry.Value ?? ValueNode.Null();
            var name = entry.Kind == ParameterKinds.BuiltIn ? Tidy(id) : names.GetValueOrDefault(id, id);
            var raw = ScalarText(value);
            var row = ValueRow(capture, name, value, null, null);
            if (entry.Display is { Length: > 0 } shown)
                row = row with { Text = Clip(shown), Hint = value.Kind is ValueKinds.Double && raw != shown ? $"{raw} internal" : null };
            return row with { Section = section, Same = raw is null or "" ? null : new ValueKey(true, id, raw) };
        }).OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase);
    }

    // ---- values ----

    private static View Value(OpenCapture capture, Focus.Value at)
    {
        ValueNode? value = new() { Kind = ValueKinds.Object, Members = capture.Node(at.Key)?.Members };
        var path = "";
        foreach (var step in at.Path.Steps)
        {
            (value, path) = (value?.Kind, step) switch
            {
                (ValueKinds.Object, string name) => (value.Members?.GetValueOrDefault(name), AtMember(path, name)),
                (ValueKinds.Map, string name) => (value.Entries?.GetValueOrDefault(name), AtEntry(path, name)),
                (ValueKinds.List, int item) => (item < value.Items?.Count ? value.Items[item] : null, $"{path}[{item}]"),
                _ => (null, path)
            };
        }

        if (value is null || capture.Row(at.Key) is not { } row)
            return Gone(at.Path.ToString(), "The capture does not hold this value.");

        var rows = value.Kind switch
        {
            ValueKinds.List => (value.Items ?? []).Select((one, i) => ValueRow(capture, $"[{i}]", one, $"{path}[{i}]", at with { Path = at.Path.Then(i) })).ToList(),
            ValueKinds.Map => (value.Entries ?? []).Select(e => ValueRow(capture, e.Key, e.Value, AtEntry(path, e.Key), at with { Path = at.Path.Then(e.Key) })).ToList(),
            _ => MemberRows(capture, value.Members ?? [],
                value.TypeName is null ? null : capture.Declared(new Node { Class = value.TypeName, Members = value.Members ?? [] }).GetValueOrDefault(value.TypeName),
                name => AtMember(path, name), name => at with { Path = at.Path.Then(name) })
        };
        return new View
        {
            Title = $"{LabelOf(row)}: {path}", Subtitle = value.Kind == ValueKinds.Object ? ShortClass(value.TypeName) : Holds(value).Text,
            ObjectKey = at.Key, Json = () => capture.ObjectJson(at.Key), Rows = rows
        };
    }

    // Where a value is in its object, as ValuePath in sRvt.Index writes it.
    private static string AtEntry(string at, string key) => $"{at}['{key.Replace(@"\", @"\\").Replace("'", @"\'")}']";

    private static string AtMember(string at, string name) => !Identifier().IsMatch(name) ? AtEntry(at, name) : at == "" ? name : $"{at}.{name}";

    /// <param name="at">Its path, for a search. Null for a value that is not a member.</param>
    /// <param name="inside">What shows the things in it.</param>
    private static Row ValueRow(OpenCapture capture, string name, ValueNode value, string? at, Focus? inside)
    {
        var text = ScalarText(value);
        var same = at is null || text is null or "" ? null : new ValueKey(false, at, text);
        switch (value.Kind)
        {
            case ValueKinds.Object or ValueKinds.List or ValueKinds.Map:
                var (count, about) = Holds(value);
                if (count == 0)
                    return Nothing(name, about);
                var line = Inline(value);
                return new Row(name, line ?? about)
                {
                    Hint = line is null ? null : about, Opens = inside, Kind = value.Kind, Class = value.Kind == ValueKinds.Object ? ClassFor(value.TypeName) : null
                };
            case ValueKinds.Ref when value.Ref is { Length: > 0 } key:
                var target = capture.Row(key);
                var label = target is null ? key : target.Name is null or "" ? LabelOf(target with { Name = $"({ShortClass(target.Class)})" }) : LabelOf(target);
                return new Row(name, label) { Opens = new Focus.Object(key), Label = label, Same = same, Kind = value.Kind, Class = ClassFor(target?.Class) };
            case ValueKinds.Geometry when value.Ref is { Length: > 0 } hash:
                return ShapeRow(name, hash);
            case ValueKinds.Null:
                return Nothing(name, "none");
            case ValueKinds.Denied or ValueKinds.Error or ValueKinds.Truncated:
                var what = value.Kind switch { ValueKinds.Denied => "left out", ValueKinds.Error => "Revit gave an error", _ => "cut short" };
                var why = value.Reason ?? value.TypeName;
                return new Row(name, what + (why is null ? "" : $" ({why}{(value.Count is { } had ? $", had {Number(had)}" : "")})")) { Tone = RowTone.NotCaptured };
            default:
                return text is null ? Nothing(name, "not recorded") : text == "" ? Nothing(name, "empty text") : new Row(name, Clip(text)) { Same = same, Kind = value.Kind };
        }
    }

    private static (int Count, string Text) Holds(ValueNode value) => value.Kind switch
    {
        ValueKinds.List => value.Items is { Count: > 0 } items ? (items.Count, Plural(items.Count, "item")) : (0, "empty list"),
        ValueKinds.Map => value.Entries is { Count: > 0 } entries ? (entries.Count, Plural(entries.Count, "entry", "entries")) : (0, "empty map"),
        _ => value.Members is { Count: > 0 } members ? (members.Count, ShortClass(value.TypeName)) : (0, $"{ShortClass(value.TypeName)} with nothing recorded")
    };

    /// <summary>A point or a color in a line. Null for anything else.</summary>
    private static string? Inline(ValueNode value)
    {
        foreach (var axes in new[] { new[] { "X", "Y", "Z" }, ["U", "V"], ["Red", "Green", "Blue"] })
        {
            var parts = axes.Select(a => value.Members?.GetValueOrDefault(a)).Select(v => v?.AsDouble ?? v?.AsInteger).ToList();
            if (parts.All(p => p is not null))
                return $"({string.Join(", ", parts.Select(p => p!.Value.ToString("G6", Culture)))})";
        }

        return null;
    }

    /// <summary>The text that the index holds for a value that can be searched for. Null for any other.</summary>
    private static string? ScalarText(ValueNode value) => value.Kind switch
    {
        ValueKinds.Double => value.AsDouble?.ToString("R", Culture) ?? value.AsString,
        ValueKinds.Int => value.AsInteger?.ToString(Culture),
        ValueKinds.Bool => value.AsBool switch { true => "true", false => "false", null => null },
        ValueKinds.String or ValueKinds.Enum or ValueKinds.TypeId => value.AsString,
        ValueKinds.Ref => value.Ref,
        _ => null
    };

    // ---- shapes: shown as the JSON that the capture has ----

    private static View Shapes(OpenCapture capture, Focus.Shapes at)
    {
        if (capture.Row(at.Key) is not { } row || capture.Node(at.Key)?.Geometry is not { } geometry || Walk(geometry, at.Path) is not { } found)
            return Gone("Shapes", "The capture has no shapes for this object.");
        return new View
        {
            Title = $"{LabelOf(row)}: Shapes{(at.Path.Steps.Count > 0 ? " · " + at.Path : "")}", Subtitle = "Lengths are in feet and angles in radians.",
            ObjectKey = at.Key, Json = () => capture.ObjectJson(at.Key), Rows = JsonRows(capture, found, path => at with { Path = path }, at.Path)
        };
    }

    private static View Shape(OpenCapture capture, Focus.Shape at)
    {
        if (capture.ShapeJson(at.Hash) is not { } json || Walk(JsonSerializer.Deserialize<JsonElement>(json), at.Path) is not { } found)
            return Gone(at.Hash, "The capture does not hold this shape.");
        return new View
        {
            Title = $"Shape {at.Hash[..Math.Min(12, at.Hash.Length)]}…{(at.Path.Steps.Count > 0 ? " · " + at.Path : "")}", Subtitle = "Lengths are in feet and angles in radians.",
            Json = () => capture.ShapeJson(at.Hash), Rows = JsonRows(capture, found, path => at with { Path = path }, at.Path)
        };
    }

    private static JsonElement? Walk(NodeGeometry geometry, ValueSteps path) => Walk(JsonSerializer.Deserialize<JsonElement>(CanonicalJson.Serialize(geometry)), path);

    private static JsonElement? Walk(JsonElement at, ValueSteps path)
    {
        foreach (var step in path.Steps)
        {
            if (step is int item && at.ValueKind == JsonValueKind.Array && item < at.GetArrayLength())
                at = at[item];
            else if (step is string name && at.ValueKind == JsonValueKind.Object && at.TryGetProperty(name, out var inside))
                at = inside;
            else
                return null;
        }

        return at;
    }

    private static List<Row> JsonRows(OpenCapture capture, JsonElement item, Func<ValueSteps, Focus> focus, ValueSteps path) => item.ValueKind switch
    {
        JsonValueKind.Array => item.EnumerateArray().Select((one, i) => JsonRow(capture, $"[{i}]", one, focus(path.Then(i)))).ToList(),
        JsonValueKind.Object => item.EnumerateObject().Select(p => JsonRow(capture, p.Name, p.Value, focus(path.Then(p.Name)))).ToList(),
        _ => []
    };

    private static Row JsonRow(OpenCapture capture, string name, JsonElement item, Focus inside)
    {
        switch (item.ValueKind)
        {
            case JsonValueKind.Array:
                return item.GetArrayLength() is > 0 and var length ? new Row(name, Plural(length, "item")) { Opens = inside } : Nothing(name, "empty list");
            case JsonValueKind.Object:
                var parts = item.EnumerateObject().ToList();
                if (parts.Count == 0)
                    return Nothing(name, "empty");
                var type = item.TryGetProperty("type", out var named) && named.ValueKind == JsonValueKind.String ? named.GetString() : null;
                var line = Point(item) ?? (item.TryGetProperty("min", out var min) && item.TryGetProperty("max", out var max) && Point(min) is { } from && Point(max) is { } to ? $"{from} to {to}" : null);
                return new Row(name, line ?? (type is null ? Plural(parts.Count, "field") : ShortClass(type))) { Opens = inside };
            case JsonValueKind.String:
                var text = item.GetString()!;
                if (name == "shape")
                    return ShapeRow(name, text);
                return capture.Row(text) is { } row ? new Row(name, LabelOf(row)) { Opens = new Focus.Object(text), Label = LabelOf(row) } : new Row(name, Clip(text));
            case JsonValueKind.Null:
                return Nothing(name, "none");
            default:
                return new Row(name, item.GetRawText());
        }
    }

    /// <summary>A point in a line. Zeros are not in the file. Null for anything else.</summary>
    private static string? Point(JsonElement item) =>
        item.ValueKind == JsonValueKind.Object && item.EnumerateObject().All(p => p.Name is "x" or "y" or "z" && p.Value.ValueKind == JsonValueKind.Number)
            ? $"({string.Join(", ", new[] { "x", "y", "z" }.Select(a => (item.TryGetProperty(a, out var n) ? n.GetDouble() : 0).ToString("G6", Culture)))})" : null;

    private static Row ShapeRow(string name, string hash)
    {
        var start = hash[..Math.Min(12, hash.Length)];
        return new Row(name, start + "…") { Kind = ValueKinds.Geometry, Opens = new Focus.Shape(hash, ValueSteps.None), Label = $"Shape {start}" };
    }

    private static Row Nothing(string name, string text) => new(name, text) { Tone = RowTone.Quiet };

    private static View Gone(string title, string text) => new() { Title = title, Empty = text, Rows = [] };

    [GeneratedRegex("^[A-Z0-9_]+$")]
    private static partial Regex BuiltInName();

    [GeneratedRegex("_+")]
    private static partial Regex Underscores();

    [GeneratedRegex("Settings?$")]
    private static partial Regex SettingsName();

    [GeneratedRegex("^[A-Za-z_][A-Za-z0-9_]*$")]
    private static partial Regex Identifier();
}
