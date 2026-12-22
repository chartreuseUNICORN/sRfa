using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using sRvt.Serialization;

namespace sRvt;

/// <summary>
/// Moves a project capture's JSON tree from schema <see cref="From"/> to the next version.
/// </summary>
/// <remarks>
/// <para>
/// A step edits the tree rather than the model because the old shape has no model any more: only
/// the current one exists as types. <see cref="DocumentCaptureUpgrader"/> stamps
/// <c>schemaVersion</c>, so a step does not.
/// </para>
/// <para>
/// <b>A step must say what the old version could not hold.</b> When the new version adds something
/// whose absence means "none", the step adds a warning naming it as unknown, as
/// <see cref="Legacy.FamRefReader"/> does for families (docs/FORMAT.md, "Unknown is not none").
/// </para>
/// <para>
/// Property lookup in the tree is case-sensitive, unlike the deserializer's, because map keys
/// (member names) are data and may differ only by case. Writers have only ever written camelCase.
/// </para>
/// </remarks>
public sealed class DocumentCaptureUpgradeStep
{
    public DocumentCaptureUpgradeStep(int from, Action<JsonObject> apply)
    {
        From = from;
        Apply = apply ?? throw new ArgumentNullException(nameof(apply));
    }

    /// <summary>The version this step reads; it produces <c>From + 1</c>.</summary>
    public int From { get; }

    /// <summary>Edits the capture's root object in place.</summary>
    public Action<JsonObject> Apply { get; }

    /// <summary>True for a step whose new version means what the old one meant, so that only the number changes.</summary>
    internal bool IsStampOnly { get; private init; }

    /// <summary>A step that changes nothing but the number, which a reader can take without editing a tree.</summary>
    internal static DocumentCaptureUpgradeStep StampOnly(int from) => new(from, _ => { }) { IsStampOnly = true };
}

/// <summary>
/// The chain of <see cref="DocumentCaptureUpgradeStep"/>s that brings an older project capture up
/// to the version the model describes. Run by <see cref="DocumentCaptureFile"/> on every read;
/// the rules it implements are docs/FORMAT.md.
/// </summary>
public sealed class DocumentCaptureUpgrader
{
    private readonly Dictionary<int, DocumentCaptureUpgradeStep> _steps;

    /// <exception cref="ArgumentException">Two steps start from the same version.</exception>
    public DocumentCaptureUpgrader(int target, params DocumentCaptureUpgradeStep[] steps)
    {
        Target = target;
        _steps = steps.ToDictionary(step => step.From);
    }

    /// <summary>
    /// The chain captures are read with. Raising <see cref="SchemaVersions.DocumentCaptureCurrent"/>
    /// means adding the step from the previous version here.
    /// </summary>
    /// <remarks>
    /// v1 → v2 only stamps the number: version 2 changes how values are written, not what they mean, and the
    /// reader undoes the encoding before this chain runs (docs/SCHEMA-V2-DESIGN.md, "Upgrade and compatibility").
    /// </remarks>
    public static DocumentCaptureUpgrader Default { get; } =
        new DocumentCaptureUpgrader(SchemaVersions.DocumentCaptureCurrent, DocumentCaptureUpgradeStep.StampOnly(1));

    /// <summary>The version this chain produces, and the newest it accepts.</summary>
    public int Target { get; }

    /// <summary>The <c>schemaVersion</c> capture text <paramref name="json"/> declares.</summary>
    /// <remarks>
    /// Read from the text, not the deserialized model, for the reason
    /// <see cref="Legacy.FamRefReader"/> gives: an absent property would silently take the model's
    /// default, and the reader would invent a version the file never claimed. Canonical output
    /// sorts <c>schemaVersion</c> after <c>nodes</c>, so this has to scan the document, but it
    /// skips every other value without building anything for it.
    /// </remarks>
    /// <exception cref="JsonException">
    /// The text is not a JSON object, or <c>schemaVersion</c> is missing, repeated (in any case),
    /// not an integer, or less than 1.
    /// </exception>
    /// <exception cref="NotSupportedException">The version is too large for an <c>int</c>, so it is newer than any library's.</exception>
    public static int ReadDeclaredVersion(string json) =>
        JsonDependencies.Guard(() => DeclaredVersion(CanonicalJson.Deserialize<Header>(json), json, exactCopy: false));

    /// <summary>
    /// False when the text declares a <c>kind</c> other than <see cref="DocumentKinds.Project"/>:
    /// its <c>schemaVersion</c> then counts something else, and none of the rules here apply.
    /// Otherwise true, with the version as <see cref="ReadDeclaredVersion"/> gives it.
    /// </summary>
    internal static bool TryReadProjectVersion(string json, out int declared)
    {
        var header = CanonicalJson.Deserialize<Header>(json);
        if (header.Kind is { } kind
            && !(kind.ValueKind == JsonValueKind.String && kind.GetString() == DocumentKinds.Project))
        {
            declared = 0;
            return false;
        }

        declared = DeclaredVersion(header, json, exactCopy: true);
        return true;
    }

