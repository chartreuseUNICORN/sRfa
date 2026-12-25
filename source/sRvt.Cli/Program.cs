using System.Globalization;
using System.Text.Json;
// Top-level statements compile into the GLOBAL namespace, so sRvt.* is not in scope by
// virtue of this project's RootNamespace the way it would be in a normal file. All four are needed.
using sRvt;
using sRvt.Cli;
using sRvt.Compare;
using sRvt.Serialization;

// srvt - read, check, diff and migrate canonical Revit family JSON.
//
// EXIT CODES (chosen so `diff` composes in a shell):
//   0  success; for diff, no differences
//   1  differences, or data that could not be compared (diff), or validation problems (validate)
//   2  usage error
//   3  input error - file missing, unreadable, or not a supported format

const int ExitOk = 0;
const int ExitFindings = 1;
const int ExitUsage = 2;
const int ExitInput = 3;

if (args.Length == 0 || IsHelp(args[0]))
{
    PrintUsage();
    return args.Length == 0 ? ExitUsage : ExitOk;
}

try
{
    return args[0].ToLowerInvariant() switch
    {
        "show" => Show(Rest(args)),
        "validate" => ValidateCommand(Rest(args)),
        "diff" => Diff(Rest(args)),
        "migrate" => Migrate(Rest(args)),
        "redact" => Redact(Rest(args)),
        "convert" => ConvertCapture(Rest(args), "convert"),
        "upgrade" => ConvertCapture(Rest(args), "upgrade"),
        "coverage" => Coverage(Rest(args)),
        "fetch" => FetchCommand(Rest(args)),
        "index" => Run(IndexCommands.Index, Rest(args)),
        "query" => Run(IndexCommands.Query, Rest(args)),
        _ => Fail($"unknown command '{args[0]}'.", ExitUsage)
    };
}
catch (IndexCommands.UsageException ex)
{
    return Fail(ex.Message, ExitUsage);
}
catch (FileNotFoundException ex)
{
    return Fail(ex.Message, ExitInput);
}
catch (JsonException ex)
{
    return Fail(ex.Message, ExitInput);
}
catch (NotSupportedException ex)
{
    return Fail(ex.Message, ExitInput);
}
catch (IOException ex)
{
    return Fail(ex.Message, ExitInput);
}
catch (UnauthorizedAccessException ex)
{
    return Fail(ex.Message, ExitInput);
}

static string[] Rest(string[] args) => args.Skip(1).ToArray();

static int Run(Action<string[]> command, string[] args)
{
    command(args);
    return ExitOk;
}

static bool IsHelp(string arg) =>
    arg is "-h" or "--help" or "help" or "-?" or "/?";

static int Fail(string message, int code)
{
    Console.Error.WriteLine("error: " + message);
    return code;
}

