using System;
using System.IO;
using System.Linq;
using RevitFamily.Serialization;

namespace RevitFamily.Model.Tests.Serialization;

/// <summary>
/// The determinism gate applied to output this library produced itself.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="DeterminismTests"/> proves the canonical serializer round-trips eight goldens captured
/// by <b>FamilyForge</b>. Valuable, but it only ever proves we can reproduce someone else's bytes.
/// This fixture is the other direction: a file <c>RevitFamily.Addin</c> wrote from a live Revit 2024
/// session, which must survive the same gate. If the two ever disagree, the format has forked from
/// its own reference implementation.
/// </para>
/// <para>
/// The capture is deliberately <b>partial</b> — see the warnings it carries and the provenance note
/// in <c>TestData\README.md</c>. Its empty collections record what the add-in's reader does not read
/// yet, not what the family lacks, and <see cref="Capture_declares_its_own_incompleteness"/> exists
/// so that stays a stated fact rather than a detail someone has to remember.
/// </para>
/// </remarks>
public class CanonicalCaptureTests
{
    private const string FileName = "ME_SingleDuctTerminalUnit_R24.family.json";

    private static string CapturePath => Path.Combine("TestData", "Capture", FileName);

    private static FamilyReference Read() =>
        CanonicalJson.ReadFile<FamilyReference>(CapturePath);

    /// <summary>
    /// The claim that matters: real add-in output re-serializes to exactly the bytes on disk. A
    /// serializer that only reproduces its own synthetic models proves nothing about what Revit
    /// actually produced.
    /// </summary>
    [Fact]
    public void Capture_round_trips_to_identical_json()
    {
        var originalJson = File.ReadAllText(CapturePath);

        var reserialized = CanonicalJson.Serialize(CanonicalJson.Deserialize<FamilyReference>(originalJson));

        reserialized.Should().Be(originalJson,
            "a capture this library wrote must re-serialize to the same bytes, or the writer and " +
            "the reader have drifted apart");
    }

    [Fact]
    public void Capture_is_the_current_schema()
    {
        var captured = Read();

        captured.SchemaVersion.Should().Be(SchemaVersions.Current);
        captured.FamilyName.Should().Be("ME_SingleDuctTerminalUnit_R24");
        captured.RevitVersion.Should().Be("2024");
        captured.Category.Should().Be("Mechanical Equipment");
        captured.CategoryId.Should().Be(-2001140);
    }

    /// <summary>
    /// Locks the shape so a change in the add-in's reader shows up here as a deliberate decision
    /// rather than a silent drift in what "a capture" means.
    /// </summary>
    [Fact]
    public void Capture_has_the_contents_it_was_recorded_with()
    {
        var captured = Read();

        captured.Parameters.Should().HaveCount(55);
        captured.Types.Should().HaveCount(2);
        captured.Elements.Should().HaveCount(4);
        captured.Elements.Should().OnlyContain(e => e.Category == "Connector");
        captured.Dimensions.Should().BeEmpty();
    }

    /// <summary>
    /// The empty collections above are gaps in the reader, not facts about the family — the same
    /// family's famref golden records 13 nested families and 34 shared parameters. The capture says
    /// so itself, and this asserts it keeps saying so: a future reader that fills those collections
    /// without dropping the warnings would be lying about its own coverage.
    /// </summary>
    [Fact]
    public void Capture_declares_its_own_incompleteness()
    {
        var captured = Read();

        captured.Warnings.Should().HaveCount(3);
        captured.Warnings.Should().OnlyContain(w => w.Contains("Partial capture"));

        captured.NestedFamilies.Should().BeEmpty();
        captured.SharedParameters.Should().BeEmpty();
        captured.Warnings.Should().Contain(w => w.Contains("NestedFamilies") && w.Contains("SharedParameters"),
            "the empty collections must be explained by a warning, not left to be misread as deletions");
    }

    /// <summary>
    /// Every array in a capture must be in a deterministic order, and this is the only place that
    /// can be checked without Revit.
    /// </summary>
    /// <remarks>
    /// <para>
    /// This exists because the ordering was once wrong and the failure was nearly invisible. The
    /// same unchanged family, captured twice on Revit 2024 ninety minutes apart across a session
    /// restart, produced two files of <b>identical length</b> containing identical data whose
    /// <c>types</c> array had simply swapped — <c>FamilyManager.Types</c> gives no ordering
    /// guarantee. Nothing about either file looked wrong; only diffing them revealed it.
    /// </para>
    /// <para>
    /// It defeats the whole premise of the format. The serializer sorts object keys but preserves
    /// array order on purpose, so determinism has to be established by the capture itself.
    /// <c>FamilyDocumentReader</c> now sorts types and parameters by name and connectors by
    /// <c>UniqueId</c> — the last because this family has two connectors both named "Global", so a
    /// name is not a unique key. That reader needs Revit to run; this fixture is its proxy.
    /// </para>
    /// </remarks>
    [Fact]
    public void Capture_arrays_are_in_deterministic_order()
    {
        var captured = Read();

        captured.Types.Select(t => t.Name)
            .Should().BeInAscendingOrder(StringComparer.Ordinal,
                "types are sorted by name; Revit's own enumeration order varies between sessions");

        captured.Parameters.Select(p => p.Name)
            .Should().BeInAscendingOrder(StringComparer.Ordinal);

        captured.Elements.Select(e => e.UniqueId)
            .Should().BeInAscendingOrder(StringComparer.Ordinal,
                "connectors are ordered by UniqueId — two of them share the name \"Global\", so "
                + "name alone would leave their order to chance");
    }

    [Fact]
    public void Capture_has_lf_line_endings()
    {
        File.ReadAllText(CapturePath).Should().NotContain("\r\n");
    }

    [Fact]
    public void Capture_ends_with_newline()
    {
        File.ReadAllText(CapturePath).Should().EndWith("\n");
    }

    /// <summary>
    /// Guards the fixture rather than the serializer, for the reason spelled out in
    /// <see cref="DeterminismTests.Golden_file_bytes_are_unmodified_on_disk"/>: the assertions above
    /// read through <c>File.ReadAllText</c> and would pass just as happily against bytes git had
    /// rewritten on checkout.
    /// </summary>
    [Fact]
    public void Capture_bytes_are_unmodified_on_disk()
    {
        var bytes = File.ReadAllBytes(CapturePath);

        bytes.Should().NotBeEmpty();
        bytes[0].Should().NotBe(0xEF, "the capture has no UTF-8 BOM");
        bytes[bytes.Length - 1].Should().Be((byte)'\n', "the capture ends with a single LF");

        for (var i = 1; i < bytes.Length; i++)
        {
            if (bytes[i] == (byte)'\n')
            {
                bytes[i - 1].Should().NotBe((byte)'\r',
                    $"{FileName} must be LF-only on disk — a CR at offset {i - 1} means git " +
                    "rewrote the file and this gate is no longer testing real bytes");
            }
        }
    }
}
