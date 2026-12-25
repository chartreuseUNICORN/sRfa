using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Autodesk.Revit.DB;
using sRvt.Geometry;
using sRvt.Reflection;

namespace sRvt.Capture;

/// <summary>
/// Reads a live family <see cref="Document"/> into a schema v1 <see cref="FamilyReference"/>.
/// Pure read: opens no transaction and mutates nothing.
/// </summary>
/// <remarks>
/// <para>
/// <b>Coverage is partial, and stated in both directions.</b> This captures the envelope, parameter
/// definitions, family types with their values, connectors, reference planes, nested family
/// definitions and instances, shared parameters, model/detail/symbolic curves, author-created
/// subcategories, dimensions and alignments, family settings, size lookup tables, geometry forms,
/// geometry combinations, filled regions and text notes — each with its parameter associations where one applies, and with
/// its geometry where it has any. It does not capture materials or images.
/// </para>
/// <para>
/// The phase 1 additions were chosen by measurement rather than by guess: a census of all 3,232
/// families in the Revit 2024 library found reference planes in 99.0% of them and nested family
/// definitions in 99.0% of model families, which makes them the two largest gaps by a wide margin.
/// See docs/CAPTURE-PLAN.md.
/// </para>
/// <para>
/// <b>Both the gaps and the coverage are recorded in <see cref="FamilyReference.Warnings"/>, and
/// that is the important part.</b> Absence in this model is meaningful, and it now means two
/// opposite things in the same file: an empty <c>Elements</c> category such as materials or images
/// means "not read", while an empty <c>SharedParameters</c> or <c>Dimensions</c> means "the family
/// has none". Identical bytes, opposite claims — so the
/// reader states which is which rather than leaving a consumer to infer it. Without that, a diff
/// against a fuller capture would report deletions that never happened. It is the same class of
/// mistake as the relation-baseline gate removed in phase 2: inferring what a file means from
/// something other than what it says.
/// </para>
/// <para>
/// Per-item failures are collected as warnings rather than thrown. A family that cannot be read
/// perfectly should still produce an honest partial capture; the alternative is a modeller losing
/// the whole operation to one malformed parameter.
/// </para>
/// </remarks>
public static class FamilyDocumentReader
{
    /// <summary>
    /// Reads <paramref name="doc"/> into a model, or returns <c>null</c> with the failure text in
    /// <paramref name="error"/>. Never throws.
    /// </summary>
    /// <remarks>
    /// Kept separate from writing the file because a caller driving a save dialog must know the
    /// captured family name before it can suggest a filename. Folding the two together would force
    /// that dialog to guess the name from the document path instead.
    /// </remarks>
    public static FamilyReference? TryRead(Document doc, out string? error) => TryRead(doc, null, out error);

    /// <summary>As the other overload, for less than everything.</summary>
    /// <param name="doc">The family document.</param>
    /// <param name="scope">See <see cref="Read(Document, CaptureScope)"/>.</param>
    /// <param name="error">Why the result is null.</param>
    public static FamilyReference? TryRead(Document doc, CaptureScope? scope, out string? error)
    {
        try
        {
            error = null;
            return Read(doc, scope);
        }
        catch (Exception ex)
        {
            error = "The family document could not be read.\n\n" + ex;
            return null;
        }
    }

    /// <summary>Extract a snapshot from an open family document.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="doc"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="doc"/> is not a family document.</exception>
    public static FamilyReference Read(Document doc) => Read(doc, null);

    /// <summary>Extract a snapshot from an open family document, of what <paramref name="scope"/> asks for.</summary>
    /// <remarks>
    /// Parameters, types, shared parameters, subcategories, family settings, size tables and the definitions of nested
    /// families are always read, unless a selection leaves out <see cref="Family"/>. The scope narrows the rest: with
    /// <see cref="CaptureScope.AllElements"/> false no other element is read, and with a selection those in it.
    /// </remarks>
    /// <param name="doc">The family document.</param>
    /// <param name="scope">
    /// Null for everything with full geometry, each shape tested by rebuilding it. The capture keeps it
    /// (<see cref="FamilyReference.Scope"/>).
    /// </param>
    /// <exception cref="ArgumentNullException"><paramref name="doc"/> is null.</exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="doc"/> is not a family document, or <paramref name="scope"/> asks for what only a project capture has.
    /// </exception>
    public static FamilyReference Read(Document doc, CaptureScope? scope)
    {
        if (doc is null) throw new ArgumentNullException(nameof(doc));
        var choice = new ElementChoice(scope);
        if (!doc.IsFamilyDocument)
            throw new ArgumentException("Document is not a family document.", nameof(doc));

        FamilyManager manager = doc.FamilyManager;

        var reference = new FamilyReference
        {
            SchemaVersion = SchemaVersions.Current,
            FamilyName = SafeFamilyName(doc),
            SourcePath = string.IsNullOrEmpty(doc.PathName) ? doc.Title : doc.PathName,
            RevitVersion = Held.Call(doc.Application, a => a.VersionNumber),
            // OwnerFamily / FamilyCategory null-returns are undocumented; null means "unknown",
            // which the model defines as distinct from "absent".
            Category = doc.OwnerFamily.Then(f => f.FamilyCategory).Then(c => c.Name),
            CapturedUtc = DateTime.UtcNow,
            Scope = scope,
        };

        // After construction, not in the initializer: it reports its own failures into
        // reference.Warnings, which does not exist until the object does.
        reference.CategoryId = ReadCategoryId(doc, reference);

        var parameters = ReadParameters(manager, reference);
        reference.Parameters.AddRange(parameters.Select(p => p.Definition));
        ReadTypes(manager, parameters, reference);
        ReadSharedParameters(parameters, reference);

        ReadConnectors(doc, manager, choice, reference);
        ReadReferencePlanes(doc, manager, choice, reference);
        ReadNestedFamilies(doc, manager, choice, reference);
        ReadCurves(doc, manager, choice, reference);
        ReadSubcategories(doc, reference);

        ReadFamilySettings(doc, manager, reference);
        ReadForms(doc, manager, choice, reference);
        ReadCombinations(doc, manager, choice, reference);
        ReadFilledRegions(doc, manager, choice, reference);
        ReadTextNotes(doc, manager, choice, reference);
        ReadDimensions(doc, choice, reference);
        ReadSizeTables(doc, reference);

        // Sorted here rather than relying on the order the readers happen to run in, so adding a
        // future element kind cannot silently reorder the array and break byte-identity. Category
        // first keeps each kind contiguous; UniqueId is the tiebreak for the same reason
        // ReadConnectors uses it - names are not unique and may be empty.
        reference.Elements.Sort(CompareElements);

        if (scope?.Geometry != GeometryLevels.None)
            ReadGeometry(doc, scope, reference);
        RecordCoverage(scope, reference);
        if (scope?.Geometry != GeometryLevels.None)
            RecordGeometryCoverage(manager, reference);

        // For every call made on them by the readers above. See Held.
        GC.KeepAlive(manager);
        GC.KeepAlive(doc);
        return reference;
    }

    private const string CombinationCategory = "Geometry Combination";

    /// <summary>The classes that <see cref="Collect{T}"/> is asked for, derived ones included.</summary>
    private static readonly Type[] Classes =
    {
        typeof(ConnectorElement), typeof(ReferencePlane), typeof(Family), typeof(FamilyInstance), typeof(CurveElement),
        typeof(GenericForm), typeof(GeomCombination), typeof(FilledRegion), typeof(TextNote), typeof(Dimension)
    };

    /// <summary>
    /// Whether this reads elements of a class at all, so that nobody is offered one that a selection could not give.
    /// </summary>
    public static bool Reads(Type elementClass) => Classes.Any(c => c.IsAssignableFrom(elementClass));

    /// <summary>Which elements a <see cref="CaptureScope"/> asks for.</summary>
    private sealed class ElementChoice
    {
        private readonly bool _all;
        private readonly HashSet<string>? _classes;
        private readonly HashSet<string>? _uniqueIds;

        public ElementChoice(CaptureScope? scope)
        {
            ScopeSelection? selection = scope?.Selection;
            if (scope is not null && (scope.DrillDepth is not null || scope.Members is not null || scope.Parameters is not null
                                      || scope.Fetched is not null || scope.AskedFor().Any()
                                      || selection?.Categories is not null || selection?.Views is not null
                                      || !(scope.Geometry is null || GeometryLevels.IsKnown(scope.Geometry))))
            {
                throw new ArgumentException("The scope asks for something that a family capture does not have.", nameof(scope));
            }

            _all = scope?.AllElements ?? true;
            if (selection?.Classes is { } classes) _classes = new HashSet<string>(classes, StringComparer.Ordinal);
            if (selection?.UniqueIds is { } ids) _uniqueIds = new HashSet<string>(ids, StringComparer.Ordinal);
            ForDefinitions = _all || _classes is not null || _uniqueIds is not null ? this : new ElementChoice(null);
        }

        /// <summary>For the definitions of nested families, which are read with the settings.</summary>
        public ElementChoice ForDefinitions { get; }

        /// <summary>An element has to be in every list that is given, as <see cref="ScopeSelection"/> says.</summary>
        public bool Has(Element element) =>
            _all && (_uniqueIds is null || _uniqueIds.Contains(element.UniqueId)) && (_classes is null || HasClass(element.GetType()));

        private bool HasClass(Type? type)
        {
            for (; type is not null; type = type.BaseType)
            {
                if (_classes!.Contains(type.FullName!) || (type.Namespace == "Autodesk.Revit.DB" && _classes.Contains(type.Name)))
                    return true;
            }

            return false;
        }
    }

