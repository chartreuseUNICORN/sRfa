// Revit-FREE, like every file in this assembly (see FamilyModel.cs): Revit enums are named here by
// their full type name as a string, and read through System.Enum and reflection only.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;

namespace sRfa;

/// <summary>
/// The one name a capture writes for an enum value, pinned so it does not depend on the .NET
/// runtime, the Revit release, or aliases a later release adds.
/// </summary>
/// <remarks>
/// <para>
/// Revit enums alias values (24 <c>BuiltInParameter</c> values have two to six names on 2023 to
/// 2026, e.g. -1001301 is <c>CASEWORK_WIDTH</c>, <c>DOOR_WIDTH</c>, <c>FAMILY_WIDTH_PARAM</c>, ...),
/// and <c>Enum.ToString</c> picks among them differently by runtime and by release: measured on
/// one Revit 2024 RevitAPI.dll, -1001302 is <c>WINDOW_THICKNESS</c> on .NET Framework 4.8 and
/// <c>FURNITURE_THICKNESS</c> on .NET 8; on .NET 8, -1002001 is <c>SYMBOL_NAME_PARAM</c> with the
/// 2023 dll and <c>ALL_MODEL_TYPE_NAME</c> with 2024's. 22 of the 24 groups disagree somewhere.
/// </para>
/// <para>
/// The rule, in order: (1) a value in <see cref="PreferredNames"/> is written with that name,
/// when the running enum defines it for that value; (2) a value with exactly one name is written
/// with it (this is what <c>ToString</c> returns too); (3) any other aliased value gets the
/// ordinal-smallest of its names, which is runtime-independent but can change if a later release
/// adds an alias that sorts earlier, so a new alias group belongs in the table. A value with no
/// name gets <c>null</c> (or <c>ToString</c>, for <see cref="Canonical(Enum)"/>).
/// </para>
/// <para>
/// The table holds every alias group found in RevitAPI.dll 2023 to 2026, each pinned to the name
/// Revit 2024's <c>Enum.ToString</c> returns on .NET Framework 4.8 — the release and runtime
/// the checked-in family goldens were captured on, so a family reader adopting this rule writes
/// those files unchanged.
/// </para>
/// </remarks>
public static class EnumNames
{
    /// <summary>Pinned names, by enum full type name, then value. Do not change an entry: it renames a key in every capture.</summary>
    public static IReadOnlyDictionary<string, IReadOnlyDictionary<long, string>> PreferredNames { get; } =
        new Dictionary<string, IReadOnlyDictionary<long, string>>(StringComparer.Ordinal)
        {
            ["Autodesk.Revit.DB.BuiltInParameter"] = new Dictionary<long, string>
            {
                [-1141011] = "FABRICATION_SEC_SIZE",
                [-1141010] = "FABRICATION_PRI_SIZE",
                [-1140988] = "MEP_SPOT_CENTERLINE_ELEVATION",
                [-1140987] = "FABRICATION_SPOT_BOTTOM_ELEVATION_INCLUDE_INSULATION_OF_PART",
                [-1140986] = "FABRICATION_SPOT_BOTTOM_ELEVATION_OF_PART",
                [-1140985] = "MEP_SPOT_TOP_ELEVATION_INCLUDE_INSULATION",
                [-1140984] = "FABRICATION_SPOT_TOP_ELEVATION_OF_PART",
                [-1017021] = "REBAR_SHAPE_ALLOWED_BAR_TYPES",
                [-1010003] = "GENERIC_DEPTH",
                [-1007907] = "CURVE_BOTTOM_LEVEL",
                [-1007900] = "ARC_CURVE_CNTR_MRK_VISIBLE",
                [-1002002] = "SYMBOL_FAMILY_NAME_PARAM",
                [-1002001] = "SYMBOL_NAME_PARAM",
                [-1001405] = "WINDOW_TYPE_ID",
                [-1001303] = "WINDOW_INSET",
                [-1001302] = "WINDOW_THICKNESS",
                [-1001301] = "DOOR_WIDTH",
                [-1001300] = "GENERIC_HEIGHT",
                [-1001211] = "WINDOW_OPERATION_TYPE",
                [-1001208] = "CURTAIN_WALL_PANELS_FINISH",
                [-1001207] = "CASEWORK_CONSTRUCTION_TYPE",
                [-1001206] = "DOOR_FIRE_RATING",
                [-1001205] = "ALL_MODEL_COST",
                [-1001203] = "ALL_MODEL_MARK",
            },
            ["Autodesk.Revit.DB.ACADVersion"] = new Dictionary<long, string> { [28] = "Default" },
            ["Autodesk.Revit.DB.BaseLoadOn"] = new Dictionary<long, string> { [-1] = "kBySpaceType" },
            ["Autodesk.Revit.DB.ConnectorType"] = new Dictionary<long, string> { [32] = "MainSurface" },
            ["Autodesk.Revit.DB.DGNFileFormat"] = new Dictionary<long, string> { [20] = "Default" },
            ["Autodesk.Revit.DB.DigitGroupingSymbol"] = new Dictionary<long, string> { [3] = "Apostrophe" },
            ["Autodesk.Revit.DB.Mechanical.OccupancyUnit"] = new Dictionary<long, string> { [-1] = "BySpaceType" },
            ["Autodesk.Revit.DB.PaperPlacementType"] = new Dictionary<long, string> { [1] = "LowerLeft" },
        };

