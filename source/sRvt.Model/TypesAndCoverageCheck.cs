// Revit-FREE, like every file in this assembly (see FamilyModel.cs).
using System;
using System.Collections.Generic;
using System.Linq;

namespace sRvt;

/// <summary>The part of <see cref="DocumentCaptureValidator"/> for the three optional sections.</summary>
internal static class TypesAndCoverageCheck
{
    public static void Run(DocumentCapture capture, List<string> problems)
    {
        var shapes = (capture.Geometry ?? new Dictionary<string, GeometryBlob>()).Values.Where(b => b is not null).ToList();
        Run(capture, () => TypeUses.Of(capture), shapes.Count, shapes.Count(b => b.IsSummaryOnly()), problems);
    }

    /// <summary>As the other overload, for a capture whose nodes and shapes are not all there at once.</summary>
    /// <param name="capture">The sections checked here, and the envelope.</param>
    /// <param name="uses">What the nodes and shapes use; asked only when there is a type table.</param>
    /// <param name="shapes">The shapes that are not null.</param>
    /// <param name="summaries">Of those, the ones that are only a summary.</param>
    public static void Run(DocumentCapture capture, Func<TypeUses> uses, int shapes, int summaries, List<string> problems)
    {
        if (capture.Types is not null) CheckTypes(uses(), capture.Types, problems);
        if (capture.Coverage is not null) CheckCoverage(capture.Coverage, problems);
        if (capture.Scope is not null) CheckScope(shapes, summaries, capture.Scope, problems);
    }

    /// <summary>What the scope says of the geometry must be so.</summary>
    private static void CheckScope(int shapes, int summaries, CaptureScope scope, List<string> problems)
    {
        if (!GeometryLevels.IsKnown(scope.Geometry))
            problems.Add($"scope.geometry is '{scope.Geometry}'; it is '{GeometryLevels.None}', '{GeometryLevels.Summary}' or '{GeometryLevels.Full}'.");
        else if (scope.Geometry == GeometryLevels.None && shapes > 0)
            problems.Add($"scope.geometry is 'none', but there are {shapes} geometry entries.");
        else if (scope.Geometry == GeometryLevels.Summary && summaries < shapes)
            problems.Add($"scope.geometry is 'summary', but {shapes - summaries} geometry entries hold a shape.");
        else if (scope.Geometry == GeometryLevels.Full && summaries > 0)
            problems.Add($"scope.geometry is 'full', but {summaries} geometry entries are only a summary.");

        // Absent says that every shape was tested, so true would be a second way of saying it.
        if (scope.RebuildTested == true)
            problems.Add("scope.rebuildTested is true; it is false or absent.");
        else if (scope.RebuildTested == false && scope.Geometry != GeometryLevels.Full)
            problems.Add($"scope.rebuildTested is false, but scope.geometry is '{scope.Geometry}'; it is only with 'full'.");

        if (scope.DrillDepth < 1)
            problems.Add($"scope.drillDepth is {scope.DrillDepth}; it is 1 or more, or absent.");
        if (scope.Members == true)
            problems.Add("scope.members is true; it is false or absent.");
        if (scope.Parameters == true)
            problems.Add("scope.parameters is true; it is false or absent.");
        foreach (var asked in scope.Switches())
        {
            if (asked.Value == false)
                problems.Add($"scope.{asked.Key} is false; it is true or absent.");
        }

        foreach (var problem in scope.Selection?.Problems() ?? Enumerable.Empty<string>())
            problems.Add("scope." + problem);

        if (scope.Fetched is { } fetched)
        {
            if (fetched.Direction is not ("uses" or "usedby" or "both"))
                problems.Add($"scope.fetched.direction is '{fetched.Direction}'; it is 'uses', 'usedby' or 'both'.");
            if (fetched.Depth < 0)
                problems.Add($"scope.fetched.depth is {fetched.Depth}; it is 0 or more.");
            if (fetched.Limit < 1)
                problems.Add($"scope.fetched.limit is {fetched.Limit}; it is 1 or more.");
            if (fetched.CutAtDepth < 1)
                problems.Add($"scope.fetched.cutAtDepth is {fetched.CutAtDepth}; it is 1 or more.");
            if (fetched.SourceSha256 is { } sha && !FetchRecord.IsSha256(sha))
                problems.Add("scope.fetched.sourceSha256 is not 64 lowercase hexadecimal digits; it is the SHA-256 of the file fetched from.");
            if (fetched.FromSlice == false)
                problems.Add("scope.fetched.fromSlice is false; it is true or absent.");
            if (scope.Selection?.UniqueIds is null)
                problems.Add("scope.fetched is there, but scope.selection.uniqueIds is not; a slice lists its full nodes there.");
        }
    }

