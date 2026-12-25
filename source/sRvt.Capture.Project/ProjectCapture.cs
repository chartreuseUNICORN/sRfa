using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading;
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
/// document's <see cref="Units"/> is one node keyed <see cref="UnitsKey"/>, the document itself is one node keyed
/// <see cref="DocumentRecord.Key"/>, and each user workset is one (<see cref="DocumentRecord"/>). An element or category
/// reached only by reference gets a <b>stub</b> node (class, category, name; no members or
/// parameters, and <see cref="Node.Stub"/> <c>true</c>) so that every <c>ref</c> resolves without
/// the capture growing into the whole model. Stubs are counted in the warnings.
/// </para>
/// <para>
/// <b>Geometry.</b> Every element that is not a type and has geometry gets it on its node, whatever its
/// class and whether or not a root yields it (docs/GEOMETRY-PLAN.md, step G3). One that no root yields
/// gets a node with class, category, name, geometry and one member, <see cref="Element.GetTypeId"/>,
/// encoded as the walker would. It is not walked and has no parameters.
/// <see cref="ScopeManifest.Geometry"/> turns all of this off, or leaves out the shapes themselves.
/// </para>
/// <para>
/// <b>Every element.</b> The root <see cref="ScopeSources.Elements"/> gives each element that no root
/// before it yielded a node of its own, types included, except <see cref="ScopeManifest.Excluded"/>.
/// <see cref="ScopeManifest.Selection"/> narrows this root, the class and category roots, and the geometry.
/// <see cref="ScopeManifest.DrillDepth"/> then adds the elements that define those that were read.
/// </para>
/// <para>
/// <b>Coverage and types.</b> Every element is counted once by class, and the type table is built from
/// the finished capture (<see cref="CoverageCount"/>, <see cref="TypeTable"/>).
/// </para>
/// <para>
/// <b>Determinism.</b> Nothing in the envelope depends on time except <see cref="DocumentCapture.CapturedUtc"/>,
/// which the caller supplies. Warnings carry counts and member names, never timings.
/// </para>
/// <para>
/// <b>Finalizers.</b> Between elements a capture may wait briefly so that blocked finalizers can run
/// (<see cref="FinalizerWait"/>). COM calls and sent messages of other threads, and window painting, can run on this one during such a wait.
/// </para>
/// </remarks>
public static class ProjectCapture
{
    /// <summary>Node key of the document's <see cref="Units"/> (not an element, so it has no UniqueId).</summary>
    public const string UnitsKey = "Document:Units";

    /// <summary>How many example paths a budget or error warning lists.</summary>
    private const int ExamplePaths = 20;

    /// <summary>The area of a node that is there only because the element has geometry.</summary>
    internal const string GeometryArea = "geometry";

    internal const string StubArea = "stub";

    /// <summary>The area of an element that <see cref="ScopeManifest.DrillDepth"/> added.</summary>
    internal const string DrillArea = "drill";

    /// <summary>How many elements that could not be read are named.</summary>
    private const int NamedFailures = 20;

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
    /// <param name="document">The document to read.</param>
    /// <param name="manifest">What to read.</param>
    /// <param name="capturedUtc">The time to record.</param>
    /// <param name="nodeAreas">See above.</param>
    /// <param name="rootFailures">See above.</param>
    /// <param name="cancellation">Checked between elements and between members. One call into Revit is never interrupted.</param>
    /// <exception cref="OperationCanceledException">The capture was stopped, and there is none.</exception>
    public static DocumentCapture Capture(Document document, ScopeManifest manifest, DateTime capturedUtc,
        out Dictionary<string, string> nodeAreas, out List<string> rootFailures, CancellationToken cancellation = default) =>
        Capture(document, manifest, capturedUtc, null, out nodeAreas, out rootFailures, cancellation);

