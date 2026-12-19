using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;
using sRvt.Capture.Project.Descriptors;
using sRvt.Geometry;
using sRvt.Reflection;
using sRvt.Reflection.Walker;

namespace sRvt.Capture.Project;

/// <summary>
/// Captures a project document into a <see cref="DocumentCapture"/>, driven by a
/// <see cref="ScopeManifest"/> (docs/PROJECT-CAPTURE-PLAN.md, step 3). Pure read: opens no
/// transaction and changes nothing.
/// </summary>
/// <remarks>
/// <para>
/// <b>Nodes.</b> Every element a root collector yields is one node keyed by its UniqueId; every
/// category (and subcategory) is one node keyed by <see cref="CaptureContext.CategoryKey"/>; the
/// document's <see cref="Units"/> is one node keyed <see cref="UnitsKey"/>. An element or category
/// reached only by reference gets a <b>stub</b> node (class, category, name; no members or
/// parameters, and <see cref="Node.Stub"/> <c>true</c>) so that every <c>ref</c> resolves without
/// the capture growing into the whole model. Stubs are counted in the warnings.
/// </para>
/// <para>
/// <b>Geometry.</b> Every element that is not a type and has geometry gets it on its node, whatever its
/// class and whether or not a root yields it (docs/GEOMETRY-PLAN.md, step G3). One that no root yields
/// gets a node with class, category, name, geometry and one member, <see cref="Element.GetTypeId"/>,
/// encoded as the walker would. It is not walked and has no parameters.
/// <see cref="ScopeManifest.Geometry"/> turns all of this off.
/// </para>
/// <para>
/// <b>Coverage and types.</b> Every element is counted once by class, and the type table is built from
/// the finished capture (<see cref="CoverageCount"/>, <see cref="TypeTable"/>).
/// </para>
/// <para>
/// <b>Determinism.</b> Nothing in the envelope depends on time except <see cref="DocumentCapture.CapturedUtc"/>,
/// which the caller supplies. Warnings carry counts and member names, never timings.
/// </para>
/// </remarks>
public static class ProjectCapture
{
    /// <summary>Node key of the document's <see cref="Units"/> (not an element, so it has no UniqueId).</summary>
    public const string UnitsKey = "Document:Units";

    /// <summary>How many example paths a budget or error warning lists.</summary>
    private const int ExamplePaths = 20;

    /// <summary>The area of a node that is there only because the element has geometry.</summary>
    private const string GeometryArea = "geometry";

    /// <summary>Capture <paramref name="document"/> with the checked-in manifest.</summary>
    public static DocumentCapture Capture(Document document, DateTime capturedUtc) =>
        Capture(document, ScopeManifest.LoadDefault(), capturedUtc, out _, out _);

