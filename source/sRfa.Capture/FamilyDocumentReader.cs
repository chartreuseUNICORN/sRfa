using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Autodesk.Revit.DB;

namespace sRfa.Capture;

/// <summary>
/// Reads a live family <see cref="Document"/> into a schema v1 <see cref="FamilyReference"/>.
/// Pure read: opens no transaction and mutates nothing. Captures parameters, types, elements,
/// dimensions, size tables and family settings; not materials or images.
/// </summary>
public static class FamilyDocumentReader
{
    /// <summary>
    /// Reads <paramref name="doc"/> into a model, or returns <c>null</c> with the failure text in
    /// <paramref name="error"/>. Never throws.
    /// </summary>
    public static FamilyReference? TryRead(Document doc, out string? error)
    {
        try
        {
            error = null;
            return Read(doc);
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
    public static FamilyReference Read(Document doc)
    {
        if (doc is null) throw new ArgumentNullException(nameof(doc));
        if (!doc.IsFamilyDocument)
            throw new ArgumentException("Document is not a family document.", nameof(doc));

        FamilyManager manager = doc.FamilyManager;

        var reference = new FamilyReference
        {
            SchemaVersion = SchemaVersions.Current,
            FamilyName = SafeFamilyName(doc),
            SourcePath = string.IsNullOrEmpty(doc.PathName) ? doc.Title : doc.PathName,
            RevitVersion = doc.Application.VersionNumber,
            Category = doc.OwnerFamily?.FamilyCategory?.Name,
            CapturedUtc = DateTime.UtcNow,
        };

        reference.CategoryId = ReadCategoryId(doc, reference);

        var parameters = ReadParameters(manager, reference);
        reference.Parameters.AddRange(parameters.Select(p => p.Definition));
        ReadTypes(manager, parameters, reference);
        ReadSharedParameters(parameters, reference);

        ReadConnectors(doc, manager, reference);
        ReadReferencePlanes(doc, manager, reference);
        ReadNestedFamilies(doc, manager, reference);
        ReadCurves(doc, manager, reference);
        ReadSubcategories(doc, reference);

        ReadFamilySettings(doc, manager, reference);
        ReadForms(doc, manager, reference);
        ReadFilledRegions(doc, manager, reference);
        ReadTextNotes(doc, manager, reference);
        ReadDimensions(doc, reference);
        ReadSizeTables(doc, reference);

        // Sorted explicitly by category then UniqueId, so element order is deterministic.
        reference.Elements.Sort(CompareElements);

        RecordCoverage(reference);
        return reference;
    }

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

        // Ordinal is captured from enumeration order before the name sort below, to preserve
        // the family's authored parameter order.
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
            }
            catch (Exception ex)
            {
                reference.Warnings.Add("Failed to read a family parameter: " + ex.Message);
            }
        }

        mapped.Sort((a, b) => string.CompareOrdinal(a.Definition.Name, b.Definition.Name));