static void PrintUsage()
{
    Console.WriteLine("""
        srvt - canonical Revit family JSON

        USAGE
          srvt show <file>              summarise a family file or project capture
          srvt validate <file>          check structure and cross-references
          srvt diff [--s|--l] <a> <b>   compare two family files
          srvt migrate <file> [-o out]  rewrite as canonical schema v1
          srvt redact <file> -o <out> [--only cat,cat]
                                        copy a project capture without known sensitive fields
          srvt convert <file> -o <out> [--layout lines|indented] [--geometry none|summary|full]
                                        rewrite a project capture, zipped or not, in a layout
          srvt upgrade <file> -o <out>  rewrite a project capture of an older version as the current one
          srvt coverage <file>          list how much of the document a project capture holds
          srvt fetch <capture> <key>... -o <out> [options]
                                        copy nodes with what they depend on as a capture of their own
          srvt index <capture> [-o out] make an index of a project capture, for fast queries
          srvt query <capture or index> [options]
                                        list nodes, or what one holds or refers to

        DIFF MODES
          --l  literal (the default). Compare every recorded aspect, identity included.
               Elements pair by UniqueId; a drifted ElementId or UniqueId is itself
               reported, and id-valued parameters compare as raw numbers.
          --s  structure. Compare the normalized structure and ignore identity drift.
               Elements pair by category and name, and an id-valued parameter is
               resolved to the element it points at before being compared.

          Use --s to diff a family rebuilt from a capture against its source, where every
          UniqueId and ElementId is fresh and --l would report the whole family as
          removed-and-added. Use --l when the two captures come from one document and you
          want the renumbering itself to show up.

        Both supported formats are read automatically: FamilyDiff .famref.json sidecars
        (schema v1-v4) and FamilyForge family.json manifests (0.1.0). The format is
        detected from the document, not the file name. show and validate also read
        project captures: a document whose top-level "kind" is set is a capture, one
        without "kind" is a family file. diff and migrate are family-only; redact,
        convert, upgrade, coverage, fetch, index and query are capture-only.

        REDACTION
          Categories: client, location, organization, path, person, project. All of them
          unless --only names some. Redacted values are marked, and the copy's warnings
          name the categories.

          Only known fields are covered. Notes, descriptions, element and view names, and
          the geometry itself can still identify a project: read the copy before sharing
          it. docs/REDACTION.md lists what is covered.

        CONVERT AND UPGRADE
          Both write the current version of the format, schema v2, from a capture of v1 or
          v2 that validates. A name ending in .zip is a package, which has a part for each class
          so that a reader unpacks only what it needs; one ending in .gz is zipped as a whole;
          any other is plain JSON. Only the way values are written and the white space change;
          fields that srvt does not know stay. upgrade is convert without options, for the
          one-time job. docs/READING.md says how to read both versions without srvt.

          --layout lines (the default) writes each node, shape and table entry on a line of
          its own, so that grep and diff work per entry. indented writes the same content
          indented by two spaces. One turns into the other with the same bytes.

          --geometry leaves shapes out, and the copy says so in its scope and warnings:
            none     no shapes, placements or boxes
            summary  placements, boxes and the measures of each shape
            full     everything; the default is what the input holds
          Nothing can be added: a capture with summaries cannot become full. Fields that srvt
          does not know stay, but not inside a shape that is left out; the warnings name those.

        FETCH
          Writes the nodes named and what they depend on as a valid capture: breadth first,
          what is not taken becomes a stub (class, category and name), and the shapes and
          types it uses come along. scope.selection.uniqueIds lists its full nodes, and a
          warning says what was fetched. A key may be a name such as BuiltInCategory.OST_Walls
          when the capture has a node of that key.
            --depth <n>          steps from the starts; 0 takes the starts only (default: all)
            --direction <d>      uses (default): what they refer to; usedby: what refers to
                                 them; both
            --limit <n>          at most n full nodes (default 1000), or none
            --stop <class>       take nodes of this class as stubs; may be repeated
            --keys <file>|-      more keys, one per line, from a file or standard input
            --index <index>      the index of the capture, for usedby and both; the one
                                 beside it is used when it was made from the capture as it is

        COVERAGE
          One line per class of element, types included:
            present        elements in the document
            captured       read in full
            geometry only  there only for the shape
            stub           class, category and name only, because something refers to it
            not captured   outside the scope of the capture
          Then what no capture with the same scope can hold. Captures made before this
          was recorded say so.

        QUERY
          Which nodes; all that are given must match:
            --class <name>       a class of Autodesk.Revit.DB, or a full name
            --category <name>    a BuiltInCategory name, such as OST_Walls
            --name <text>        the whole name
            --contains <text>    a part of the name, whatever the case
            --param <key>[=...]  has the parameter, with this value
            --member <path>[=...]  the same for a member, such as Definition.IsItemized
              after the = sign: a text or number, a range (1.5..3, 2.. or ..9), or
              nothing, for a value that is empty
          Or one of:
            --node <key>         one node with its members, parameters and shapes
            --refs-from <key>    what a node refers to
            --refs-to <key>      what refers to a node, or to a name such as
                                 BuiltInCategory.OST_Walls
          And:
            --limit <n>          at most n of each list (default 100)
            --json               as JSON

          Given a capture, query uses the index beside it (<capture>.index.sqlite), and
          writes it first when it is missing or was not made from the capture as it is.
          Numbers are in Revit's internal units unless a unit is shown. An index holds
          the same private data as its capture. docs/INDEX.md says more.

        EXIT CODES (identical in both diff modes)
          0  success; for diff, no differences were found
          1  diff found differences or data it could not compare, or validate found problems
          2  usage error
          3  input error - missing file, or not a supported format

        NOTES
          migrate writes to stdout unless -o is given. Prefer -o when the bytes matter:
          the canonical format is LF-terminated UTF-8 without a BOM, and a console
          redirect on Windows may not preserve that. -o writes the bytes directly.
        """);
}