    /// <summary>
    /// A type may be missing, because a writer leaves out what it cannot look up. What is there must
    /// be complete: its bases, and for an enum every name that an enum value uses.
    /// </summary>
    private static void CheckTypes(TypeUses uses, Dictionary<string, TypeDef> types, List<string> problems)
    {
        foreach (var pair in types)
        {
            if (string.IsNullOrEmpty(pair.Key))
            {
                problems.Add("a types key is empty.");
                continue;
            }

            var where = $"types['{pair.Key}']";
            if (pair.Value is not { } type)
            {
                problems.Add($"{where} is null.");
                continue;
            }

            if (type.Base is not null && type.Values is not null)
                problems.Add($"{where} has both a base and values; an enum has no base.");
            else if (type.Base is not null && !types.ContainsKey(type.Base))
                problems.Add($"{where} has base '{type.Base}', which is not in types.");
            else if (IsItsOwnBase(pair.Key, types))
                problems.Add($"{where} is its own base, directly or through others.");

            if (type.Values?.Keys.Any(string.IsNullOrEmpty) == true)
                problems.Add($"{where} has a value with an empty name.");
        }

        foreach (var used in uses.EnumValues)
        {
            if (!types.TryGetValue(used.Key, out var type) || type is null) continue;
            foreach (var name in used.Value.Where(name => type.Values?.ContainsKey(name) != true).OrderBy(n => n, StringComparer.Ordinal))
                problems.Add($"types['{used.Key}'] has no value '{name}', which an enum value uses.");
        }
    }

    private static bool IsItsOwnBase(string name, Dictionary<string, TypeDef> types)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var next = types[name]?.Base; next is not null && seen.Add(next);
             next = types.TryGetValue(next, out var type) ? type?.Base : null)
        {
            if (next == name) return true;
        }
        return false;
    }

    private static void CheckCoverage(CaptureCoverage coverage, List<string> problems)
    {
        foreach (var pair in coverage.Classes ?? new Dictionary<string, ClassCoverage>())
        {
            if (string.IsNullOrEmpty(pair.Key))
            {
                problems.Add("a coverage.classes key is empty.");
                continue;
            }

            var where = $"coverage.classes['{pair.Key}']";
            if (pair.Value is not { } counts)
                problems.Add($"{where} is null.");
            else if (counts.Present < 0 || counts.Captured < 0 || counts.GeometryOnly < 0 || counts.Stub < 0)
                problems.Add($"{where} has a negative count.");
            else if (counts.OutOfScope() < 0)
                problems.Add($"{where} has {counts.Present - counts.OutOfScope()} elements captured, geometry only or stub, but only {counts.Present} present.");
        }

        var areas = coverage.NotCaptured ?? new List<NotCapturedArea>();
        for (var i = 0; i < areas.Count; i++)
        {
            var where = $"coverage.notCaptured[{i}]";
            if (areas[i] is not { } area)
            {
                problems.Add($"{where} is null.");
                continue;
            }

            if (string.IsNullOrWhiteSpace(area.Area)) problems.Add($"{where} has no area.");
            if (string.IsNullOrWhiteSpace(area.Reason)) problems.Add($"{where} has no reason.");
            if (area.Members?.Any(string.IsNullOrWhiteSpace) == true) problems.Add($"{where} has a member without a name.");
        }
    }
}