    /// <summary>As the overload without <paramref name="timings"/>, which receives how long each part took. Null measures nothing.</summary>
    public static DocumentCapture Capture(Document document, ScopeManifest manifest, DateTime capturedUtc, CaptureTimings? timings,
        out Dictionary<string, string> nodeAreas, out List<string> rootFailures, CancellationToken cancellation = default)
    {
        using var capture = Capture(document, manifest, capturedUtc, NodeSpool.InMemory(), timings, out nodeAreas, out rootFailures, cancellation);
        return capture.ToCapture();
    }

    /// <summary>
    /// As the overload that returns a <see cref="DocumentCapture"/>, with the nodes and shapes put into <paramref name="nodes"/> as
    /// they are read. With a spool on disk the capture does not hold them, only their keys.
    /// </summary>
    /// <param name="document">The document to read.</param>
    /// <param name="manifest">What to read.</param>
    /// <param name="capturedUtc">The time to record.</param>
    /// <param name="nodes">An empty spool, which the result disposes; and so does a capture that throws.</param>
    /// <param name="timings">How long each part took. Null measures nothing.</param>
    /// <param name="nodeAreas">As for the other overload.</param>
    /// <param name="rootFailures">As for the other overload.</param>
    /// <param name="cancellation">As for the other overload.</param>
    /// <exception cref="OperationCanceledException">The capture was stopped, and there is none.</exception>
    public static SpooledCapture Capture(Document document, ScopeManifest manifest, DateTime capturedUtc, NodeSpool nodes,
        CaptureTimings? timings, out Dictionary<string, string> nodeAreas, out List<string> rootFailures, CancellationToken cancellation = default)
    {
        if (nodes is null) throw new ArgumentNullException(nameof(nodes));
        try
        {
            return CaptureInto(document, manifest, capturedUtc, nodes, timings, out nodeAreas, out rootFailures, cancellation);
        }
        catch
        {
            nodes.Dispose();
            throw;
        }
    }

