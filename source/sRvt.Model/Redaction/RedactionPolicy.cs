// Revit-FREE, like every file in this assembly (see FamilyModel.cs). Class, member and parameter
// names reach the policy only as strings.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using sRvt.Serialization;

namespace sRvt;

/// <summary>
/// Which known slots of a <see cref="DocumentCapture"/> hold sensitive data, as data: the
/// checked-in default is the embedded <c>RedactionPolicy.json</c>. <see cref="CaptureRedactor"/>
/// applies it. What it covers and does not cover: docs/REDACTION.md.
/// </summary>
public sealed class RedactionPolicy
{
    /// <summary>The only policy version this library reads.</summary>
    public const int CurrentVersion = 1;

    /// <summary>Must be <see cref="CurrentVersion"/>. No default, so a policy that omits it is rejected.</summary>
    public int Version { get; set; }

    /// <summary>
    /// Values never swept for (see <see cref="RedactionRule.Sweep"/>): placeholders and Revit's
    /// template defaults, which identify nobody and could equal unrelated text. The covered slot
    /// itself is redacted whatever it holds.
    /// </summary>
    public List<string> SweepIgnore { get; set; } = new List<string>();

    public List<RedactionRule> Rules { get; set; } = new List<RedactionRule>();

    /// <summary>
    /// Strict, as in the scope manifest: a property that maps to no member fails the load. A
    /// misspelled one would otherwise leave a field in the file without a word.
    /// </summary>
    private static readonly JsonSerializerOptions ParseOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    /// <summary>The checked-in policy, embedded in this assembly.</summary>
    public static RedactionPolicy LoadDefault()
    {
        using var stream = typeof(RedactionPolicy).Assembly.GetManifestResourceStream("sRvt.Redaction.RedactionPolicy.json")
                           ?? throw new InvalidOperationException("RedactionPolicy.json is not embedded.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return Parse(reader.ReadToEnd());
    }

    /// <summary>Read a policy, rejecting anything <see cref="Check"/> does. Throws <see cref="FormatException"/>.</summary>
    public static RedactionPolicy Parse(string json)
    {
        if (json is null) throw new ArgumentNullException(nameof(json));

        return JsonDependencies.Guard(() => ParseCore(json));
    }

    private static RedactionPolicy ParseCore(string json)
    {
        RedactionPolicy? policy;
        try
        {
            // The deserializer keeps the last of two equal properties, which would drop a whole
            // "rules" list silently.
            using (var document = JsonDocument.Parse(json))
                RejectRepeatedProperties(document.RootElement, "$");

            policy = JsonSerializer.Deserialize<RedactionPolicy>(json, ParseOptions);
        }
        catch (JsonException ex)
        {
            throw new FormatException("Redaction policy is invalid: " + ex.Message, ex);
        }

        if (policy is null)
            throw new FormatException("Redaction policy is invalid: the JSON is null.");

        policy.Check();
        return policy;
    }

    /// <summary>
    /// Rejects an unknown version, category, action or selector value, a rule that does not name
    /// exactly one selector, and two rules with the same selector. Also run by
    /// <see cref="CaptureRedactor"/>, so a policy built in code is held to the same rules.
    /// </summary>
    internal void Check()
    {
        var problems = new List<string>();

        if (Version != CurrentVersion)
            problems.Add($"version is {Version}, expected {CurrentVersion}.");
        if (SweepIgnore is null || SweepIgnore.Contains(null!))
            problems.Add("sweepIgnore is null or has a null entry.");
        if (Rules is null || Rules.Count == 0)
            problems.Add("there are no rules.");

        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < (Rules?.Count ?? 0); i++)
        {
            var rule = Rules![i];
            if (rule is null)
            {
                problems.Add($"rules[{i}] is null.");
                continue;
            }

            if (rule.Category is null || !RedactionCategories.All.Contains(rule.Category))
                problems.Add($"rules[{i}] has category '{rule.Category}'; the categories are {string.Join(", ", RedactionCategories.All)}.");
            if (rule.Action != RedactionActions.Drop && rule.Action != RedactionActions.Replace)
                problems.Add($"rules[{i}] has action '{rule.Action}'; the actions are '{RedactionActions.Drop}' and '{RedactionActions.Replace}'.");

            var selector = rule.Selector(out var problem);
            if (problem is not null)
                problems.Add($"rules[{i}] {problem}");
            else if (!seen.Add(selector!))
                problems.Add($"rules[{i}] repeats the selector of an earlier rule: {selector}.");
        }

        if (problems.Count > 0)
            throw new FormatException("Redaction policy is invalid: " + string.Join(" ", problems));
    }

