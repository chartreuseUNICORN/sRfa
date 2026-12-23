using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using sRvt.Serialization;

namespace sRvt;

/// <summary>
/// Structural checks over a loaded <see cref="DocumentCapture"/>, reported as a list of
/// human-readable problems — the same shape the CLI's family validator returns, so
/// <c>srvt validate</c> prints both the same way.
/// </summary>
/// <remarks>
/// <para>
/// <b>What "valid" means here</b> (docs/PROJECT-CAPTURE-PLAN.md, "Schema"): the envelope declares
/// a kind and schema this library knows, every <c>ref</c> anywhere resolves to a node key or a
/// built-in (<see cref="BuiltInRefs"/>), every <c>geometry</c> value's hash resolves to a
/// <see cref="DocumentCapture.Geometry"/> entry, and no key is duplicated. Recorded geometry must
/// be well formed, and every stored hash must equal the one recomputed from what it names. The type
/// table, the coverage and the scope are optional; see <see cref="TypesAndCoverageCheck"/>.
/// </para>
/// <para>
/// <b>Duplicate keys need the source text.</b> Once deserialized into a dictionary a repeated
/// JSON key is already gone — one value silently won. So the exact-duplicate check runs over the
/// raw JSON when it is supplied (<see cref="Validate(DocumentCapture, string)"/>); the
/// case-folding check (two node or geometry keys differing only by case) runs on the model.
/// </para>
/// <para>
/// Like the family validator, nothing here is a completeness requirement: an empty capture is
/// valid. Absent data means "not captured".
/// </para>
/// </remarks>
public static class DocumentCaptureValidator
{
    /// <summary>Validate the model alone. Exact duplicate JSON keys cannot be seen this way; see the overload.</summary>
    public static List<string> Validate(DocumentCapture capture) => Validate(capture, null);

    /// <summary>
    /// Validate the model and, when <paramref name="sourceJson"/> is given, the text it was read
    /// from for duplicate keys.
    /// </summary>
    public static List<string> Validate(DocumentCapture capture, string? sourceJson)
    {
        if (capture is null) throw new ArgumentNullException(nameof(capture));

        var problems = new List<string>();
        CheckEnvelope(capture, problems);

        if (sourceJson is not null)
            problems.AddRange(JsonDependencies.Guard(() => SourceProblems(sourceJson)));

        var nodes = capture.Nodes ?? new Dictionary<string, Node>();
        var geometry = capture.Geometry ?? new Dictionary<string, GeometryBlob>();

        CheckKeys(nodes.Keys, "node", problems);
        CheckKeys(geometry.Keys, "geometry", problems);
        TypesAndCoverageCheck.Run(capture, problems);

        var context = Context.Of(nodes, geometry, problems);
        foreach (var pair in nodes)
            CheckNode(pair.Key, pair.Value, context);

        CheckBlobs(geometry, context);
        return problems;
    }

    /// <summary>
    /// Validate the capture file at <paramref name="path"/>, plain or zipped: what
    /// <see cref="Validate(DocumentCapture, string)"/> gives for its text and <see cref="DocumentCaptureFile.Parse(string)"/>
    /// of it, holding a node at a time rather than the text and the graph.
    /// </summary>
    /// <remarks>
    /// The file is read twice, first for its keys. A file that is not as this library writes one, in the order of its
    /// sections, the spelling of their names, its kind or its version, is read whole instead, as are its problems.
    /// </remarks>
    /// <exception cref="IOException">As <see cref="CanonicalJson.ReadText"/>.</exception>
    /// <exception cref="JsonException">As <see cref="DocumentCaptureFile.Parse(string)"/>.</exception>
    /// <exception cref="NotSupportedException">As <see cref="DocumentCaptureFile.Parse(string)"/>.</exception>
    public static List<string> ValidateFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("A source path is required.", nameof(path));

        if (TryValidateFile(path, out var problems))
            return problems;