    /// <summary>Per enum type: each defined value's canonical name. Built once per type, on first use.</summary>
    private static readonly ConcurrentDictionary<Type, Dictionary<long, string>> Names = new();

    /// <summary>The canonical name of <paramref name="value"/> in <paramref name="enumType"/>, or null when no member has it.</summary>
    public static string? Canonical(Type enumType, long value)
    {
        if (enumType is null) throw new ArgumentNullException(nameof(enumType));
        if (!enumType.IsEnum) throw new ArgumentException(enumType.FullName + " is not an enum.", nameof(enumType));

        return Names.GetOrAdd(enumType, Build).TryGetValue(value, out var name) ? name : null;
    }

    /// <summary>
    /// <see cref="Canonical(Type, long)"/> for a boxed enum; an undefined value (a flags
    /// combination, say) falls back to <c>ToString</c>, which is then the only spelling there is.
    /// </summary>
    public static string Canonical(Enum value)
    {
        if (value is null) throw new ArgumentNullException(nameof(value));

        var type = value.GetType();
        // A ulong above long.MaxValue has no long form; no Revit enum has one.
        if (Enum.GetUnderlyingType(type) == typeof(ulong) && Convert.ToUInt64(value, CultureInfo.InvariantCulture) > long.MaxValue)
            return value.ToString();

        return Canonical(type, Convert.ToInt64(value, CultureInfo.InvariantCulture)) ?? value.ToString();
    }

    private static Dictionary<long, string> Build(Type type)
    {
        var map = new Dictionary<long, string>();
        foreach (var field in type.GetFields(BindingFlags.Public | BindingFlags.Static))
        {
            var fieldValue = Convert.ToInt64(field.GetRawConstantValue(), CultureInfo.InvariantCulture);
            if (!map.TryGetValue(fieldValue, out var existing) || string.CompareOrdinal(field.Name, existing) < 0)
                map[fieldValue] = field.Name;
        }

        if (type.FullName is { } fullName && PreferredNames.TryGetValue(fullName, out var preferred))
        {
            foreach (var pair in preferred)
            {
                var field = type.GetField(pair.Value, BindingFlags.Public | BindingFlags.Static);
                if (field is not null && Convert.ToInt64(field.GetRawConstantValue(), CultureInfo.InvariantCulture) == pair.Key)
                    map[pair.Key] = pair.Value;
            }
        }

        return map;
    }
}
