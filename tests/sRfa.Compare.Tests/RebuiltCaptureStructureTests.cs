using System.Globalization;
using System.IO;
using sRfa.Serialization;

namespace sRfa.Compare.Tests;

/// <summary>
/// Structure mode over the real capture, renumbered: the rebuild case the mode exists for, run on
/// captured data rather than on a hand-built graph.
/// </summary>
/// <remarks>
/// <para>
/// Every other structure-mode case constructs its elements in memory, and that is how the Type Id
/// false positive shipped: <c>StructureModeTests</c> fabricates a <c>FamilySymbol</c> as a captured
/// element so the id resolves, while <c>FamilyDocumentReader</c> emits no symbol snapshot at all.
/// The tests exercised a resolution path that never fires in production, and the fallback that does
/// fire — comparing two displays that are each the raw id echoed back — reported all 13 nested
/// instances of a rebuilt family as changed.
/// </para>
/// <para>
/// Only ElementIds are renumbered here; UniqueIds are left alone. A rebuild reassigns both, but
/// pairing on fresh UniqueIds is a separate defect with its own separate cause (capture list order),
/// and mixing the two would leave this class unable to say which one it caught.
/// </para>
/// </remarks>
public class RebuiltCaptureStructureTests
{
    /// <summary>Arbitrary, and larger than any id in the fixture so no renumbered id collides.</summary>
    private const long RebuildOffset = 900000;

    private static FamilyReference ReadCapture()
    {
        string path = Path.Combine(
            AppContext.BaseDirectory, "TestData", "Capture",
            "ME_SingleDuctTerminalUnit_R24.family.json");
        File.Exists(path).Should().BeTrue(
            "the linked fixture must reach the output directory, or this class would be asserting "
            + "against files that are not there");
        return CanonicalJson.ReadFile<FamilyReference>(path);
    }

    /// <summary>
    /// The same capture with every document-scoped id reassigned — a pure renumbering, which is what
    /// a rebuild of an unchanged family produces. Nothing about what any id <i>names</i> changes.
    /// </summary>
    private static FamilyReference Renumbered()
    {
        FamilyReference capture = ReadCapture();

        foreach (ElementSnapshot element in capture.Elements)
        {
            element.ElementId = Renumber(element.ElementId);

            foreach (ParameterValue value in element.Values.Values)
            {
                string? before = value.AsElementId;
                value.AsElementId = Renumber(before);

                // The reader echoes the id into the display when Revit returns no value string, so a
                // renumbering carries that echo with it. Leaving the old number in the display would
                // model a capture no reader can produce.
                if (before != null && string.Equals(value.Display, before, StringComparison.Ordinal))
                    value.Display = value.AsElementId;
            }
        }

        foreach (DimensionSnapshot dimension in capture.Dimensions)
        {
            dimension.ElementId = Renumber(dimension.ElementId);
            foreach (RelationEndpoint endpoint in dimension.Endpoints)
                endpoint.ElementId = Renumber(endpoint.ElementId);
        }

        return capture;
    }

    /// <summary>
    /// Shift a positive id. Non-numeric values and ids at or below zero are left alone: -1 is
    /// <c>InvalidElementId</c> and the negatives below it are built-in ids, none of which a rebuild
    /// touches.
    /// </summary>
    private static string? Renumber(string? id)
    {
        if (id == null) return null;
        if (!long.TryParse(id, NumberStyles.Integer, CultureInfo.InvariantCulture, out long value))
            return id;
        return value <= 0
            ? id
            : (value + RebuildOffset).ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Pins the data the class depends on. Without this, capturing a family whose Type Ids happened
    /// to resolve — or a reader change that gave them a real display — would make the case below
    /// pass while proving nothing.
    /// </summary>
    [Fact]
    public void TheFixture_CarriesTypeIdsThatResolveNowhereAndDisplayAsTheirOwnId()
    {
        FamilyReference capture = ReadCapture();

        var typeIds = capture.Elements
            .Select(e => e.Values.TryGetValue("Type Id", out ParameterValue? v) ? v : null)
            .Where(v => v?.AsElementId != null && !v.AsElementId.StartsWith("-", StringComparison.Ordinal))
            .ToList();

        typeIds.Should().HaveCount(13, "the fixture's nested instances are what the defect was found on");
        typeIds.Should().OnlyContain(v => v!.Display == v.AsElementId,
            "Revit returns no value string for Type Id, so the reader echoes the raw id into the "
            + "display - which is the fallback that has to stop being treated as evidence");

        var captured = capture.Elements.Select(e => e.ElementId).ToHashSet(StringComparer.Ordinal);
        typeIds.Should().OnlyContain(v => !captured.Contains(v!.AsElementId!),
            "no FamilySymbol is captured, so not one Type Id resolves to a captured element");
    }

    /// <summary>
    /// The regression: renumbering alone is drift, and structure mode must absorb all of it.
    /// </summary>
    [Fact]
    public void Renumbering_every_id_is_no_difference_in_structure_mode()
    {
        FamilyDiffResult result =
            FamilyDiffEngine.Compare(ReadCapture(), Renumbered(), DiffMode.Structure);

        result.ToDisplayText().Should().Be("No differences.");
        result.HasChanges.Should().BeFalse();
        result.ElementDiffs.Should().OnlyContain(e => !e.HasChanges);
        result.RelationDiffs.Should().OnlyContain(r => !r.HasChanges);
    }

    /// <summary>
    /// The other half, and the guard against the case above going vacuous: the same pair in literal
    /// mode reports the renumbering, which proves the fixture really does carry the ids that
    /// structure mode is being credited with absorbing.
    /// </summary>
    [Fact]
    public void Renumbering_every_id_is_reported_in_literal_mode()
    {
        FamilyDiffResult result =
            FamilyDiffEngine.Compare(ReadCapture(), Renumbered(), DiffMode.Literal);

        result.HasChanges.Should().BeTrue();
        result.ElementDiffs.Where(e => e.HasChanges).Should().NotBeEmpty();
    }
}
