// Revit-FREE, like every file in this assembly (see FamilyModel.cs).
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using sRvt.Serialization;

namespace sRvt;

/// <summary>
/// <see cref="DocumentCaptureValidator.ValidateFile"/> for a file as this library writes one, read an entry at a
/// time: the same problems, in the same order, as validating its text and the graph parsed from it. The rows of
/// <c>tables</c> are nodes, each of its table's class.
/// </summary>
/// <remarks>
/// <para>
/// The file is read twice. The first pass takes the keys of the nodes and shapes, the duplicate keys inside each,
/// the faces of each shape and the type names used; the second checks each node, then each shape, against those.
/// What stays in memory is a key per node and shape, the small sections, and the problems.
/// </para>
/// <para>
/// <b>Anything unusual gives up</b>, and the caller validates the whole text instead: bytes that
/// are not UTF-8, a top-level name that is unknown or spelled in another case or given twice, a duplicate node or
/// shape key, a null map, a kind other than <c>project</c>, a version other than 1 or the current number,
/// <c>declarations</c> after the entries or in a version 1 file, and any exception. Those are the cases where the
/// meaning of the file depends on how the whole of it is read.
/// </para>
/// <para>
/// A version 2 file is decoded an entry at a time against its declarations, which sort before the entries
/// (docs/SCHEMA-V2-DESIGN.md, "Validation"); a version 1 file is read as it is.
/// </para>
/// </remarks>
internal static class CaptureFileValidation
{
    private const string NodesName = CaptureEntryReader.NodesName;
    private const string GeometryName = CaptureEntryReader.GeometryName;

    /// <returns>False when the file is not one this can read; then <paramref name="problems"/> is null.</returns>
    public static bool TryValidate(Func<Stream> open, out List<string> problems) => TryValidateWithEnvelope(open, out problems, out _);

    /// <param name="open">Opens the file, once for each pass.</param>
    /// <param name="problems">What is wrong; null when this returns false.</param>
    /// <param name="envelope">The capture without its nodes and shapes, as the file states it; null when this returns false.</param>
    public static bool TryValidateWithEnvelope(Func<Stream> open, out List<string> problems, out DocumentCapture? envelope) =>
        TryValidateWithEnvelope(open, out problems, out envelope, out _);

    /// <param name="open">Opens the file, once for each pass.</param>
    /// <param name="problems">What is wrong; null when this returns false.</param>
    /// <param name="envelope">The capture without its nodes and shapes, as the file states it; null when this returns false.</param>
    /// <param name="warnings">As <see cref="DocumentCaptureValidator.Warnings(DocumentCapture)"/>; null when this returns false.</param>
    public static bool TryValidateWithEnvelope(Func<Stream> open, out List<string> problems, out DocumentCapture? envelope, out List<string> warnings)
    {
        problems = null!;
        envelope = null;
        warnings = null!;
        try
        {
            var keys = new KeysPass();
            var read = Read(open, keys);
            if (read is null) return false;

            var head = Head(read, out var version);
            if (head is null) return false;
            if (version == 1 && keys.HasDeclarations) return false;

            var checks = new ChecksPass(keys, decode: version >= CaptureCodec.Version, head.Scope?.Selection?.UniqueIds);
            if (Read(open, checks) is null) return false;

            problems = Assemble(head, read, keys, checks);
            envelope = head;
            warnings = DocumentCaptureValidator.Warnings(head, keys.NodeKeys.Count, checks.StubsOutside);
            return true;
        }
        catch (Exception exception) when (IsFallback(exception))
        {
            return false;
        }
    }

    /// <summary>
    /// What reading the whole text would also meet, and report as it always has: a file that is not JSON or not
    /// UTF-8, a value the model cannot hold, or a file that cannot be read. Running out of memory, and any other
    /// failure of the process rather than of the file, goes to the caller: reading the whole text would only make it
    /// worse.
    /// </summary>
    /// <remarks>Text refused before it is parsed is refused by the whole text in the same words, so it goes to the caller.</remarks>
    private static bool IsFallback(Exception exception) => exception is not JsonTextRefusedException and (JsonException
        or IOException
        or InvalidDataException // a broken .gz
        or DecoderFallbackException
        or NotSupportedException
        or FormatException
        or OverflowException
        or InvalidCastException
        or KeyNotFoundException
        or ArgumentException
        or InvalidOperationException);