        return WithIndex(path, ValidateText(CanonicalJson.ReadText(path)));
    }

    /// <summary>
    /// Validate the text of a capture: what <see cref="ValidateFile"/> gives for a file that holds it. A structural
    /// fault that can be reported in place is a problem; a file that cannot be read as a capture at all throws.
    /// </summary>
    /// <exception cref="JsonException">As <see cref="DocumentCaptureFile.Parse(string)"/>.</exception>
    /// <exception cref="NotSupportedException">As <see cref="DocumentCaptureFile.Parse(string)"/>.</exception>
    public static List<string> ValidateText(string json) => ValidateText(json, out _);

    /// <summary><see cref="ValidateText(string)"/>, and the capture as it was read for it, faults and all.</summary>
    public static List<string> ValidateText(string json, out DocumentCapture capture)
    {
        if (json is null) throw new ArgumentNullException(nameof(json));
        capture = DocumentCaptureFile.ParseForValidation(json);
        return Validate(capture, json);
    }

    /// <summary>
    /// <see cref="ValidateFile"/> for a project capture of the current version as this library writes one, which
    /// is read an entry at a time. False for any other file, which this does not read whole: not a project capture,
    /// another version, or one whose meaning depends on reading the whole of it (see <see cref="ValidateFile"/>).
    /// </summary>
    public static bool TryValidateFile(string path, out List<string> problems) => TryValidateFile(path, out problems, out _);

    /// <summary>
    /// <see cref="TryValidateFile(string, out List{string})"/>, and the capture without its nodes and shapes, as the
    /// file states it: enough to tell, for one, whether it is a fetched slice (<see cref="CaptureFetch.IsFetchedSlice"/>).
    /// </summary>
    public static bool TryValidateFile(string path, out List<string> problems, out DocumentCapture? envelope)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("A source path is required.", nameof(path));

        return TryValidateFile(path, out problems, out envelope, out _);
    }

    /// <summary>
    /// <see cref="TryValidateFile(string, out List{string}, out DocumentCapture)"/>, and what
    /// <see cref="Warnings(DocumentCapture)"/> gives for the file.
    /// </summary>
    public static bool TryValidateFile(string path, out List<string> problems, out DocumentCapture? envelope, out List<string> warnings)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("A source path is required.", nameof(path));

        if (!CaptureFileValidation.TryValidateWithEnvelope(() => CanonicalJson.OpenRead(path), out problems, out envelope, out warnings))
            return false;
        WithIndex(path, problems);
        return true;
    }

    /// <summary>
    /// With what is wrong with the index of a package, when nothing is wrong with its text. A reader of single nodes
    /// goes by the index, and one of the whole text never sees it.
    /// </summary>
    private static List<string> WithIndex(string path, List<string> problems)
    {
        if (problems.Count == 0 && CapturePackage.IsPackage(path))
            problems.AddRange(JsonDependencies.Guard(() => CapturePackage.IndexProblems(path)));
        return problems;
    }

    /// <summary>
    /// What is not wrong in a capture but may mislead its reader, one sentence each: a file whose nodes are mostly stubs
    /// outside its selection, as in a fetched slice, that does not say it is one (docs/FORMAT.md, "A fetched slice").
    /// </summary>
    public static List<string> Warnings(DocumentCapture capture)
    {
        if (capture is null) throw new ArgumentNullException(nameof(capture));

        var selected = new HashSet<string>(capture.Scope?.Selection?.UniqueIds ?? new List<string>(), StringComparer.Ordinal);
        var nodes = capture.Nodes ?? new Dictionary<string, Node>();
        var stubs = nodes.Count(p => p.Value?.Stub == true && !selected.Contains(p.Key));
        return Warnings(capture, nodes.Count, stubs);
    }

    /// <param name="capture">The envelope.</param>
    /// <param name="nodes">How many nodes the file holds.</param>
    /// <param name="stubsOutside">How many of them are stubs not in <c>scope.selection.uniqueIds</c>.</param>
    internal static List<string> Warnings(DocumentCapture capture, int nodes, int stubsOutside)
    {
        var warnings = new List<string>();
        if (!CaptureFetch.IsFetchedSlice(capture) && stubsOutside > 0 && 2L * stubsOutside > nodes)
        {
            warnings.Add($"{stubsOutside.ToString(System.Globalization.CultureInfo.InvariantCulture)} of the {nodes.ToString(System.Globalization.CultureInfo.InvariantCulture)} nodes are stubs outside scope.selection, "
                         + "as in a fetched slice, and scope.fetched is not there: if this file is a slice, what it counts is the slice, not the model (docs/FORMAT.md, \"A fetched slice\").");
        }

        return warnings;
    }

    /// <summary>Kind, version and time: the checks of the envelope alone.</summary>
    internal static void CheckEnvelope(DocumentCapture capture, List<string> problems)
    {
        if (capture.Kind != DocumentKinds.Project)
        {
            problems.Add(capture.Kind is null
                ? $"kind is missing, expected '{DocumentKinds.Project}'."
                : $"kind is '{capture.Kind}', which this library does not know; expected '{DocumentKinds.Project}'.");
        }

        if (capture.SchemaVersion != SchemaVersions.DocumentCaptureCurrent)
        {
            problems.Add(
                $"schemaVersion is {capture.SchemaVersion}, expected {SchemaVersions.DocumentCaptureCurrent}.");
        }

        if (capture.CapturedUtc.HasValue && capture.CapturedUtc.Value.Kind != DateTimeKind.Utc)
        {
            problems.Add(
                $"capturedUtc has Kind={capture.CapturedUtc.Value.Kind}, expected Utc. A local-kind "
                + "value serializes with an offset instead of 'Z'.");
        }
    }

    internal static void CheckNode(string key, Node? node, Context context)
    {
        var problems = context.Problems;
        var where = $"nodes['{key}']";
        if (node is null)
        {
            problems.Add($"{where} is null.");
            return;
        }

        if (node.Stub == false)
            problems.Add($"{where} has stub false; a walked node omits stub.");
        else if (node.Stub == true && (node.Members?.Count > 0 || node.Parameters?.Count > 0))
            problems.Add($"{where} is a stub but has members or parameters; a stub carries class, category and name only.");

        if (node.ElementId is not null && node.Stub != true)
            problems.Add($"{where} has an elementId but is no stub.");

        if (node.Members is not null)
        {
            foreach (var member in node.Members)
                CheckValue(member.Value, $"{where}.members['{member.Key}']", context);
        }

        if (node.Parameters is not null)
            CheckParameters(node.Parameters, where, context);

        if (node.Geometry is not null)
        {
            if (node.Stub == true)
                problems.Add($"{where} is a stub but has geometry; a stub carries class, category and name only.");
            CheckNodeGeometry(node.Geometry, $"{where}.geometry", context);
        }
    }

    /// <summary>
    /// The geometry checks of a project capture, for a family capture. Its face materials are not
    /// looked up, because a family capture does not have its materials among its elements.
    /// </summary>
    public static List<string> ValidateGeometry(FamilyReference family)
    {
        if (family is null) throw new ArgumentNullException(nameof(family));

        var problems = new List<string>();
        var geometry = family.Geometry ?? new Dictionary<string, GeometryBlob>();
        var context = Context.Of(null, geometry, problems);
        CheckKeys(geometry.Keys, "geometry", problems);
        foreach (var element in family.Elements ?? new List<ElementSnapshot>())
        {
            if (element?.Geometry is not null)
                CheckNodeGeometry(element.Geometry, $"elements['{element.UniqueId}'].geometry", context);
        }

        CheckBlobs(geometry, context);
        return problems;
    }

    /// <summary>
    /// Every JSON object in capture text <paramref name="json"/> that repeats a key the way the
    /// deserializer would collapse, as one problem each.
    /// </summary>
    /// <remarks>
    /// The comparison follows what the key binds to, found by walking the
    /// <see cref="DocumentCapture"/> type alongside the JSON. An object that binds to a typed
    /// property set (the envelope, <see cref="Node"/>, <see cref="ValueNode"/>, ...) compares keys
    /// <b>ignoring case</b>, because the deserializer matches property names case-insensitively, so
    /// <c>"nodes"</c> and <c>"Nodes"</c> are one property and one copy would be silently dropped. An
    /// object that binds to a dictionary (<see cref="DocumentCapture.Nodes"/>,
    /// <see cref="Node.Members"/>, <see cref="ValueNode.Entries"/>, ...) compares keys
    /// <b>ordinally</b>, because dictionary keys are data: two members differing only by case are
    /// two members. Content under a property the model does not have is never bound and is skipped.
    /// </remarks>
    /// <exception cref="JsonException">The text is not JSON.</exception>
    public static List<string> FindDuplicateKeys(string json)
    {
        if (json is null) throw new ArgumentNullException(nameof(json));

        return JsonDependencies.Guard(() => FindDuplicateKeysCore(json));
    }

    /// <summary>
    /// What only the text shows: for a version 2 file, the problems of its declarations and of the values that do not
    /// decode, in the order of the file; then the duplicate keys, found in the decoded text so that a path names a
    /// member as version 1 does.
    /// </summary>
    private static List<string> SourceProblems(string json)
    {
        // The text a caller hands over is checked as every reader checks it (docs/FORMAT.md, "Limits").
        CaptureLimits.Check(json);
        // A known name in another case is reported in the words of the readers that refuse it, also beside the name it
        // varies; the walk for duplicate keys passes over it.
        var problems = DocumentCaptureFile.TopLevelNameProblems(json);
        using var document = JsonDocument.Parse(json);
        if (HasDeclaredValues(json))
        {
            using var expanded = CaptureCodec.Expanded(document.RootElement, problems, keepDeclarations: true);
            FindDuplicateKeys(expanded.RootElement, typeof(DocumentCapture), "$", problems);
        }
        else
        {
            FindDuplicateKeys(document.RootElement, typeof(DocumentCapture), "$", problems);
        }

        return problems;
    }

    /// <summary>A project capture of version 2 or later, as the reader decides it.</summary>
    private static bool HasDeclaredValues(string json)
    {
        try
        {
            return DocumentCaptureUpgrader.TryReadProjectVersion(json, out var declared) && declared >= CaptureCodec.Version;
        }
        catch (Exception exception) when (exception is JsonException or NotSupportedException)
        {
            return false;
        }
    }

    internal static List<string> FindDuplicateKeysCore(string json)
    {
        var problems = new List<string>();
        using var document = JsonDocument.Parse(json);
        FindDuplicateKeys(document.RootElement, typeof(DocumentCapture), "$", problems);
        return problems;
    }

    internal static void FindDuplicateKeys(JsonElement element, Type type, string path, List<string> problems)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;

        if (element.ValueKind == JsonValueKind.Array)
        {
            if (!TryGetGeneric(type, typeof(List<>), out var itemType)) return;

            var index = 0;
            foreach (var item in element.EnumerateArray())
            {
                FindDuplicateKeys(item, itemType[0], $"{path}[{index}]", problems);
                index++;
            }
            return;
        }

        if (element.ValueKind != JsonValueKind.Object) return;

        if (TryGetGeneric(type, typeof(Dictionary<,>), out var keyValue))
        {
            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in element.EnumerateObject())
            {
                if (!keys.Add(property.Name))
                    problems.Add($"duplicate key '{property.Name}' in {path}.");
                FindDuplicateKeys(property.Value, keyValue[1], $"{path}['{property.Name}']", problems);
            }
            return;
        }

        if (type.Namespace != typeof(DocumentCapture).Namespace || !type.IsClass) return;

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var property in element.EnumerateObject())
        {
            // Reported as such by SourceProblems, and read by no reader.
            if (path == "$" && DocumentCaptureFile.TopLevelNameProblem(property.Name) is not null) continue;
            if (!names.Add(property.Name))
                problems.Add($"duplicate key '{property.Name}' in {path}.");

            var bound = type.GetProperty(
                property.Name,
                BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);
            if (bound is not null)
                FindDuplicateKeys(property.Value, bound.PropertyType, $"{path}['{property.Name}']", problems);
        }
    }

    private static bool TryGetGeneric(Type type, Type definition, out Type[] arguments)
    {
        if (type.IsGenericType && type.GetGenericTypeDefinition() == definition)
        {
            arguments = type.GetGenericArguments();
            return true;
        }

        arguments = Type.EmptyTypes;
        return false;
    }

    /// <summary>
    /// Keys are matched ordinally, but two that differ only by case are rejected: the planned
    /// split layout writes one file per key, and Windows and macOS filesystems fold case.
    /// </summary>
    internal static void CheckKeys(IEnumerable<string> keys, string what, List<string> problems)
    {
        var folded = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var key in keys)
        {
            if (string.IsNullOrEmpty(key))
            {
                problems.Add($"a {what} key is empty.");
                continue;
            }

            if (folded.TryGetValue(key, out var first))
                problems.Add($"{what} keys '{first}' and '{key}' differ only by case.");
            else
                folded[key] = key;
        }
    }

    private static void CheckParameters(List<ParameterEntry> parameters, string where, Context context)
    {
        var identities = new HashSet<string>(StringComparer.Ordinal);

        for (var i = 0; i < parameters.Count; i++)
        {
            var parameter = parameters[i];
            var at = $"{where}.parameters[{i}]";
            if (parameter is null)
            {
                context.Problems.Add($"{at} is null.");
                continue;
            }

            if (!ParameterKinds.IsKnown(parameter.Kind))
            {
                context.Problems.Add(
                    $"{at} has kind '{parameter.Kind}'; expected '{ParameterKinds.BuiltIn}', "
                    + $"'{ParameterKinds.Shared}' or '{ParameterKinds.Project}'.");
            }

            if (string.IsNullOrEmpty(parameter.Key))
                context.Problems.Add($"{at} has no key.");
            else if (!identities.Add(parameter.Kind + "\n" + parameter.Key))
                context.Problems.Add($"{where} has parameter {parameter.Kind} '{parameter.Key}' more than once.");

            if (parameter.Value is null)
                context.Problems.Add($"{at} ({parameter.Kind} '{parameter.Key}') has no value.");
            else
                CheckValue(parameter.Value, $"{at}.value", context);

            // By storage type, because a redacted value is no longer a double and keeps its spec.
            if (parameter.Spec is { } spec && (!TypeIds.IsWellFormed(spec) || parameter.StorageType != "Double"))
            {
                context.Problems.Add(
                    $"{at} ({parameter.Kind} '{parameter.Key}') has spec '{spec}' and storage type '{parameter.StorageType}'; "
                    + "only a Double has a spec, and it is an id such as autodesk.spec.aec:length-2.0.0.");
            }
        }
    }

    private static void CheckBlobs(Dictionary<string, GeometryBlob> geometry, Context context)
    {
        foreach (var pair in geometry)
            CheckShape(pair.Key, pair.Value, context);
    }

    internal static void CheckShape(string key, GeometryBlob? blob, Context context)
    {
        var where = $"geometry['{key}']";
        if (blob is null)
            context.Problems.Add($"{where} is null.");
        else
            CheckBlob(key, blob, where, context);
    }

    private static void CheckNodeGeometry(NodeGeometry geometry, string where, Context context)
    {
        CheckItems(geometry.Shapes, $"{where}.shapes", context, CheckPlacedShape);

        if (geometry.Box is null) return;
        if (geometry.Box.Min is null) context.Problems.Add($"{where}.box has no min.");
        if (geometry.Box.Max is null) context.Problems.Add($"{where}.box has no max.");
    }

    private static void CheckPlacedShape(PlacedShape placed, string where, Context context)
    {
        if (placed.Shape is null)
            context.Problems.Add($"{where} names no shape.");
        else if (!context.HasShape(placed.Shape))
            context.Problems.Add($"{where} names shape '{placed.Shape}', which has no geometry entry.");

        if (placed.Placement is null)
        {
            context.Problems.Add($"{where} has no placement.");
        }
        else
        {
            var expected = GeometryHasher.Placement(placed.Placement);
            if (!string.Equals(placed.PlacementHash, expected, StringComparison.Ordinal))
            {
                context.Problems.Add(
                    $"{where} has placementHash '{placed.PlacementHash}', but its placement hashes to '{expected}'.");
            }
        }

        if (placed.FaceMaterials is not null)
            CheckFaceMaterials(placed, placed.FaceMaterials, where, context);
    }

    private static void CheckFaceMaterials(PlacedShape placed, List<string?> materials, string where, Context context)
    {
        for (var i = 0; i < materials.Count; i++)
        {
            if (materials[i] is not null)
                CheckValue(ValueNode.FromRef(materials[i]!), $"{where}.faceMaterials[{i}]", context);
        }

        if (materials.Count == 1) return;

        // A missing or malformed shape is reported on its own.
        if (placed.Shape is null || context.FaceCount(placed.Shape) is not { } expected)
            return;

        if (materials.Count != expected)
        {
            context.Problems.Add(
                $"{where} has {materials.Count} faceMaterials, but its shape has {expected} faces and meshes; expected 1 or {expected}.");
        }
    }

    private static void CheckBlob(string key, GeometryBlob blob, string where, Context context)
    {
        var before = context.Problems.Count;

        CheckItems(blob.Solids, $"{where}.solids", context, CheckBRep);
        CheckItems(blob.Meshes, $"{where}.meshes", context, CheckMesh);
        CheckItems(blob.Primitives, $"{where}.primitives", context, CheckPrimitive);

        // A malformed shape has no defined hash, and its own problems already say why.
        if (context.Problems.Count != before) return;
        if (blob.Solids.Count == 0 && blob.Meshes.Count == 0 && blob.Primitives.Count == 0) return;

        var expected = GeometryHasher.Shape(blob);
        if (!string.Equals(key, expected, StringComparison.Ordinal))
            context.Problems.Add($"{where} holds a shape that hashes to '{expected}'.");

        CheckSummary(blob, where, context);
    }

    /// <summary>
    /// What of a summary the shape beside it decides, which the hash leaves out: how many solids and faces it has,
    /// and that the faces by surface type add up to them (docs/FORMAT.md, "What validate checks").
    /// </summary>
    /// <remarks>
    /// The edge count is Revit's, which counts edges otherwise than the edge list of a solid does, and volume, area,
    /// box and centroid are Revit's measures: none can be checked without Revit. A shape kept as SAT has no solids
    /// to count.
    /// </remarks>
    private static void CheckSummary(GeometryBlob blob, string where, Context context)
    {
        if (blob.Summary is not { } summary || blob.Sat is not null) return;

        if (summary.SolidCount != blob.Solids.Count)
            context.Problems.Add($"{where}.summary.solidCount is {Text(summary.SolidCount)}, but the shape holds {Text(blob.Solids.Count)} solid(s).");

        long faces = blob.Solids.Sum(s => (long)(s?.Faces?.Count ?? 0));
        if (summary.FaceCount != faces)
            context.Problems.Add($"{where}.summary.faceCount is {Text(summary.FaceCount)}, but its solids hold {Text(faces)} face(s).");

        if (summary.FaceSurfaceTypes is { } types)
        {
            if (types.Values.Any(count => count < 0))
                context.Problems.Add($"{where}.summary.faceSurfaceTypes has a count below zero.");
            else if (types.Values.Sum(count => (long)count) != summary.FaceCount)
                context.Problems.Add($"{where}.summary.faceSurfaceTypes adds up to {Text(types.Values.Sum(count => (long)count))}, not to its faceCount of {Text(summary.FaceCount)}.");
            else if (summary.FaceCount == faces)
                CheckSurfaceTypes(blob, types, where, context);
        }
    }

    /// <summary>
    /// The faces by surface type against the surfaces the faces record. Revit names a type by its short name, and the
    /// record by its full one. A face whose surface could not be read records none, and may be of any type, so a type
    /// is a problem only where the faces record more surfaces of it than the summary counts.
    /// </summary>
    private static void CheckSurfaceTypes(GeometryBlob blob, Dictionary<string, int> types, string where, Context context)
    {
        var recorded = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var face in blob.Solids.SelectMany(s => s?.Faces ?? Enumerable.Empty<FaceDef>()))
        {
            if (face?.Surface?.Type is not { } type) continue;
            var name = type.Substring(type.LastIndexOfAny(['.', '+']) + 1);
            recorded.TryGetValue(name, out var count);
            recorded[name] = count + 1;
        }

        foreach (var pair in recorded.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            var counted = types.TryGetValue(pair.Key, out var n) ? n : 0;
            if (pair.Value > counted)
                context.Problems.Add($"{where}.summary.faceSurfaceTypes counts {Text(counted)} face(s) of type '{pair.Key}', but its solids hold {Text(pair.Value)} face(s) whose surface is one.");
        }
    }

    private static string Text(long number) => number.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static void CheckBRep(BRepDef brep, string where, Context context)
    {
        if (!BRepKinds.IsKnown(brep.Kind))
            context.Problems.Add($"{where} has unknown kind '{brep.Kind}'.");
        if (brep.IsVoid == true && brep.Kind != BRepKinds.Solid)
            context.Problems.Add($"{where} is a void but its kind is '{brep.Kind}', not '{BRepKinds.Solid}'.");

        var uses = new Dictionary<int, int>();
        var repeated = false;
        CheckItems(brep.Edges, $"{where}.edges", context, (edge, at, _) =>
        {
            if (uses.ContainsKey(edge.Id))
            {
                repeated = true;
                context.Problems.Add($"{at} repeats edge id {edge.Id}.");
            }

            uses[edge.Id] = 0;
            if (edge.Curve is null)
                context.Problems.Add($"{at}.curve is missing.");
            else
                CheckPrimitive(edge.Curve, $"{at}.curve", context);
        });

        CheckItems(brep.Faces, $"{where}.faces", context, (face, at, _) => CheckFace(face, uses, at, context));

        // With a repeated id, which edge a co-edge means is already undecided.
        if (!repeated)
        {
            foreach (var edge in uses.Where(u => u.Value > 2))
                context.Problems.Add($"{where} uses edge {edge.Key} {edge.Value} times; an edge has at most two uses.");
        }

        if (brep.BuildOrder is { } order && brep.Faces is { } faces && !order.OrderBy(i => i).SequenceEqual(Enumerable.Range(0, faces.Count)))
            context.Problems.Add($"{where}.buildOrder does not name each of the {faces.Count} faces once.");

        if (brep.Fallback is not null)
            CheckMesh(brep.Fallback, $"{where}.fallback", context);
    }

    private static void CheckFace(FaceDef face, Dictionary<int, int> uses, string where, Context context)
    {
        if (face.Surface is not null)
            CheckPrimitive(face.Surface, $"{where}.surface", context);
        if (face.Mesh is not null)
            CheckMesh(face.Mesh, $"{where}.mesh", context);

        if (face.Surface is null && face.Mesh is null)
            context.Problems.Add($"{where} has neither a surface nor a mesh.");
        if (face.Surface is not null && face.Mesh is not null)
            context.Problems.Add($"{where} has both a surface and a mesh; only a face whose surface was not read carries a mesh.");

        CheckItems(face.Loops, $"{where}.loops", context, (loop, loopAt, _) =>
            CheckItems(loop.CoEdges, $"{loopAt}.coEdges", context, (coEdge, at, _) =>
            {
                if (uses.TryGetValue(coEdge.EdgeId, out var count))
                    uses[coEdge.EdgeId] = count + 1;
                else
                    context.Problems.Add($"{at} uses edge {coEdge.EdgeId}, which the B-rep does not have.");
            }));
    }

    /// <summary>Any type, so only what holds for all of them: a type name, and values that are what their kind says.</summary>
    private static void CheckPrimitive(PrimitiveDef primitive, string where, Context context)
    {
        try
        {
            // The text the hash is taken over, which refuses the first malformed value it meets.
            GeometryText.Exact.Primitive(primitive, where);
        }
        catch (ArgumentException exception)
        {
            context.Problems.Add(exception.Message);
            return;
        }

        foreach (var member in primitive.Members)
            CheckValue(member.Value, $"{where}.members['{member.Key}']", context);
    }

    private static void CheckMesh(MeshDef mesh, string where, Context context)
    {
        CheckItems(mesh.Vertices, $"{where}.vertices", context, (_, _, _) => { });

        if (mesh.Triangles is null)
        {
            context.Problems.Add($"{where}.triangles is null.");
            return;
        }

        if (mesh.Triangles.Count % 3 != 0)
            context.Problems.Add($"{where}.triangles has {mesh.Triangles.Count} indices, which is not a multiple of 3.");

        var count = mesh.Vertices?.Count ?? 0;
        for (var i = 0; i < mesh.Triangles.Count; i++)
        {
            if (mesh.Triangles[i] < 0 || mesh.Triangles[i] >= count)
                context.Problems.Add($"{where}.triangles[{i}] is {mesh.Triangles[i]}, but there are {count} vertices.");
        }
    }

    /// <summary>Run <paramref name="check"/> on each item, reporting a null list or a null item instead.</summary>
    private static void CheckItems<T>(List<T>? items, string where, Context context, Action<T, string, Context> check)
        where T : class
    {
        if (items is null)
        {
            context.Problems.Add($"{where} is null.");
            return;
        }

        for (var i = 0; i < items.Count; i++)
        {
            if (items[i] is null)
                context.Problems.Add($"{where}[{i}] is null.");
            else
                check(items[i], $"{where}[{i}]", context);
        }
    }

    private static void CheckValue(ValueNode? value, string where, Context context)
    {
        // Version 1 let a JSON null stand where a value belongs, and nothing reported it. Version 2 writes the null
        // value as null, so in the model a missing object is always a fault (docs/SCHEMA-V2-DESIGN.md, question 5).
        if (value is null)
        {
            context.Problems.Add($"{where} is null; every value is an object with a kind.");
            return;
        }

        switch (value.Kind)
        {
            case ValueKinds.Ref:
                if (string.IsNullOrEmpty(value.Ref))
                    context.Problems.Add($"{where} is a ref with no target.");
                else if (context.HasNode is not null && !BuiltInRefs.IsBuiltIn(value.Ref) && !context.HasNode(value.Ref!))
                    context.Problems.Add($"{where} refers to '{value.Ref}', which is neither a node nor a built-in.");
                break;

            case ValueKinds.Geometry:
                if (string.IsNullOrEmpty(value.Ref))
                    context.Problems.Add($"{where} is a geometry value with no hash.");
                else if (!context.HasShape(value.Ref!))
                    context.Problems.Add($"{where} names geometry '{value.Ref}', which has no geometry entry.");
                break;
        }

        if (value.Members is not null)
        {
            foreach (var member in value.Members)
                CheckValue(member.Value, $"{where}.members['{member.Key}']", context);
        }

        if (value.Items is not null)
        {
            for (var i = 0; i < value.Items.Count; i++)
                CheckValue(value.Items[i], $"{where}.items[{i}]", context);
        }

        if (value.Entries is not null)
        {
            foreach (var entry in value.Entries)
                CheckValue(entry.Value, $"{where}.entries['{entry.Key}']", context);
        }
    }

    /// <summary>What the checks of one node or shape need to know of the rest of the capture.</summary>
    internal sealed class Context
    {
        public Context(Func<string, bool>? hasNode, Func<string, bool> hasShape, Func<string, int?> faceCount, List<string> problems)
        {
            HasNode = hasNode;
            HasShape = hasShape;
            FaceCount = faceCount;
            Problems = problems;
        }

        public static Context Of(Dictionary<string, Node>? nodes, Dictionary<string, GeometryBlob> geometry, List<string> problems) =>
            new(nodes is null ? null : nodes.ContainsKey, geometry.ContainsKey,
                key => geometry.TryGetValue(key, out var blob) ? FacesOf(blob) : null, problems);

        /// <summary>Null when refs cannot be resolved, so that they are not looked up.</summary>
        public Func<string, bool>? HasNode { get; }

        public Func<string, bool> HasShape { get; }

        /// <summary>The faces and meshes of a shape, which is what a list of face materials is as long as. Null for none, or a malformed one.</summary>
        public Func<string, int?> FaceCount { get; }

        public List<string> Problems { get; }

        public static int? FacesOf(GeometryBlob? blob) =>
            blob?.Solids is null || blob.Meshes is null ? null : blob.Solids.Sum(s => s?.Faces?.Count ?? 0) + blob.Meshes.Count;
    }
}