    /// <summary>
    /// Capture <paramref name="document"/> under <paramref name="manifest"/>.
    /// <paramref name="nodeAreas"/> receives each node key's scope-table area (<c>stub</c> for stubs,
    /// <c>geometry</c> for elements that are there only because they have geometry).
    /// <paramref name="rootFailures"/> receives one line per root that threw, or that yielded no
    /// nodes without being <see cref="ScopeRoot.Optional"/>; a non-empty list means the capture is
    /// incomplete and the caller must fail. Each line is also in the warnings.
    /// </summary>
    public static DocumentCapture Capture(Document document, ScopeManifest manifest, DateTime capturedUtc,
        out Dictionary<string, string> nodeAreas, out List<string> rootFailures)
    {
        if (document is null) throw new ArgumentNullException(nameof(document));
        if (manifest is null) throw new ArgumentNullException(nameof(manifest));

        var context = new CaptureContext(document);
        var walker = new ObjectWalker(BuildOptions(manifest, context));
        var omitted = new SortedSet<string>(StringComparer.Ordinal);
        var nodes = new Dictionary<string, Node>(StringComparer.Ordinal);
        var areas = new Dictionary<string, string>(StringComparer.Ordinal);
        var warnings = new List<string>();
        var failures = new List<string>();

        foreach (var root in manifest.Roots)
        {
            var area = root.Area ?? "unassigned";
            var before = nodes.Count;
            try
            {
                if (root.Source == ScopeSources.Units)
                {
                    AddNode(nodes, areas, UnitsKey, area, () => Walked(walker, document.GetUnits(), omitted,
                        typeof(Units).FullName!, null, "Units", warnings, UnitsKey));
                }
                else if (root.Source == ScopeSources.Categories)
                {
                    var settings = Held.Call(document, d => d.Settings);
                    foreach (var category in Held.Items<Category>(Held.Call(settings, s => s.Categories)))
                    {
                        AddCategory(nodes, areas, walker, category, area, omitted, warnings);
                        foreach (var sub in Held.Items<Category>(Held.Call(category, c => c.SubCategories)))
                            AddCategory(nodes, areas, walker, sub, area, omitted, warnings);
                    }
                }
                else
                {
                    foreach (var element in Collect(document, root))
                        AddElement(nodes, areas, walker, context, element, area, omitted, warnings);
                }
            }
            catch (Exception exception)
            {
                var failure = $"root {root}: failed with {exception.GetType().FullName}; {nodes.Count - before} nodes captured before the failure.";
                warnings.Add(failure);
                failures.Add(failure);
                continue;
            }

            var count = nodes.Count - before;
            warnings.Add($"root {root}: {count} nodes.");
            if (count == 0 && !root.Optional)
                failures.Add($"root {root}: 0 nodes, and the root is not optional.");
        }

        var shapes = new Dictionary<string, GeometryBlob>(StringComparer.Ordinal);
        if (manifest.Geometry)
        {
            try
            {
                AddGeometry(nodes, shapes, areas, context, warnings);
            }
            catch (Exception exception)
            {
                var failure = $"geometry: failed with {exception.GetType().FullName}; the elements after the failure have none.";
                warnings.Add(failure);
                failures.Add(failure);
            }
        }
        else
        {
            warnings.Add("geometry: off in the scope manifest.");
        }

        AddStubs(nodes, areas, context, warnings);
        AddPolicyWarnings(manifest, omitted, nodes, context, warnings);
        var coverage = ReadCoverage(document, manifest, nodes, areas, context.MethodsLeftOut, warnings);
        if (failures.Count > 0)
            warnings.Add($"root failures: {failures.Count}; the capture is incomplete.");

        nodeAreas = areas;
        rootFailures = failures;
        var capture = new DocumentCapture
        {
            Source = StableSource(document),
            RevitVersion = Held.Call(document.Application, a => a.VersionNumber),
            CapturedUtc = DateTime.SpecifyKind(capturedUtc, DateTimeKind.Utc),
            ScopeManifestHash = manifest.ComputeHash(),
            Nodes = nodes,
            Geometry = shapes,
            Coverage = coverage,
            Warnings = warnings
        };
        capture.Types = TypeTable.Build(capture, ResolveType, warnings);
        return capture;
    }

    /// <summary>
    /// Count every element, types included. Null with a warning when the document cannot be counted:
    /// the rest of the capture is complete without it.
    /// </summary>
    private static CaptureCoverage? ReadCoverage(Document document, ScopeManifest manifest, Dictionary<string, Node> nodes,
        Dictionary<string, string> areas, ICollection<string> leftOut, List<string> warnings)
    {
        try
        {
            // A collector needs a filter. These two together pass everything.
            using var notTypes = new ElementIsElementTypeFilter(true);
            using var types = new ElementIsElementTypeFilter(false);
            using var everything = new LogicalOrFilter(notTypes, types);
            using var collector = new FilteredElementCollector(document).WherePasses(everything);

            var count = new CoverageCount();
            foreach (var element in collector)
            {
                count.Add(() => element.UniqueId, () => element.GetType().FullName);
                GC.KeepAlive(element);
            }

            return count.Finish(nodes, key => areas.TryGetValue(key, out var area) && area == GeometryArea, manifest.NotCaptured, leftOut, warnings);
        }
        catch (Exception exception)
        {
            warnings.Add($"coverage: failed with {exception.GetType().FullName}; it is not recorded.");
            // The section would have listed them.
            foreach (var member in leftOut)
                warnings.Add("left out: " + member);
            return null;
        }
    }