    private static CaptureEntryReader.CaptureEnvelope? Read(Func<Stream> open, CaptureEntryPass pass)
    {
        var envelope = CaptureEntryReader.Read(open, pass);
        return envelope is null || envelope.Extra is { Count: > 0 } ? null : envelope;
    }

    /// <summary>
    /// The capture without its nodes and shapes, bound as <see cref="DocumentCaptureFile.Parse(string)"/> binds it:
    /// version 1 is stamped as the current one, as its upgrade does.
    /// </summary>
    private static DocumentCapture? Head(CaptureEntryReader.CaptureEnvelope envelope, out int number)
    {
        number = 0;
        if (!envelope.Small.TryGetValue("kind", out var kind) || kind.ValueKind != JsonValueKind.String
            || kind.GetString() != DocumentKinds.Project)
        {
            return null;
        }

        if (!envelope.Small.TryGetValue("schemaVersion", out var version) || version.ValueKind != JsonValueKind.Number
            || !version.TryGetInt32(out number) || number is not (1 or SchemaVersions.DocumentCaptureCurrent)
            || version.GetRawText() != number.ToString(System.Globalization.CultureInfo.InvariantCulture))
        {
            return null;
        }

        using var bytes = new MemoryStream();
        using (var writer = new Utf8JsonWriter(bytes))
        {
            writer.WriteStartObject();
            foreach (var pair in envelope.Small)
            {
                if (pair.Key == "declarations") continue;
                writer.WritePropertyName(pair.Key);
                pair.Value.WriteTo(writer);
            }

            writer.WriteEndObject();
        }

        bytes.Position = 0;
        var head = JsonSerializer.Deserialize<DocumentCapture>(bytes, CanonicalJson.Options.DeserializeOptions);
        if (head is null || head.Kind != DocumentKinds.Project || head.SchemaVersion != number)
            return null;
        head.SchemaVersion = SchemaVersions.DocumentCaptureCurrent;
        return head;
    }

    private static List<string> Assemble(DocumentCapture head, CaptureEntryReader.CaptureEnvelope envelope, KeysPass keys, ChecksPass checks)
    {
        var problems = new List<string>();
        DocumentCaptureValidator.CheckEnvelope(head, problems);

        // A known name in another case, in the words of the readers that refuse it, as the whole text reports it.
        foreach (var name in envelope.Seen)
        {
            if (DocumentCaptureFile.TopLevelNameProblem(name) is { } problem) problems.Add(problem);
        }

        if (keys.DeclarationProblems is { } declarationProblems) problems.AddRange(declarationProblems);
        problems.AddRange(keys.DecodeProblems);

        // Duplicate keys in the order of the document, as one walk over the whole of it would find them. The rows of
        // tables join nodes where the first of the two is, as in the decoded text, whose paths these are.
        var nodesDone = false;
        foreach (var name in envelope.Seen)
        {
            if (DocumentCaptureFile.TopLevelNameProblem(name) is not null) continue;
            if (name is NodesName or CaptureCodec.TablesName)
            {
                if (!nodesDone) problems.AddRange(keys.NodeDuplicates);
                nodesDone = true;
            }
            else if (name == GeometryName)
                problems.AddRange(keys.ShapeDuplicates);
            else if (envelope.Small.TryGetValue(name, out var element) && typeof(DocumentCapture).GetProperty(name,
                         System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance
                         | System.Reflection.BindingFlags.IgnoreCase) is { } property)
            {
                DocumentCaptureValidator.FindDuplicateKeys(element, property.PropertyType, $"$['{name}']", problems);
            }
        }

        DocumentCaptureValidator.CheckKeys(keys.NodeKeys, "node", problems);
        DocumentCaptureValidator.CheckKeys(keys.ShapeKeys, "geometry", problems);
        TypesAndCoverageCheck.Run(head, () => keys.Uses, keys.Shapes, keys.Summaries, problems);
        problems.AddRange(checks.NodeProblems);
        problems.AddRange(checks.ShapeProblems);
        return problems;
    }

    /// <summary>
    /// The first pass decodes when the declarations have come, which in a file as this library writes one is before
    /// any entry; then the version is not yet known, but a version 1 file with declarations gives up afterwards.
    /// </summary>
    private sealed class KeysPass : CaptureEntryPass
    {
        private readonly HashSet<string> _nodes = new(StringComparer.Ordinal);