static int Show(string[] args)
{
    if (args.Length != 1) return Fail("show takes exactly one file.", ExitUsage);

    if (CaptureFile.TryRead(args[0], out var capture, out _))
        return ShowCapture(capture);

    var (family, format) = FamilyFile.Read(args[0]);

    Console.WriteLine($"{family.FamilyName ?? "<unnamed>"}");
    Console.WriteLine($"  source format   {Describe(format)}");
    Console.WriteLine($"  schema          v{family.SchemaVersion.ToString(CultureInfo.InvariantCulture)} (canonical)");
    Console.WriteLine($"  category        {family.Category ?? "<not recorded>"}"
                      + (family.CategoryId.HasValue
                          ? $"  (id {family.CategoryId.Value.ToString(CultureInfo.InvariantCulture)})"
                          : string.Empty));
    Console.WriteLine($"  revit version   {family.RevitVersion ?? "<not recorded>"}");
    Console.WriteLine($"  captured        {(family.CapturedUtc.HasValue ? family.CapturedUtc.Value.ToString("O", CultureInfo.InvariantCulture) : "<not recorded>")}");
    Console.WriteLine($"  source path     {family.SourcePath ?? "<not recorded>"}");
    if (family.Scope is { } scope)
        Console.WriteLine($"  scope           {FamilyScope(scope)}");
    Console.WriteLine();
    Console.WriteLine($"  parameters      {family.Parameters.Count}");
    Console.WriteLine($"  types           {family.Types.Count}");
    Console.WriteLine($"  elements        {family.Elements.Count}{ByCategory(family)}");
    Console.WriteLine($"  dimensions      {family.Dimensions.Count}");
    Console.WriteLine($"  nested families {family.NestedFamilies.Count}");
    Console.WriteLine($"  shared params   {family.SharedParameters.Count}");

    if (family.Warnings.Count > 0)
    {
        Console.WriteLine();
        Console.WriteLine($"  {family.Warnings.Count} capture warning(s):");
        foreach (string warning in family.Warnings)
            Console.WriteLine("    - " + warning);
    }

    return ExitOk;
}

static string FamilyScope(CaptureScope scope)
{
    string elements = !scope.AllElements ? "parameters, types and settings only"
        : scope.Selection is not { } selection ? "every element"
        : "chosen elements: " + string.Join("; ", selection.Given().Select(l =>
            l.Key == "uniqueIds" ? $"{l.Value.Count.ToString(CultureInfo.InvariantCulture)} by UniqueId" : string.Join(", ", l.Value)));
    return $"{elements}; geometry {scope.Geometry ?? GeometryLevels.Full}"
           + (scope.RebuildTested == false ? " (shapes not tested by rebuilding)" : "");
}

// Guards the family-only verbs: a capture's numeric schemaVersion would otherwise get it read as a
// famref and summarised as an empty family.
static bool IsCapture(string path) => CaptureFile.TryRead(path, out _, out _);

// validate reports an unknown kind or a newer version as a problem. The other verbs would leave out, without
// a word, whatever this version does not know.
static string? Unsupported(DocumentCapture capture)
{
    if (capture.Kind != DocumentKinds.Project)
        return $"document kind '{capture.Kind}' is not supported; expected '{DocumentKinds.Project}'.";

    if (capture.SchemaVersion > SchemaVersions.DocumentCaptureCurrent)
    {
        return $"project capture schema v{capture.SchemaVersion.ToString(CultureInfo.InvariantCulture)} is newer than this srvt reads, "
               + $"which is up to v{SchemaVersions.DocumentCaptureCurrent.ToString(CultureInfo.InvariantCulture)}. A newer capture needs a newer srvt.";
    }

    return null;
}

static int Coverage(string[] args)
{
    if (args.Length != 1) return Fail("coverage takes exactly one file.", ExitUsage);

    if (!CaptureFile.TryRead(args[0], out var capture, out _))
        return Fail("coverage works on project captures only; this is not one.", ExitInput);
    if (Unsupported(capture) is { } reason) return Fail(reason, ExitInput);

    Console.WriteLine($"{capture.Source ?? "<unnamed>"}{SliceNote(capture)}");
    Console.WriteLine();
    if (CaptureFetch.IsFetchedSlice(capture))
    {
        Console.WriteLine("  The counts below are those of the capture the slice was fetched from, not of the slice.");
        Console.WriteLine();
    }

    if (capture.Coverage is not { } coverage)
    {
        Console.WriteLine("  coverage is not recorded in this file.");
        return ExitOk;
    }

    var rows = (coverage.Classes ?? [])
        .Where(c => c.Value is not null)
        .OrderBy(c => c.Key, StringComparer.Ordinal)
        .Select(c => (Name: c.Key, Counts: new long[] { c.Value.Present, c.Value.Captured, c.Value.GeometryOnly, c.Value.Stub, c.Value.OutOfScope() }))
        .ToList();
    string[] headings = ["present", "captured", "geometry only", "stub", "not captured"];
    rows.Add(("total", headings.Select((_, i) => rows.Sum(r => r.Counts[i])).ToArray()));

    int width = rows.Max(r => r.Name.Length);
    Console.WriteLine("  " + "class".PadRight(width) + string.Concat(headings.Select(h => "  " + h.PadLeft(7))));
    foreach (var (name, counts) in rows)
    {
        Console.WriteLine("  " + name.PadRight(width) + string.Concat(counts.Select((count, i) =>
            "  " + count.ToString(CultureInfo.InvariantCulture).PadLeft(Math.Max(7, headings[i].Length)))));
    }

    if (coverage.NotCaptured is { Count: > 0 } areas)
    {
        Console.WriteLine();
        Console.WriteLine("  Never in a capture with this scope:");
        foreach (var area in areas)
        {
            Console.WriteLine($"    - {area?.Area}: {area?.Reason}");
            foreach (var member in area?.Members ?? new List<string>())
                Console.WriteLine($"        {member}");
        }
    }

    return ExitOk;
}