    private static SpooledCapture CaptureInto(Document document, ScopeManifest manifest, DateTime capturedUtc, NodeSpool nodes,
        CaptureTimings? timings, out Dictionary<string, string> nodeAreas, out List<string> rootFailures, CancellationToken cancellation)
    {
        if (document is null) throw new ArgumentNullException(nameof(document));
        if (manifest is null) throw new ArgumentNullException(nameof(manifest));
        if (nodes.Count > 0 || nodes.ShapeCount > 0) throw new ArgumentException("The spool must be empty.", nameof(nodes));

        var context = new CaptureContext(document)
        {
            DoubleZeroed = timings is null ? null : timings.DoubleZeroed,
            Drill = manifest.DrillDepth is > 0 and var depth ? new ReferenceDrill(depth) : null
        };
        var options = BuildOptions(manifest, context);
        options.Cancellation = cancellation;
        if (timings is not null)
        {
            options.MemberRead = timings.Member;
            timings.Elements = Count(document, manifest.Geometry != GeometryLevel.None, out var withGeometry);
            timings.GeometryElements = withGeometry;
        }

        var finalizers = new FinalizerWait();
        if (timings is not null)
            timings.Finalizers = finalizers;

        var walker = new ObjectWalker(options);
        var omitted = new SortedSet<string>(StringComparer.Ordinal);
        var areas = new Dictionary<string, string>(StringComparer.Ordinal);
        var warnings = new List<string>();
        var failures = new List<string>();

        var start = Stopwatch.GetTimestamp();
        var selection = ReadSelection(document, manifest, failures);
        if (selection is not null)
            timings?.Area("selection", Stopwatch.GetTimestamp() - start);
        warnings.AddRange(failures);

        foreach (var root in manifest.Roots)
        {
            cancellation.ThrowIfCancellationRequested();
            var area = root.Area ?? "unassigned";
            var before = nodes.Count;
            start = Stopwatch.GetTimestamp();
            try
            {
                if (root.Source == ScopeSources.Units)
                {
                    AddNode(nodes, areas, UnitsKey, area, () => Walked(walker, document.GetUnits(), omitted,
                        typeof(Units).FullName!, null, "Units", warnings, UnitsKey));
                }
                else if (root.Source == ScopeSources.Document)
                {
                    AddNode(nodes, areas, DocumentRecord.Key, area, () => Walked(walker, document, omitted,
                        typeof(Document).FullName!, null, StableSource(document), warnings, DocumentRecord.Key));
                }
                else if (root.Source == ScopeSources.Worksets)
                {
                    foreach (var workset in DocumentRecord.Worksets(document))
                    {
                        var key = DocumentRecord.WorksetKey(workset);
                        AddNode(nodes, areas, key, area, () => Walked(walker, workset, omitted,
                            typeof(Workset).FullName!, null, SafeName(() => workset.Name), warnings, key));
                    }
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
                else if (root.Source == ScopeSources.Elements)
                {
                    AddElements(Everything(document), nodes, areas, walker, context, manifest, selection, area, omitted, warnings, failures, timings, finalizers, cancellation);
                }
                else
                {
                    foreach (var element in Collect(document, root))
                    {
                        cancellation.ThrowIfCancellationRequested();
                        finalizers.IfDue();
                        if (IsSelected(selection, element))
                            AddElement(nodes, areas, walker, context, manifest, element, area, omitted, warnings, timings);
                    }
                }
            }
            catch (Exception exception) when (!CaptureLimit.EndsCapture(exception, cancellation))
            {
                var failure = $"root {root}: failed with {exception.GetType().FullName}; {nodes.Count - before} nodes captured before the failure.";
                warnings.Add(failure);
                failures.Add(failure);
                continue;
            }
            finally
            {
                timings?.Area(area + ": " + root, Stopwatch.GetTimestamp() - start);
            }

            var count = nodes.Count - before;
            warnings.Add($"root {root}: {count} nodes.");
            // A selection may leave any root of elements without one.
            if (count == 0 && !root.Optional && (selection is null || ScopeSources.IsOutsideSelection(root.Source)))
                failures.Add($"root {root}: 0 nodes, and the root is not optional.");
        }

        Drill();
        if (manifest.Geometry != GeometryLevel.None)
        {
            using var geometryTime = timings?.Measure(CaptureTimings.GeometryArea);
            try
            {
                AddGeometry(nodes, areas, context, selection, manifest.Geometry == GeometryLevel.Summary, manifest.TestRebuild,
                    warnings, timings, finalizers, cancellation);
            }
            catch (Exception exception) when (!CaptureLimit.EndsCapture(exception, cancellation))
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

        // The materials of the faces. They have no geometry of their own.
        Drill();
        if (context.Drill is not null)
            warnings.Add($"drill: {areas.Values.Count(a => a == DrillArea)} elements added in at most {manifest.DrillDepth} levels, because others are defined by them.");

        cancellation.ThrowIfCancellationRequested();
        using var restTime = timings?.Measure("stubs, coverage and types");
        AddStubs(nodes, areas, context, warnings);
        var uses = TypeUses.Empty();
        AddPolicyWarnings(manifest, omitted, nodes, uses, context, warnings);
        var coverage = ReadCoverage(document, manifest, nodes, areas, context, warnings, finalizers, cancellation);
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
            Nodes = new Dictionary<string, Node>(StringComparer.Ordinal),
            Geometry = new Dictionary<string, GeometryBlob>(StringComparer.Ordinal),
            Coverage = coverage,
            Scope = manifest.ToScope(),
            Warnings = warnings
        };

        // The nodes were added to the uses as the policy warnings read them; the shapes are final only now. One at
        // a time, as they may be on disk. Not as they are recorded: a later shape can take the place of one with its key,
        // and the key covers the name of an enum value but not the enum, which the types name.
        foreach (var key in nodes.ShapeKeys)
        {
            if (nodes.Shape(key) is { } shape)
                uses.AddShape(shape);
        }

        capture.Types = TypeTable.Build(uses, ResolveType, warnings);
        return new SpooledCapture(capture, nodes);

        // One that is read already is passed over, and a key that is not an element of this document gives none.
        void Drill()
        {
            using var time = context.Drill is null ? null : timings?.Measure(DrillArea);
            while (context.Drill?.Next() is { Count: > 0 } keys)
            {
                var elements = keys
                    .Where(k => context.ReachedElements.TryGetValue(k, out var stub) && !LinkReference.IsLink(stub.Class))
                    .Select(k => document.GetElement(k)).Where(e => e is not null);
                AddElements(elements, nodes, areas, walker, context, manifest, null, DrillArea, omitted, warnings, failures, timings, finalizers, cancellation);
            }
        }
    }

    /// <summary>
    /// Count every element, types included. Null with a warning when the document cannot be counted:
    /// the rest of the capture is complete without it.
    /// </summary>
    private static CaptureCoverage? ReadCoverage(Document document, ScopeManifest manifest, NodeSpool nodes,
        Dictionary<string, string> areas, CaptureContext context, List<string> warnings, FinalizerWait finalizers,
        CancellationToken cancellation)
    {
        var leftOut = context.MethodsLeftOut;
        var notCaptured = CoverageCount.Areas(manifest, context.MembersDenied, context.NotOpened.Keys);
        CoverageCount.AddSkipped(notCaptured, manifest, context.MembersSkipped, leftOut);
        try
        {
            var count = new CoverageCount();
            foreach (var element in Everything(document))
            {
                cancellation.ThrowIfCancellationRequested();
                finalizers.IfDue();
                count.Add(() => element.UniqueId, () => element.GetType().FullName);
                GC.KeepAlive(element);
            }

            return count.Finish(nodes.Outlines(), key => areas.TryGetValue(key, out var area) && area == GeometryArea, notCaptured, leftOut, warnings);
        }
        catch (Exception exception) when (!CaptureLimit.EndsCapture(exception, cancellation))
        {
            warnings.Add($"coverage: failed with {exception.GetType().FullName}; it is not recorded.");
            // The section would have listed them.
            foreach (var member in leftOut.Concat(notCaptured.SelectMany(a => a.Members ?? new List<string>())))
                warnings.Add("left out: " + member);
            return null;
        }
    }

    /// <param name="document">The document.</param>
    /// <param name="geometry">Whether geometry is read at all.</param>
    /// <param name="withGeometry">The elements that are asked for it.</param>
    internal static int Count(Document document, bool geometry, out int withGeometry)
    {
        using var notTypes = new FilteredElementCollector(document).WhereElementIsNotElementType();
        using var types = new FilteredElementCollector(document).WhereElementIsElementType();
        var count = notTypes.GetElementCount();
        withGeometry = geometry ? count : 0;
        return count + types.GetElementCount();
    }

    /// <summary>How many elements the document has, types included: what <see cref="CaptureLimit.ForElements"/> takes.</summary>
    public static int CountElements(Document document) => Count(document, geometry: false, out _);

    /// <summary>Every element of the document, types included, by ascending id.</summary>
    internal static IEnumerable<Element> Everything(Document document)
    {
        // A collector needs a filter. These two together pass everything.
        using var notTypes = new ElementIsElementTypeFilter(true);
        using var types = new ElementIsElementTypeFilter(false);
        using var everything = new LogicalOrFilter(notTypes, types);
        using var collector = new FilteredElementCollector(document).WherePasses(everything);
        foreach (var element in collector)
            yield return element;
    }

    /// <summary>
    /// Those of the elements that have no node yet. One that cannot be read does not stop the rest:
    /// it has no node, and is a failure.
    /// </summary>
    private static void AddElements(IEnumerable<Element> elements, NodeSpool nodes, Dictionary<string, string> areas, ObjectWalker walker,
        CaptureContext context, ScopeManifest manifest, ElementSelection? selection, string area, ISet<string> omitted,
        List<string> warnings, List<string> failures, CaptureTimings? timings, FinalizerWait finalizers, CancellationToken cancellation)
    {
        var excluded = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var failed = 0;
        foreach (var element in elements)
        {
            cancellation.ThrowIfCancellationRequested();
            finalizers.IfDue();
            try
            {
                if (nodes.Contains(element.UniqueId) || !IsSelected(selection, element))
                    continue;

                var className = element.GetType().FullName!;
                var rule = manifest.Excluded?.Find(e => e.Matches(className, () => Held.Call(element, x => x.Category) is not null));
                if (rule is not null)
                {
                    excluded[rule.Area!] = excluded.TryGetValue(rule.Area!, out var n) ? n + 1 : 1;
                    continue;
                }

                AddElement(nodes, areas, walker, context, manifest, element, area, omitted, warnings, timings);
            }
            catch (Exception exception) when (!CaptureLimit.EndsCapture(exception, cancellation))
            {
                if (++failed > NamedFailures)
                    continue;

                var failure = $"element {SafeName(() => element.UniqueId)} ({element.GetType().FullName}): not read, {exception.GetType().FullName}.";
                warnings.Add(failure);
                failures.Add(failure);
            }
            finally
            {
                GC.KeepAlive(element);
            }
        }

        foreach (var pair in excluded)
            warnings.Add($"excluded: {pair.Value} elements, {pair.Key}.");
        if (failed > NamedFailures)
        {
            var failure = $"elements: {failed} were not read; the first {NamedFailures} are named.";
            warnings.Add(failure);
            failures.Add(failure);
        }
    }

    /// <summary>
    /// Null when the manifest has none. A name that the API or the document does not have is a failure,
    /// and matches nothing.
    /// </summary>
    private static ElementSelection? ReadSelection(Document document, ScopeManifest manifest, List<string> failures)
    {
        if (manifest.Selection is not { } selection)
            return null;

        foreach (var name in selection.Classes ?? new List<string>())
        {
            if (!ElementSelection.IsElementClass(typeof(Element).Assembly.GetType(ScopeManifest.FullClassName(name), throwOnError: false), typeof(Element)))
                failures.Add($"selection: '{name}' is not a class of element in RevitAPI.");
        }

        foreach (var id in selection.UniqueIds ?? new List<string>())
        {
            if (document.GetElement(id) is null)
                failures.Add($"selection: the document has no element '{id}'.");
        }

        return new ElementSelection(selection, Category, () => (selection.Views ?? new List<string>()).SelectMany(InView).ToList());

        string Category(string name)
        {
            if (ElementSelection.IsCategoryName<BuiltInCategory>(name))
            {
                var category = (BuiltInCategory)Enum.Parse(typeof(BuiltInCategory), name);
                // False for the obsolete ones, which no element has.
                if (Autodesk.Revit.DB.Category.IsBuiltInCategoryValid(category))
                    return EnumNames.Canonical(category);
            }

            failures.Add($"selection: '{name}' is not the name of a category.");
            return name;
        }

        List<string> InView(string id)
        {
            var shown = new List<string>();
            if (document.GetElement(id) is not View view)
            {
                failures.Add($"selection: the document has no view '{id}'.");
            }
            else if (!FilteredElementCollector.IsViewValidForElementIteration(document, view.Id))
            {
                failures.Add($"selection: the view '{id}' cannot say what it shows.");
            }
            else
            {
                using var collector = new FilteredElementCollector(document, view.Id);
                foreach (var element in collector)
                    shown.Add(Held.Call(element, e => e.UniqueId));
            }

            return shown;
        }
    }

    private static bool IsSelected(ElementSelection? selection, Element element) =>
        selection is null || selection.Contains(Held.Call(element, e => e.UniqueId), element.GetType(), () => ElementCategory(element));

    /// <summary>The Revit API first: almost every name is from there.</summary>
    private static Type? ResolveType(string name) =>
        typeof(Element).Assembly.GetType(name, throwOnError: false)
        ?? typeof(object).Assembly.GetType(name, throwOnError: false)
        ?? AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType(name, throwOnError: false)).FirstOrDefault(t => t is not null);