        protected override bool Lenient => true;

        public List<string> NodeKeys { get; } = new();
        public List<string> ShapeKeys { get; } = new();
        public List<string> NodeDuplicates { get; } = new();
        public List<string> ShapeDuplicates { get; } = new();
        public List<string> DecodeProblems { get; } = new();
        public Dictionary<string, int?> FaceCounts { get; } = new(StringComparer.Ordinal);
        public TypeUses Uses { get; } = TypeUses.Empty();
        public int Shapes { get; private set; }
        public int Summaries { get; private set; }

        public bool HasNode(string key) => _nodes.Contains(key);

        protected override void Node(string key, JsonElement element)
        {
            if (!_nodes.Add(key))
            {
                GaveUp = true;
                return;
            }

            NodeKeys.Add(key);
            using var expanded = HasDeclarations || RowClass is not null ? Expand(node: true, key, element, DecodeProblems) : null;
            var node = expanded?.RootElement ?? element;
            DocumentCaptureValidator.FindDuplicateKeys(node, typeof(Node), $"$['{NodesName}']['{key}']", NodeDuplicates);
            Uses.AddNode(node.Deserialize<Node>(CanonicalJson.Options.DeserializeOptions));
        }

        protected override void Shape(string key, JsonElement element)
        {
            if (FaceCounts.ContainsKey(key))
            {
                GaveUp = true;
                return;
            }

            ShapeKeys.Add(key);
            using var expanded = HasDeclarations ? Expand(node: false, key, element, DecodeProblems) : null;
            var blob = expanded?.RootElement ?? element;
            DocumentCaptureValidator.FindDuplicateKeys(blob, typeof(GeometryBlob), $"$['{GeometryName}']['{key}']", ShapeDuplicates);
            var shape = blob.Deserialize<GeometryBlob>(CanonicalJson.Options.DeserializeOptions);
            FaceCounts.Add(key, DocumentCaptureValidator.Context.FacesOf(shape));
            Uses.AddShape(shape);
            if (shape is null) return;
            Shapes++;
            if (shape.IsSummaryOnly()) Summaries++;
        }
    }

    private sealed class ChecksPass : CaptureEntryPass
    {
        private readonly bool _decode;
        private readonly HashSet<string> _selected;
        private readonly DocumentCaptureValidator.Context _nodeContext;
        private readonly DocumentCaptureValidator.Context _shapeContext;

        /// <param name="keys">The first pass.</param>
        /// <param name="decode">Whether the file is of a version with declared values; the first pass has reported what does not decode.</param>
        public ChecksPass(KeysPass keys, bool decode, IEnumerable<string>? selected)
        {
            _decode = decode;
            _selected = new HashSet<string>(selected ?? Enumerable.Empty<string>(), StringComparer.Ordinal);
            _nodeContext = new DocumentCaptureValidator.Context(keys.HasNode, keys.FaceCounts.ContainsKey, Faces, NodeProblems);
            _shapeContext = new DocumentCaptureValidator.Context(keys.HasNode, keys.FaceCounts.ContainsKey, Faces, ShapeProblems);

            int? Faces(string key) => keys.FaceCounts.TryGetValue(key, out var count) ? count : null;
        }

        protected override bool Lenient => true;

        public List<string> NodeProblems { get; } = new();
        public List<string> ShapeProblems { get; } = new();

        /// <summary>The nodes that are stubs and not selected.</summary>
        public int StubsOutside { get; private set; }

        protected override void Node(string key, JsonElement element)
        {
            using var expanded = _decode ? Expand(node: true, key, element, new List<string>()) : null;
            var node = (expanded?.RootElement ?? element).Deserialize<Node>(CanonicalJson.Options.DeserializeOptions);
            if (node?.Stub == true && !_selected.Contains(key)) StubsOutside++;
            DocumentCaptureValidator.CheckNode(key, node, _nodeContext);
        }

        protected override void Shape(string key, JsonElement element)
        {
            using var expanded = _decode ? Expand(node: false, key, element, new List<string>()) : null;
            DocumentCaptureValidator.CheckShape(key, (expanded?.RootElement ?? element).Deserialize<GeometryBlob>(CanonicalJson.Options.DeserializeOptions), _shapeContext);
        }
    }
}