static int ShowCapture(DocumentCapture capture)
{
    if (Unsupported(capture) is { } reason) return Fail(reason, ExitInput);

    // A file can say null where the model has an empty collection.
    capture.Nodes ??= new();
    capture.Geometry ??= new();
    capture.Warnings ??= new();

    Console.WriteLine($"{capture.Source ?? "<unnamed>"}{SliceNote(capture)}");
    Console.WriteLine($"  kind            {capture.Kind}");
    Console.WriteLine($"  schema          v{capture.SchemaVersion.ToString(CultureInfo.InvariantCulture)} (document capture)");
    Console.WriteLine($"  revit version   {capture.RevitVersion ?? "<not recorded>"}");
    Console.WriteLine($"  captured        {(capture.CapturedUtc.HasValue ? capture.CapturedUtc.Value.ToString("O", CultureInfo.InvariantCulture) : "<not recorded>")}");
    Console.WriteLine($"  scope manifest  {capture.ScopeManifestHash ?? "<not recorded>"}");
    if (capture.Scope is { } scope)
    {
        var selected = scope.Selection?.Given().Select(l => $"{l.Value.Count} {l.Key}").ToList();
        Console.WriteLine($"  scope           {(scope.AllElements ? "all elements" : "the areas of the manifest")}, "
                          + $"geometry {scope.Geometry}{(scope.RebuildTested == false && scope.Geometry == GeometryLevels.Full ? " (shapes not tested by rebuilding)" : "")}"
                          + $"{string.Concat(scope.AskedFor().Select(a => ", with " + a))}"
                          + $"{(selected is null ? "" : ", selected by " + string.Join(", ", selected))}"
                          + $"{(scope.DrillDepth is { } drill ? $", {drill.ToString(CultureInfo.InvariantCulture)} level(s) of what defines them" : "")}"
                          + $"{(scope.Members == false ? ", without properties" : "")}{(scope.Parameters == false ? ", without parameters" : "")}");
    }
    Console.WriteLine();
    Console.WriteLine($"  nodes           {capture.Nodes.Count}{ByClass(capture)}");
    Console.WriteLine($"  parameters      {capture.Nodes.Values.Sum(n => n?.Parameters?.Count ?? 0)}");
    Console.WriteLine($"  geometry blobs  {capture.Geometry.Count}");

    if (capture.Warnings.Count > 0)
    {
        Console.WriteLine();
        Console.WriteLine($"  {capture.Warnings.Count} capture warning(s):");
        foreach (string warning in capture.Warnings)
            Console.WriteLine("    - " + warning);
    }

    return ExitOk;
}

// A fetched slice says so wherever counts are shown, which are of the slice and not of the model (docs/READING.md).
static string SliceNote(DocumentCapture capture)
{
    if (!CaptureFetch.IsFetchedSlice(capture)) return "";
    int full = capture.Scope?.Selection?.UniqueIds?.Count ?? 0;
    return $" (a fetched slice: {full.ToString(CultureInfo.InvariantCulture)} full node(s), the rest stubs)";
}

static string ByClass(DocumentCapture capture)
{
    if (capture.Nodes.Count == 0) return string.Empty;

    var groups = capture.Nodes.Values
        .GroupBy(n => n?.Class ?? "<unknown class>", StringComparer.Ordinal)
        .OrderBy(g => g.Key, StringComparer.Ordinal)
        .Select(g => $"{g.Key} {g.Count().ToString(CultureInfo.InvariantCulture)}");

    return "  (" + string.Join(", ", groups) + ")";
}

static string Describe(FamilyFileFormat format) => format switch
{
    FamilyFileFormat.ForgeManifest => "FamilyForge manifest 0.1.0 (promoted)",
    _ => "famref sidecar / canonical (promoted)"
};

static string ByCategory(FamilyReference family)
{
    if (family.Elements.Count == 0) return string.Empty;

    var groups = family.Elements
        .GroupBy(e => e.Category ?? "<uncategorised>", StringComparer.Ordinal)
        .OrderBy(g => g.Key, StringComparer.Ordinal)
        .Select(g => $"{g.Key} {g.Count().ToString(CultureInfo.InvariantCulture)}");

    return "  (" + string.Join(", ", groups) + ")";
}

