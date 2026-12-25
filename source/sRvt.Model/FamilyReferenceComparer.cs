using System;
using System.Collections.Generic;

namespace sRvt;

/// <summary>
/// Structural equality for <see cref="FamilyReference"/> and everything beneath it.
/// </summary>
/// <remarks>
/// <para>
/// The v1 model is mutable classes (docs/PLAN.md — FamilyDiff's POCO style), which means
/// reference equality and nothing else. That is fine for a snapshot being filled in by an
/// extractor and fatal for the one assertion this library exists to support:
/// <c>Deserialize(Serialize(x))</c> must equal <c>x</c>. This supplies the equality the class
/// choice gave up. Records would have provided it for free — but only shallowly, since a record
/// holding a <c>List&lt;T&gt;</c> still compares that list by reference, so a deep walk would
/// have been needed either way.
/// </para>
/// <para>
/// <b>This is deliberately strict, not lenient.</b> It is a round-trip oracle for a format whose
/// contract is byte-identity, so it answers "would these serialize to the same bytes", not "are
/// these about the same family". Concretely: strings compare ordinally, doubles compare by their
/// bit pattern (so <c>-0.0</c> differs from <c>0.0</c>, although the writer now prints both as "0"),
/// <see cref="DateTime"/> compares on <see cref="DateTime.Kind"/> as well as ticks (a local-kind
/// timestamp writes an offset where a UTC one writes "Z"), and list order is significant because
/// the canonical format preserves array order. Dictionaries are the one exception: they compare
/// by key, ignoring order, because the canonical writer sorts every object's keys anyway and
/// insertion order therefore cannot survive a round trip in the first place. Geometry is compared by
/// <see cref="DocumentCaptureComparer"/>, to which <c>-0.0</c> and <c>0.0</c> are one number, as they
/// are in the bytes.
/// </para>
/// <para>
/// Null-tolerant throughout, including inside collections. Legacy files can and do carry explicit
/// <c>null</c> in slots a later schema made mandatory, and a comparer that throws on the data the
/// legacy readers are built to accept would be useless for testing them.
/// </para>
/// </remarks>
public sealed class FamilyReferenceComparer : IEqualityComparer<FamilyReference>
{
    /// <summary>The shared instance. The comparer is stateless.</summary>
    public static readonly FamilyReferenceComparer Instance = new FamilyReferenceComparer();

    public bool Equals(FamilyReference? x, FamilyReference? y)
    {
        if (ReferenceEquals(x, y)) return true;
        if (x is null || y is null) return false;

        return x.SchemaVersion == y.SchemaVersion
               && Str(x.FamilyName, y.FamilyName)
               && Str(x.SourcePath, y.SourcePath)
               && Str(x.RevitVersion, y.RevitVersion)
               && Str(x.Category, y.Category)
               && x.CategoryId == y.CategoryId
               && SameInstant(x.CapturedUtc, y.CapturedUtc)
               && ListEquals(x.Parameters, y.Parameters, ParameterDefEquals)
               && ListEquals(x.Types, y.Types, TypeEquals)
               && ListEquals(x.Elements, y.Elements, ElementEquals)
               && ListEquals(x.Dimensions, y.Dimensions, DimensionEquals)
               && ListEquals(x.NestedFamilies, y.NestedFamilies, NestedEquals)
               && ListEquals(x.SharedParameters, y.SharedParameters, SharedEquals)
               && ListEquals(x.SizeTables, y.SizeTables, SizeTableEquals)
               && DictEquals(x.Geometry, y.Geometry, DocumentCaptureComparer.BlobEquals)
               && DocumentCaptureComparer.ScopeEquals(x.Scope, y.Scope)
               && ListEquals(x.Warnings, y.Warnings, Str);
    }

