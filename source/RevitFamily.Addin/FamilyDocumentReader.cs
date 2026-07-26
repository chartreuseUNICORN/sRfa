using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Autodesk.Revit.DB;

namespace RevitFamily.Addin;

/// <summary>
/// Reads a live family <see cref="Document"/> into a schema v1 <see cref="FamilyReference"/>.
/// Pure read: opens no transaction and mutates nothing.
/// </summary>
/// <remarks>
/// <para>
/// <b>Coverage is deliberately partial.</b> This captures the envelope, parameter definitions,
/// family types with their values, and connectors with their parameter associations. It does not
/// capture materials, images, nested families, reference planes, geometry forms, dimensions or
/// alignments. Those belong to the full extractor, and merging FamilyDiff's and FamilyForge's
/// extractors into one is a much larger job than this add-in is meant to be.
/// </para>
/// <para>
/// <b>Every gap is recorded in <see cref="FamilyReference.Warnings"/>, and that is the important
/// part.</b> Absence in this model is meaningful — an empty <c>Dimensions</c> list is documented to
/// mean "the source did not record any". Without the warnings, a capture from this reader would be
/// indistinguishable from a family that genuinely has no dimensions, and a diff against a fuller
/// capture would report deletions that never happened. That is the same class of mistake as the
/// relation-baseline gate removed in phase 2: inferring what a file means from something other than
/// what it says.
/// </para>
/// <para>
/// Per-item failures are collected as warnings rather than thrown. A family that cannot be read
/// perfectly should still produce an honest partial capture; the alternative is a modeller losing
/// the whole operation to one malformed parameter.
/// </para>
/// </remarks>
public static class FamilyDocumentReader
{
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
            // OwnerFamily / FamilyCategory null-returns are undocumented; null means "unknown",
            // which the model defines as distinct from "absent".
            Category = doc.OwnerFamily?.FamilyCategory?.Name,
            CapturedUtc = DateTime.UtcNow,
        };

        // After construction, not in the initializer: it reports its own failures into
        // reference.Warnings, which does not exist until the object does.
        reference.CategoryId = ReadCategoryId(doc, reference);

        var parameters = ReadParameters(manager, reference);
        reference.Parameters.AddRange(parameters.Select(p => p.Definition));
        ReadTypes(manager, parameters, reference);
        ReadConnectors(doc, manager, reference);

        RecordCoverageGaps(reference);
        return reference;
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

        foreach (FamilyParameter parameter in manager.GetParameters().Cast<FamilyParameter>())
        {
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
                    // Not read: FamilyParameter exposes IsReporting only on some releases, and a
                    // wrong `false` is worse than an honest null - the model defines null as
                    // "not recorded".
                    IsReporting = null,
                }));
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

        // A type that has no value for the parameter yields an all-null cell rather than a zero.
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
    private static void ReadConnectors(Document doc, FamilyManager manager, FamilyReference reference)
    {
        // Ordered by UniqueId for the determinism reason given on ReadTypes. A FilteredElementCollector
        // guarantees no order either, and UniqueId is the only key here that is both stable within
        // the document and actually unique — this family has two connectors both named "Global", so
        // name alone would leave their relative order to chance. It also makes the fallback numbering
        // below deterministic: with an unordered source, an unnamed connector could be "Connector 1"
        // in one capture and "Connector 3" in the next.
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
                };

                foreach (Parameter parameter in connector.GetOrderedParameters())
                {
                    try
                    {
                        string? name = parameter.Definition?.Name;
                        if (string.IsNullOrEmpty(name)) continue;

                        snapshot.Values[name!] = ReadElementValue(parameter);

                        FamilyParameter? associated = manager.GetAssociatedFamilyParameter(parameter);
                        string? associatedName = associated?.Definition?.Name;
                        if (!string.IsNullOrEmpty(associatedName))
                            snapshot.Associations[name!] = associatedName!;
                    }
                    catch (Exception ex)
                    {
                        reference.Warnings.Add(
                            $"Failed to read a parameter on connector '{snapshot.Name}': {ex.Message}");
                    }
                }

                reference.Elements.Add(snapshot);
            }
            catch (Exception ex)
            {
                reference.Warnings.Add("Failed to read a connector element: " + ex.Message);
            }
        }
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
    /// State what this reader did not look at, so an empty collection is never mistaken for a
    /// family that genuinely has none. See the class remarks.
    /// </summary>
    private static void RecordCoverageGaps(FamilyReference reference)
    {
        reference.Warnings.Add(
            "Partial capture (RevitFamily.Addin): materials, images, nested families, reference "
            + "planes and geometry forms were not read, so Elements contains connectors only.");
        reference.Warnings.Add(
            "Partial capture (RevitFamily.Addin): dimensions and alignments were not read, so "
            + "Dimensions is empty regardless of what the family contains.");
        reference.Warnings.Add(
            "Partial capture (RevitFamily.Addin): NestedFamilies and SharedParameters were not "
            + "read and are empty. Do not diff this capture against a fuller one and read the "
            + "absences as deletions.");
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
        ForgeTypeId dataType = definition.GetDataType();
        return dataType?.TypeId;
    }

    private static string? GetGroupTypeId(Definition definition)
    {
#if REVIT2024_OR_GREATER
        ForgeTypeId group = definition.GetGroupTypeId();
        return group?.TypeId;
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