static int ValidateCommand(string[] args)
{
    if (args.Length != 1) return Fail("validate takes exactly one file.", ExitUsage);

    List<string> problems;
    List<string> warnings = [];
    string slice = "";
    if (File.Exists(args[0]) && DocumentCaptureValidator.TryValidateFile(args[0], out var streamed, out var envelope, out var streamedWarnings))
    {
        // A project capture as srvt writes one, an entry at a time (issue 20).
        problems = streamed;
        warnings = streamedWarnings;
        slice = SliceNote(envelope!);
    }
    else if (CaptureFile.TryReadText(args[0], out var json))
    {
        // What the library's file validation gives, so that the command and the library agree on every file.
        problems = DocumentCaptureValidator.ValidateText(json, out var capture);
        warnings = DocumentCaptureValidator.Warnings(capture);
        slice = SliceNote(capture);
    }
    else
    {
        var (family, _) = FamilyFile.Read(args[0]);
        problems = Validator.Validate(family);
    }

    // A warning is not a problem: it goes to stderr, and the exit is as the problems make it.
    foreach (string warning in warnings)
        Console.Error.WriteLine("warning: " + warning);

    if (problems.Count == 0)
    {
        Console.WriteLine($"{args[0]}: ok{slice}");
        return ExitOk;
    }

    Console.WriteLine($"{args[0]}: {problems.Count.ToString(CultureInfo.InvariantCulture)} problem(s){slice}");
    foreach (string problem in problems)
        Console.WriteLine("  - " + problem);

    return ExitFindings;
}

static int Diff(string[] args)
{
    string? referencePath = null;
    string? currentPath = null;
    DiffMode? mode = null;

    // Flags are recognised in any position, following the shape Migrate uses below.
    for (int i = 0; i < args.Length; i++)
    {
        switch (args[i])
        {
            case "--s" or "-s" or "--structure":
                if (mode == DiffMode.Literal) return Fail("--s and --l are mutually exclusive.", ExitUsage);
                mode = DiffMode.Structure;
                break;
            case "--l" or "-l" or "--literal":
                if (mode == DiffMode.Structure) return Fail("--s and --l are mutually exclusive.", ExitUsage);
                mode = DiffMode.Literal;
                break;
            default:
                if (args[i].StartsWith("-", StringComparison.Ordinal))
                    return Fail($"unknown option '{args[i]}'.", ExitUsage);
                if (referencePath is null) referencePath = args[i];
                else if (currentPath is null) currentPath = args[i];
                else return Fail($"unexpected argument '{args[i]}'.", ExitUsage);
                break;
        }
    }

    if (referencePath is null || currentPath is null) return Fail("diff takes exactly two files.", ExitUsage);

    // Interleaved, file by file, so the first file's error is reported first (as before captures).
    const string CaptureDiff = "diff compares family files; project captures are not supported yet.";
    if (IsCapture(referencePath)) return Fail(CaptureDiff, ExitInput);
    var (reference, _) = FamilyFile.Read(referencePath);
    if (IsCapture(currentPath)) return Fail(CaptureDiff, ExitInput);
    var (current, _) = FamilyFile.Read(currentPath);

    if (reference.Scope is not null || current.Scope is not null)
    {
        Console.Error.WriteLine("note: at least one of the two captures did not read everything, so what it lacks can show as added or removed.");
        Console.Error.WriteLine($"  first   {(reference.Scope is { } first ? FamilyScope(first) : "everything")}");
        Console.Error.WriteLine($"  second  {(current.Scope is { } second ? FamilyScope(second) : "everything")}");
    }

    FamilyDiffResult result = FamilyDiffEngine.Compare(reference, current, mode ?? DiffMode.Literal);
    Console.Write(result.ToDisplayText());
    if (!result.ToDisplayText().EndsWith("\n", StringComparison.Ordinal))
        Console.WriteLine();

    return result.HasChanges ? ExitFindings : ExitOk;
}

static int Migrate(string[] args)
{
    string? input = null;
    string? output = null;

    for (int i = 0; i < args.Length; i++)
    {
        if (args[i] is "-o" or "--out")
        {
            if (i + 1 >= args.Length) return Fail("-o needs a path.", ExitUsage);
            output = args[++i];
        }
        else if (input is null)
        {
            input = args[i];
        }
        else
        {
            return Fail($"unexpected argument '{args[i]}'.", ExitUsage);
        }
    }

    if (input is null) return Fail("migrate needs an input file.", ExitUsage);

    if (IsCapture(input))
        return Fail("migrate rewrites family files; a project capture has nothing to migrate.", ExitInput);

    var (family, _) = FamilyFile.Read(input);

    if (output is null)
    {
        Console.Write(CanonicalJson.Serialize(family));
        return ExitOk;
    }

    CanonicalJson.WriteFile(family, output);
    Console.Error.WriteLine($"wrote {output}");
    return ExitOk;
}