    public int GetHashCode(FamilyReference obj)
    {
        if (obj is null) throw new ArgumentNullException(nameof(obj));

        var hash = Seed;
        hash = Mix(hash, obj.SchemaVersion);
        hash = Mix(hash, StrHash(obj.FamilyName));
        hash = Mix(hash, StrHash(obj.SourcePath));
        hash = Mix(hash, StrHash(obj.RevitVersion));
        hash = Mix(hash, StrHash(obj.Category));
        hash = Mix(hash, obj.CategoryId.GetHashCode());
        hash = Mix(hash, obj.CapturedUtc?.Ticks.GetHashCode() ?? 0);
        hash = Mix(hash, obj.CapturedUtc is null ? -1 : (int)obj.CapturedUtc.Value.Kind);

        // Only the counts, not the contents. Hashing the whole tree would walk every parameter of
        // every type on every lookup, and the equality check below it is the expensive-but-exact
        // part; this just has to be consistent with Equals, which counts are.
        hash = Mix(hash, obj.Parameters?.Count ?? -1);
        hash = Mix(hash, obj.Types?.Count ?? -1);
        hash = Mix(hash, obj.Elements?.Count ?? -1);
        hash = Mix(hash, obj.Dimensions?.Count ?? -1);
        hash = Mix(hash, obj.NestedFamilies?.Count ?? -1);
        hash = Mix(hash, obj.SharedParameters?.Count ?? -1);
        hash = Mix(hash, obj.SizeTables?.Count ?? -1);
        hash = Mix(hash, obj.Geometry?.Count ?? -1);
        hash = Mix(hash, obj.Warnings?.Count ?? -1);
        return hash;
    }

    // ---- per-type comparisons ----

    private static bool ParameterDefEquals(ParameterDef? a, ParameterDef? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null) return false;