    /// <param name="header">The fields as the deserializer binds them.</param>
    /// <param name="json">The text they are from.</param>
    /// <param name="exactCopy">
    /// Whether a <c>schemaVersion</c> beside one in another case is read rather than refused: for a validator, which
    /// reports the other name as a problem in the words of <see cref="DocumentCaptureFile.TopLevelNameProblem"/>.
    /// </param>
    private static int DeclaredVersion(Header header, string json, bool exactCopy)
    {
        // The checks refuse a name given twice, so copies differ in case; which one the deserializer would bind, and
        // which one an upgrade would restamp, are not something to guess at. The refusal is in the words of every reader.
        if (header.SchemaVersionCount > 1)
        {
            JsonElement? exact = null;
            string? other = null;
            using (var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = CanonicalJson.Options.DeserializeOptions.MaxDepth }))
            {
                foreach (var member in document.RootElement.EnumerateObject())
                {
                    if (member.Name == "schemaVersion") exact = member.Value.Clone();
                    else if (other is null && string.Equals(member.Name, "schemaVersion", StringComparison.OrdinalIgnoreCase)) other = member.Name;
                }
            }

            if (!exactCopy || exact is null)
            {
                throw new JsonException(other is not null && DocumentCaptureFile.TopLevelNameProblem(other) is { } problem
                    ? problem
                    : "This project capture's schemaVersion appears more than once (property names match regardless of case).");
            }

            header = new Header { SchemaVersion = exact };
        }

        if (header.SchemaVersion is not { } version)
            throw new JsonException("This project capture has no schemaVersion, so its format is unknown.");

        var text = version.GetRawText();
        if (version.ValueKind == JsonValueKind.Number)
        {
            if (version.TryGetInt32(out var declared) && declared >= 1) return declared;

            // JSON allows no leading zero, so digits alone that do not fit an int are a larger number.
            if (declared == 0 && text != "0" && text.All(c => c >= '0' && c <= '9')) throw Default.Newer(text);
        }

        throw new JsonException($"This project capture's schemaVersion is {text}; it must be an integer, 1 or higher.");
    }

    /// <summary>
    /// Capture text at <see cref="Target"/>: <paramref name="json"/> itself when it is already
    /// there, otherwise the result of running each step from its declared version in order.
    /// </summary>
    /// <exception cref="JsonException">
    /// The text is not a usable capture (see <see cref="ReadDeclaredVersion"/>), or a step failed on it.
    /// </exception>
    /// <exception cref="NotSupportedException">
    /// The capture is newer than <see cref="Target"/>, or the chain has no step from a version it needs.
    /// </exception>
    public string Upgrade(string json) =>
        JsonDependencies.Guard(() => Upgrade(json, ReadDeclaredVersion(json)));

    /// <summary>
    /// True when every step from <paramref name="declared"/> to <see cref="Target"/> only stamps the number, so that
    /// a reader can deserialize the text as it is and set the version, with no tree.
    /// </summary>
    internal bool OnlyStamps(int declared)
    {
        for (var version = declared; version < Target; version++)
        {
            if (!_steps.TryGetValue(version, out var step) || !step.IsStampOnly) return false;
        }

        return true;
    }

    internal string Upgrade(string json, int declared)
    {
        if (declared == Target) return json;
        if (declared > Target) throw Newer(Text(declared));

        // Before parsing, so a broken chain costs nothing and leaves nothing half-upgraded.
        for (var version = declared; version < Target; version++)
        {
            if (!_steps.ContainsKey(version))
            {
                throw new NotSupportedException(
                    $"project capture schema v{Text(declared)} cannot be upgraded to v{Text(Target)}: "
                    + $"this library has no step from v{Text(version)} to v{Text(version + 1)}.");
            }
        }

        var root = JsonNode.Parse(json)!.AsObject();
        for (var version = declared; version < Target; version++)
        {
            try
            {
                Stamp(root, version);
                _steps[version].Apply(root);
                Stamp(root, version + 1);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // A step assumes the old version's shape, so what it throws on a file that lacks it
                // (or on a repeated key, which JsonObject reports on first use) says nothing useful
                // alone. It leaves as the exception every reader uses for a bad file.
                throw new JsonException(
                    $"project capture could not be upgraded from v{Text(version)} to v{Text(version + 1)}: {ex.Message}", ex);
            }
        }

        return root.ToJsonString();
    }

    /// <summary>Leaves exactly one <c>schemaVersion</c>, whatever case the file spelled it in.</summary>
    private static void Stamp(JsonObject root, int version)
    {
        var spellings = root.Select(property => property.Key)
            .Where(key => string.Equals(key, "schemaVersion", StringComparison.OrdinalIgnoreCase))
            .ToList();
        foreach (var key in spellings) root.Remove(key);

        root["schemaVersion"] = version;
    }

    internal NotSupportedException Newer(string declared, Exception? inner = null) =>
        new NotSupportedException(
            $"project capture schema v{declared} is newer than this library reads, which is up to "
            + $"v{Text(Target)}. A newer capture needs a newer sRvt.",
            inner);

    internal static string Text(int version) => version.ToString(CultureInfo.InvariantCulture);

    /// <summary>The two envelope fields that decide how the rest is read.</summary>
    private sealed class Header
    {
        private JsonElement? _schemaVersion;

        public JsonElement? Kind { get; set; }

        /// <summary>The deserializer assigns a repeated property once per copy, which is what makes a repeat visible.</summary>
        public JsonElement? SchemaVersion
        {
            get => _schemaVersion;
            set
            {
                _schemaVersion = value;
                SchemaVersionCount++;
            }
        }

        [JsonIgnore]
        public int SchemaVersionCount { get; private set; }
    }
}