static int Redact(string[] args)
{
    string? input = null;
    string? output = null;
    string[]? categories = null;

    for (int i = 0; i < args.Length; i++)
    {
        if (args[i] is "-o" or "--out")
        {
            if (i + 1 >= args.Length) return Fail("-o needs a path.", ExitUsage);
            if (output is not null) return Fail("-o is given twice.", ExitUsage);
            output = args[++i];
        }
        else if (args[i] == "--only")
        {
            if (i + 1 >= args.Length) return Fail("--only needs a comma-separated list of categories.", ExitUsage);
            if (categories is not null) return Fail("--only is given twice.", ExitUsage);
            categories = args[++i].Split(',', StringSplitOptions.TrimEntries);
        }
        else if (args[i].StartsWith("-", StringComparison.Ordinal))
        {
            // Never taken for a file name: a mistyped --only would otherwise redact something else.
            return Fail($"unknown option '{args[i]}'.", ExitUsage);
        }
        else if (input is null)
        {
            input = args[i];
        }
        else
        {
            return Fail($"unexpected argument '{args[i]}'.", ExitUsage);
        }
    }

    if (input is null) return Fail("redact needs an input file.", ExitUsage);
    if (string.IsNullOrWhiteSpace(output)) return Fail("redact needs -o <out>; it never writes to stdout.", ExitUsage);

    string? unknown = categories?.FirstOrDefault(c => !RedactionCategories.All.Contains(c));
    if (unknown is not null)
        return Fail($"unknown category '{unknown}'; the categories are {string.Join(", ", RedactionCategories.All)}.", ExitUsage);

    if (OutputProblem("redact", input, output) is { } outputProblem) return Fail(outputProblem, ExitUsage);

    if (!CaptureFile.TryRead(input, out var capture, out var json))
        return Fail("redact works on project captures only; this is not one.", ExitInput);

    // An unknown schema or a malformed graph may hold values in places the policy does not know.
    if (Invalid(input, capture, json, "redacted") is { } invalid) return Fail(invalid, ExitInput);

    DocumentCapture redacted = CaptureRedactor.Redact(capture, categories: categories);

    Replace(input, output, path => DocumentCaptureFile.Save(redacted, path));

    Console.Error.WriteLine($"wrote {output}");
    Console.Error.WriteLine(redacted.Warnings[^1]);
    return ExitOk;
}

