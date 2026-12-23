using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using sRvt.Serialization;

namespace sRvt.Capture.Project;

/// <summary>
/// The declarative policy of a project capture (docs/PROJECT-CAPTURE-PLAN.md, "Roots are declared
/// by type, not by path" and "Member policy"): which roots, which members are denied for
/// determinism, which collections are unordered, and the budget. The checked-in default is the
/// embedded <c>ScopeManifest.json</c>; <c>ScopeManifest.Wide.json</c> adds every other element to it.
/// </summary>
public sealed class ScopeManifest
{
    public int Version { get; set; } = 1;

    public List<ScopeRoot> Roots { get; set; } = new List<ScopeRoot>();

    /// <summary>
    /// Determinism overlay: entries in the <see cref="sRvt.Reflection.Walker.WalkerOptions.DeterminismDenyList"/>
    /// form (<c>Member</c>, <c>Type.Member</c> or <c>Full.Type.Member</c>).
    /// </summary>
    public List<string> DeterminismDenyList { get; set; } = new List<string>();

    /// <summary><c>DeclaringTypeName.Member</c> whose collection value is unordered.</summary>
    public List<string> UnorderedMembers { get; set; } = new List<string>();

    /// <summary>Collection type names (simple <c>Type.Name</c>) that are unordered wherever reached.</summary>
    public List<string> UnorderedCollectionTypes { get; set; } = new List<string>();

    /// <summary>
    /// The methods that are recorded although their class has no setter for them, each with the reason.
    /// Any other method without one is left out (<see cref="sRvt.Reflection.Walker.WalkerOptions.KeptMethods"/>).
    /// Null, or absent from the file, records every method that reads.
    /// </summary>
    public List<KeptMethod>? KeptMethods { get; set; }

    /// <summary>
    /// Members that some objects of their class do not have a value for, each group with the check that the API
    /// offers. Without the check, each is an error at every object it does not apply to.
    /// </summary>
    public List<ConditionalMembers>? AppliesWhen { get; set; }

    /// <summary>The checks of <see cref="AppliesWhen"/> and of <see cref="KeptMethods"/>, by member.</summary>
    internal Dictionary<string, string> Checks()
    {
        var checks = (KeptMethods ?? new List<KeptMethod>()).Where(k => k.When is not null)
            .ToDictionary(k => k.Member!, k => k.When!, StringComparer.Ordinal);
        foreach (var group in AppliesWhen ?? new List<ConditionalMembers>())
        {
            foreach (var member in group.Members!)
                checks.Add(member, group.When!);
        }

        return checks;
    }

    /// <summary>
    /// The members that need an argument and whose data the capture has in another form, each with where it is.
    /// They are not listed as missing in <see cref="CaptureCoverage.NotCaptured"/>. Changes nothing else.
    /// </summary>
    public List<CapturedMember>? CapturedElsewhere { get; set; }

    public ScopeBudget Budget { get; set; } = new ScopeBudget();

    /// <summary>
    /// How much to record of the geometry of every element that has any, beside what <see cref="Roots"/>
    /// select. Full unless the manifest says otherwise.
    /// </summary>
    public GeometryLevel Geometry { get; set; } = GeometryLevel.Full;

    /// <summary>
    /// Test that each shape can be rebuilt: build every solid again from its record in Revit and compare it
    /// with the original, adding triangles where it fails. Off by default, because it reads each solid twice.
    /// Off, <see cref="CaptureScope.RebuildTested"/> is false in a capture with full geometry.
    /// </summary>
    /// <remarks>
    /// How to capture, not what: so it is not part of the file of a manifest and not in <see cref="ComputeHash"/>.
    /// A field, because the JSON of a manifest has properties only; a manifest read from JSON has it off, and one
    /// that names it is rejected. (This assembly does not use the JSON library itself, so it cannot mark a
    /// property to be left out.)
    /// </remarks>
    public bool TestRebuild;

    private bool? _revitWarnings, _viewElements, _elementOverrides, _scheduleCells;

    /// <summary>
    /// Record the warnings Revit has on the document, as <c>GetWarnings</c> of the node <c>Document</c>. True, or
    /// null for off: false becomes null, which the JSON leaves out, so a manifest without the switch, or with it
    /// off, has the hash it had before there was one. So it is with the three below.
    /// </summary>
    public bool? RevitWarnings { get => _revitWarnings; set => _revitWarnings = value == true ? true : null; }

