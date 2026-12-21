using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using sRvt.Index;
using sRvt.Serialization;

namespace sRvt.Cli;

/// <summary><c>srvt index</c> and <c>srvt query</c>.</summary>
internal static class IndexCommands
{
    private const int DefaultLimit = 100;

    private static readonly JsonSerializerOptions Quoted = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>Wrong arguments. The message is shown as it is.</summary>
    internal sealed class UsageException(string message) : Exception(message);

    public static void Index(string[] args)
    {
        string? input = null;
        string? output = null;
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] is "-o" or "--out")
                Once(ref output, args, ref i);
            else
                Positional(ref input, args[i]);
        }

        if (input is null) throw new UsageException("index needs a capture file.");

        output ??= CaptureIndex.DefaultPath(input);
        CaptureIndex.Build(input, output);
        Console.Error.WriteLine($"wrote {output}");
        using var index = CaptureIndex.Open(output);
        NoteSlice(index);
    }

    public static void Query(string[] args)
    {
        string? input = null, limitText = null, node = null, refsFrom = null, refsTo = null;
        string? ofClass = null, category = null, name = null, contains = null;
        bool json = false;
        var query = new NodeQuery();
        var members = new List<string>();
        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--class": Once(ref ofClass, args, ref i); break;
                case "--category": Once(ref category, args, ref i); break;
                case "--name": Once(ref name, args, ref i); break;
                case "--contains": Once(ref contains, args, ref i); break;
                case "--param": query.Values.Add(Test(Value(args, ref i), ValueTest.Parameter)); break;
                case "--member": query.Values.Add(Test(Value(args, ref i), path => { members.Add(path); return ValueTest.Member(path); })); break;
                case "--node": Once(ref node, args, ref i); break;
                case "--refs-from": Once(ref refsFrom, args, ref i); break;
                case "--refs-to": Once(ref refsTo, args, ref i); break;
                case "--limit": Once(ref limitText, args, ref i); break;
                case "--json": json = true; break;
                default: Positional(ref input, args[i]); break;
            }
        }

        if (input is null) throw new UsageException("query needs a capture or an index.");

        (query.Class, query.Category, query.Name, query.NameContains) = (ofClass, category, name, contains);
        bool filtered = query.Values.Count > 0 || new[] { ofClass, category, name, contains }.Any(f => f is not null);
        if (new[] { node, refsFrom, refsTo }.Count(f => f is not null) + (filtered ? 1 : 0) > 1)
            throw new UsageException("--node, --refs-from, --refs-to and the filters cannot be combined.");

        int limit = DefaultLimit;
        if (limitText is not null && (!int.TryParse(limitText, NumberStyles.None, CultureInfo.InvariantCulture, out limit) || limit < 1))
            throw new UsageException("--limit needs a whole number above 0.");

        if (query.Values.Count > CaptureIndex.MaxValueTests)
            throw new UsageException($"--param and --member can be given {CaptureIndex.MaxValueTests} times at most.");

        using var index = Open(input);
        NoteNotCaptured(index, members);
        if (node is not null)
            ShowNode(index, node, limit, json);
        else if (refsFrom is not null)
            ShowRefs(index.RefsFrom(Known(index, refsFrom), limit), json, r => $"{r.Path}  ->  {Line(r.TargetNode, r.Target)}");
        else if (refsTo is not null)
            ShowRefs(index.RefsTo(refsTo, limit), json, r => $"{Line(r.Source, "")}  {r.Path}");
        else
            ShowNodes(index, query, limit, json);
    }

    private static CaptureIndex Open(string input)
    {
        if (!File.Exists(input))
            throw new FileNotFoundException($"No such file: {input}", input);

        string? capture = input;
        if (CaptureIndex.IsDatabase(input) && (capture = CaptureIndex.CaptureBeside(input)) is null)
        {
            Console.Error.WriteLine("note: the capture is not beside the index, so whether it has changed since was not checked.");
            return CaptureIndex.Open(input);
        }

        var index = CaptureIndex.OpenOrBuild(capture, out string? built);
        if (built is not null)
            Console.Error.WriteLine($"note: {built} Wrote {CaptureIndex.DefaultPath(capture)}");
        NoteSlice(index);
        return index;
    }

    /// <summary>Otherwise the answers of a fetched slice look like answers about the whole document.</summary>
    private static void NoteSlice(CaptureIndex index)
    {
        if (!CaptureFetch.IsFetchedSlice(index.Envelope)) return;
        int full = index.Envelope.Scope?.Selection?.UniqueIds?.Count ?? 0;
        Console.Error.WriteLine($"note: this is a fetched slice of {full.ToString(CultureInfo.InvariantCulture)} full node(s); "
                                + "the other nodes are stubs, and the answers are about the slice, not the whole capture.");
    }

    /// <summary>Otherwise an empty result looks like an answer about the document.</summary>
    private static void NoteNotCaptured(CaptureIndex index, List<string> paths)
    {
        // The names in a path, without what is in brackets.
        var names = paths.SelectMany(p => Regex.Replace(p, @"\['(\\.|[^'\\])*'\]|\[\d+\]", "").Split('.')).ToHashSet(StringComparer.Ordinal);
        foreach (var area in index.Envelope.Coverage?.NotCaptured ?? [])
        {
            foreach (string member in (area?.Members ?? []).Where(m => m is not null && names.Contains(m[(m.LastIndexOf('.') + 1)..])))
                Console.Error.WriteLine($"note: the capture leaves out {member}: {area!.Area}. {area.Reason}");
        }
    }

    private static void ShowNodes(CaptureIndex index, NodeQuery query, int limit, bool json)
    {
        var page = index.Find(query, limit);
        if (json)
        {
            WriteJson(page);
            return;
        }

        foreach (var node in page.Items)
            Console.WriteLine(Line(node, ""));
        More(page.HasMore);

        // Otherwise a short list looks like a document with few of them.
        string? ofClass = query.Class is null || query.Class.Contains('.') ? query.Class : "Autodesk.Revit.DB." + query.Class;
        if (ofClass is not null && !CaptureFetch.IsFetchedSlice(index.Envelope) && index.Envelope.Coverage?.Classes?.GetValueOrDefault(ofClass)?.OutOfScope() is { } missing and > 0)
            Console.Error.WriteLine($"note: {missing.ToString(CultureInfo.InvariantCulture)} more of this class are in the document and not in the capture.");
    }

    private static void ShowNode(CaptureIndex index, string key, int limit, bool json)
    {
        var node = index.Node(Known(index, key))!;
        var (members, parameters, shapes) = (index.Members(key, limit), index.Parameters(key, limit), index.Shapes(key, limit));
        if (json)
        {
            WriteJson(new { node, members, parameters, shapes });
            return;
        }

        Console.WriteLine(Line(node, ""));
        if (node.IsStub)
        {
            Console.WriteLine("  Only this much was captured, because another node refers to it.");
            return;
        }

        Console.WriteLine("  members");
        foreach (var member in members.Items)
            Console.WriteLine($"    {member.Path} = {Text(member)}");
        More(members.HasMore);

        Console.WriteLine("  parameters");
        foreach (var parameter in parameters.Items)
            Console.WriteLine($"    {parameter.Kind} {parameter.Key} = {Text(parameter.Value)}{(parameter.Spec is null ? "" : $"  {parameter.Spec}")}{(parameter.Display is null ? "" : $"  [{parameter.Display}]")}");
        More(parameters.HasMore);

        Console.WriteLine(node.HasGeometry ? "  shapes" : "  no geometry is recorded");
        foreach (var shape in shapes.Items)
            Console.WriteLine($"    {shape.Shape}");
        More(shapes.HasMore);
    }

    private static void ShowRefs(IndexPage<IndexedRef> page, bool json, Func<IndexedRef, string> line)
    {
        if (json)
        {
            WriteJson(page);
            return;
        }

        foreach (var found in page.Items)
            Console.WriteLine(line(found));
        More(page.HasMore);
    }

    /// <summary>An empty list must not stand for a key that is not there.</summary>
    private static string Known(CaptureIndex index, string key) =>
        index.Node(key) is not null ? key : throw new IOException($"The capture has no node '{key}'.");

    private static string Line(IndexedNode? node, string target) => node is null
        ? target
        : $"{node.Key}  {node.Class ?? "-"}  {node.Category ?? "-"}  {node.Name ?? "-"}{(node.IsStub ? "  (stub)" : "")}";

    private static string Text(IndexedValue value) => value.State switch
    {
        ValueState.Redacted => "(redacted)",
        ValueState.NotCaptured => $"(not captured: {value.Reason ?? value.Type ?? value.Kind})",
        _ when value.Kind == ValueKinds.Null => "(null)",
        // In quotes, so that a text is never taken for one of the words here.
        _ when value.Kind == ValueKinds.String => JsonSerializer.Serialize(value.Text ?? "", Quoted),
        ValueState.Empty => "(0 items)",
        _ when value.Kind == ValueKinds.Object => value.Type ?? "(object)",
        _ when value.Text is null && value.Count is { } count => $"({count.ToString(CultureInfo.InvariantCulture)} items)",
        _ => value.Text ?? Convert.ToString(value.Number, CultureInfo.InvariantCulture) + (value.Unit is null ? "" : " " + value.Unit)
    };

    private static void More(bool hasMore)
    {
        if (hasMore)
            Console.Error.WriteLine("note: there are more; raise --limit to see them.");
    }

    private static void WriteJson<T>(T value) => Console.Write(CanonicalJson.Serialize(value));

    /// <summary><c>NAME</c>, <c>NAME=</c>, <c>NAME=VALUE</c> or <c>NAME=MIN..MAX</c>.</summary>
    private static ValueTest Test(string text, Func<string, ValueTest> create)
    {
        // The last one, because a project parameter or the key of a map may contain the sign; a value that does needs the library.
        int at = text.LastIndexOf('=');
        if (at < 0)
            return create(text);

        var test = create(text[..at]);
        string value = text[(at + 1)..];
        int dots = value.IndexOf("..", StringComparison.Ordinal);
        if (value.Length == 0)
            test.State = ValueState.Empty;
        else if (dots >= 0 && Number(value[..dots], out double? min) && Number(value[(dots + 2)..], out double? max) && (min ?? max) is not null)
            (test.Min, test.Max) = (min, max);
        else
            test.EqualTo = value;
        return test;
    }

    /// <summary>A finite number, or nothing for an open end.</summary>
    private static bool Number(string text, out double? number)
    {
        number = null;
        if (text.Length == 0) return true;
        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed) || !double.IsFinite(parsed)) return false;
        number = parsed;
        return true;
    }

    private static string Value(string[] args, ref int i) =>
        i + 1 < args.Length ? args[++i] : throw new UsageException($"{args[i]} needs a value.");

    private static void Once(ref string? option, string[] args, ref int i)
    {
        if (option is not null) throw new UsageException($"{args[i]} is given twice.");
        option = Value(args, ref i);
    }

    private static void Positional(ref string? input, string argument)
    {
        if (argument.StartsWith('-')) throw new UsageException($"unknown option '{argument}'.");
        if (input is not null) throw new UsageException($"unexpected argument '{argument}'.");
        input = argument;
    }
}