        return mapped;
    }

    /// <summary>Reads family types, emitted in name order rather than Revit's enumeration order (which is not stable).</summary>
    private static void ReadTypes(
        FamilyManager manager, List<MappedParameter> parameters, FamilyReference reference)
    {
        foreach (FamilyType type in manager.Types
                     .Cast<FamilyType>()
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

        // No value for this type yields an all-null cell, not a zero.
        if (!type.HasValue(parameter)) return value;

        switch (parameter.StorageType)
        {
            case StorageType.Double:
                value.AsDouble = type.AsDouble(parameter);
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

        // AsValueString is the units-aware display form; fall back to the raw typed value.
        string? valueString = type.AsValueString(parameter);
        value.Display = !string.IsNullOrEmpty(valueString)
            ? valueString
            : value.AsString
              ?? value.AsDouble?.ToString("R", CultureInfo.InvariantCulture)
              ?? value.AsInteger?.ToString(CultureInfo.InvariantCulture)
              ?? value.AsElementId;

        return value;
    }

    /// <summary>Connectors, with the family parameter associations driving each.</summary>
    private static void ReadConnectors(Document doc, FamilyManager manager, FamilyReference reference)
    {
        // Ordered by UniqueId, since names are not unique (may collide or be empty).
        List<Element> connectors = new FilteredElementCollector(doc)
            .OfClass(typeof(ConnectorElement))
            .ToElements()
            .OrderBy(e => e.UniqueId, StringComparer.Ordinal)
            .ToList();

        int index = 0;
        foreach (Element connector in connectors)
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
                reference.Elements.Add(snapshot);
            }
            catch (Exception ex)
            {
                reference.Warnings.Add("Failed to read a connector element: " + ex.Message);
            }
        }
    }

    /// <summary>
    /// Every literal Revit parameter on one element, plus its associated family parameter.
    /// Must be called last, after any pseudo-values written into the same
    /// <see cref="ElementSnapshot.Values"/> dictionary — this overwrites keys that collide with
    /// real Revit parameter names, so pseudo-value keys must carry a distinguishing prefix.
    /// </summary>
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
    /// HVAC connectors have it — are NOT fixed by this list, and cannot be: no BuiltInParameter
    /// exposes System Classification for the electrical domain at all. Only the typed
    /// <c>ConnectorElement.SystemClassification</c> property reaches it, which would have to be a
    /// prefixed pseudo-value rather than a parameter. Also declared as an open gap.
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
            string? name = parameter.Definition?.Name;
            if (string.IsNullOrEmpty(name)) return;
            if (!overwrite && snapshot.Values.ContainsKey(name!)) return;

            snapshot.Values[name!] = ReadElementValue(parameter);

            FamilyParameter? associated = manager.GetAssociatedFamilyParameter(parameter);
            string? associatedName = associated?.Definition?.Name;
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
    /// Reference planes, with bubble/free/normal points matching the
    /// <c>NewReferencePlane(bubbleEnd, freeEnd, cutVec, view)</c> creation arguments.
    /// </summary>
    private static void ReadReferencePlanes(Document doc, FamilyManager manager, FamilyReference reference)
    {
        List<Element> planes = new FilteredElementCollector(doc)
            .OfClass(typeof(ReferencePlane))
            .ToElements()
            .OrderBy(e => e.UniqueId, StringComparer.Ordinal)
            .ToList();

        int index = 0;
        foreach (Element element in planes)
        {
            index++;
            try
            {
                var plane = (ReferencePlane)element;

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
    private static void ReadNestedFamilies(Document doc, FamilyManager manager, FamilyReference reference)
    {
        ElementId? ownerId = SafeRead(() => doc.OwnerFamily?.Id);

        var definitions = new List<NestedFamilyRef>();
        foreach (Element element in new FilteredElementCollector(doc).OfClass(typeof(Family)).ToElements())
        {
            try
            {
                // Skip the document's own owner family; it is the subject, not something nested.
                if (ownerId is not null && element.Id == ownerId) continue;

                var family = (Family)element;
                definitions.Add(new NestedFamilyRef
                {
                    Name = SafeRead(() => family.Name),
                    Category = SafeRead(() => family.FamilyCategory?.Name),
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

        List<Element> instances = new FilteredElementCollector(doc)
            .OfClass(typeof(FamilyInstance))
            .ToElements()
            .OrderBy(e => e.UniqueId, StringComparer.Ordinal)
            .ToList();

        foreach (Element element in instances)
        {
            try
            {
                var instance = (FamilyInstance)element;
                string? familyName = SafeRead(() => instance.Symbol?.Family?.Name);
                string? typeName = SafeRead(() => instance.Symbol?.Name);

                var snapshot = new ElementSnapshot
                {
                    Category = "Nested Family",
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

    /// <summary>Linework: model curves, detail curves and symbolic curves (all derive from <c>CurveElement</c>).</summary>
    private static void ReadCurves(Document doc, FamilyManager manager, FamilyReference reference)
    {
        List<Element> curves = new FilteredElementCollector(doc)
            .OfClass(typeof(CurveElement))
            .ToElements()
            .OrderBy(e => e.UniqueId, StringComparer.Ordinal)
            .ToList();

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
                    // Element.Name on a curve is its line style (recorded separately below).
                    Name = element.GetType().Name,
                    UniqueId = element.UniqueId,
                    ElementId = SafeRead(() => ElementIdToString(element.Id)),
                };

                AddString(snapshot, "Line Style", SafeRead(() => curveElement.LineStyle?.Name));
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
            reference.Warnings.Add(
                $"Curve '{snapshot.UniqueId}' is a {curve.GetType().Name}; its control points were "
                + "not captured, so it cannot be rebuilt from this record.");
        }

        Plane? plane = SafeRead(() => curveElement.SketchPlane?.GetPlane());
        if (plane is null) return;

        AddPoint(snapshot, "Plane Origin", SafeRead(() => plane.Origin));
        AddPoint(snapshot, "Plane Normal", SafeRead(() => plane.Normal));
    }

    /// <summary>
    /// Author-created subcategories of the family's own category. Revit's built-in subcategories
    /// are angle-bracketed (<c>&lt;Hidden Lines&gt;</c>, <c>&lt;Overhead&gt;</c>) and excluded.
    /// </summary>
    private static void ReadSubcategories(Document doc, FamilyReference reference)
    {
        Category? parent = SafeRead(() => doc.OwnerFamily?.FamilyCategory);
        if (parent is null) return;

        var children = new List<Category>();
        try
        {
            foreach (Category child in parent.SubCategories)
                children.Add(child);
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
                    // Category has an Id but no UniqueId.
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
                AddString(snapshot, "Material", SafeRead(() => child.Material?.Name));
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
    /// Family-level settings on <see cref="Document.OwnerFamily"/>: placement type, in-place,
    /// parametric, curtain panel, conceptual mass, plus behavioural parameters read via
    /// <see cref="ReadElementParameters"/>.
    /// </summary>
    private static void ReadFamilySettings(Document doc, FamilyManager manager, FamilyReference reference)
    {
        try
        {
            Family family = doc.OwnerFamily;

            var snapshot = new ElementSnapshot
            {
                Category = "Family Settings",
                // OwnerFamily.Name is empty until the family is loaded into a project.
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
    /// Geometry forms — identity, subcategory and visibility only; not a geometry capture, so a
    /// form here cannot be rebuilt from this record. "Form Visible"/"Form Subcategory" are prefixed
    /// to avoid colliding with Revit's own same-named parameters read later by <see cref="ReadElementParameters"/>.
    /// </summary>
    private static void ReadForms(Document doc, FamilyManager manager, FamilyReference reference)
    {
        List<Element> forms = new FilteredElementCollector(doc)
            .OfClass(typeof(GenericForm))
            .ToElements()
            .OrderBy(e => e.UniqueId, StringComparer.Ordinal)
            .ToList();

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
                AddString(snapshot, "Form Subcategory", SafeRead(() => form.Subcategory?.Name));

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
    /// Filled regions, recorded by identity, type and boundary counts. Boundary curves are not
    /// captured, so a region here cannot be rebuilt from this record.
    /// </summary>
    private static void ReadFilledRegions(Document doc, FamilyManager manager, FamilyReference reference)
    {
        List<Element> regions = new FilteredElementCollector(doc)
            .OfClass(typeof(FilledRegion))
            .ToElements()
            .OrderBy(e => e.UniqueId, StringComparer.Ordinal)
            .ToList();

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

                ReadElementParameters(element, manager, snapshot, reference);
                reference.Elements.Add(snapshot);

                reference.Warnings.Add(
                    $"Filled region '{snapshot.UniqueId}' boundary curves were not captured, so it "
                    + "cannot be rebuilt from this record.");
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
    private static void ReadTextNotes(Document doc, FamilyManager manager, FamilyReference reference)
    {
        List<Element> notes = new FilteredElementCollector(doc)
            .OfClass(typeof(TextNote))
            .ToElements()
            .OrderBy(e => e.UniqueId, StringComparer.Ordinal)
            .ToList();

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
                AddString(snapshot, "Text Note Type", SafeRead(() => note.TextNoteType?.Name));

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
    /// elements in their own right. Reads every <c>Dimension</c> element without filtering,
    /// including Revit's own automatic sketch dimensions.
    /// </summary>
    private static void ReadDimensions(Document doc, FamilyReference reference)
    {
        List<Element> dimensions = new FilteredElementCollector(doc)
            .OfClass(typeof(Dimension))
            .ToElements()
            .OrderBy(e => e.UniqueId, StringComparer.Ordinal)
            .ToList();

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
                    // NumberOfSegments == 0 for both an alignment and a single-segment dimension;
                    // a single-segment dimension carries a Value and an alignment does not.
                    Kind = (segmentCount ?? 0) == 0 && value is null ? "Alignment" : "Dimension",
                    StyleType = SafeRead(() => dimension.DimensionType?.StyleType.ToString()),
                    Label = SafeRead(() => dimension.FamilyLabel?.Definition?.Name),
                    IsLocked = SafeBool(() => dimension.IsLocked) ?? false,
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
    /// <see cref="RelationEndpoint.Anchor"/> is classified by the resolved element's type, not the
    /// reference type (which carries no re-derivability information). Defaults to
    /// <c>"Geometry"</c> conservatively when re-derivability is not known.
    /// </summary>
    private static void ReadDimensionEndpoints(Document doc, Dimension dimension, DimensionSnapshot snapshot)
    {
        foreach (Reference dimensionReference in dimension.References)
        {
            Element? target = SafeRead(() => doc.GetElement(dimensionReference.ElementId));

            snapshot.Endpoints.Add(new RelationEndpoint
            {
                StableReference = SafeRead(() => dimensionReference.ConvertToStableRepresentation(doc)),
                ReferenceType = SafeRead(() => dimensionReference.ElementReferenceType.ToString()),
                ElementUniqueId = SafeRead(() => target?.UniqueId),
                ElementId = SafeRead(() => ElementIdToString(target?.Id)),
                ElementName = SafeRead(() => target?.Name),
                ElementCategory = SafeRead(() => target?.Category?.Name),
                Anchor = target switch
                {
                    null => "Unresolved",
                    ReferencePlane => "ReferencePlane",
                    Level => "NamedElement",
                    FamilyInstance => "NamedElement",
                    _ => "Geometry",
                },
            });
        }
    }

    /// <summary>
    /// Family size lookup tables, into <see cref="FamilyReference.SizeTables"/>. Cells travel as
    /// values rather than a file reference, so the table data survives independent of the file.
    /// </summary>
    private static void ReadSizeTables(Document doc, FamilyReference reference)
    {
        ElementId? familyId = SafeRead(() => doc.OwnerFamily?.Id);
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

        // Null means the family has no size tables, not an error.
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
                        SpecTypeId = SafeRead(() => header.GetSpecTypeId()?.TypeId),
                        UnitTypeId = SafeRead(() => header.GetUnitTypeId()?.TypeId),
                    });
                }

                int rowCount = table.NumberOfRows;
                for (int r = 0; r < rowCount; r++)
                {
                    var row = new List<string?>();
                    for (int c = 0; c < columnCount; c++)
                    {
                        // Copied to locals: the lambda would otherwise close over the loop variables.
                        int rowIndex = r;
                        int columnIndex = c;
                        row.Add(SafeRead(() => table.AsValueString(rowIndex, columnIndex)));
                    }

                    snapshot.Rows.Add(row);
                }

                tables.Add(snapshot);
            }
            catch (Exception ex)
            {
                reference.Warnings.Add($"Failed to read the size table '{name}': {ex.Message}");
            }
        }

        tables.Sort((a, b) => string.CompareOrdinal(a.Name ?? string.Empty, b.Name ?? string.Empty));
        reference.SizeTables.AddRange(tables);
    }

    private static void AddString(ElementSnapshot snapshot, string name, string? value)
    {
        if (string.IsNullOrEmpty(value)) return;

        snapshot.Values[name] = new ParameterValue { AsString = value, Display = value };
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

    /// <summary>Line weight; "not set" and a failed read both collapse to null.</summary>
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
    /// The typed shared-parameter summary, sourced from family parameters with <c>IsShared</c> set.
    /// Ordered by GUID, the shared parameter's identity (names may collide).
    /// </summary>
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
                value.AsDouble = parameter.AsDouble();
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
    /// States the reader's coverage — both what is read and what is not — into
    /// <see cref="FamilyReference.Warnings"/>, so no empty collection has to be guessed at.
    /// </summary>
    private static void RecordCoverage(FamilyReference reference)
    {
        reference.Warnings.Add(
            "Capture coverage (sRfa.Capture): parameters, types, connectors, reference planes, "
            + "nested family definitions and instances, shared parameters, model/detail/symbolic "
            + "curves, author-created subcategories, dimensions and alignments, family settings, "
            + "size lookup tables, geometry forms, filled regions and text notes ARE read. An "
            + "empty list for any of those means the family contains none.");
        reference.Warnings.Add(
            "Partial capture (sRfa.Capture): materials and images were not read, so Elements omits "
            + "them regardless of what the family contains.");
        reference.Warnings.Add(
            "Partial capture (sRfa.Capture): geometry forms are recorded by identity, subcategory "
            + "and visibility only. Their solid geometry is not captured, so a form listed here "
            + "cannot be rebuilt from this record.");
        reference.Warnings.Add(
            "Partial capture (sRfa.Capture): filled regions are recorded by identity, type and "
            + "boundary counts only. Their boundary curves are not captured, so a region listed "
            + "here cannot be rebuilt from this record.");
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
            "Partial capture (sRfa.Capture): System Classification is NOT read for electrical "
            + "connectors, only for duct and pipe connectors. No BuiltInParameter exposes it in the "
            + "electrical domain; only the typed ConnectorElement.SystemClassification property "
            + "reaches it. An electrical connector with no System Classification key here has not "
            + "been shown to lack one.");
    }

    /// <summary><c>FamilyParameter.IsReporting</c>, null if the read fails.</summary>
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

    /// <summary>Evaluates a probe expression, yielding null for whatever it throws.</summary>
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

    private static double? SafeDouble(Func<double> read)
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

    /// <summary>Same shape as <see cref="SafeDouble"/>, for probes whose result is already nullable.</summary>
    private static double? SafeNullableDouble(Func<double?> read)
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
            ElementId? id = doc.OwnerFamily?.FamilyCategory?.Id;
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
    // Each build configuration compiles against its own Revit release's reference assemblies,
    // so a missing member across all ten configurations is a build error, not a runtime surprise.

    // Revit 2022+: GetDataType() exists and GetSpecTypeId() is [Obsolete].
    private static string? GetDataTypeId(Definition definition)
    {
        ForgeTypeId dataType = definition.GetDataType();
        return dataType?.TypeId;
    }

    private static string? GetGroupTypeId(Definition definition)
    {
#if REVIT2024_OR_GREATER
        ForgeTypeId group = definition.GetGroupTypeId();
        return group?.TypeId;
#else
        // 2022/2023: GetGroupTypeId() is unavailable; use the BuiltInParameterGroup enum name.
        return definition.ParameterGroup.ToString();
#endif
    }

    private static string? GetBuiltInId(Definition definition)
    {
        if (definition is InternalDefinition internalDefinition &&
            internalDefinition.BuiltInParameter != BuiltInParameter.INVALID)
        {
            return internalDefinition.BuiltInParameter.ToString();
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