    /// <summary>
    /// Every chosen element of one class, ordered by UniqueId for the reason given on <see cref="ReadConnectors"/>. A new
    /// class belongs in <see cref="Classes"/> too.
    /// </summary>
    private static List<T> Collect<T>(Document doc, ElementChoice choice) where T : Element
    {
        using var collector = new FilteredElementCollector(doc);
        return collector
            .OfClass(typeof(T))
            .ToElements()
            .Cast<T>()
            .Where(choice.Has)
            .OrderBy(e => e.UniqueId, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>
    /// <c>?.</c> for a Revit object that nothing else holds: <see cref="Held.Call"/>, or null for a null target.
    /// </summary>
    private static TResult? Then<T, TResult>(this T? target, Func<T, TResult?> call)
        where T : class
        where TResult : class =>
        target is null ? null : Held.Call(target, call);

    private static int CompareElements(ElementSnapshot a, ElementSnapshot b)
    {
        int byCategory = string.CompareOrdinal(a.Category ?? string.Empty, b.Category ?? string.Empty);
        return byCategory != 0
            ? byCategory
            : string.CompareOrdinal(a.UniqueId ?? string.Empty, b.UniqueId ?? string.Empty);
    }

    /// <summary>A family parameter paired with the schema v1 definition built from it.</summary>
    private sealed class MappedParameter
    {
        public MappedParameter(FamilyParameter source, ParameterDef definition)
        {
            Source = source;
            Definition = definition;
        }

        public FamilyParameter Source { get; }
        public ParameterDef Definition { get; }
    }

    private static List<MappedParameter> ReadParameters(FamilyManager manager, FamilyReference reference)
    {
        var mapped = new List<MappedParameter>();

        // Captured before the name sort below, from the enumeration's own position: determinism
        // comes from the sort, parity with the family's authored order comes from this field.
        // Reading the ordinal after sorting would record the sort's own output, not Revit's.
        int ordinal = 0;
        foreach (FamilyParameter parameter in manager.GetParameters().Cast<FamilyParameter>())
        {
            int order = ordinal++;
            try
            {
                Definition definition = parameter.Definition;
                mapped.Add(new MappedParameter(parameter, new ParameterDef
                {
                    Name = definition.Name,
                    DataTypeId = GetDataTypeId(definition),
                    GroupTypeId = GetGroupTypeId(definition),
                    IsInstance = parameter.IsInstance,
                    Formula = parameter.Formula, // null when the parameter has no formula
                    StorageType = parameter.StorageType.ToString(),
                    IsShared = parameter.IsShared,
                    SharedGuid = parameter.IsShared ? parameter.GUID.ToString() : null,
                    BuiltInId = GetBuiltInId(definition),
                    IsReporting = GetIsReporting(parameter),
                    Order = order,
                }));
                GC.KeepAlive(definition);
            }
            catch (Exception ex)
            {
                reference.Warnings.Add("Failed to read a family parameter: " + ex.Message);
            }
        }

        // Sorted, for the reason given on ReadTypes. Done here rather than in the enumeration so a
        // parameter whose Definition throws is still caught per-item above; by this point every Name
        // is already materialised and cannot fail.
        mapped.Sort((a, b) => string.CompareOrdinal(a.Definition.Name, b.Definition.Name));

        return mapped;
    }

    /// <remarks>
    /// <para>
    /// Types are emitted in <b>name order</b>, not in Revit's enumeration order. This is load-bearing.
    /// <c>FamilyManager.Types</c> gives no ordering guarantee, and it demonstrably varies: the same
    /// unchanged family captured twice on Revit 2024, ninety minutes apart across a session restart,
    /// produced <c>[SingleDuctTerminalUnit_NoHeat, SingleDuctTerminalUnit]</c> and then
    /// <c>[SingleDuctTerminalUnit, SingleDuctTerminalUnit_NoHeat]</c> — identical data, different
    /// bytes.
    /// </para>
    /// <para>
    /// That is precisely the failure the canonical format exists to prevent. The serializer sorts
    /// object <i>keys</i> recursively but deliberately preserves array order, because array order can
    /// carry meaning — so a capture that feeds it a non-deterministic sequence defeats byte-identity
    /// no matter how careful the writer is. Determinism has to start here, at the source.
    /// </para>
    /// </remarks>
    private static void ReadTypes(
        FamilyManager manager, List<MappedParameter> parameters, FamilyReference reference)
    {
        foreach (FamilyType type in Held.Items<FamilyType>(manager.Types)
                     .OrderBy(t => t.Name, StringComparer.Ordinal))
        {
            try
            {
                var snapshot = new FamilyTypeSnapshot { Name = type.Name };

                foreach (MappedParameter parameter in parameters)
                {
                    string? name = parameter.Definition.Name;
                    if (string.IsNullOrEmpty(name)) continue;

                    try
                    {
                        snapshot.Values[name!] = ReadValue(type, parameter.Source);
                    }
                    catch (Exception ex)
                    {
                        reference.Warnings.Add(
                            $"Failed to read '{name}' on type '{type.Name}': {ex.Message}");
                    }
                }

                reference.Types.Add(snapshot);
            }
            catch (Exception ex)
            {
                reference.Warnings.Add("Failed to read a family type: " + ex.Message);
            }
        }
    }

    /// <summary>Read one parameter's value on one type into the Revit-free typed slots.</summary>
    private static ParameterValue ReadValue(FamilyType type, FamilyParameter parameter)
    {
        var value = new ParameterValue();

        // A type that has no value for the parameter yields an all-null cell rather than a zero.
        if (!type.HasValue(parameter)) return value;

        switch (parameter.StorageType)
        {
            case StorageType.Double:
                // Null when there is none, which is not an unset number.
                value.AsDouble = type.AsDouble(parameter) is { } number ? UnsetDouble.ToZero(number) : null;
                break;
            case StorageType.Integer:
                value.AsInteger = type.AsInteger(parameter);
                break;
            case StorageType.String:
                value.AsString = type.AsString(parameter);
                break;
            case StorageType.ElementId:
                value.AsElementId = ElementIdToString(type.AsElementId(parameter));
                break;
        }

        // AsValueString is the units-aware human form where the storage type supports one; fall
        // back to the raw typed value so Display is never silently empty.
        string? valueString = type.AsValueString(parameter);
        value.Display = !string.IsNullOrEmpty(valueString)
            ? valueString
            : value.AsString
              ?? value.AsDouble?.ToString("R", CultureInfo.InvariantCulture)
              ?? value.AsInteger?.ToString(CultureInfo.InvariantCulture)
              ?? value.AsElementId;

        return value;
    }

    /// <summary>
    /// Connectors, with the parameter associations that make them worth capturing — an association
    /// is the link between a connector's parameter and the family parameter driving it, and it is
    /// what RfaTest's connector requirement evaluates.
    /// </summary>
    private static void ReadConnectors(
        Document doc, FamilyManager manager, ElementChoice choice, FamilyReference reference)
    {
        // Ordered by UniqueId for the determinism reason given on ReadTypes. A FilteredElementCollector
        // guarantees no order either, and UniqueId is the only key here that is both stable within
        // the document and actually unique — this family has two connectors both named "Global", so
        // name alone would leave their relative order to chance. It also makes the fallback numbering
        // below deterministic: with an unordered source, an unnamed connector could be "Connector 1"
        // in one capture and "Connector 3" in the next.
        // Bound as ConnectorElement rather than Element. The collector already guarantees the type;
        // binding it loosely was the whole reason Domain and the electrical System Classification
        // were unreachable, since every read then went through the parameter API.
        List<ConnectorElement> connectors = Collect<ConnectorElement>(doc, choice);

        int index = 0;
        foreach (ConnectorElement connector in connectors)
        {
            index++;
            try
            {
                var snapshot = new ElementSnapshot
                {
                    Category = "Connector",
                    Name = string.IsNullOrEmpty(connector.Name)
                        ? "Connector " + index.ToString(CultureInfo.InvariantCulture)
                        : connector.Name,
                    UniqueId = connector.UniqueId,
                    ElementId = SafeRead(() => ElementIdToString(connector.Id)),
                };

                ReadElementParameters(connector, manager, snapshot, reference);

                // The two typed members no BuiltInParameter reaches. Written AFTER the parameter
                // passes and only where the key is absent - which is not the ordering violation it
                // looks like. ReadElementParameters' remarks forbid writing a pseudo-value first
                // because the collision is then silent; an explicit absence check gives a real
                // parameter the same precedence with none of the silence. So a duct or pipe
                // connector keeps the built-in's integer and only the connectors that have no such
                // parameter - the electrical ones - are filled from the typed property.
                AddStringIfAbsent(snapshot, "Domain", SafeRead(() => connector.Domain.ToString()));
                AddStringIfAbsent(
                    snapshot,
                    "System Classification",
                    ReadSystemClassification(connector, snapshot, reference));

                reference.Elements.Add(snapshot);
            }
            catch (Exception ex)
            {
                reference.Warnings.Add("Failed to read a connector element: " + ex.Message);
            }
        }
    }

    /// <summary>
    /// <c>ConnectorElement.SystemClassification</c>, the only route to a connector's system
    /// classification outside the duct and pipe domains.
    /// </summary>
    /// <remarks>
    /// Not <see cref="SafeRead{T}"/>, deliberately. Getter behaviour on domains that are neither
    /// duct nor pipe is undocumented, so a throw must not take the whole connector read down with
    /// it — but it must also not collapse to the same silent null as "this connector genuinely has
    /// none", which is precisely the condition that made the original gap invisible. A warning
    /// naming the connector is what keeps the two apart. <c>ToString()</c> on the enum rather than
    /// the parameter's display string, because the member name is locale-stable and the display
    /// string is not.
    /// </remarks>
    private static string? ReadSystemClassification(
        ConnectorElement connector, ElementSnapshot snapshot, FamilyReference reference)
    {
        try
        {
            return connector.SystemClassification.ToString();
        }
        catch (Exception ex)
        {
            reference.Warnings.Add(
                $"Failed to read SystemClassification on connector '{snapshot.Name}': {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// Every literal Revit parameter on one element, plus the family parameter each is associated
    /// with. Shared by connectors, reference planes and nested instances — an association is the
    /// same relationship in all three cases, and duplicating the read per element kind is how the
    /// three drift apart.
    /// </summary>
    /// <remarks>
    /// <b>Always called last, after any pseudo-values a caller writes into the same
    /// <see cref="ElementSnapshot.Values"/> dictionary.</b> A pseudo-value whose key happens to
    /// match a real Revit parameter name is silently overwritten here — this is exactly how
    /// <see cref="ReadForms"/>'s "Visible" and "Subcategory" pseudo-values lost data to Revit's own
    /// same-named parameters, caught only by a live capture. So: any future pseudo-value whose
    /// meaning differs from a same-named Revit parameter must carry a distinguishing prefix (as
    /// "Form Visible" and "Form Subcategory" now do); do not reorder the calls to "fix" this
    /// instead, since that would silently change every other element kind's behaviour.
    /// </remarks>
    private static void ReadElementParameters(
        Element element, FamilyManager manager, ElementSnapshot snapshot, FamilyReference reference)
    {
        foreach (Parameter parameter in element.GetOrderedParameters())
            RecordParameter(parameter, manager, snapshot, reference, overwrite: true);

        // Second pass: the identity built-ins GetOrderedParameters cannot reach. See
        // IdentityBuiltIns for what is in the list and what is deliberately not.
        foreach (BuiltInParameter builtIn in IdentityBuiltIns)
        {
            Parameter? parameter = SafeRead(() => element.get_Parameter(builtIn));
            if (parameter == null) continue;
            RecordParameter(parameter, manager, snapshot, reference, overwrite: false);
        }
    }

    /// <summary>
    /// Built-in parameters that carry an element's identity references but have no UI slot on the
    /// element, and so never appear in <c>GetOrderedParameters()</c>. Read explicitly by
    /// <see cref="ReadElementParameters"/> after the ordered pass.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Without these the capture has element ids but no edges between them: which type a nested
    /// instance points at is the single most consequential thing a family diff can miss, and before
    /// this list existed, repointing one produced a completely empty diff.
    /// </para>
    /// <para>
    /// <b>Every member here is one the API reference pins to exactly one enum value for the observed
    /// display name.</b> That bar excludes more than it admits, on purpose: a mis-guessed member
    /// returns null from <c>get_Parameter</c>, which is indistinguishable from the parameter being
    /// legitimately absent, so a wrong entry here would look exactly like success and quietly
    /// capture nothing. Deliberately NOT included, and declared in <see cref="RecordCoverage"/>
    /// instead — <c>Category</c> and <c>Design Option</c> (two same-named members each, and which
    /// one an element answers to is not documented), <c>Family Name</c>, <c>Type Name</c> and
    /// <c>Type</c> (likewise ambiguous, and the evidence suggests "Type" was never a parameter),
    /// and <c>Area</c> (fourteen members share that display name).
    /// </para>
    /// <para>
    /// The electrical connectors that started this — the ones missing System Classification where
    /// HVAC connectors have it — are not fixed by this list and cannot be: no BuiltInParameter
    /// exposes System Classification for the electrical domain at all. That gap is closed a level
    /// up instead, in <see cref="ReadConnectors"/>, from the typed
    /// <c>ConnectorElement.SystemClassification</c> property. The two RBS members below are not
    /// made redundant by it and stay: they are read first, so duct and pipe connectors keep an
    /// integer value carrying Revit's own display string rather than an enum member name, and they
    /// remain the fallback if the typed read throws.
    /// </para>
    /// </remarks>
    private static readonly BuiltInParameter[] IdentityBuiltIns =
    {
        BuiltInParameter.SYMBOL_ID_PARAM,                                   // "Type Id"
        BuiltInParameter.HOST_ID_PARAM,                                     // "Host Id"
        BuiltInParameter.ELEM_FAMILY_PARAM,                                 // "Family"
        BuiltInParameter.ELEM_FAMILY_AND_TYPE_PARAM,                        // "Family and Type"
        BuiltInParameter.RBS_DUCT_CONNECTOR_SYSTEM_CLASSIFICATION_PARAM,    // duct connectors
        BuiltInParameter.RBS_PIPE_CONNECTOR_SYSTEM_CLASSIFICATION_PARAM,    // pipe connectors
    };

    /// <summary>
    /// Record one parameter's value and any family-parameter association onto the snapshot.
    /// </summary>
    /// <param name="overwrite">
    /// True for the ordered pass, which owns the snapshot's value keys. False for the identity pass,
    /// which must never clobber a key that is already there: an existing key is either the same
    /// parameter the ordered pass already read, or a caller's pseudo-value — and silently
    /// overwriting a pseudo-value is exactly how "Visible" and "Subcategory" lost their data before
    /// they were renamed (see this method's caller and the remarks on ReadForms).
    /// </param>
    private static void RecordParameter(
        Parameter parameter, FamilyManager manager, ElementSnapshot snapshot,
        FamilyReference reference, bool overwrite)
    {
        try
        {
            // The key is Revit's own definition name, never a display string assumed here. If a
            // built-in in the list above turns out to be named something other than expected, the
            // capture records the truth rather than a guess.
            string? name = parameter.Definition.Then(d => d.Name);
            if (string.IsNullOrEmpty(name)) return;
            if (!overwrite && snapshot.Values.ContainsKey(name!)) return;

            snapshot.Values[name!] = ReadElementValue(parameter);

            string? associatedName = manager.GetAssociatedFamilyParameter(parameter)
                .Then(p => p.Definition).Then(d => d.Name);
            GC.KeepAlive(parameter);
            if (!string.IsNullOrEmpty(associatedName))
                snapshot.Associations[name!] = associatedName!;
        }
        catch (Exception ex)
        {
            reference.Warnings.Add(
                $"Failed to read a parameter on '{snapshot.Name}': {ex.Message}");
        }
    }

    /// <summary>
    /// Reference planes — in 99.0% of the 3,232 families censused, and the highest-value gap the
    /// library sweep measured.
    /// </summary>
    /// <remarks>
    /// <para>
    /// They matter out of proportion to their own content: a reference plane is the only endpoint
    /// class that is re-derivable <i>by name</i>, so it is the anchor a reconstructed dimension can
    /// actually be attached to. A dimension landing on solid geometry can be captured but not
    /// rebuilt; one landing on a named reference plane can. Capturing planes first is what makes
    /// the later dimension work reconstructible rather than merely diffable.
    /// </para>
    /// <para>
    /// The three points recorded are exactly the arguments
    /// <c>NewReferencePlane(bubbleEnd, freeEnd, cutVec, view)</c> demands, per PARITY.md's rule that
    /// capture fields are derived backwards from creation-API arguments rather than forwards from
    /// whatever the read API happens to expose.
    /// </para>
    /// </remarks>
    private static void ReadReferencePlanes(
        Document doc, FamilyManager manager, ElementChoice choice, FamilyReference reference)
    {
        List<ReferencePlane> planes = Collect<ReferencePlane>(doc, choice);

        int index = 0;
        foreach (Element element in planes)
        {
            index++;
            try
            {
                var plane = (ReferencePlane)element;

                // Unnamed reference planes are ordinary - Revit only names the ones an author names.
                // The index fallback is deterministic because the source list is sorted above.
                string name = SafeRead(() => plane.Name) is { Length: > 0 } named
                    ? named
                    : "Reference Plane " + index.ToString(CultureInfo.InvariantCulture);

                var snapshot = new ElementSnapshot
                {
                    Category = "Reference Plane",
                    Name = name,
                    UniqueId = element.UniqueId,
                    ElementId = SafeRead(() => ElementIdToString(element.Id)),
                };

                AddPoint(snapshot, "Bubble End", SafeRead(() => plane.BubbleEnd));
                AddPoint(snapshot, "Free End", SafeRead(() => plane.FreeEnd));
                AddPoint(snapshot, "Normal", SafeRead(() => plane.Normal));

                ReadElementParameters(element, manager, snapshot, reference);
                reference.Elements.Add(snapshot);
            }
            catch (Exception ex)
            {
                reference.Warnings.Add("Failed to read a reference plane: " + ex.Message);
            }
        }
    }

    /// <summary>
    /// Nested families, from both ends: the loaded definitions into
    /// <see cref="FamilyReference.NestedFamilies"/> and the placed instances into
    /// <see cref="FamilyReference.Elements"/>.
    /// </summary>
    /// <remarks>
    /// Both, not either — the model's own remarks note that FamilyDiff and FamilyForge recorded this
    /// same subject at different depths and schema v1 deliberately keeps both forms. The library
    /// sweep says why it is worth the duplication: nested family <i>types</i> are in 99.0% of model
    /// families while placed <i>instances</i> are in only 17.7%, so a family can load a definition
    /// and place none of it. Recording only instances would silently lose the definition.
    /// </remarks>
    private static void ReadNestedFamilies(
        Document doc, FamilyManager manager, ElementChoice choice, FamilyReference reference)
    {
        ElementId? ownerId = SafeRead(() => doc.OwnerFamily.Then(f => f.Id));

        var definitions = new List<NestedFamilyRef>();
        foreach (Element element in Collect<Family>(doc, choice.ForDefinitions))
        {
            try
            {
                // The document's own family is a Family element in the document too; it is the
                // subject of the capture, not something nested inside it.
                if (ownerId is not null && element.Id == ownerId) continue;

                var family = (Family)element;
                definitions.Add(new NestedFamilyRef
                {
                    Name = SafeRead(() => family.Name),
                    Category = SafeRead(() => family.FamilyCategory.Then(c => c.Name)),
                });
            }
            catch (Exception ex)
            {
                reference.Warnings.Add("Failed to read a nested family definition: " + ex.Message);
            }
        }

        definitions.Sort((a, b) =>
        {
            int byName = string.CompareOrdinal(a.Name ?? string.Empty, b.Name ?? string.Empty);
            return byName != 0
                ? byName
                : string.CompareOrdinal(a.Category ?? string.Empty, b.Category ?? string.Empty);
        });
        reference.NestedFamilies.AddRange(definitions);

        List<FamilyInstance> instances = Collect<FamilyInstance>(doc, choice);

        foreach (Element element in instances)
        {
            try
            {
                var instance = (FamilyInstance)element;
                string? familyName = SafeRead(() => instance.Symbol.Then(s => s.Family).Then(f => f.Name));
                string? typeName = SafeRead(() => instance.Symbol.Then(s => s.Name));

                var snapshot = new ElementSnapshot
                {
                    Category = "Nested Family",
                    // "Family : Type", the form the model's remarks specify for this category.
                    Name = string.IsNullOrEmpty(familyName) && string.IsNullOrEmpty(typeName)
                        ? SafeRead(() => instance.Name)
                        : (familyName ?? "?") + " : " + (typeName ?? "?"),
                    UniqueId = element.UniqueId,
                    ElementId = SafeRead(() => ElementIdToString(element.Id)),
                };

                ReadElementParameters(element, manager, snapshot, reference);
                reference.Elements.Add(snapshot);
            }
            catch (Exception ex)
            {
                reference.Warnings.Add("Failed to read a nested family instance: " + ex.Message);
            }
        }
    }

    /// <summary>
    /// Linework: model curves, detail curves and symbolic curves. The largest measured gap after
    /// phase 1 — model lines are in 95.6% of model families and detail lines in 82.4% of annotation
    /// families, so plain 2D linework appears in more families than extrusions do.
    /// </summary>
    /// <remarks>
    /// <para>
    /// One collector serves all three kinds: <c>ModelCurve</c>, <c>DetailCurve</c> and
    /// <c>SymbolicCurve</c> all derive from <c>CurveElement</c>, confirmed by compiling
    /// <c>ApiSurfaceProbe.CurveReadSurface</c> — an inheritance fact the XML reference cannot state.
    /// Symbolic curves were planned for phase 4, but sharing a base class means <i>excluding</i>
    /// them would have been the extra work, so they arrive here.
    /// </para>
    /// <para>
    /// <b>No new schema types.</b> Geometry travels as pseudo-values, the shape
    /// <see cref="ElementSnapshot"/> documents for exactly this case and the one phase 1 used for
    /// reference-plane endpoints. The fields are those the rebuild calls demand —
    /// <c>Line.CreateBound(start, end)</c> and
    /// <c>Arc.Create(centre, radius, startAngle, endAngle, xAxis, yAxis)</c> — plus the sketch
    /// plane's origin and normal, because <c>NewModelCurve</c> takes a <c>SketchPlane</c> and a
    /// curve without its plane cannot be placed. Solid geometry in phase 4 will need real POCOs;
    /// lines and arcs do not.
    /// </para>
    /// <para>
    /// <b>The tail is recorded, not dropped.</b> Ellipses and splines appear in 25 families of
    /// 3,232. Their control points are not captured, but their presence, type, endpoints and plane
    /// are — and each one adds a warning naming the element, so a rebuild cannot quietly omit a
    /// curve and still look complete.
    /// </para>
    /// </remarks>
    private static void ReadCurves(
        Document doc, FamilyManager manager, ElementChoice choice, FamilyReference reference)
    {
        List<CurveElement> curves = Collect<CurveElement>(doc, choice);

        foreach (Element element in curves)
        {
            try
            {
                var curveElement = (CurveElement)element;

                string category = curveElement switch
                {
                    ModelCurve => "Model Curve",
                    DetailCurve => "Detail Curve",
                    SymbolicCurve => "Symbolic Curve",
                    _ => "Curve",
                };

                var snapshot = new ElementSnapshot
                {
                    Category = category,
                    // The runtime class is the only name these carry - Element.Name on a curve is
                    // its line style, which is recorded separately below as a value.
                    Name = element.GetType().Name,
                    UniqueId = element.UniqueId,
                    ElementId = SafeRead(() => ElementIdToString(element.Id)),
                };

                AddString(snapshot, "Line Style", SafeRead(() => curveElement.LineStyle.Then(s => s.Name)));
                ReadCurveGeometry(curveElement, snapshot, reference);

                ReadElementParameters(element, manager, snapshot, reference);
                reference.Elements.Add(snapshot);
            }
            catch (Exception ex)
            {
                reference.Warnings.Add("Failed to read a curve element: " + ex.Message);
            }
        }
    }

    /// <summary>
    /// One curve's geometry and the plane it sits on, in the terms the creation API accepts.
    /// </summary>
    private static void ReadCurveGeometry(
        CurveElement curveElement, ElementSnapshot snapshot, FamilyReference reference)
    {
        Curve? curve = SafeRead(() => curveElement.GeometryCurve);
        if (curve is null)
        {
            reference.Warnings.Add(
                $"Curve '{snapshot.UniqueId}' exposed no geometry, so only its identity was captured.");
            return;
        }

        AddString(snapshot, "Curve Type", curve.GetType().Name);
        AddDouble(snapshot, "Length", SafeDouble(() => curve.Length));

        bool? bound = SafeBool(() => curve.IsBound);
        if (bound is not null)
            AddString(snapshot, "Is Bound", bound.Value ? "True" : "False");

        // Endpoints only exist on a bound curve; asking an unbound one throws.
        if (bound == true)
        {
            AddPoint(snapshot, "Start", SafeRead(() => curve.GetEndPoint(0)));
            AddPoint(snapshot, "End", SafeRead(() => curve.GetEndPoint(1)));
        }

        if (curve is Arc arc)
        {
            AddPoint(snapshot, "Centre", SafeRead(() => arc.Center));
            AddDouble(snapshot, "Radius", SafeDouble(() => arc.Radius));
            AddPoint(snapshot, "X Axis", SafeRead(() => arc.XDirection));
            AddPoint(snapshot, "Y Axis", SafeRead(() => arc.YDirection));
        }
        else if (curve is not Line)
        {
            // Ellipses and splines: 25 families of 3,232. These values go as far as the common surface
            // allows, and the curve is named so the shortfall is visible rather than inferred from a
            // silence. ReadGeometry records the curve itself when Revit shows it.
            reference.Warnings.Add(
                $"Curve '{snapshot.UniqueId}' is a {curve.GetType().Name}; its values do not "
                + "describe it fully, so it can be rebuilt only from its geometry, if it has any here.");
        }

        GC.KeepAlive(curve);

        Plane? plane = SafeRead(() => curveElement.SketchPlane.Then(s => s.GetPlane()));
        if (plane is null) return;

        // NewModelCurve and NewSymbolicCurve both take a SketchPlane, so a curve without its plane
        // is not placeable no matter how exactly its geometry was recorded.
        AddPoint(snapshot, "Plane Origin", SafeRead(() => plane.Origin));
        AddPoint(snapshot, "Plane Normal", SafeRead(() => plane.Normal));
        GC.KeepAlive(plane);
    }

    /// <summary>
    /// Subcategories of the family's own category — in 59.4% of the library, up to 14 in one family,
    /// and the same proportion in model and annotation families alike.
    /// </summary>
    /// <remarks>
    /// Only author-created ones are recorded. Revit's built-in subcategories are angle-bracketed
    /// (<c>&lt;Hidden Lines&gt;</c>, <c>&lt;Overhead&gt;</c>) and arrive with the template, so
    /// capturing them would bury the handful an author actually made in boilerplate — the same
    /// author-intent rule that keeps 4.6 million library-wide <c>GraphicsStyle</c> elements out of
    /// the capture.
    /// </remarks>
    private static void ReadSubcategories(Document doc, FamilyReference reference)
    {
        Category? parent = SafeRead(() => doc.OwnerFamily.Then(f => f.FamilyCategory));
        if (parent is null) return;

        List<Category> children;
        try
        {
            children = Held.Items<Category>(parent.SubCategories);
            GC.KeepAlive(parent);
        }
        catch (Exception ex)
        {
            reference.Warnings.Add("Failed to enumerate subcategories: " + ex.Message);
            return;
        }

        foreach (Category child in children
                     .Where(c => SafeRead(() => c.Name) is { Length: > 0 } n
                                 && !n.StartsWith("<", StringComparison.Ordinal))
                     .OrderBy(c => SafeRead(() => c.Name), StringComparer.Ordinal))
        {
            try
            {
                var snapshot = new ElementSnapshot
                {
                    Category = "Subcategory",
                    Name = SafeRead(() => child.Name),
                    // Category has an Id but no UniqueId; the built-in id is its stable identity.
                    UniqueId = SafeRead(() => ElementIdToLong(child.Id).ToString(CultureInfo.InvariantCulture)),
                    // Deliberately the same value as UniqueId above. A subcategory is the one kind
                    // here whose stable identity IS its id, and leaving this null to avoid the
                    // duplication would punch a hole in the ElementId -> element index that
                    // structure-mode reference resolution looks things up in.
                    ElementId = SafeRead(() => ElementIdToString(child.Id)),
                };

                AddDouble(snapshot, "Line Weight Projection",
                    SafeLineWeight(child, GraphicsStyleType.Projection));
                AddDouble(snapshot, "Line Weight Cut",
                    SafeLineWeight(child, GraphicsStyleType.Cut));
                AddString(snapshot, "Material", SafeRead(() => child.Material.Then(m => m.Name)));
                AddString(snapshot, "Line Pattern Projection", SafeRead(() =>
                    ElementIdToLong(child.GetLinePatternId(GraphicsStyleType.Projection))
                        .ToString(CultureInfo.InvariantCulture)));

                reference.Elements.Add(snapshot);
            }
            catch (Exception ex)
            {
                reference.Warnings.Add("Failed to read a subcategory: " + ex.Message);
            }
        }
    }

    /// <summary>
    /// Family-level settings that live on <see cref="Document.OwnerFamily"/> rather than on any
    /// element in it: placement type, in-place, parametric, curtain panel, conceptual mass, plus
    /// the twelve behavioural parameters (Always vertical, Shared, Work Plane-Based, Part Type,
    /// Room Calculation Point, OmniClass, …) that ride along as ordinary parameters on the Family
    /// element and arrive via <see cref="ReadElementParameters"/>.
    /// </summary>
    /// <remarks>
    /// A family rebuilt without these loads successfully and then misbehaves in a way no parameter
    /// diff would explain: it floats free of its host's work plane, drops its room calculation
    /// point, or refuses to nest where its placement type says it should. The failure is
    /// behavioural, not a value mismatch, which is exactly why it is easy to miss.
    /// </remarks>
    private static void ReadFamilySettings(Document doc, FamilyManager manager, FamilyReference reference)
    {
        try
        {
            Family family = doc.OwnerFamily;

            var snapshot = new ElementSnapshot
            {
                Category = "Family Settings",
                // In a family document doc.OwnerFamily.Name is empty because the owner family is
                // not named until it is loaded into a project, so the document's own name is the
                // only honest display name available.
                Name = SafeRead(() => family.Name) is { Length: > 0 } named ? named : reference.FamilyName,
                UniqueId = SafeRead(() => family.UniqueId),
                ElementId = SafeRead(() => ElementIdToString(family.Id)),
            };

            AddString(snapshot, "Family Placement Type", SafeRead(() => family.FamilyPlacementType.ToString()));
            AddString(snapshot, "Is In Place", BoolString(SafeBool(() => family.IsInPlace)));
            AddString(snapshot, "Is Parametric", BoolString(SafeBool(() => family.IsParametric)));
            AddString(snapshot, "Is Curtain Panel Family", BoolString(SafeBool(() => family.IsCurtainPanelFamily)));
            AddString(snapshot, "Is Conceptual Mass Family", BoolString(SafeBool(() => family.IsConceptualMassFamily)));

            ReadElementParameters(family, manager, snapshot, reference);
            reference.Elements.Add(snapshot);
        }
        catch (Exception ex)
        {
            reference.Warnings.Add("Failed to read family settings: " + ex.Message);
        }
    }

    /// <summary>
    /// Geometry forms — identity, subcategory and visibility. <see cref="ReadGeometry"/> adds the shape.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>What makes the form parametric is not captured</b>: its sketch, path, axis and offsets. The
    /// resulting solid can be rebuilt from this record, the extrusion or sweep that made it cannot.
    /// </para>
    /// <para>
    /// <b>"Form Visible" and "Form Subcategory" are prefixed, not written as "Visible" and
    /// "Subcategory".</b> Every pseudo-value below shares one dictionary with the element's real
    /// Revit parameters, and <see cref="ReadElementParameters"/> runs after these lines and
    /// overwrites any key it also uses. Revit itself has parameters literally named "Visible" and
    /// "Subcategory", so both were being silently destroyed: the pseudo-value's boolean was
    /// replaced by Revit's own "Visible" parameter, and — the damaging case — the pseudo-value's
    /// subcategory NAME was replaced by an ElementId-valued "Subcategory" parameter that cannot
    /// re-derive a subcategory by name, which is what a rebuild needs. A live capture of
    /// ME_SingleDuctTerminalUnit_R24 proved this, not inspection; that family has no form
    /// subcategory so nothing was lost there, but a library census found form subcategories in
    /// 14.5% of model families, and in every one the name was being destroyed.
    /// </para>
    /// </remarks>
    private static void ReadForms(
        Document doc, FamilyManager manager, ElementChoice choice, FamilyReference reference)
    {
        List<GenericForm> forms = Collect<GenericForm>(doc, choice);

        foreach (Element element in forms)
        {
            try
            {
                var form = (GenericForm)element;

                string name = SafeRead(() => form.Name) is { Length: > 0 } named
                    ? named
                    : element.GetType().Name;

                var snapshot = new ElementSnapshot
                {
                    Category = "Form",
                    Name = name,
                    UniqueId = element.UniqueId,
                    ElementId = SafeRead(() => ElementIdToString(element.Id)),
                };

                AddString(snapshot, "Form Type", element.GetType().Name);
                AddString(snapshot, "Is Solid", BoolString(SafeBool(() => form.IsSolid)));
                AddString(snapshot, "Form Visible", BoolString(SafeBool(() => form.Visible)));
                AddString(snapshot, "Form Subcategory", SafeRead(() => form.Subcategory.Then(c => c.Name)));

                try
                {
                    FamilyElementVisibility visibility = form.GetVisibility();
                    AddString(snapshot, "Shown In Coarse", BoolString(visibility.IsShownInCoarse));
                    AddString(snapshot, "Shown In Medium", BoolString(visibility.IsShownInMedium));
                    AddString(snapshot, "Shown In Fine", BoolString(visibility.IsShownInFine));
                    AddString(snapshot, "Shown In Plan RCP Cut", BoolString(visibility.IsShownInPlanRCPCut));
                    AddString(snapshot, "Shown In Top Bottom", BoolString(visibility.IsShownInTopBottom));
                    AddString(snapshot, "Shown In Front Back", BoolString(visibility.IsShownInFrontBack));
                    AddString(snapshot, "Shown In Left Right", BoolString(visibility.IsShownInLeftRight));
                    GC.KeepAlive(visibility);
                }
                catch (Exception ex)
                {
                    reference.Warnings.Add(
                        $"Failed to read visibility for form '{snapshot.Name}': {ex.Message}");
                }

                ReadElementParameters(element, manager, snapshot, reference);
                reference.Elements.Add(snapshot);
            }
            catch (Exception ex)
            {
                reference.Warnings.Add("Failed to read a geometry form: " + ex.Message);
            }
        }
    }

    /// <summary>
    /// Geometry combinations: forms that are joined, or cut by a void. <see cref="ReadGeometry"/> adds the
    /// resulting shape.
    /// </summary>
    /// <remarks>
    /// Found live on Revit 2024: a member returns no geometry unless hidden objects are asked for, and then
    /// its shape from before it was joined or cut. Only the combination has the result.
    /// </remarks>
    private static void ReadCombinations(
        Document doc, FamilyManager manager, ElementChoice choice, FamilyReference reference)
    {
        foreach (GeomCombination combination in Collect<GeomCombination>(doc, choice))
        {
            try
            {
                var snapshot = new ElementSnapshot
                {
                    Category = CombinationCategory,
                    Name = SafeRead(() => combination.Name) is { Length: > 0 } named
                        ? named
                        : combination.GetType().Name,
                    UniqueId = combination.UniqueId,
                    ElementId = SafeRead(() => ElementIdToString(combination.Id)),
                };

                try
                {
                    // Sorted, because Revit does not document the order.
                    snapshot.Members = Held.Items<Element>(combination.AllMembers)
                        .Select(member => member.UniqueId)
                        .OrderBy(id => id, StringComparer.Ordinal)
                        .ToList();
                }
                catch (Exception ex)
                {
                    reference.Warnings.Add(
                        $"Failed to read the members of geometry combination '{snapshot.UniqueId}': {ex.GetType().FullName}.");
                }

                ReadElementParameters(combination, manager, snapshot, reference);
                reference.Elements.Add(snapshot);
            }
            catch (Exception ex)
            {
                reference.Warnings.Add($"Failed to read a geometry combination: {ex.GetType().FullName}.");
            }
            GC.KeepAlive(combination);
        }
    }

    /// <summary>
    /// Filled regions, recorded by identity, type and boundary counts. <see cref="ReadGeometry"/> adds
    /// the filled face, whose edges are the boundary.
    /// </summary>
    private static void ReadFilledRegions(
        Document doc, FamilyManager manager, ElementChoice choice, FamilyReference reference)
    {
        List<FilledRegion> regions = Collect<FilledRegion>(doc, choice);

        foreach (Element element in regions)
        {
            try
            {
                var region = (FilledRegion)element;

                var snapshot = new ElementSnapshot
                {
                    Category = "Filled Region",
                    Name = SafeRead(() => element.Name),
                    UniqueId = element.UniqueId,
                    ElementId = SafeRead(() => ElementIdToString(element.Id)),
                };

                AddString(snapshot, "Is Masking", BoolString(SafeBool(() => region.IsMasking)));

                IList<CurveLoop>? boundaries = SafeRead(() => region.GetBoundaries());
                AddDouble(snapshot, "Loop Count", boundaries?.Count);
                AddDouble(snapshot, "Curve Count", boundaries?.Sum(loop => loop.NumberOfCurves()));
                GC.KeepAlive(boundaries);

                ReadElementParameters(element, manager, snapshot, reference);
                reference.Elements.Add(snapshot);
            }
            catch (Exception ex)
            {
                reference.Warnings.Add("Failed to read a filled region: " + ex.Message);
            }
        }
    }

    /// <summary>
    /// Text notes: full text, placement, alignment and type. Name is a truncated display form;
    /// the untruncated text is recorded separately as the "Text" value.
    /// </summary>
    private static void ReadTextNotes(
        Document doc, FamilyManager manager, ElementChoice choice, FamilyReference reference)
    {
        List<TextNote> notes = Collect<TextNote>(doc, choice);

        foreach (Element element in notes)
        {
            try
            {
                var note = (TextNote)element;

                string? text = SafeRead(() => note.Text);
                string displayName = "Text Note";
                if (text is { Length: > 0 } nonEmpty)
                {
                    string cleaned = nonEmpty.Replace('\r', ' ').Replace('\n', ' ').Trim();
                    if (cleaned.Length > 0)
                        displayName = cleaned.Length > 80 ? cleaned.Substring(0, 80) : cleaned;
                }

                var snapshot = new ElementSnapshot
                {
                    Category = "Text Note",
                    Name = displayName,
                    UniqueId = element.UniqueId,
                    ElementId = SafeRead(() => ElementIdToString(element.Id)),
                };

                AddString(snapshot, "Text", text);
                AddPoint(snapshot, "Coord", SafeRead(() => note.Coord));
                AddPoint(snapshot, "Base Direction", SafeRead(() => note.BaseDirection));
                AddPoint(snapshot, "Up Direction", SafeRead(() => note.UpDirection));
                AddDouble(snapshot, "Width", SafeDouble(() => note.Width));
                AddDouble(snapshot, "Height", SafeDouble(() => note.Height));
                AddDouble(snapshot, "Leader Count", SafeInt(() => note.LeaderCount));
                AddString(snapshot, "Horizontal Alignment", SafeRead(() => note.HorizontalAlignment.ToString()));
                AddString(snapshot, "Vertical Alignment", SafeRead(() => note.VerticalAlignment.ToString()));
                AddString(snapshot, "Keep Rotated Text Readable",
                    SafeRead(() => note.KeepRotatedTextReadable.ToString()));
                AddString(snapshot, "Text Note Type", SafeRead(() => note.TextNoteType.Then(t => t.Name)));

                ReadElementParameters(element, manager, snapshot, reference);
                reference.Elements.Add(snapshot);
            }
            catch (Exception ex)
            {
                reference.Warnings.Add("Failed to read a text note: " + ex.Message);
            }
        }
    }

    /// <summary>
    /// Dimensions and alignments, into <see cref="FamilyReference.Dimensions"/> rather than
    /// <see cref="FamilyReference.Elements"/> — these are relations between references, not
    /// elements in their own right.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Over-capture, not filtering.</b> This reads every <c>Dimension</c> element the document
    /// holds, including the ones Revit generates itself under "Automatic Sketch Dimensions".
    /// Filtering them would need a <c>BuiltInCategory</c> identity that could not be verified
    /// against the local 2024 reference, and keying on the localized display name would silently
    /// capture nothing on a non-English Revit. Over-capturing is visible in a diff; silently
    /// dropping is not.
    /// </para>
    /// </remarks>
    private static void ReadDimensions(Document doc, ElementChoice choice, FamilyReference reference)
    {
        List<Dimension> dimensions = Collect<Dimension>(doc, choice);

        foreach (Element element in dimensions)
        {
            try
            {
                var dimension = (Dimension)element;

                int? segmentCount = SafeInt(() => dimension.NumberOfSegments);
                double? value = SafeNullableDouble(() => dimension.Value);

                var snapshot = new DimensionSnapshot
                {
                    UniqueId = element.UniqueId,
                    ElementId = SafeRead(() => ElementIdToString(element.Id)),
                    SegmentCount = segmentCount ?? 0,
                    Value = value,
                    // Revit reports NumberOfSegments == 0 for a single-segment dimension as well as
                    // for an alignment, so segment count alone cannot separate them - but a
                    // single-segment dimension carries a Value and an alignment does not. Validated
                    // against FamilyDiff's independently written extractor: applied to its 23
                    // recorded dimensions for this family, this rule reproduces its own 13-Alignment
                    // / 10-Dimension split exactly (13 with no segments and no value, 7
                    // single-segment carrying a value, 3 multi-segment). A confirmed rule, not a
                    // guess.
                    Kind = (segmentCount ?? 0) == 0 && value is null ? "Alignment" : "Dimension",
                    StyleType = SafeRead(() => dimension.DimensionType.Then(t => t.StyleType.ToString())),
                    Label = SafeRead(() => dimension.FamilyLabel.Then(p => p.Definition).Then(d => d.Name)),
                    IsLocked = SafeBool(() => dimension.IsLocked) ?? false,
                    // The model slot is bool?; the Revit property is plain bool, so null here means
                    // the read itself failed, not that the dimension has no equality state.
                    AreSegmentsEqual = SafeBool(() => dimension.AreSegmentsEqual),
                    ValueString = SafeRead(() => dimension.ValueString),
                };

                ReadDimensionEndpoints(doc, dimension, snapshot);

                reference.Dimensions.Add(snapshot);
            }
            catch (Exception ex)
            {
                reference.Warnings.Add("Failed to read a dimension: " + ex.Message);
            }
        }

        reference.Dimensions.Sort((a, b) =>
            string.CompareOrdinal(a.UniqueId ?? string.Empty, b.UniqueId ?? string.Empty));
    }

    /// <summary>
    /// One endpoint per <see cref="Reference"/> in <c>dimension.References</c>, order preserved.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <see cref="RelationEndpoint.Anchor"/> is classified by the RESOLVED ELEMENT'S TYPE, never by
    /// the reference type. In FamilyDiff's capture of this family, all 49 endpoints report
    /// <c>REFERENCE_TYPE_SURFACE</c> — including every one of the 31 landing on a reference plane —
    /// so the reference type carries no information about re-derivability; only the resolved
    /// element does.
    /// </para>
    /// <para>
    /// The element NAME cannot be used either: an <c>Extrusion</c> reports
    /// <c>Name == "Extrusion"</c>, so a non-empty name would wrongly read as author-given. The
    /// default is <c>"Geometry"</c> deliberately — claiming re-derivability wrongly is the dangerous
    /// error, so anything not known to be re-derivable falls to the conservative side.
    /// </para>
    /// </remarks>
    private static void ReadDimensionEndpoints(Document doc, Dimension dimension, DimensionSnapshot snapshot)
    {
        foreach (Reference dimensionReference in Held.Items<Reference>(dimension.References))
        {
            Element? target = SafeRead(() => doc.GetElement(dimensionReference.ElementId));

            snapshot.Endpoints.Add(new RelationEndpoint
            {
                StableReference = SafeRead(() => dimensionReference.ConvertToStableRepresentation(doc)),
                ReferenceType = SafeRead(() => dimensionReference.ElementReferenceType.ToString()),
                ElementUniqueId = SafeRead(() => target?.UniqueId),
                ElementId = SafeRead(() => ElementIdToString(target?.Id)),
                ElementName = SafeRead(() => target?.Name),
                ElementCategory = SafeRead(() => target?.Category.Then(c => c.Name)),
                Anchor = target switch
                {
                    null => "Unresolved",
                    ReferencePlane => "ReferencePlane",
                    Level => "NamedElement",
                    FamilyInstance => "NamedElement",
                    _ => "Geometry",
                },
            });
            GC.KeepAlive(target);
        }
    }

    /// <summary>
    /// Family size lookup tables, into <see cref="FamilyReference.SizeTables"/>.
    /// </summary>
    /// <remarks>
    /// The cells travel as values, not as a file reference, because a rebuild that restores the
    /// <c>size_lookup(...)</c> formula text without the table it reads produces a family that
    /// loads, flexes, passes every parameter comparison and is silently the wrong size.
    /// </remarks>
    private static void ReadSizeTables(Document doc, FamilyReference reference)
    {
        ElementId? familyId = SafeRead(() => doc.OwnerFamily.Then(f => f.Id));
        if (familyId is null) return;

        FamilySizeTableManager? manager;
        try
        {
            manager = FamilySizeTableManager.GetFamilySizeTableManager(doc, familyId);
        }
        catch (Exception ex)
        {
            reference.Warnings.Add("Failed to read the family's size table manager: " + ex.Message);
            return;
        }

        // Null is the normal answer for a family with no size tables, not an error.
        if (manager is null) return;

        IList<string> names;
        try
        {
            names = manager.GetAllSizeTableNames();
        }
        catch (Exception ex)
        {
            reference.Warnings.Add("Failed to enumerate size tables: " + ex.Message);
            return;
        }

        var tables = new List<SizeTableSnapshot>();
        foreach (string name in names.OrderBy(n => n, StringComparer.Ordinal))
        {
            try
            {
                FamilySizeTable table = manager.GetSizeTable(name);
                var snapshot = new SizeTableSnapshot { Name = name };

                int columnCount = table.NumberOfColumns;
                for (int c = 0; c < columnCount; c++)
                {
                    FamilySizeTableColumn header = table.GetColumnHeader(c);
                    snapshot.Columns.Add(new SizeTableColumnDef
                    {
                        Name = SafeRead(() => header.Name),
                        SpecTypeId = SafeRead(() => header.GetSpecTypeId().Then(t => t.TypeId)),
                        UnitTypeId = SafeRead(() => header.GetUnitTypeId().Then(t => t.TypeId)),
                    });
                    GC.KeepAlive(header);
                }

                int rowCount = table.NumberOfRows;
                for (int r = 0; r < rowCount; r++)
                {
                    var row = new List<string?>();
                    for (int c = 0; c < columnCount; c++)
                    {
                        // Copied into locals before the lambda closes over them - a for loop's
                        // control variables are shared across iterations, unlike a foreach's, so a
                        // lambda capturing r/c directly would silently read the wrong cell. Same
                        // pattern InspectDocumentCommand.WriteSizeTables already uses.
                        int rowIndex = r;
                        int columnIndex = c;
                        row.Add(SafeRead(() => table.AsValueString(rowIndex, columnIndex)));
                    }

                    snapshot.Rows.Add(row);
                }

                tables.Add(snapshot);
                GC.KeepAlive(table);
            }
            catch (Exception ex)
            {
                reference.Warnings.Add($"Failed to read the size table '{name}': {ex.Message}");
            }
        }

        GC.KeepAlive(manager);
        tables.Sort((a, b) => string.CompareOrdinal(a.Name ?? string.Empty, b.Name ?? string.Empty));
        reference.SizeTables.AddRange(tables);
    }

    private static void AddString(ElementSnapshot snapshot, string name, string? value)
    {
        if (string.IsNullOrEmpty(value)) return;

        snapshot.Values[name] = new ParameterValue { AsString = value, Display = value };
    }

    /// <summary>
    /// A pseudo-value that yields to a real Revit parameter of the same name instead of racing it.
    /// </summary>
    /// <remarks>
    /// The inverse of <see cref="AddString"/>, and what lets a caller write a pseudo-value *after*
    /// <see cref="ReadElementParameters"/> without breaking the ordering rule in that method's
    /// remarks. The rule exists because a pseudo-value written first is overwritten with no error
    /// and no warning; an explicit absence check leaves the real parameter with exactly the same
    /// precedence and makes the outcome legible at the call site. Use this only where the
    /// pseudo-value and a same-named parameter mean the same thing — where they mean different
    /// things, the key still needs a distinguishing prefix.
    /// </remarks>
    private static void AddStringIfAbsent(ElementSnapshot snapshot, string name, string? value)
    {
        if (snapshot.Values.ContainsKey(name)) return;

        AddString(snapshot, name, value);
    }

    /// <summary>Renders a nullable bool as "True"/"False", or null when the read itself failed.</summary>
    private static string? BoolString(bool? value) => value is null ? null : (value.Value ? "True" : "False");

    private static bool? SafeBool(Func<bool> read)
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
    /// Line weight, which Revit returns as a nullable int — its own "not set" is meaningful, and
    /// distinct from the read having failed. Both collapse to null here because
    /// <see cref="AddDouble"/> omits the key either way, and the coverage warning already says the
    /// reader looked.
    /// </summary>
    private static double? SafeLineWeight(Category category, GraphicsStyleType styleType)
    {
        try
        {
            return category.GetLineWeight(styleType);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// The typed shared-parameter summary. Sourced from the family parameters that report
    /// <c>IsShared</c> rather than from <c>SharedParameterElement</c>, because it is the binding
    /// this family actually uses that matters, not every definition the document happens to know.
    /// </summary>
    /// <remarks>
    /// Ordered by GUID, which is the shared parameter's identity — two shared parameters may carry
    /// the same name, and it is precisely the GUID that distinguishes them.
    /// </remarks>
    private static void ReadSharedParameters(List<MappedParameter> parameters, FamilyReference reference)
    {
        var shared = new List<SharedParameterRef>();

        foreach (MappedParameter mapped in parameters)
        {
            if (!mapped.Definition.IsShared) continue;

            try
            {
                Definition definition = mapped.Source.Definition;
                shared.Add(new SharedParameterRef
                {
                    Name = mapped.Definition.Name,
                    Guid = mapped.Definition.SharedGuid,
                    DataType = GetDataTypeId(definition),
                    ParameterGroup = GetGroupTypeId(definition),
                });
                GC.KeepAlive(definition);
            }
            catch (Exception ex)
            {
                reference.Warnings.Add(
                    $"Failed to read the shared parameter '{mapped.Definition.Name}': {ex.Message}");
            }
        }

        shared.Sort((a, b) => string.CompareOrdinal(a.Guid ?? string.Empty, b.Guid ?? string.Empty));
        reference.SharedParameters.AddRange(shared);
    }

    /// <summary>
    /// Records an <c>XYZ</c> as three separate numeric values rather than one formatted string.
    /// A diff can then report that one ordinate moved, and no double ever round-trips through text.
    /// </summary>
    private static void AddPoint(ElementSnapshot snapshot, string prefix, XYZ? point)
    {
        if (point is null) return;

        AddDouble(snapshot, prefix + " X", SafeDouble(() => point.X));
        AddDouble(snapshot, prefix + " Y", SafeDouble(() => point.Y));
        AddDouble(snapshot, prefix + " Z", SafeDouble(() => point.Z));
    }

    private static void AddDouble(ElementSnapshot snapshot, string name, double? value)
    {
        if (value is null) return;

        snapshot.Values[name] = new ParameterValue
        {
            AsDouble = value,
            Display = value.Value.ToString("R", CultureInfo.InvariantCulture),
        };
    }

    private static ParameterValue ReadElementValue(Parameter parameter)
    {
        var value = new ParameterValue();
        if (!parameter.HasValue) return value;

        switch (parameter.StorageType)
        {
            case StorageType.Double:
                value.AsDouble = UnsetDouble.ToZero(parameter.AsDouble());
                break;
            case StorageType.Integer:
                value.AsInteger = parameter.AsInteger();
                break;
            case StorageType.String:
                value.AsString = parameter.AsString();
                break;
            case StorageType.ElementId:
                value.AsElementId = ElementIdToString(parameter.AsElementId());
                break;
        }

        string? valueString = parameter.AsValueString();
        value.Display = !string.IsNullOrEmpty(valueString)
            ? valueString
            : value.AsString
              ?? value.AsDouble?.ToString("R", CultureInfo.InvariantCulture)
              ?? value.AsInteger?.ToString(CultureInfo.InvariantCulture)
              ?? value.AsElementId;

        return value;
    }

    /// <summary>
    /// The geometry of everything in <see cref="FamilyReference.Elements"/>, as in a project capture: one
    /// procedure, whatever the element is. Nothing here asks for its class or its coverage category.
    /// </summary>
    /// <remarks>
    /// Runs after the sort, so that the order of its warnings is the order of the elements.
    /// </remarks>
    private static void ReadGeometry(Document doc, CaptureScope? scope, FamilyReference reference)
    {
        reference.Geometry = new Dictionary<string, GeometryBlob>(StringComparer.Ordinal);

        // One reader for all of them: it tests each distinct shape once.
        bool summary = scope?.Geometry == GeometryLevels.Summary;
        var reader = new GeometryReader(new GeometryReadOptions { TestRebuild = !summary && scope?.RebuildTested != false });
        var table = new GeometryTable("element", reference.Geometry, reference.Warnings);
        foreach (ElementSnapshot snapshot in reference.Elements)
        {
            if (string.IsNullOrEmpty(snapshot.UniqueId))
                continue;

            table.Add(
                () => snapshot.UniqueId!,
                () =>
                {
                    // A subcategory is recorded as an element but is not one: its id finds nothing.
                    if (doc.GetElement(snapshot.UniqueId) is not { } element)
                        return new GeometryReading(null, new Dictionary<string, GeometryBlob>(), Array.Empty<string>());

                    ElementGeometry read = reader.Read(element);
                    GC.KeepAlive(element);
                    return summary
                        ? new GeometryReading(read.Node is null ? null : GeometryReduction.Summary(read.Node),
                            read.Blobs.ToDictionary(b => b.Key, b => GeometryReduction.Summary(b.Value), StringComparer.Ordinal), read.Problems)
                        : new GeometryReading(read.Node, read.Blobs, read.Problems);
                },
                _ => geometry => snapshot.Geometry = geometry);
        }

        reference.Warnings.Add(table.Summary(
            $"{table.Elements} of the {reference.Elements.Count} elements of this capture have any"));
    }

    /// <summary>What a reader of the recorded geometry has to know to show it correctly.</summary>
    private static void RecordGeometryCoverage(FamilyManager manager, FamilyReference reference)
    {
        string? type = SafeRead(() => manager.CurrentType.Then(t => t.Name));
        reference.Warnings.Add(
            "Capture coverage (sRfa.Capture): the geometry of every element in Elements IS read, at "
            + "fine detail, without the objects Revit hides, and in the family's coordinates. An element "
            + "without any gave none that way, or could not be read, and then a warning names it. "
            + "It is that of one family type only, the one that was current"
            + (string.IsNullOrEmpty(type) ? "" : $" ('{type}')")
            + ". A form is recorded whether or not it is visible, and a void as a solid turned "
            + "inside out, with a negative volume: see the form's Form Visible, Shown In and Is Solid values "
            + "before showing it. A form that is joined or cut has none of its own: the Geometry Combination that "
            + "lists it in members has the resulting shape. Face materials are "
            + "UniqueIds of materials, which this capture does not list.");

        var members = new HashSet<string>(
            reference.Elements.SelectMany(e => e.Members ?? new List<string>()), StringComparer.Ordinal);
        List<string> empty = reference.Elements
            .Where(e => e.Category == CombinationCategory && e.Geometry is null && !members.Contains(e.UniqueId!))
            .Select(e => e.UniqueId!)
            .ToList();
        if (empty.Count > 0)
        {
            reference.Warnings.Add(
                $"Partial capture (sRfa.Capture): {empty.Count} geometry combinations have no geometry, so nothing "
                + "here shows the shape of the forms they join or cut: " + string.Join(", ", empty) + ".");
        }
    }

    /// <summary>
    /// State the reader's coverage — both halves of it — so no empty collection has to be guessed at.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The gap half is unchanged in purpose: an empty materials/images slot in <c>Elements</c> must
    /// not be mistaken for a family that genuinely has none — that read never happened.
    /// </para>
    /// <para>
    /// The <b>covered</b> half is what lets each phase land without a schema bump. Until phase 1,
    /// every collection this reader left empty was declared unread, so "empty" always meant
    /// "unknown". Now that reference planes, nested families, shared parameters, dimensions,
    /// family settings, size tables, forms, combinations, filled regions and text notes are read, empty means the
    /// family has none — the opposite claim, from identical bytes. Saying so positively keeps that
    /// a <i>statement</i> rather than an inference, which is the same principle behind the
    /// relation-baseline gate removed in phase 2. A schema version would carry this more cheaply
    /// for machines and remains the right next step; this does not depend on it.
    /// </para>
    /// </remarks>
    private static void RecordCoverage(CaptureScope? scope, FamilyReference reference)
    {
        // The golden at tests/sRvt.Model.Tests/TestData/Capture/ME_SingleDuctTerminalUnit_R24.family.json
        // carries these texts. Nothing headless runs this reader, so a change here needs a new capture
        // from a live Revit session. Do not edit the golden to compensate.
        if (scope?.Geometry == GeometryLevels.None)
        {
            reference.Warnings.Add("Partial capture (sRfa.Capture): geometry was not asked for, so no element has any here "
                                   + "whatever the family contains.");
        }

        if (scope is not null && (!scope.AllElements || scope.Selection is not null))
        {
            reference.Warnings.Add(
                "Partial capture (sRfa.Capture): only some elements were asked for; scope says which. Connectors, reference "
                + "planes, nested families, curves, dimensions, forms, combinations, filled regions and text notes that "
                + "are missing here may be in the family. Parameters, types, shared parameters, author-created "
                + "subcategories, family settings and size lookup tables ARE read in full.");
        }
        else reference.Warnings.Add(
            "Capture coverage (sRfa.Capture): parameters, types, connectors, reference planes, "
            + "nested family definitions and instances, shared parameters, model/detail/symbolic "
            + "curves, author-created subcategories, dimensions and alignments, family settings, "
            + "size lookup tables, geometry forms, geometry combinations, filled regions and text notes "
            + "ARE read. An empty list for any of those means the family contains none.");
        reference.Warnings.Add(
            "Partial capture (sRfa.Capture): materials and images were not read, so Elements omits "
            + "them regardless of what the family contains.");
        reference.Warnings.Add(
            "Partial capture (sRfa.Capture): geometry forms are recorded by identity, subcategory, "
            + "visibility and resulting geometry. Their sketches, paths and offsets are not captured, so "
            + "a form can be rebuilt from this record as a shape, but not as the same parametric form.");
        reference.Warnings.Add(
            "Partial capture (sRfa.Capture): filled regions are recorded by identity, type, "
            + "boundary counts and resulting geometry, whose edges are the boundary. Their sketches are "
            + "not captured.");
        reference.Warnings.Add(
            "Capture coverage (sRfa.Capture): every element, dimension and dimension endpoint "
            + "records its Revit ElementId alongside its UniqueId. An ElementId is document-scoped "
            + "and is NOT stable across a reload into a project, a version upgrade, or a rebuild "
            + "from this record - compare it only within one document's lineage.");
        reference.Warnings.Add(
            "Capture coverage (sRfa.Capture): the identity built-in parameters Type Id, Host Id, "
            + "Family, Family and Type, and duct/pipe connector System Classification ARE read, "
            + "via explicit built-in lookups rather than GetOrderedParameters. An empty slot for "
            + "one of those means the element does not carry it.");
        reference.Warnings.Add(
            "Partial capture (sRfa.Capture): the built-in identity parameters Category, Design "
            + "Option, Family Name, Type Name, Type and Area are NOT read. GetOrderedParameters "
            + "omits them and each one's display name maps to more than one BuiltInParameter "
            + "member, so reading them would mean guessing which - and a wrong guess returns null, "
            + "which is indistinguishable from an absent parameter. An absent key for any of those "
            + "is therefore unknown, not 'the element has none'.");
        reference.Warnings.Add(
            "Capture coverage (sRfa.Capture): Domain and System Classification ARE read on every "
            + "connector, from the typed ConnectorElement members. System Classification comes from "
            + "the duct or pipe built-in parameter where the connector has one and from the typed "
            + "property otherwise, so that one key carries an integer with a localised display on "
            + "duct and pipe connectors and a locale-stable enum member name elsewhere - compare it "
            + "as a display string, not as a storage slot. A connector missing either key means the "
            + "typed read threw, and a separate warning names that connector.");
    }

    /// <summary>
    /// <c>FamilyParameter.IsReporting</c>, which this reader previously wrote as an unconditional
    /// <c>null</c> on the grounds that it exists only on some releases.
    /// </summary>
    /// <remarks>
    /// The library census read it on every parameter of all 3,232 families in the Revit 2024
    /// library without a single failure, and found 51 families using it. Whether it compiles on
    /// 2022 and 2023 is a separate question that the ten-configuration build answers directly —
    /// each configuration compiles against its own release's reference assemblies, so a missing
    /// member is a build error naming it rather than a runtime surprise. No guard is written here
    /// speculatively; if a release needs one the compiler will say which.
    /// </remarks>
    private static bool? GetIsReporting(FamilyParameter parameter)
    {
        try
        {
            return parameter.IsReporting;
        }
        catch (Exception)
        {
            // null is "not recorded", which is honest; false would be a claim.
            return null;
        }
    }

    /// <summary>
    /// Evaluates a probe expression, yielding null for whatever it throws. One property that throws
    /// on one element is a data point, not a reason to lose the element.
    /// </summary>
    private static T? SafeRead<T>(Func<T?> read) where T : class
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

    /// <summary>A number as it is recorded: see <see cref="UnsetDouble"/>. Null when the read fails.</summary>
    private static double? SafeDouble(Func<double> read)
    {
        try
        {
            return UnsetDouble.ToZero(read());
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// Same shape as <see cref="SafeDouble"/>, for probes whose result is already nullable —
    /// <c>Dimension.Value</c> being the case that forced this, since <c>double? read()</c> cannot
    /// be passed where <see cref="SafeDouble"/> expects a plain <c>double</c>.
    /// </summary>
    private static double? SafeNullableDouble(Func<double?> read)
    {
        try
        {
            return read() is { } value ? UnsetDouble.ToZero(value) : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static int? SafeInt(Func<int> read)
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

    private static string SafeFamilyName(Document doc)
    {
        try
        {
            string title = doc.Title;
            return string.IsNullOrEmpty(title) ? "Unnamed" : Path.GetFileNameWithoutExtension(title);
        }
        catch
        {
            return "Unnamed";
        }
    }

    private static int? ReadCategoryId(Document doc, FamilyReference? reference)
    {
        try
        {
            ElementId? id = doc.OwnerFamily.Then(f => f.FamilyCategory).Then(c => c.Id);
            if (id is null) return null;

            long raw = ElementIdToLong(id);
            if (raw < int.MinValue || raw > int.MaxValue)
            {
                reference?.Warnings.Add(
                    "Family category id " + raw.ToString(CultureInfo.InvariantCulture)
                    + " does not fit the schema's 32-bit CategoryId; recorded as null.");
                return null;
            }

            return (int)raw;
        }
        catch (Exception ex)
        {
            reference?.Warnings.Add("Failed to read the family category id: " + ex.Message);
            return null;
        }
    }

    // --- cross-version API drift -----------------------------------------------------------
    //
    // The symbols come from Nice3point.Revit.Sdk, confirmed by querying DefineConstants rather
    // than assumed: an R24 build defines REVIT2024, REVIT2024_OR_GREATER, REVIT2023_OR_GREATER
    // and REVIT2022_OR_GREATER; an R22 build defines only REVIT2022 and REVIT2022_OR_GREATER.
    //
    // Each branch compiles against that release's own reference assemblies, so a clean build
    // across all ten configurations proves these members EXIST on each. It does not prove they
    // behave identically - only a live session per release can show that.

    /// <summary>
    /// The parameter's data type. <b>No version guard is needed</b>, which contradicts the
    /// assumption carried in FamilyDiff's extractor.
    /// </summary>
    /// <remarks>
    /// FamilyDiff branches here on <c>#if R21 || R22</c>, calling the older
    /// <c>Definition.GetSpecTypeId()</c> on 2022 with the comment "GetDataType() not yet present"
    /// - explicitly marked "unverified (no local 2021/2022 refs)". With the Revit 2022 reference
    /// assemblies actually restored, that turns out to be wrong for 2022: <c>GetDataType()</c>
    /// exists and compiles clean, while <c>GetSpecTypeId()</c> is already marked
    /// <c>[Obsolete]</c> there ("deprecated in Revit 2022 ... please use the GetDataType() method
    /// instead") and produces CS0618.
    ///
    /// So the guard was not merely unnecessary on 2022 - it selected the deprecated call. 2021 is
    /// untested and outside this add-in's range; the claim may well hold there.
    /// </remarks>
    private static string? GetDataTypeId(Definition definition)
    {
        return definition.GetDataType().Then(t => t.TypeId);
    }

    private static string? GetGroupTypeId(Definition definition)
    {
#if REVIT2024_OR_GREATER
        return definition.GetGroupTypeId().Then(t => t.TypeId);
#else
        // 2022/2023: GetGroupTypeId() is unavailable; the BuiltInParameterGroup enum name is the
        // stable identifier. Note this makes DataTypeId/GroupTypeId encodings differ by release -
        // a diff across releases will report changes that are encoding drift, not edits.
        return definition.ParameterGroup.ToString();
#endif
    }

    private static string? GetBuiltInId(Definition definition)
    {
        if (definition is InternalDefinition internalDefinition &&
            internalDefinition.BuiltInParameter != BuiltInParameter.INVALID)
        {
            // Pinned name: Enum.ToString picks among aliased values differently by runtime and Revit release.
            return EnumNames.Canonical(internalDefinition.BuiltInParameter);
        }

        return null;
    }

    private static long ElementIdToLong(ElementId id)
    {
#if REVIT2024_OR_GREATER
        return id.Value;          // 64-bit accessor; IntegerValue is deprecated from 2024
#else
        return id.IntegerValue;   // 2022/2023
#endif
    }

    private static string? ElementIdToString(ElementId? id) =>
        id is null ? null : ElementIdToLong(id).ToString(CultureInfo.InvariantCulture);
}