    /// <summary>Record which elements each view shows, as <c>#elementsInView</c> of the view. Revit may have to work out the graphics of every view for it.</summary>
    public bool? ViewElements { get => _viewElements; set => _viewElements = value == true ? true : null; }

    /// <summary>Record the graphic overrides of single elements in views, as <c>GetElementOverrides</c>, and what a view hides of its own, as <c>#hiddenElements</c>.</summary>
    public bool? ElementOverrides { get => _elementOverrides; set => _elementOverrides = value == true ? true : null; }

    /// <summary>Record the texts in the cells of schedules, as <c>GetCellText</c>.</summary>
    public bool? ScheduleCells { get => _scheduleCells; set => _scheduleCells = value == true ? true : null; }

    /// <summary>The members never read. The switches decide about theirs, whatever the manifest lists.</summary>
    internal IEnumerable<string> DeniedNow()
    {
        var asked = Switched();
        return (DeniedMembers ?? new List<NotCapturedArea>()).SelectMany(g => g.Members!).Where(m => !asked.ContainsKey(m))
            .Concat(asked.Where(s => !s.Value).Select(s => s.Key));
    }

    /// <summary>The entries of <see cref="DeniedMembers"/> that a switch lifts, each with whether it is on.</summary>
    private Dictionary<string, bool> Switched() => new(StringComparer.Ordinal)
    {
        ["Document.GetWarnings"] = RevitWarnings == true,
        ["View.#elementsInView"] = ViewElements == true,
        ["View.GetElementOverrides"] = ElementOverrides == true,
        ["View.#hiddenElements"] = ElementOverrides == true,
        ["TableView.GetCellText"] = ScheduleCells == true
    };

    /// <summary>Narrows every root that collects elements, and the geometry. Null selects everything.</summary>
    public ScopeSelection? Selection { get; set; }

    /// <summary>
    /// How many levels of the elements that define the ones read to add, read in full as they are: 1 adds the types,
    /// levels, hosts, materials and systems they name, 2 what those name. <see cref="ReferenceDrill"/> has the rule,
    /// which never follows a link. Null or 0 adds none, and leaves each of them a stub.
    /// </summary>
    public int? DrillDepth { get; set; }

    /// <summary>
    /// False leaves out the members of elements, except <c>GetTypeId</c>. Null reads them. The units and categories
    /// that <see cref="Roots"/> ask for have nothing else, and keep theirs.
    /// </summary>
    public bool? Members { get; set; }

    /// <summary>False leaves out the parameters of elements. Null reads them.</summary>
    public bool? Parameters { get; set; }

    /// <summary>
    /// Members that are never read, in groups with the reason (<see cref="sRvt.Reflection.Walker.WalkerOptions.DeniedMembers"/>).
    /// A member is <c>Type.Member</c>, <c>Full.Type.Member</c>, or a name alone for every type. Those
    /// that an object of the capture has are added to <see cref="CaptureCoverage.NotCaptured"/>.
    /// </summary>
    public List<NotCapturedArea>? DeniedMembers { get; set; }

    /// <summary>The elements that the root <see cref="ScopeSources.Elements"/> passes over. A reference to one still gives it a stub.</summary>
    public List<ExcludedElements>? Excluded { get; set; }

    /// <summary>What a capture can never hold, and why. Copied to <see cref="CaptureCoverage.NotCaptured"/>.</summary>
    public List<NotCapturedArea> NotCaptured { get; set; } = new List<NotCapturedArea>();

    /// <summary>The checked-in manifest, embedded in this assembly.</summary>
    public static ScopeManifest LoadDefault() => Parse(Embedded("ScopeManifest.json"));

    /// <summary>
    /// The default manifest with every other element of the document. <c>ScopeManifest.Wide.json</c> holds
    /// only what it adds, so the two cannot drift apart: its lists are appended, its other values replace.
    /// </summary>
    public static ScopeManifest LoadWide() =>
        Parse(JsonText.Extend(Embedded("ScopeManifest.json"), Embedded("ScopeManifest.Wide.json")));