    private static void RejectRepeatedProperties(JsonElement element, string path)
    {
        if (element.ValueKind == JsonValueKind.Array)
        {
            var index = 0;
            foreach (var item in element.EnumerateArray())
                RejectRepeatedProperties(item, $"{path}[{index++}]");
        }
        else if (element.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var property in element.EnumerateObject())
            {
                if (!names.Add(property.Name))
                    throw new JsonException($"duplicate property '{property.Name}' in {path}.");
                RejectRepeatedProperties(property.Value, $"{path}.{property.Name}");
            }
        }
    }
}

/// <summary>
/// One rule: a category, an action and exactly one selector — <see cref="Envelope"/>,
/// <see cref="Class"/> with <see cref="Member"/>, <see cref="NodeName"/>, <see cref="NodeGeometry"/>,
/// <see cref="ParameterKind"/> with <see cref="ParameterKey"/>, or <see cref="Text"/>.
/// </summary>
public sealed class RedactionRule
{
    internal const string AbsolutePath = "absolutePath";

    /// <summary>The name of a category that an imported or linked drawing made.</summary>
    internal const string DrawingCategory = "drawingCategory";

    /// <summary>The user in the name of that user's default 3D view.</summary>
    internal const string UserView = "userView";

    private static readonly string[] Texts = { AbsolutePath, DrawingCategory, UserView };

    /// <summary>One of <see cref="RedactionCategories"/>.</summary>
    public string? Category { get; set; }

    /// <summary>One of <see cref="RedactionActions"/>.</summary>
    public string? Action { get; set; }

    /// <summary>An envelope field. Only <c>source</c>: the others are format metadata.</summary>
    public string? Envelope { get; set; }

    /// <summary>
    /// Simple type name (<c>ProjectInfo</c>) owning <see cref="Member"/>; matched against a node's
    /// class and against the type of an object nested at any depth.
    /// </summary>
    public string? Class { get; set; }

    public string? Member { get; set; }

    /// <summary>Simple type name of nodes whose <see cref="Node.Name"/> is sensitive.</summary>
    public string? NodeName { get; set; }

    /// <summary>
    /// Simple type name of nodes whose <see cref="Node.Geometry"/> says where they are, when that is
    /// sensitive. Only dropped: geometry has no form that marks it as removed.
    /// </summary>
    public string? NodeGeometry { get; set; }

    /// <summary>One of <see cref="ParameterKinds"/>, on a node of any class.</summary>
    public string? ParameterKind { get; set; }

    /// <summary>Also matches the <c>key#n</c> form the capture gives a repeated parameter.</summary>
    public string? ParameterKey { get; set; }

    /// <summary>
    /// A text known by what it looks like or where it stands, not by its field: <c>absolutePath</c>,
    /// <c>drawingCategory</c> or <c>userView</c>.
    /// </summary>
    public string? Text { get; set; }

    /// <summary>
    /// One of <see cref="RedactionSweeps"/> when the value identifies someone or something by itself,
    /// so that it is also removed where it is repeated elsewhere in the document. Null for values
    /// that are often generic (a status, a site name): only the slot itself is redacted.
    /// </summary>
    public string? Sweep { get; set; }