        return Str(a.Name, b.Name)
               && Str(a.DataTypeId, b.DataTypeId)
               && Str(a.GroupTypeId, b.GroupTypeId)
               && a.IsInstance == b.IsInstance
               && Str(a.Formula, b.Formula)
               && Str(a.StorageType, b.StorageType)
               && a.IsShared == b.IsShared
               && Str(a.SharedGuid, b.SharedGuid)
               && Str(a.BuiltInId, b.BuiltInId)
               && a.IsReporting == b.IsReporting
               && a.Order == b.Order;
    }

    private static bool TypeEquals(FamilyTypeSnapshot? a, FamilyTypeSnapshot? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null) return false;

        return Str(a.Name, b.Name)
               && DictEquals(a.Values, b.Values, ValueEquals);
    }

    private static bool ElementEquals(ElementSnapshot? a, ElementSnapshot? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null) return false;

        return Str(a.Category, b.Category)
               && Str(a.Name, b.Name)
               && Str(a.UniqueId, b.UniqueId)
               && Str(a.ElementId, b.ElementId)
               && DictEquals(a.Values, b.Values, ValueEquals)
               && DictEquals(a.Associations, b.Associations, Str)
               && MembersEqual(a.Members, b.Members)
               && DocumentCaptureComparer.NodeGeometryEquals(a.Geometry, b.Geometry);
    }

    /// <summary>Not recorded and recorded as empty are different claims, and serialize differently.</summary>
    private static bool MembersEqual(List<string>? a, List<string>? b) =>
        a is null || b is null ? a is null && b is null : ListEquals(a, b, Str);

    private static bool ValueEquals(ParameterValue? a, ParameterValue? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null) return false;

        return Dbl(a.AsDouble, b.AsDouble)
               && a.AsInteger == b.AsInteger
               && Str(a.AsString, b.AsString)
               && Str(a.AsElementId, b.AsElementId)
               && Str(a.Display, b.Display);
    }

    private static bool DimensionEquals(DimensionSnapshot? a, DimensionSnapshot? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null) return false;

        return Str(a.UniqueId, b.UniqueId)
               && Str(a.ElementId, b.ElementId)
               && Str(a.Kind, b.Kind)
               && Str(a.StyleType, b.StyleType)
               && Str(a.Label, b.Label)
               && a.IsLocked == b.IsLocked
               && a.AreSegmentsEqual == b.AreSegmentsEqual
               && a.SegmentCount == b.SegmentCount
               && Dbl(a.Value, b.Value)
               && Str(a.ValueString, b.ValueString)
               && ListEquals(a.Endpoints, b.Endpoints, EndpointEquals);
    }

    private static bool EndpointEquals(RelationEndpoint? a, RelationEndpoint? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null) return false;

        return Str(a.StableReference, b.StableReference)
               && Str(a.ElementUniqueId, b.ElementUniqueId)
               && Str(a.ElementId, b.ElementId)
               && Str(a.ElementName, b.ElementName)
               && Str(a.ElementCategory, b.ElementCategory)
               && Str(a.ReferenceType, b.ReferenceType)
               && Str(a.Anchor, b.Anchor);
    }

    private static bool NestedEquals(NestedFamilyRef? a, NestedFamilyRef? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null) return false;

        return Str(a.Name, b.Name) && Str(a.Category, b.Category);
    }

    private static bool SharedEquals(SharedParameterRef? a, SharedParameterRef? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null) return false;

        return Str(a.Name, b.Name)
               && Str(a.Guid, b.Guid)
               && Str(a.DataType, b.DataType)
               && Str(a.ParameterGroup, b.ParameterGroup);
    }

    private static bool SizeTableEquals(SizeTableSnapshot? a, SizeTableSnapshot? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null) return false;

        return Str(a.Name, b.Name)
               && ListEquals(a.Columns, b.Columns, SizeTableColumnEquals)
               && ListEquals(a.Rows, b.Rows, RowEquals);
    }

    private static bool SizeTableColumnEquals(SizeTableColumnDef? a, SizeTableColumnDef? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null) return false;

        return Str(a.Name, b.Name)
               && Str(a.SpecTypeId, b.SpecTypeId)
               && Str(a.UnitTypeId, b.UnitTypeId);
    }

    private static bool RowEquals(List<string?>? a, List<string?>? b) => ListEquals(a, b, Str);

    // ---- primitives ----

    private static bool Str(string? a, string? b) => string.Equals(a, b, StringComparison.Ordinal);

    /// <summary>
    /// Bit-pattern comparison, not <c>==</c>, so no two doubles with different G17 text can
    /// compare equal. Since the writer folds <c>-0.0</c> into "0" (cross-runtime determinism, see
    /// <c>InvariantDoubleConverter.Text</c>) this is stricter than the bytes for that one value:
    /// <c>-0.0</c> and <c>0.0</c> compare unequal here yet serialize identically. Strict-but-safe
    /// was kept over loosening the oracle.
    /// </summary>
    private static bool Dbl(double? a, double? b)
    {
        if (a is null || b is null) return a is null && b is null;
        return BitConverter.DoubleToInt64Bits(a.Value) == BitConverter.DoubleToInt64Bits(b.Value);
    }

    /// <summary>
    /// Ticks and <see cref="DateTime.Kind"/> both. Kind is not cosmetic here: it decides whether
    /// the canonical writer emits "Z" or a numeric UTC offset, so two values with identical ticks
    /// and different kinds serialize to different bytes.
    /// </summary>
    private static bool SameInstant(DateTime? a, DateTime? b)
    {
        if (a is null || b is null) return a is null && b is null;
        return a.Value.Ticks == b.Value.Ticks && a.Value.Kind == b.Value.Kind;
    }

    private static bool ListEquals<T>(List<T>? a, List<T>? b, Func<T?, T?, bool> item)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null) return false;
        if (a.Count != b.Count) return false;

        for (var i = 0; i < a.Count; i++)
        {
            if (!item(a[i], b[i])) return false;
        }

        return true;
    }

    /// <summary>
    /// Key-set equality plus per-key value equality. Order is ignored on purpose: the canonical
    /// writer sorts every object's keys, so a dictionary's insertion order is destroyed by the
    /// first serialization and asserting on it would make every round trip fail.
    /// </summary>
    private static bool DictEquals<T>(
        Dictionary<string, T>? a,
        Dictionary<string, T>? b,
        Func<T?, T?, bool> value)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null) return false;
        if (a.Count != b.Count) return false;

        foreach (var kvp in a)
        {
            if (!b.TryGetValue(kvp.Key, out var other)) return false;
            if (!value(kvp.Value, other)) return false;
        }

        return true;
    }

    // ---- hashing ----
    //
    // FNV-1a style, written out by hand because System.HashCode does not exist on
    // netstandard2.0 and Microsoft.Bcl.HashCode would be a second runtime dependency — which the
    // AppDomain budget in docs/VISION.md does not allow for a convenience.

    private const int Seed = unchecked((int)2166136261);

    private static int Mix(int hash, int value) => unchecked((hash ^ value) * 16777619);

    private static int StrHash(string? value) =>
        value is null ? 0 : StringComparer.Ordinal.GetHashCode(value);
}
