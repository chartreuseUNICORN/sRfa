using System;
using System.Collections.Generic;
using System.Linq;

namespace sRvt.Capture.Project;

/// <summary>
/// Which elements <see cref="ScopeManifest.DrillDepth"/> adds: those that the elements read so far refer to because
/// they are defined by them, level by level. Revit-free, so that it is tested headlessly.
/// </summary>
/// <remarks>
/// <para>
/// <b>Only upwards.</b> A type, a level, a host, a material or a system defines an element. What an element lists
/// (the ducts of a system, the symbols of a family) or touches does not, and following it would reach most of a
/// model. So a reference that is itself an item of a list is not followed, except under <see cref="DefiningLists"/>,
/// and nothing is followed under <see cref="NotDefining"/>. Whatever is not followed stays in the file as a
/// reference to a stub.
/// </para>
/// <para>
/// <b>Links.</b> A link is never followed (<see cref="IsLink"/>): the reference to it is all that is recorded.
/// </para>
/// </remarks>
internal sealed class ReferenceDrill
{
    /// <summary>Lists of what an element is made from, placed on or shows, and not of what belongs to it.</summary>
    private static readonly HashSet<string> DefiningLists = new(StringComparer.Ordinal)
    {
        "GetTaggedElementIds", "GetSourceElementIds", "GetHostIds", "GetAllRebarShapeIds", "GetMEPSystems", "GetOrderedFilters"
    };

    /// <summary>
    /// Members that name a neighbour, or what Revit finds by position. <c>Class.Member</c> is for a member of the
    /// element itself, a name alone for one at any depth.
    /// </summary>
    private static readonly HashSet<string> NotDefining = new(StringComparer.Ordinal)
    {
        "AllRefs", "BaseEquipment", "BaseEquipmentConnector", "FindAssociatedPlanViewId",
        "FamilyInstance.Space", "FamilyInstance.Room", "FamilyInstance.FromRoom", "FamilyInstance.ToRoom"
    };

    private static readonly HashSet<string> Links = new(StringComparer.Ordinal)
    {
        "Autodesk.Revit.DB.RevitLinkInstance", "Autodesk.Revit.DB.RevitLinkType", "Autodesk.Revit.DB.CADLinkType"
    };

    private readonly int _depth;
    private readonly Dictionary<string, int> _levels = new(StringComparer.Ordinal);
    private readonly HashSet<string> _read = new(StringComparer.Ordinal);
    private readonly SortedDictionary<int, SortedSet<string>> _waiting = new();
    private bool _following;

    /// <param name="depth">How many levels to add to the elements that are read before the first <see cref="Next"/>.</param>
    public ReferenceDrill(int depth) => _depth = depth;

    /// <summary>Whether a class is one of a linked file, by its full name.</summary>
    public static bool IsLink(string? className) => className is not null && Links.Contains(className);

    /// <summary>Whether the element was read.</summary>
    public bool HasRead(string key) => _read.Contains(key);

    /// <summary>An element was read. One read before the first <see cref="Next"/> is a start.</summary>
    public void Read(string key, Node node)
    {
        // Another start may have referred to it before it was its turn.
        if (!_following)
            _levels[key] = 0;
        _read.Add(key);
        Reach(key, DefiningReferences(node));
    }

    /// <summary>What an element that was read refers to, beside what its node says. Ignored for one that was not.</summary>
    public void Reach(string key, IEnumerable<string> references)
    {
        if (!_read.Contains(key) || !_levels.TryGetValue(key, out var level) || level >= _depth)
            return;

        foreach (var reference in references)
        {
            if (_levels.ContainsKey(reference))
                continue;

            _levels.Add(reference, level + 1);
            if (!_waiting.TryGetValue(level + 1, out var keys))
                _waiting.Add(level + 1, keys = new SortedSet<string>(StringComparer.Ordinal));
            keys.Add(reference);
        }
    }

    /// <summary>The keys of the next level to read, ordered; empty at the end. A key need not be an element, or may be read already.</summary>
    public IReadOnlyList<string> Next()
    {
        _following = true;
        if (_waiting.Count == 0)
            return Array.Empty<string>();

        var level = _waiting.First();
        _waiting.Remove(level.Key);
        return level.Value.ToList();
    }

    /// <summary>What the element is defined by: see the remarks on this class.</summary>
    public static IEnumerable<string> DefiningReferences(Node node)
    {
        var found = new List<string>();
        var simple = node.Class is { } name ? name.Substring(name.LastIndexOf('.') + 1) : "";
        foreach (var member in node.Members)
        {
            if (!NotDefining.Contains(simple + "." + member.Key))
                Member(member.Key, member.Value, found);
        }

        foreach (var parameter in node.Parameters)
            Collect(parameter.Value, false, found);
        return found;
    }

    private static void Member(string name, ValueNode? value, List<string> found)
    {
        if (!NotDefining.Contains(name))
            Collect(value, DefiningLists.Contains(name), found);
    }

    private static void Collect(ValueNode? value, bool items, List<string> found)
    {
        if (value is null)
            return;
        if (value.Kind == ValueKinds.Ref && !string.IsNullOrEmpty(value.Ref))
            found.Add(value.Ref!);

        foreach (var member in value.Members ?? new Dictionary<string, ValueNode>())
            Member(member.Key, member.Value, found);
        foreach (var item in (value.Items ?? new List<ValueNode>()).Concat((value.Entries ?? new Dictionary<string, ValueNode>()).Values))
        {
            if (items || item?.Kind != ValueKinds.Ref)
                Collect(item, items, found);
        }
    }
}