    /// <summary>The selector's identity, or null and the <paramref name="problem"/> with it.</summary>
    internal string? Selector(out string? problem)
    {
        var isMember = Class is not null || Member is not null;
        var isParameter = ParameterKind is not null || ParameterKey is not null;

        var selectors = new List<string>();
        if (Envelope is not null) selectors.Add("envelope " + Envelope);
        if (isMember) selectors.Add("member " + Class + "." + Member);
        if (NodeName is not null) selectors.Add("nodeName " + NodeName);
        if (NodeGeometry is not null) selectors.Add("nodeGeometry " + NodeGeometry);
        if (isParameter) selectors.Add("parameter " + ParameterKind + " " + ParameterKey);
        if (Text is not null) selectors.Add("text " + Text);

        if (selectors.Count != 1)
            problem = "must name exactly one of envelope, class and member, nodeName, nodeGeometry, parameterKind and parameterKey, and text.";
        else if (Envelope is not null && Envelope != "source")
            problem = $"has envelope '{Envelope}'; the only envelope field is 'source'.";
        else if (isMember && (!IsSimpleName(Class) || string.IsNullOrWhiteSpace(Member)))
            problem = "needs both class, a simple type name, and member.";
        else if (NodeName is not null && !IsSimpleName(NodeName))
            problem = "needs nodeName to be a simple type name.";
        else if (NodeGeometry is not null && !IsSimpleName(NodeGeometry))
            problem = "needs nodeGeometry to be a simple type name.";
        else if (NodeGeometry is not null && Action == RedactionActions.Replace)
            problem = "has action 'replace' on a nodeGeometry selector, which can only drop.";
        else if (NodeGeometry is not null && Sweep is not null)
            problem = "has sweep on a nodeGeometry selector, which holds no text.";
        else if (isParameter && (!ParameterKinds.IsKnown(ParameterKind) || string.IsNullOrWhiteSpace(ParameterKey)))
            problem = "needs both a known parameterKind and a parameterKey.";
        else if (Text is not null && !Texts.Contains(Text))
            problem = $"has text '{Text}'; the text shapes are {string.Join(", ", Texts.Select(t => "'" + t + "'"))}.";
        else if (Text is not null && Action == RedactionActions.Drop)
            problem = "has action 'drop' on a text selector, which can only replace.";
        else if (Sweep is not null && Sweep != RedactionSweeps.Value && Sweep != RedactionSweeps.FileName)
            problem = $"has sweep '{Sweep}'; the sweeps are '{RedactionSweeps.Value}' and '{RedactionSweeps.FileName}'.";
        else if (Sweep is not null && Text is not null)
            problem = "has sweep on a text selector, which already looks everywhere.";
        else
            problem = null;

        return problem is null ? selectors[0] : null;
    }

    // A namespace-qualified name would never match, and a rule that never matches is a leak.
    private static bool IsSimpleName(string? name) => !string.IsNullOrWhiteSpace(name) && name!.IndexOf('.') < 0;
}

/// <summary>The <see cref="RedactionRule.Category"/> strings. They are written into redacted files: never rename one.</summary>
public static class RedactionCategories
{
    public const string Client = "client";
    public const string Location = "location";
    public const string Organization = "organization";
    public const string Path = "path";
    public const string Person = "person";
    public const string Project = "project";

    /// <summary>Every category, in ordinal order.</summary>
    public static IReadOnlyList<string> All { get; } = new[] { Client, Location, Organization, Path, Person, Project };
}

/// <summary>The <see cref="RedactionRule.Action"/> strings.</summary>
public static class RedactionActions
{
    /// <summary>Remove the member, parameter or geometry; null the envelope field or node name.</summary>
    public const string Drop = "drop";

    /// <summary>Put a visible mark in its place: see <see cref="CaptureRedactor.Redacted"/>.</summary>
    public const string Replace = "replace";
}

/// <summary>The <see cref="RedactionRule.Sweep"/> strings.</summary>
public static class RedactionSweeps
{
    /// <summary>Removed wherever it is the whole of another text, and cut out of the source and warnings.</summary>
    public const string Value = "value";

    /// <summary>
    /// The value is or contains a file name: removed from any text that contains it with its
    /// extension, and without one from the same node, the source and the warnings.
    /// </summary>
    public const string FileName = "fileName";
}