    /// <summary>The Revit API first: almost every name is from there.</summary>
    private static Type? ResolveType(string name) =>
        typeof(Element).Assembly.GetType(name, throwOnError: false)
        ?? typeof(object).Assembly.GetType(name, throwOnError: false)
        ?? AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType(name, throwOnError: false)).FirstOrDefault(t => t is not null);

    /// <summary>
    /// The document's name, without a path or a <c>.rvt</c>/<c>.rte</c> extension: <c>Title</c>
    /// carries the extension or not depending on the Explorer "hide extensions" setting. A
    /// workshared document is named by its central model, so every user's local copy (whose file
    /// name usually carries the user's name) gives the same source.
    /// </summary>
    internal static string StableSource(Document document)
    {
        string? name = null;
        try
        {
            if (document.IsWorkshared && document.GetWorksharingCentralModelPath() is { } central)
                name = System.IO.Path.GetFileName(Held.Call(central, ModelPathUtils.ConvertModelPathToUserVisiblePath));
        }
        catch (Exception)
        {
            // A detached or otherwise central-less document is named by its title.
        }

        if (string.IsNullOrEmpty(name))
            name = document.Title;

        return StripExtension(name!);
    }

    internal static string StripExtension(string name)
    {
        foreach (var extension in new[] { ".rvt", ".rte" })
        {
            if (name.Length > extension.Length && name.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
                return name.Substring(0, name.Length - extension.Length);
        }

        return name;
    }

    internal static WalkerOptions BuildOptions(ScopeManifest manifest, CaptureContext context)
    {
        var unorderedMembers = new HashSet<string>(manifest.UnorderedMembers, StringComparer.Ordinal);
        var unorderedTypes = new HashSet<string>(manifest.UnorderedCollectionTypes, StringComparer.Ordinal);

        var options = new WalkerOptions
        {
            MaxDepth = manifest.Budget.MaxDepth,
            MaxCollectionSize = manifest.Budget.MaxCollectionSize,
            TypeResolver = (value, level) => RevitDescriptorResolver.Resolve(value, level, context),
            DeterminismDenyList = new HashSet<string>(manifest.DeterminismDenyList, StringComparer.Ordinal),
            KeptMethods = manifest.KeptMethods is null ? null : new HashSet<string>(manifest.KeptMethods.Select(k => k.Member!), StringComparer.Ordinal),
            MethodLeftOut = member => context.MethodsLeftOut.Add(member),
            IsUnorderedMember = (type, member) => unorderedMembers.Contains(type.Name + "." + member),
            IsUnorderedCollection = type => unorderedTypes.Contains(type.Name),
            NodeKey = context.NodeKey
        };
        options.Converters.Add(new RevitValueConverter(context));
        return options;
    }

    private static IEnumerable<Element> Collect(Document document, ScopeRoot root)
    {
        FilteredElementCollector collector;
        if (root.Class is not null)
        {
            var name = root.Class.Contains(".") ? root.Class : "Autodesk.Revit.DB." + root.Class;
            var type = typeof(Element).Assembly.GetType(name, throwOnError: false)
                       ?? throw new ArgumentException($"class '{root.Class}' is not a type in RevitAPI.");
            collector = new FilteredElementCollector(document).OfClass(type);
        }
        else if (root.Category is not null)
        {
            var category = (BuiltInCategory)Enum.Parse(typeof(BuiltInCategory), root.Category);
            collector = new FilteredElementCollector(document).OfCategory(category);
        }
        else
        {
            throw new ArgumentException($"root has no class, category or known source ('{root.Source}').");
        }

        // Collector order is ascending ElementId, which is stable for an unchanged document; node
        // order in the output is the canonical key sort anyway.
        foreach (var element in collector)
        {
            if (root.CategoryParent is not null && !HasParentCategory(element, root.CategoryParent))
                continue;

            yield return element;
        }

        GC.KeepAlive(collector);
    }

    /// <summary>Compared by value, not name: the manifest may spell any alias of the category.</summary>
    private static bool HasParentCategory(Element element, string parent)
    {
        var category = Held.Call(element, e => e is GraphicsStyle style ? style.GraphicsStyleCategory : e.Category);
        var parentCategory = category is null ? null : Held.Call(category, c => c.Parent);
        return parentCategory is not null &&
               CaptureContext.IdValue(Held.Call(parentCategory, c => c.Id)) == Convert.ToInt64(Enum.Parse(typeof(BuiltInCategory), parent), CultureInfo.InvariantCulture);
    }

    private static void AddNode(Dictionary<string, Node> nodes, Dictionary<string, string> areas, string key, string area, Func<Node> build)
    {
        if (nodes.ContainsKey(key))
            return;

        nodes[key] = build();
        areas[key] = area;
    }

    private static void AddCategory(Dictionary<string, Node> nodes, Dictionary<string, string> areas, ObjectWalker walker,
        Category category, string area, ISet<string> omitted, List<string> warnings)
    {
        var key = CaptureContext.CategoryKey(category);
        AddNode(nodes, areas, key, area, () => CategoryNode(walker, category, key, omitted, warnings));
        GC.KeepAlive(category);
    }

    internal static Node CategoryNode(ObjectWalker walker, Category category, string key, ISet<string> omitted, List<string> warnings)
    {
        var node = Walked(walker, category, omitted, typeof(Category).FullName!,
            CaptureContext.BuiltInCategoryName(category.Id), SafeName(() => category.Name), warnings, key);
        GC.KeepAlive(category);
        return node;
    }

    private static void AddElement(Dictionary<string, Node> nodes, Dictionary<string, string> areas, ObjectWalker walker,
        CaptureContext context, Element element, string area, ISet<string> omitted, List<string> warnings)
    {
        var key = element.UniqueId;
        AddNode(nodes, areas, key, area, () => ElementNode(walker, context, element, key, omitted, warnings, out _));
        GC.KeepAlive(element);
    }

    /// <param name="parameters">The parameter each entry was read from, in the same order.</param>
    internal static Node ElementNode(ObjectWalker walker, CaptureContext context, Element element, string key,
        ISet<string> omitted, List<string> warnings, out List<Parameter> parameters)
    {
        var node = Walked(walker, element, omitted, element.GetType().FullName!, ElementCategory(element),
            SafeName(() => element.Name), warnings, key);
        node.Parameters = ParameterReader.Read(element, context, warnings, key, out parameters);
        GC.KeepAlive(element);
        return node;
    }

    /// <summary>Read the geometry of every element that is not a type. See the remarks on this class.</summary>
    private static void AddGeometry(Dictionary<string, Node> nodes, Dictionary<string, GeometryBlob> shapes,
        Dictionary<string, string> areas, CaptureContext context, List<string> warnings)
    {
        // One reader for all of them: it tests each distinct shape once.
        var reader = new GeometryReader();
        var geometry = new GeometryNodes(nodes, shapes, warnings);
        using var collector = new FilteredElementCollector(context.Document).WhereElementIsNotElementType();
        foreach (var element in collector)
        {
            string? key = null;
            if (geometry.Add(() => key = element.UniqueId, () => ReadGeometry(reader, element, context), () => GeometryNode(element, context)))
                areas[key!] = GeometryArea;
            GC.KeepAlive(element);
        }

        warnings.Add(geometry.Summary());
    }

    private static GeometryReading ReadGeometry(GeometryReader reader, Element element, CaptureContext context)
    {
        var read = reader.Read(element);

        // The reader names a material by UniqueId. Reaching it here gives one outside the roots a stub.
        var materials = read.Node?.Shapes.SelectMany(s => s.FaceMaterials ?? new List<string?>()).Distinct() ?? Array.Empty<string?>();
        foreach (var material in materials)
        {
            if (material is not null && context.Document.GetElement(material) is { } target)
                context.NodeKey(target);
        }

        return new GeometryReading(read.Node, read.Blobs, read.Problems);
    }

    private static Node GeometryNode(Element element, CaptureContext context) => new()
    {
        Class = element.GetType().FullName,
        Category = ElementCategory(element),
        Name = SafeName(() => element.Name),
        Members = new Dictionary<string, ValueNode>(StringComparer.Ordinal)
        {
            [nameof(Element.GetTypeId)] = context.EncodeId(element.GetTypeId())
        }
    };

    private static Node Walked(ObjectWalker walker, object root, ISet<string> omitted, string className, string? category,
        string? name, List<string> warnings, string key)
    {
        var value = walker.Walk(root, omitted);
        if (value.Kind != ValueKinds.Object)
            warnings.Add($"node {key}: the root walk produced '{value.Kind}' ({value.TypeName ?? value.Reason}), not an object; members are empty.");

        return new Node
        {
            Class = className,
            Category = category,
            Name = name,
            Members = value.Members ?? new Dictionary<string, ValueNode>(StringComparer.Ordinal)
        };
    }

    private static string? ElementCategory(Element element)
    {
        try
        {
            var category = Held.Call(element, e => e.Category);
            return category is null ? null : CaptureContext.BuiltInCategoryName(Held.Call(category, c => c.Id));
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static string? SafeName(Func<string?> read)
    {
        try
        {
            return read();
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// A stub node for every element and category reached by reference but not captured as a root.
    /// Stubs are not walked, so they reach nothing new and the loop is one pass.
    /// </summary>
    private static void AddStubs(Dictionary<string, Node> nodes, Dictionary<string, string> areas, CaptureContext context,
        List<string> warnings)
    {
        var elementStubs = 0;
        var categoryStubs = 0;
        var byClass = new SortedDictionary<string, int>(StringComparer.Ordinal);

        foreach (var pair in context.ReachedElements.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            if (nodes.ContainsKey(pair.Key))
                continue;

            var element = pair.Value;
            var className = element.GetType().FullName!;
            nodes[pair.Key] = new Node { Class = className, Category = ElementCategory(element), Name = SafeName(() => element.Name), Stub = true };
            areas[pair.Key] = "stub";
            byClass[className] = byClass.TryGetValue(className, out var n) ? n + 1 : 1;
            elementStubs++;
        }

        foreach (var pair in context.ReachedCategories.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            if (nodes.ContainsKey(pair.Key))
                continue;

            var category = pair.Value;
            nodes[pair.Key] = new Node
            {
                Class = typeof(Category).FullName,
                Category = CaptureContext.BuiltInCategoryName(category.Id),
                Name = SafeName(() => category.Name),
                Stub = true
            };
            areas[pair.Key] = "stub";
            categoryStubs++;
        }

        if (elementStubs + categoryStubs == 0)
            return;

        warnings.Add($"stub nodes: {elementStubs + categoryStubs} ({elementStubs} elements, {categoryStubs} categories) reached by reference outside the roots; they are marked stub: true and carry class, category and name only.");
        foreach (var pair in byClass)
            warnings.Add($"stub nodes of class {pair.Key}: {pair.Value}.");
    }

    private static void AddPolicyWarnings(ScopeManifest manifest, SortedSet<string> omitted, Dictionary<string, Node> nodes,
        CaptureContext context, List<string> warnings)
    {
        warnings.Add($"determinism overlay: {manifest.DeterminismDenyList.Count} entries ({string.Join(", ", manifest.DeterminismDenyList)}); matching members are recorded as denied/determinism, except methods without a setter, which are left out.");
        warnings.Add($"determinism overlay, asset properties: {string.Join(", ", AssetPropertiesDescriptor.DeniedPropertyNames)} recorded as denied/determinism (a machine-local temp path of the material preview).");

        var scan = new ValueScan();
        foreach (var pair in nodes.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            foreach (var member in pair.Value.Members.OrderBy(m => m.Key, StringComparer.Ordinal))
                scan.Visit(member.Value, $"nodes['{pair.Key}'].members['{member.Key}']");

            for (var i = 0; i < pair.Value.Parameters.Count; i++)
                scan.Visit(pair.Value.Parameters[i].Value, $"nodes['{pair.Key}'].parameters[{i}].value");
        }

        warnings.Add($"budget: maxDepth {manifest.Budget.MaxDepth}, maxCollectionSize {manifest.Budget.MaxCollectionSize}; {scan.Truncated.Values.Sum()} values truncated{Counts(scan.Truncated)}.");
        foreach (var path in scan.TruncatedPaths)
            warnings.Add("truncated: " + path);

        warnings.Add($"errors: {scan.Errors.Values.Sum()} values read as error{Counts(scan.Errors)}.");
        foreach (var path in scan.ErrorPaths)
            warnings.Add("error: " + path);

        warnings.Add($"denied: {scan.Denied.Values.Sum()} values{Counts(scan.Denied)}.");

        foreach (var problem in context.SpecProblems)
            warnings.Add("units: " + problem);

        if (context.UnresolvedIds > 0)
            warnings.Add($"element ids: {context.UnresolvedIds} positive ids resolved to neither an element nor a category; written as ElementId objects with their raw value.");
        if (context.UnnamedNegativeIds > 0)
            warnings.Add($"element ids: {context.UnnamedNegativeIds} negative ids are neither a BuiltInCategory nor a BuiltInParameter; written as ElementId objects with their raw value.");

        warnings.Add($"omitted members: {omitted.Count} (global denies, and parameterless methods without a read prefix); none of them was invoked.");
        if (context.MethodsLeftOut.Count > 0)
            warnings.Add($"methods without a setter left out: {context.MethodsLeftOut.Count}; they are listed in coverage.notCaptured.");
        foreach (var member in omitted)
            warnings.Add("omitted: " + member);
    }

    private static string Counts(SortedDictionary<string, int> counts) =>
        counts.Count == 0 ? "" : " (" + string.Join(", ", counts.Select(c => c.Key + " " + c.Value.ToString(CultureInfo.InvariantCulture))) + ")";

    /// <summary>Counts truncated, error and denied values over a capture, in a fixed traversal order.</summary>
    private sealed class ValueScan
    {
        public SortedDictionary<string, int> Truncated { get; } = new(StringComparer.Ordinal);
        public SortedDictionary<string, int> Errors { get; } = new(StringComparer.Ordinal);
        public SortedDictionary<string, int> Denied { get; } = new(StringComparer.Ordinal);
        public List<string> TruncatedPaths { get; } = new();
        public List<string> ErrorPaths { get; } = new();

        public void Visit(ValueNode? value, string path)
        {
            if (value is null)
                return;

            switch (value.Kind)
            {
                case ValueKinds.Truncated:
                    Bump(Truncated, value.Reason ?? "");
                    if (TruncatedPaths.Count < ExamplePaths) TruncatedPaths.Add(path + " (" + value.Reason + ")");
                    break;
                case ValueKinds.Error:
                    Bump(Errors, value.TypeName ?? "");
                    if (ErrorPaths.Count < ExamplePaths) ErrorPaths.Add(path + " (" + value.TypeName + ")");
                    break;
                case ValueKinds.Denied:
                    Bump(Denied, value.Reason ?? "");
                    break;
            }

            if (value.Members is not null)
                foreach (var member in value.Members.OrderBy(m => m.Key, StringComparer.Ordinal))
                    Visit(member.Value, path + ".members['" + member.Key + "']");

            if (value.Items is not null)
                for (var i = 0; i < value.Items.Count; i++)
                    Visit(value.Items[i], path + ".items[" + i.ToString(CultureInfo.InvariantCulture) + "]");

            if (value.Entries is not null)
                foreach (var entry in value.Entries.OrderBy(e => e.Key, StringComparer.Ordinal))
                    Visit(entry.Value, path + ".entries['" + entry.Key + "']");
        }

        private static void Bump(SortedDictionary<string, int> counts, string key) =>
            counts[key] = counts.TryGetValue(key, out var n) ? n + 1 : 1;
    }
}
