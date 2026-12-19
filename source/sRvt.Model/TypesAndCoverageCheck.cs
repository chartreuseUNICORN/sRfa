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
        if (capture.Types is not null) CheckTypes(capture, capture.Types, problems);
        if (capture.Coverage is not null) CheckCoverage(capture.Coverage, problems);
        if (capture.Scope is not null) CheckScope(capture, capture.Scope, problems);
    }

    /// <summary>What the scope says of the geometry must be so.</summary>
    private static void CheckScope(DocumentCapture capture, CaptureScope scope, List<string> problems)
    {
        var shapes = (capture.Geometry ?? new Dictionary<string, GeometryBlob>()).Values.Where(b => b is not null).ToList();
        var summaries = shapes.Count(b => b.IsSummaryOnly());
        if (!GeometryLevels.IsKnown(scope.Geometry))
            problems.Add($"scope.geometry is '{scope.Geometry}'; it is '{GeometryLevels.None}', '{GeometryLevels.Summary}' or '{GeometryLevels.Full}'.");
        else if (scope.Geometry == GeometryLevels.None && shapes.Count > 0)
            problems.Add($"scope.geometry is 'none', but there are {shapes.Count} geometry entries.");
        else if (scope.Geometry == GeometryLevels.Summary && summaries < shapes.Count)
            problems.Add($"scope.geometry is 'summary', but {shapes.Count - summaries} geometry entries hold a shape.");
        else if (scope.Geometry == GeometryLevels.Full && summaries > 0)
            problems.Add($"scope.geometry is 'full', but {summaries} geometry entries are only a summary.");

        foreach (var problem in scope.Selection?.Problems() ?? Enumerable.Empty<string>())
            problems.Add("scope." + problem);
    }

    /// <summary>
    /// A type may be missing, because a writer leaves out what it cannot look up. What is there must
    /// be complete: its bases, and for an enum every name that an enum value uses.
    /// </summary>
    private static void CheckTypes(DocumentCapture capture, Dictionary<string, TypeDef> types, List<string> problems)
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

        foreach (var used in TypeUses.Of(capture).EnumValues)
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