    /// <summary>
    /// The document's name, without a path or a <c>.rvt</c>/<c>.rte</c> extension: <c>Title</c>
    /// carries the extension or not depending on the Explorer "hide extensions" setting. A
    /// workshared document is named by its central model, so every user's local copy (whose file
    /// name usually carries the user's name) gives the same source. One opened detached has no central model, and its
    /// title is that of the file with <c>_detached</c> added, which is taken off again.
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
            // A document without a central model is named by its title.
        }

        if (!string.IsNullOrEmpty(name))
            return StripExtension(name!);

        name = StripExtension(document.Title);
        const string detached = "_detached";
        return document.IsDetached && name.Length > detached.Length && name.EndsWith(detached, StringComparison.OrdinalIgnoreCase)
            ? name.Substring(0, name.Length - detached.Length)
            : name;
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
            TypeResolver = (value, level) => LinkedIdDescriptor.For(value, level, context) ?? RevitDescriptorResolver.Resolve(value, level, context),
            DeterminismDenyList = new HashSet<string>(manifest.DeterminismDenyList, StringComparer.Ordinal),
            AppliesWhen = manifest.Checks(),
            KeptMethods = manifest.KeptMethods is null ? null : new HashSet<string>(manifest.KeptMethods.Select(k => k.Member!), StringComparer.Ordinal),
            MethodLeftOut = member => context.MethodsLeftOut.Add(member),
            MemberSkipped = member => context.MembersSkipped.Add(member),
            DeniedMembers = new HashSet<string>(manifest.DeniedNow(), StringComparer.Ordinal),
            MemberDenied = context.Denied,
            ModelNamespace = "Autodesk",
            NotOpened = context.Closed,
            DoubleZeroed = context.DoubleZeroed,
            IsUnorderedMember = (type, member) => unorderedMembers.Contains(type.Name + "." + member),
            IsUnorderedCollection = type => unorderedTypes.Contains(type.Name),
            NodeKey = value => value is Element element && LinkReference.Enters(context.Source, element.GetType().FullName) ? null : context.NodeKey(value)
        };
        options.Converters.Add(new LinkConverter(context));
        options.Converters.Add(new RevitValueConverter(context));
        context.Encode = new ObjectWalker(options).Walk;
        return options;
    }

    private static IEnumerable<Element> Collect(Document document, ScopeRoot root)
    {
        FilteredElementCollector collector;
        if (root.Class is not null)
        {
            var type = typeof(Element).Assembly.GetType(ScopeManifest.FullClassName(root.Class), throwOnError: false)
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

    private static void AddNode(NodeSpool nodes, Dictionary<string, string> areas, string key, string area, Func<Node> build)
    {
        if (nodes.Contains(key))
            return;

        nodes.Add(key, build());
        areas[key] = area;
    }

    private static void AddCategory(NodeSpool nodes, Dictionary<string, string> areas, ObjectWalker walker,
        Category category, string area, ISet<string> omitted, List<string> warnings)
    {
        var key = CaptureContext.CategoryKey(category);
        AddNode(nodes, areas, key, area, () => Walked(walker, category, omitted, typeof(Category).FullName!,
            CaptureContext.BuiltInCategoryName(category.Id), SafeName(() => category.Name), warnings, key));
        GC.KeepAlive(category);
    }

    private static void AddElement(NodeSpool nodes, Dictionary<string, string> areas, ObjectWalker walker,
        CaptureContext context, ScopeManifest manifest, Element element, string area, ISet<string> omitted, List<string> warnings, CaptureTimings? timings)
    {
        var key = element.UniqueId;
        AddNode(nodes, areas, key, area, () =>
        {
            var start = Stopwatch.GetTimestamp();
            try
            {
                context.Source = element.GetType().FullName;
                var node = manifest.Members == false
                    ? GeometryNode(element, context)
                    : WalkedElement(walker, element, key, omitted, warnings);
                if (manifest.Parameters != false)
                    node.Parameters = ParameterReader.Read(element, context, warnings, key, out _);
                context.Drill?.Read(key, node);
                timings?.ElementRead();
                return node;
            }
            finally
            {
                timings?.Class(element.GetType().FullName!, Stopwatch.GetTimestamp() - start);
            }
        });
        GC.KeepAlive(element);
    }

    /// <param name="parameters">The parameter each entry was read from, in the same order.</param>
    internal static Node ElementNode(ObjectWalker walker, CaptureContext context, Element element, string key,
        ISet<string> omitted, List<string> warnings, out List<Parameter> parameters)
    {
        context.Source = element.GetType().FullName;
        var node = WalkedElement(walker, element, key, omitted, warnings);
        node.Parameters = ParameterReader.Read(element, context, warnings, key, out parameters);
        GC.KeepAlive(element);
        return node;
    }

    private static Node WalkedElement(ObjectWalker walker, Element element, string key, ISet<string> omitted, List<string> warnings) =>
        Walked(walker, element, omitted, element.GetType().FullName!, ElementCategory(element), SafeName(() => element.Name), warnings, key);

    /// <summary>Read the geometry of every element that is not a type. See the remarks on this class.</summary>
    private static void AddGeometry(NodeSpool nodes, Dictionary<string, string> areas, CaptureContext context,
        ElementSelection? selection, bool summary, bool testRebuild, List<string> warnings, CaptureTimings? timings, FinalizerWait finalizers, CancellationToken cancellation)
    {
        // One reader for all of them: it tests each distinct shape once, if asked to. A summary has nothing to rebuild.
        var stages = timings?.GeometryToTime;
        var reader = new GeometryReader(new GeometryReadOptions { TestRebuild = testRebuild && !summary, DoubleZeroed = context.DoubleZeroed }) { Stages = stages };
        var geometry = new GeometryNodes(nodes, warnings);
        // Around the loop, so that going through the collector and the selection, which every element costs, has a stage.
        using var loop = GeometryStages.Enter(stages, CollectorStage);
        using var collector = new FilteredElementCollector(context.Document).WhereElementIsNotElementType();
        foreach (var element in collector)
        {
            cancellation.ThrowIfCancellationRequested();
            // The reader keeps no Revit object from one element to the next: it forgets each shape's when it is done.
            finalizers.IfDue();
            timings?.GeometryRead();
            if (!SafeSelected(element))
                continue;

            string? key = null;
            var start = stages is null ? 0 : Stopwatch.GetTimestamp();
            bool added, recorded;
            using (GeometryStages.Enter(stages, TableStage))
                added = geometry.Add(() => key = element.UniqueId, () => ReadGeometry(reader, element, context, summary, stages), () => GeometryNode(element, context), out recorded);
            if (recorded)
                reader.Recorded();
            if (added)
                areas[key!] = GeometryArea;
            stages?.Element(element.GetType().FullName!, Stopwatch.GetTimestamp() - start);
            GC.KeepAlive(element);
        }

        warnings.Add(geometry.Summary());

        // One that cannot be asked goes on to the table, which warns of it.
        bool SafeSelected(Element element)
        {
            try
            {
                return IsSelected(selection, element) || context.Drill?.HasRead(element.UniqueId) == true;
            }
            catch (Exception)
            {
                return true;
            }
        }
    }

    /// <summary>The stage of the geometry that is the capture's own: its table, new nodes and summaries.</summary>
    internal const string TableStage = "capture: table, nodes and summaries";

    /// <summary>The stage of the geometry's loop beside the elements: the collector, the selection, the element's class, the waits for finalizers.</summary>
    internal const string CollectorStage = "capture: collector, selection and waits";

    private static GeometryReading ReadGeometry(GeometryReader reader, Element element, CaptureContext context, bool summary, GeometryStages? stages)
    {
        var full = reader.Read(element);
        var read = summary
            ? new GeometryReading(GeometryNodes.Summarized(full.Node), GeometryNodes.Summaries(full.Blobs), full.Problems)
            : new GeometryReading(full.Node, full.Blobs, full.Problems);

        // The reader names a material by UniqueId. Reaching it here gives one outside the roots a stub.
        using var stage = GeometryStages.Enter(stages, GeometryStages.Materials);
        var materials = read.Node?.Shapes.SelectMany(s => s.FaceMaterials ?? new List<string?>()).Distinct() ?? Array.Empty<string?>();
        foreach (var material in materials)
        {
            if (material is not null && context.Document.GetElement(material) is { } target)
                context.NodeKey(target);
        }

        context.Drill?.Reach(element.UniqueId, materials.OfType<string>());
        return read;
    }

    /// <summary>What an element has whose members are not read.</summary>
    private static Node GeometryNode(Element element, CaptureContext context)
    {
        context.Source = element.GetType().FullName;
        return new Node
        {
            Class = context.Source,
            Category = ElementCategory(element),
            Name = SafeName(() => element.Name),
            Members = new Dictionary<string, ValueNode>(StringComparer.Ordinal)
            {
                [nameof(Element.GetTypeId)] = context.EncodeId(element.GetTypeId())
            }
        };
    }

    private static Node Walked(ObjectWalker walker, object root, ISet<string> omitted, string className, string? category,
        string? name, List<string> warnings, string key)
    {
        var value = walker.WalkObject(root, omitted);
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

    internal static string? ElementCategory(Element element)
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

    internal static string? SafeName(Func<string?> read)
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
    private static void AddStubs(NodeSpool nodes, Dictionary<string, string> areas, CaptureContext context,
        List<string> warnings)
    {
        var elementStubs = 0;
        var categoryStubs = 0;
        var byClass = new SortedDictionary<string, int>(StringComparer.Ordinal);

        foreach (var pair in context.ReachedElements.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            if (nodes.Contains(pair.Key))
                continue;

            var className = pair.Value.Class!;
            nodes.Add(pair.Key, pair.Value);
            areas[pair.Key] = StubArea;
            byClass[className] = byClass.TryGetValue(className, out var n) ? n + 1 : 1;
            elementStubs++;
        }

        foreach (var pair in context.ReachedCategories.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            if (nodes.Contains(pair.Key))
                continue;

            nodes.Add(pair.Key, pair.Value);
            areas[pair.Key] = StubArea;
            categoryStubs++;
        }

        if (elementStubs + categoryStubs == 0)
            return;

        warnings.Add($"stub nodes: {elementStubs + categoryStubs} ({elementStubs} elements, {categoryStubs} categories) reached by reference outside the roots; they are marked stub: true and carry class, category and name only.");
        foreach (var pair in byClass)
            warnings.Add($"stub nodes of class {pair.Key}: {pair.Value}.");
    }

    /// <param name="uses">Gets what every node uses, as each is read for the scan. A spool on disk is read once.</param>
    private static void AddPolicyWarnings(ScopeManifest manifest, SortedSet<string> omitted, NodeSpool nodes, TypeUses uses,
        CaptureContext context, List<string> warnings)
    {
        warnings.Add($"determinism overlay: {manifest.DeterminismDenyList.Count} entries ({string.Join(", ", manifest.DeterminismDenyList)}); matching members are recorded as denied/determinism, except methods without a setter, which are left out.");
        warnings.Add($"determinism overlay, asset properties: {string.Join(", ", AssetPropertiesDescriptor.DeniedPropertyNames)} recorded as denied/determinism (a machine-local temp path of the material preview).");

        var scan = new ValueScan();
        foreach (var pair in nodes.Read(sorted: true))
        {
            uses.AddNode(pair.Value);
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
            warnings.Add($"element ids: {context.UnresolvedIds} ids resolved to neither an element nor a category, or belong to no link; written as ElementId objects with their raw value.");
        if (context.UnnamedNegativeIds > 0)
            warnings.Add($"element ids: {context.UnnamedNegativeIds} negative ids are neither a BuiltInCategory nor a BuiltInParameter; written as ElementId objects with their raw value.");

        warnings.Add($"omitted members: {omitted.Count} (global denies, and parameterless methods without a read prefix); none of them was invoked.");
        if (context.MethodsLeftOut.Count > 0)
            warnings.Add($"methods without a setter left out: {context.MethodsLeftOut.Count}; they are listed in coverage.notCaptured.");
        foreach (var pair in context.NotOpened)
            warnings.Add($"not opened: {pair.Key} gave {string.Join(", ", pair.Value)}.");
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