    private static string Embedded(string name)
    {
        using var stream = typeof(ScopeManifest).Assembly.GetManifestResourceStream("sRvt.Capture.Project." + name)
                           ?? throw new InvalidOperationException(name + " is not embedded.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    /// <summary>What a capture under this manifest says of itself.</summary>
    internal CaptureScope ToScope() => new()
    {
        AllElements = Roots.Any(r => r.Source == ScopeSources.Elements),
        Geometry = GeometryLevels.Name(Geometry),
        // Absent means tested, as in every capture before the field. A summary has no faces to test.
        RebuildTested = Geometry == GeometryLevel.Full && !TestRebuild ? false : null,
        Selection = Selection,
        DrillDepth = DrillDepth > 0 ? DrillDepth : null,
        Members = Members == false ? false : null,
        Parameters = Parameters == false ? false : null,
        RevitWarnings = RevitWarnings,
        ViewElements = ViewElements,
        ElementOverrides = ElementOverrides,
        ScheduleCells = ScheduleCells
    };

    /// <summary>A class as this manifest may write it: a name in <c>Autodesk.Revit.DB</c>, or a full name.</summary>
    internal static string FullClassName(string name) => name.Contains(".") ? name : "Autodesk.Revit.DB." + name;

    /// <summary>
    /// Read a manifest, rejecting unknown properties, roots that do not name exactly one of
    /// <c>class</c>, <c>category</c> or <c>source</c>, a selection that selects nothing, and entries of
    /// <c>notCaptured</c>, <c>keptMethods</c>, <c>capturedElsewhere</c>, <c>deniedMembers</c> or
    /// <c>excluded</c> without a name of their own and a reason. Throws <see cref="FormatException"/>.
    /// </summary>
    public static ScopeManifest Parse(string json)
    {
        if (json is null) throw new ArgumentNullException(nameof(json));

        // Strict, because a misspelled categoryParent would otherwise widen its root without a word.
        var manifest = JsonText.ParseStrict<ScopeManifest>(json, "Scope manifest");

        var problems = new List<string>();
        for (var i = 0; i < manifest.Roots.Count; i++)
        {
            var root = manifest.Roots[i];
            if (root is null)
            {
                problems.Add($"roots[{i}] is null.");
                continue;
            }

            var selectors = new List<string>();
            if (root.Class is not null) selectors.Add("class");
            if (root.Category is not null) selectors.Add("category");
            if (root.Source is not null) selectors.Add("source");

            if (selectors.Count != 1)
                problems.Add($"roots[{i}] names {(selectors.Count == 0 ? "none" : string.Join(", ", selectors))} of class, category and source; exactly one is required.");
            else if (root.Source is not null && !ScopeSources.All.Contains(root.Source))
                problems.Add($"roots[{i}] has source '{root.Source}'; the sources are '{string.Join("', '", ScopeSources.All)}'.");
            else if (root.Source is not null && root.CategoryParent is not null)
                problems.Add($"roots[{i}] has categoryParent on a source root, which does not use it.");
        }

        var areas = new HashSet<string>(StringComparer.Ordinal);
        if (manifest.NotCaptured is null)
            problems.Add("notCaptured is null.");
        CheckAreas("notCaptured", manifest.NotCaptured, e => e.Area, e => e.Reason, areas, problems);
        CheckAreas("excluded", manifest.Excluded, e => e.Area, e => e.Reason, areas, problems);
        CheckAreas("deniedMembers", manifest.DeniedMembers, e => e.Area, e => e.Reason, areas, problems);

        for (var i = 0; i < (manifest.Excluded?.Count ?? 0); i++)
        {
            if (manifest.Excluded![i] is { } entry && string.IsNullOrWhiteSpace(entry.Class))
                problems.Add($"excluded[{i}] has no class.");
        }

        var denied = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < (manifest.DeniedMembers?.Count ?? 0); i++)
        {
            if (manifest.DeniedMembers![i] is not { } entry) continue;

            if (entry.Members is not { Count: > 0 }) problems.Add($"deniedMembers[{i}] has no members.");
            foreach (var member in entry.Members ?? new List<string>())
            {
                if (string.IsNullOrWhiteSpace(member)) problems.Add($"deniedMembers[{i}] has a member without a name.");
                else if (!denied.Add(member)) problems.Add($"deniedMembers[{i}] repeats member '{member}'.");
            }
        }

        if (manifest.DrillDepth < 0)
            problems.Add("drillDepth is below 0.");
        problems.AddRange(manifest.Selection?.Problems() ?? Array.Empty<string>());

        CheckMembers("keptMethods", manifest.KeptMethods, e => e.Member, e => e.Reason, problems);
        if (manifest.KeptMethods?.Exists(k => k?.When is { } when && !IsCheck(when)) == true)
            problems.Add("keptMethods has an entry whose when is empty or has an alternative without a name.");
        CheckConditions(manifest, problems);
        CheckMembers("capturedElsewhere", manifest.CapturedElsewhere, e => e.Member, e => e.Reason, problems);

        if (problems.Count > 0)
            throw new FormatException("Scope manifest is invalid: " + string.Join(" ", problems));

        return manifest;
    }

    private static void CheckConditions(ScopeManifest manifest, List<string> problems)
    {
        var members = new HashSet<string>((manifest.KeptMethods ?? new List<KeptMethod>()).Where(k => k?.When is not null && k.Member is not null)
            .Select(k => k.Member!), StringComparer.Ordinal);
        for (var i = 0; i < (manifest.AppliesWhen?.Count ?? 0); i++)
        {
            if (manifest.AppliesWhen![i] is not { } entry)
            {
                problems.Add($"appliesWhen[{i}] is null.");
                continue;
            }

            if (entry.When is null || !IsCheck(entry.When)) problems.Add($"appliesWhen[{i}] has no when, or one with an alternative without a name.");
            if (string.IsNullOrWhiteSpace(entry.Reason)) problems.Add($"appliesWhen[{i}] has no reason.");
            if (entry.Members is not { Count: > 0 }) problems.Add($"appliesWhen[{i}] has no members.");
            foreach (var member in entry.Members ?? new List<string>())
            {
                if (member is null || member.IndexOf('.') <= 0) problems.Add($"appliesWhen[{i}] has a member that is not of the form Type.Member.");
                else if (!members.Add(member)) problems.Add($"appliesWhen[{i}] gives '{member}' a second check.");
            }
        }
    }

    /// <summary>One or more names between bars, each with at most one <c>!</c> before it.</summary>
    private static bool IsCheck(string when) => when.Split('|').All(part =>
    {
        var name = part.Trim();
        if (name.StartsWith("!", StringComparison.Ordinal)) name = name.Substring(1);
        return name.Length > 0 && name.All(c => char.IsLetterOrDigit(c) || c == '_');
    });

    private static void CheckAreas<T>(string list, List<T>? entries, Func<T, string?> area, Func<T, string?> reason,
        ISet<string> areas, List<string> problems) where T : class
    {
        for (var i = 0; i < (entries?.Count ?? 0); i++)
        {
            if (entries![i] is not { } entry)
            {
                problems.Add($"{list}[{i}] is null.");
                continue;
            }

            if (string.IsNullOrWhiteSpace(area(entry))) problems.Add($"{list}[{i}] has no area.");
            else if (!areas.Add(area(entry)!)) problems.Add($"{list}[{i}] repeats area '{area(entry)}'.");
            if (string.IsNullOrWhiteSpace(reason(entry))) problems.Add($"{list}[{i}] has no reason.");
        }
    }

    private static void CheckMembers<T>(string list, List<T>? entries, Func<T, string?> name, Func<T, string?> reason,
        List<string> problems) where T : class
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < (entries?.Count ?? 0); i++)
        {
            if (entries![i] is not { } entry)
            {
                problems.Add($"{list}[{i}] is null.");
                continue;
            }

            if (name(entry) is not { } member || member.IndexOf('.') <= 0) problems.Add($"{list}[{i}] has no member of the form Type.Member.");
            else if (!names.Add(member)) problems.Add($"{list}[{i}] repeats member '{member}'.");
            if (string.IsNullOrWhiteSpace(reason(entry))) problems.Add($"{list}[{i}] has no reason.");
        }
    }

    /// <summary>Lowercase hex sha256 of this manifest's canonical JSON.</summary>
    public string ComputeHash()
    {
        var bytes = Encoding.UTF8.GetBytes(CanonicalJson.Serialize(this));
        using var sha = SHA256.Create();
        var hash = sha.ComputeHash(bytes);
        var text = new StringBuilder(hash.Length * 2);
        foreach (var b in hash)
            text.Append(b.ToString("x2", System.Globalization.CultureInfo.InvariantCulture));
        return text.ToString();
    }
}