// convert, and upgrade, which is convert without options.
static int ConvertCapture(string[] args, string verb)
{
    string? input = null;
    string? output = null;
    GeometryLevel? geometry = null;
    CaptureLayout? layout = null;
    bool options = verb == "convert";
    string done = verb == "convert" ? "converted" : "upgraded";

    for (int i = 0; i < args.Length; i++)
    {
        if (args[i] is "-o" or "--out")
        {
            if (i + 1 >= args.Length) return Fail("-o needs a path.", ExitUsage);
            if (output is not null) return Fail("-o is given twice.", ExitUsage);
            output = args[++i];
        }
        else if (options && args[i] == "--geometry")
        {
            if (i + 1 >= args.Length) return Fail("--geometry needs none, summary or full.", ExitUsage);
            if (geometry is not null) return Fail("--geometry is given twice.", ExitUsage);
            string level = args[++i];
            if (!GeometryLevels.IsKnown(level)) return Fail($"--geometry is '{level}'; it is none, summary or full.", ExitUsage);
            geometry = Enum.GetValues<GeometryLevel>().Single(l => GeometryLevels.Name(l) == level);
        }
        else if (options && args[i] == "--layout")
        {
            if (i + 1 >= args.Length) return Fail("--layout needs lines or indented.", ExitUsage);
            if (layout is not null) return Fail("--layout is given twice.", ExitUsage);
            layout = args[++i] switch
            {
                "lines" => CaptureLayout.Lines,
                "indented" => CaptureLayout.Indented,
                _ => null
            };
            if (layout is null) return Fail($"--layout is '{args[i]}'; it is lines or indented.", ExitUsage);
        }
        else if (args[i].StartsWith("-", StringComparison.Ordinal))
        {
            return Fail($"unknown option '{args[i]}'.", ExitUsage);
        }
        else if (input is null)
        {
            input = args[i];
        }
        else
        {
            return Fail($"unexpected argument '{args[i]}'.", ExitUsage);
        }
    }

    if (input is null) return Fail($"{verb} needs an input file.", ExitUsage);
    if (string.IsNullOrWhiteSpace(output)) return Fail($"{verb} needs -o <out>; it never writes to stdout.", ExitUsage);
    if (OutputProblem(verb, input, output) is { } outputProblem) return Fail(outputProblem, ExitUsage);
    CaptureLayout chosen = layout ?? CaptureLayout.Lines;
    if (chosen != CaptureLayout.Lines && output.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        return Fail("a package (.zip) is always in the lines layout.", ExitUsage);

    // A project capture as srvt writes one is checked and copied a part at a time (issue 20). Leaving out
    // geometry needs the whole text.
    if (geometry is null && File.Exists(input) && DocumentCaptureValidator.TryValidateFile(input, out var streamed))
    {
        if (streamed.Count > 0) return Fail(InvalidText(input, streamed.Count, done), ExitInput);
        Replace(input, output, path => DocumentCaptureFile.SaveFile(input, path, chosen));
        Console.Error.WriteLine($"wrote {output}");
        return ExitOk;
    }

    if (!CaptureFile.TryRead(input, out var capture, out var json))
        return Fail($"{verb} works on project captures only; this is not one.", ExitInput);

    // What does not validate, such as a repeated key, could lose something without a word.
    if (Invalid(input, capture, json, done) is { } invalid) return Fail(invalid, ExitInput);

    // The text and not the capture read from it, which lacks every field that srvt does not know.
    List<string> added = [];
    if (geometry is { } wanted) json = GeometryReduction.Reduce(json, capture, wanted, out added);
    Replace(input, output, path => DocumentCaptureFile.SaveText(json, path, chosen));

    Console.Error.WriteLine($"wrote {output}");
    foreach (string warning in added) Console.Error.WriteLine(warning);
    return ExitOk;
}

// fetch: nodes with their dependency chain as a capture of their own (docs/SCHEMA-V2-RELATIONAL.md, "Fetch").
static int FetchCommand(string[] args)
{
    string? input = null;
    string? output = null;
    string? keysFrom = null;
    string? indexPath = null;
    List<string> starts = [];
    var options = new FetchOptions { Limit = 1000 };
    bool depthGiven = false, directionGiven = false, limitGiven = false;

    for (int i = 0; i < args.Length; i++)
    {
        string arg = args[i];
        bool option = arg.StartsWith("-", StringComparison.Ordinal) && arg != "-";
        if (option && arg is not ("-o" or "--out" or "--depth" or "--direction" or "--limit" or "--stop" or "--keys" or "--index"))
            return Fail($"unknown option '{arg}'.", ExitUsage);
        if (option && i + 1 >= args.Length) return Fail($"{arg} needs a value.", ExitUsage);

        switch (option ? arg : null)
        {
            case "-o" or "--out":
                if (output is not null) return Fail("-o is given twice.", ExitUsage);
                output = args[++i];
                break;
            case "--depth":
                if (depthGiven) return Fail("--depth is given twice.", ExitUsage);
                depthGiven = true;
                string depth = args[++i];
                if (depth != "all")
                {
                    if (!int.TryParse(depth, NumberStyles.None, CultureInfo.InvariantCulture, out int steps))
                        return Fail($"--depth is '{depth}'; it is a number of 0 or more, or all.", ExitUsage);
                    options.Depth = steps;
                }

                break;
            case "--direction":
                if (directionGiven) return Fail("--direction is given twice.", ExitUsage);
                directionGiven = true;
                FetchDirection? direction = args[++i] switch
                {
                    "uses" => FetchDirection.Uses,
                    "usedby" => FetchDirection.UsedBy,
                    "both" => FetchDirection.Both,
                    _ => null
                };
                if (direction is null) return Fail($"--direction is '{args[i]}'; it is uses, usedby or both.", ExitUsage);
                options.Direction = direction.Value;
                break;
            case "--limit":
                if (limitGiven) return Fail("--limit is given twice.", ExitUsage);
                limitGiven = true;
                string limit = args[++i];
                if (limit == "none")
                {
                    options.Limit = null;
                }
                else if (!int.TryParse(limit, NumberStyles.None, CultureInfo.InvariantCulture, out int most) || most < 1)
                {
                    return Fail($"--limit is '{limit}'; it is a number of 1 or more, or none.", ExitUsage);
                }
                else
                {
                    options.Limit = most;
                }

                break;
            case "--stop":
                options.StopAt.Add(args[++i]);
                break;
            case "--keys":
                if (keysFrom is not null) return Fail("--keys is given twice.", ExitUsage);
                keysFrom = args[++i];
                break;
            case "--index":
                if (indexPath is not null) return Fail("--index is given twice.", ExitUsage);
                indexPath = args[++i];
                break;
            default:
                if (input is null) input = arg;
                else starts.Add(arg);
                break;
        }
    }

    if (input is null) return Fail("fetch needs a capture.", ExitUsage);
    if (string.IsNullOrWhiteSpace(output)) return Fail("fetch needs -o <out>; it never writes to stdout.", ExitUsage);
    if (OutputProblem("fetch", input, output) is { } outputProblem) return Fail(outputProblem, ExitUsage);
    if (keysFrom is not null)
    {
        IEnumerable<string> lines = keysFrom == "-" ? ReadLines(Console.In) : File.ReadLines(keysFrom);
        starts.AddRange(lines.Select(l => l.Trim()).Where(l => l.Length > 0));
    }

    if (starts.Count == 0) return Fail("fetch needs a key to start from.", ExitUsage);
    if (!File.Exists(input)) return Fail($"No such file: {input}", ExitInput);

    using (var hash = System.Security.Cryptography.SHA256.Create())
    using (var stream = File.OpenRead(input))
        options.SourceSha256 = Convert.ToHexString(hash.ComputeHash(stream)).ToLowerInvariant();

    using var source = CaptureFileSource.Open(input, Path.GetDirectoryName(Path.GetFullPath(output)));
    var keys = source.Keys().ToHashSet(StringComparer.Ordinal);
    if (starts.FirstOrDefault(k => !keys.Contains(k)) is { } unknown)
        return Fail($"'{unknown}' is not a node of {input}.", ExitInput);

    using var index = options.Direction == FetchDirection.Uses ? null : IndexOf(input, indexPath);
    Func<string, IEnumerable<string>>? refsTo = index is null
        ? null
        : target => index.RefsTo(target, int.MaxValue).Items.Select(r => r.Source.Key).Distinct(StringComparer.Ordinal).ToList();

    using var result = CaptureFetch.Fetch(source, starts, options, refsTo);
    Replace(input, output, path => result.Save(path));

    int full = result.Envelope.Scope!.Selection!.UniqueIds!.Count;
    Console.Error.WriteLine($"wrote {output}: {full.ToString(CultureInfo.InvariantCulture)} full node(s), "
                            + $"{(result.Nodes.Count - full).ToString(CultureInfo.InvariantCulture)} stub(s), "
                            + $"{result.ShapeCount.ToString(CultureInfo.InvariantCulture)} shape(s)");
    // The slice's own cut only: a slice of a slice leaves out what its source said of its own fetch.
    foreach (string warning in result.Envelope.Warnings.Where(w => w.StartsWith(CaptureFetch.CutPrefix + " ", StringComparison.Ordinal)))
        Console.Error.WriteLine(warning);
    return ExitOk;
}

static IEnumerable<string> ReadLines(TextReader reader)
{
    while (reader.ReadLine() is { } line) yield return line;
}

// The index of a capture for the reverse references: the one named, which must fit, or the one beside it if it fits.
static sRvt.Index.CaptureIndex? IndexOf(string capture, string? named)
{
    if (named is not null) return sRvt.Index.CaptureIndex.OpenFor(capture, named);
    if (!File.Exists(sRvt.Index.CaptureIndex.DefaultPath(capture))) return null;
    try
    {
        return sRvt.Index.CaptureIndex.OpenFor(capture);
    }
    catch (sRvt.Index.CaptureIndexException)
    {
        return null;
    }
}

// Why a command that makes a copy of a capture cannot write it to this path, or null.
static string? OutputProblem(string command, string input, string output)
{
    if (OperatingSystem.IsWindows() && Path.GetFileName(Path.GetFullPath(output)).Contains(':'))
        return "-o names an alternate data stream, not a file.";

    return string.Equals(Path.GetFullPath(input), Path.GetFullPath(output), StringComparison.OrdinalIgnoreCase)
        ? $"-o is the input file; {command} does not overwrite its input."
        : null;
}

static string? Invalid(string input, DocumentCapture capture, string json, string done)
{
    int problems = DocumentCaptureValidator.Validate(capture, json).Count;
    return problems == 0 ? null : InvalidText(input, problems, done);
}

static string InvalidText(string input, int problems, string done) =>
    $"{input} has {problems.ToString(CultureInfo.InvariantCulture)} validation problem(s), so it was not {done}; "
    + "srvt validate lists them.";

// Written beside the output and moved over it, so that an interrupted run cannot leave half a
// file that looks finished. The name is short, because the output's own may be as long as names
// get; only .gz or .zip is kept of it, so that a writer that goes by the name still does.
static void Replace(string input, string output, Action<string> write)
{
    string target = Path.GetFullPath(output);
    string suffix = new[] { ".gz", ".zip" }.FirstOrDefault(s => target.EndsWith(s, StringComparison.OrdinalIgnoreCase)) ?? "";
    string partial = Path.Combine(Path.GetDirectoryName(target) ?? "", Path.GetRandomFileName() + suffix);
    try
    {
        // The index of an earlier capture at this path still has what is left out now.
        sRvt.Index.CaptureIndex.Delete(target);
        write(partial);

        // The input is held open meanwhile, so that another spelling of its path (a junction, a
        // short name) cannot be replaced: the move fails instead.
        using (new FileStream(input, FileMode.Open, FileAccess.Read, FileShare.Read))
            File.Move(partial, target, overwrite: true);
    }
    finally
    {
        File.Delete(partial);
    }
}
