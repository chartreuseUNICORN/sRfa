using System;
using System.Collections.Generic;

namespace sRfa;

/// <summary>
/// Structural, deep, null-tolerant equality for <see cref="FamilyReference"/> and everything
/// beneath it. Strings compare ordinally, doubles by bit pattern, dates on ticks and Kind, list
/// order is significant, and dictionaries compare by key ignoring order.
/// </summary>
public sealed class FamilyReferenceComparer : IEqualityComparer<FamilyReference>
{
    /// <summary>The shared instance. The comparer is stateless.</summary>
    public static readonly FamilyReferenceComparer Instance = new FamilyReferenceComparer();

    /// <summary>Deep structural equality. Two nulls are equal; one null is not.</summary>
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
               && ListEquals(x.Warnings, y.Warnings, Str);
    }

    /// <summary>Hash consistent with <see cref="Equals(FamilyReference?, FamilyReference?)"/>.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="obj"/> is null.</exception>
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

        // Hashes only collection counts, not contents; consistent with Equals since counts differ implies inequality.
        hash = Mix(hash, obj.Parameters?.Count ?? -1);
        hash = Mix(hash, obj.Types?.Count ?? -1);
        hash = Mix(hash, obj.Elements?.Count ?? -1);
        hash = Mix(hash, obj.Dimensions?.Count ?? -1);
        hash = Mix(hash, obj.NestedFamilies?.Count ?? -1);
        hash = Mix(hash, obj.SharedParameters?.Count ?? -1);
        hash = Mix(hash, obj.SizeTables?.Count ?? -1);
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
               && DictEquals(a.Associations, b.Associations, Str);
    }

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

    /// <summary>Bit-pattern comparison, not <c>==</c>; distinguishes <c>-0.0</c> from <c>0.0</c>.</summary>
    private static bool Dbl(double? a, double? b)
    {
        if (a is null || b is null) return a is null && b is null;
        return BitConverter.DoubleToInt64Bits(a.Value) == BitConverter.DoubleToInt64Bits(b.Value);
    }

    /// <summary>Compares both ticks and <see cref="DateTime.Kind"/>.</summary>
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

    /// <summary>Key-set equality plus per-key value equality. Order is ignored.</summary>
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
    // FNV-1a style, hand-written since System.HashCode is unavailable on netstandard2.0.

    private const int Seed = unchecked((int)2166136261);

    private static int Mix(int hash, int value) => unchecked((hash ^ value) * 16777619);

    private static int StrHash(string? value) =>
        value is null ? 0 : StringComparer.Ordinal.GetHashCode(value);
}