/// <summary>
/// One root: exactly one of <see cref="Class"/> (a <c>FilteredElementCollector.OfClass</c> type,
/// simple name in <c>Autodesk.Revit.DB</c> or a full name), <see cref="Category"/> (a
/// <c>BuiltInCategory</c> member name) or <see cref="Source"/> (one of <see cref="ScopeSources"/>).
/// </summary>
public sealed class ScopeRoot
{
    /// <summary>The scope-table row this root belongs to, for reporting.</summary>
    public string? Area { get; set; }

    public string? Class { get; set; }

    public string? Category { get; set; }

    public string? Source { get; set; }

    /// <summary>Optional: keep only elements whose category's parent is this <c>BuiltInCategory</c>.</summary>
    public string? CategoryParent { get; set; }

    /// <summary>
    /// A root that may legitimately yield no nodes (a project need not have global parameters or
    /// selection filters). A root that is not optional and yields none fails the capture, as does
    /// any root that throws, optional or not.
    /// </summary>
    public bool Optional { get; set; }

    public override string ToString() =>
        (Class is not null ? "class " + Class + (CategoryParent is null ? "" : " under " + CategoryParent)
         : Category is not null ? "category " + Category
         : "source " + Source)
        + (Optional ? " (optional)" : "");
}

/// <summary>One entry of <see cref="ScopeManifest.KeptMethods"/>.</summary>
public sealed class KeptMethod
{
    /// <summary><c>Type.Member</c> or <c>Full.Type.Member</c>, of the class that declares the method.</summary>
    public string? Member { get; set; }

