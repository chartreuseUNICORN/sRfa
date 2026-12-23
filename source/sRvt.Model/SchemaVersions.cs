namespace sRvt;

/// <summary>
/// Schema identifiers for the canonical family JSON and the two legacy formats it supersedes.
/// The format is versioned independently of this library — see docs/VISION.md, "The format is
/// versioned; the library is only its reference implementation."
/// </summary>
public static class SchemaVersions
{
    /// <summary>
    /// The unified canonical schema. Writers emit this and only this.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>v2 — coverage became a positive claim.</b> Through v1 every collection a reader left empty
    /// was declared unread, so "empty" uniformly meant "unknown". Capture phase 1 broke that: with
    /// reference planes, nested families and shared parameters now read, an empty
    /// <see cref="FamilyReference.SharedParameters"/> means the family has none, while an empty
    /// <see cref="FamilyReference.Dimensions"/> still means "not read". Same bytes, opposite claims.
    /// </para>
    /// <para>
    /// The change is purely additive to the shape — no member was added, removed or retyped, so a v1
    /// document deserializes into the v2 model unchanged. What the number distinguishes is the
    /// <i>meaning of absence</i>, which is not something a consumer can recover by inspecting the
    /// document. Precedent: the famref schema was also purely additive across v2, v3 and v4 and
    /// still bumped each time.
    /// </para>
    /// <para>
    /// Both legacy readers promote to this value and record what the source format could never
    /// carry, so a promoted document does not silently acquire v2's stronger claim about its own
    /// empty collections. That is the whole reason the bump is safe.
    /// </para>
    /// </remarks>
    public const int Current = 2;

    /// <summary>
    /// The first canonical schema. Retained because the legacy readers must state which absences in
    /// a promoted document are "unknown" rather than "none", and that distinction is exactly what
    /// separates v1 from <see cref="Current"/>.
    /// </summary>
    public const int FirstCanonical = 1;

    /// <summary>
    /// Highest FamilyDiff <c>.famref.json</c> schema this library reads. The famref schema is
    /// purely additive (v2 added elements, v3 the family category, v4 dimensions), so v1–v4 all
    /// deserialize into the current model with absent members left at their defaults.
    /// </summary>
    public const int LegacyFamRefMax = 4;

    /// <summary>
    /// The FamilyForge <c>family.json</c> manifest version this library reads.
    /// </summary>
    public const string LegacyForgeManifest = "0.1.0";

    /// <summary>
    /// The project-capture envelope's schema (<see cref="DocumentCapture"/>,
    /// docs/PROJECT-CAPTURE-PLAN.md, "Schema"). Versioned independently of <see cref="Current"/>:
    /// the two documents share a serializer and nothing else, and a family-schema bump says
    /// nothing about the envelope. A document says which one it is by its top-level <c>kind</c>
    /// (see <see cref="DocumentKinds"/>); a document with no <c>kind</c> is a family document.
    /// </summary>
    /// <remarks>
    /// <para>
    /// docs/FORMAT.md says when this changes. Raising it also needs a step from the old version in
    /// <see cref="DocumentCaptureUpgrader.Default"/> and a frozen fixture of the new one.
    /// </para>
    /// <para>
    /// <b>v2 — declared values</b> (docs/SCHEMA-V2-DESIGN.md). The file declares the shape of each member and
    /// each parameter once, and a value that fits its declaration is written bare. The meaning is version 1's: the
    /// model is unchanged, the step from v1 only stamps the number, and the encoding is undone as a file is read.
    /// </para>
    /// </remarks>
    public const int DocumentCaptureCurrent = 2;
}