    /// <summary>
    /// For a method that throws for some objects: the property or method of the same object, such as
    /// <c>IsRebarShapeDriven</c>, that says whether it applies (<see cref="sRvt.Reflection.Walker.WalkerOptions.AppliesWhen"/>).
    /// Null reads it always.
    /// </summary>
    public string? When { get; set; }

    public string? Reason { get; set; }
}

/// <summary>One entry of <see cref="ScopeManifest.AppliesWhen"/>: members of one class that share a check.</summary>
public sealed class ConditionalMembers
{
    /// <summary>Each <c>Type.Member</c> or <c>Full.Type.Member</c>, of the class that declares it: properties or methods.</summary>
    public List<string>? Members { get; set; }

    /// <summary>
    /// The property or parameterless method of the same object that says whether they apply. <c>!UseDefault</c> applies
    /// where it is false, and <c>IsBound|IsCyclic</c> where one of the two is true.
    /// </summary>
    public string? When { get; set; }

    public string? Reason { get; set; }
}

/// <summary>One entry of <see cref="ScopeManifest.CapturedElsewhere"/>.</summary>
public sealed class CapturedMember
{
    /// <summary><c>Type.Member</c> or <c>Full.Type.Member</c>, of the class that declares the member.</summary>
    public string? Member { get; set; }

    /// <summary>Where the capture has it.</summary>
    public string? Reason { get; set; }

    /// <summary>The capture has it only if the manifest reads geometry (<see cref="ScopeManifest.Geometry"/>).</summary>
    public bool OnlyWithGeometry { get; set; }

    /// <param name="member">As the walker reports it: <c>Namespace.Type.Member</c>.</param>
    internal bool Names(string member) =>
        member == Member || member.EndsWith("." + Member, StringComparison.Ordinal);
}

public sealed class ScopeBudget
{
    public int MaxDepth { get; set; } = 8;

    public int MaxCollectionSize { get; set; } = 1000;
}

/// <summary>Elements that are not read, and why. They become an area of <see cref="CaptureCoverage.NotCaptured"/>.</summary>
public sealed class ExcludedElements
{
    public string? Area { get; set; }

    /// <summary>The class itself, not those derived from it: a name in <c>Autodesk.Revit.DB</c> or a full name.</summary>
    public string? Class { get; set; }

    /// <summary>Only those of the class that have no category.</summary>
    public bool WithoutCategory { get; set; }

    public string? Reason { get; set; }

    internal bool Matches(string className, Func<bool> hasCategory) =>
        ScopeManifest.FullClassName(Class!) == className && !(WithoutCategory && hasCategory());
}

/// <summary>Names of the root sources.</summary>
public static class ScopeSources
{
    public const string Units = "units";
    public const string Categories = "categories";

    /// <summary>The document itself, as one node.</summary>
    public const string Document = "document";

    /// <summary>The user worksets, a node each. A document that is not workshared has none.</summary>
    public const string Worksets = "worksets";

    /// <summary>Every element, types included, that no root before this one yielded.</summary>
    public const string Elements = "elements";

    internal static readonly IReadOnlyList<string> All = new[] { Units, Categories, Document, Worksets, Elements };

    /// <summary>Whether a selection of elements leaves the root as it is.</summary>
    internal static bool IsOutsideSelection(string? source) => source is Units or Categories or Document or Worksets;
}
