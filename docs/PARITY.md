# Reproducing a family at parity — the exposure surface

_Companion to [PLAN.md](PLAN.md). PLAN.md records what this repository has built; this file records
what it would take to **rebuild** a family from a capture, and where that is impossible._

The goal is not a capture that diffs well. It is a capture carrying every argument the Revit creation
APIs demand, so that a family can be reconstructed from it. Those are different bars, and the second
is strictly higher: a diff is content with a name and a UniqueId for an extrusion, while
`NewExtrusion` wants a profile, a sketch plane and an offset.

So the fields are derived **backwards from the creation APIs**, not forwards from what happens to be
readable. A field a create API needs and the capture lacks is a parity hole. A field nothing consumes
is diff-only weight.

## Provenance of the claims below

Three independent sources, and it is worth keeping them distinct because they have different
strengths:

| Source | What it establishes | Limit |
|---|---|---|
| `references\2024\` (generated from `RevitAPI.xml`) | that a member exists, and its exact signature | carries no inheritance data, and `P:` entries do not say whether a property has a setter |
| `Dev\ApiSurfaceProbe.cs` — compile-only, never executed | reachability and settability, by whether the call compiles | one release at a time; says nothing about runtime behaviour |
| `Dev\InspectDocumentCommand.cs` — the census, run live | what a real family actually contains | one family; another may hold classes this one does not |

Where a claim is none of these, it is marked **unverified** and must stay that way until it is
measured. This repository has been wrong before by inferring rather than checking — FamilyDiff's
`GetSpecTypeId` guard selected a deprecated call on 2022 on the strength of an assumption marked
"unverified (no local refs)".

## What the probe settled

`ApiSurfaceProbe` compiles clean on `Debug.R24` at 0 warnings. Because it is compiled and never run,
a clean build **is** the measurement. It answers the questions the generated reference could not:

| Question | Answer | Consequence |
|---|---|---|
| Does `Document.FamilyCreate` reach `ItemFactoryBase`? | **yes** — `NewReferencePlane`, `NewReferencePlane2`, `NewAlignment`, `NewModelCurve`, `NewFamilyInstance` all bind | reference planes, alignments and nested instances are creatable inside a family document |
| `Dimension.FamilyLabel` settable? | **yes** | dimension labelling is reconstructible; area 4 stays PARTIAL instead of falling to capture-only |
| `Dimension.IsLocked`, `.AreSegmentsEqual` settable? | **yes** | lock and EQ state round-trip |
| `ReferencePlane.Name` settable? | **yes** | name-based reference re-derivation is viable — the anchor the dimension rebuild depends on |
| `ExternalDefinitionCreationOptions.GUID` settable? | **yes** | the one identity in the whole schema that can be forced |

The first row is the important one. It was the single unverified fact gating three separate areas,
and the answer was affirmative, so nothing collapses on it.

## The matrix

`captured` refers to `FamilyDocumentReader` as it stands. Nine areas, in dependency order rather than
in schema order.

### 1. Shared parameters — ROUND-TRIPS

| | |
|---|---|
| **Create** | `DefinitionGroups.Create(String)` → `Definitions.Create(ExternalDefinitionCreationOptions)` → `SharedParameterElement.Create(Document, ExternalDefinition)` → `FamilyManager.AddParameter(ExternalDefinition, ForgeTypeId, Boolean)` |
| **Needs** | name, data type `ForgeTypeId`, group `ForgeTypeId`, GUID, plus a shared-parameter file on disk |
| **Captured** | nothing — `SharedParameters[]` is always empty |
| **Gap** | the whole area, but it is pure capture work; every argument has a home in `SharedParameterRef` |

The only place in the schema where a **captured identity can be reproduced exactly**:
`ExternalDefinitionCreationOptions.GUID` is documented "if not explicitly set, a random GUID is used",
and the probe confirms the setter. Everything else in the format is identity-lossy.

Two practical constraints. There is no in-memory `ExternalDefinition` factory, so reconstruction must
write a scratch `.txt`, point `Application.SharedParametersFilename` at it, and **restore the user's
original setting afterwards** — a global mutation with a user-visible consequence if it leaks.
Whether `OpenSharedParameterFile()` creates a missing file or returns null is **unverified**. Validate
the group with `IsUserAssignableParameterGroup(ForgeTypeId)` before adding; not every captured group
is assignable, and an unassignable one throws.

The census found **45** `SharedParameterElement` against 55 family parameters.

### 2. Materials — PARTIAL

| | |
|---|---|
| **Create** | `Material.Create(Document, String)`, then the property setters |
| **Needs** | name; then `Color`, `Transparency`, `Shininess`, `Smoothness`, `MaterialClass`, `MaterialCategory`, the four `*PatternId` and three `*AssetId` links |
| **Captured** | nothing |
| **Gap** | whole area; and the asset layer is not reproducible even once captured |

Shading round-trips. The appearance layer does not: `AppearanceAssetId`, `StructuralAssetId`,
`ThermalAssetId` and the pattern ids are `ElementId`s pointing at *other elements*, and an element id
is meaningless in a different document. They must be re-resolved by name against the target. Whether
an `AppearanceAssetElement` can be created from scratch is **unverified** — the authoring surface is
`Autodesk.Revit.DB.Visual`, which the research did not enumerate.

Materials must exist **before** anything referencing them, so this area precedes geometry and types.

Census: **42** materials, most of them template defaults. Under the author-intent policy only those
actually referenced by geometry are captured.

### 3. Reference planes — ROUND-TRIPS

| | |
|---|---|
| **Create** | `doc.FamilyCreate.NewReferencePlane(XYZ, XYZ, XYZ, View)` (probe-confirmed reachable) |
| **Needs** | `BubbleEnd`, `FreeEnd`, a third `XYZ`, a `View`; then `Name` |
| **Captured** | nothing — `RecordCoverageGaps` names them explicitly as not read |
| **Gap** | whole area, and it is the **highest value-to-effort ratio in this document** |

Reference planes are the only endpoint class that can be **re-derived by name** in a rebuilt
document: `ReferencePlane.Name` is settable (probe-confirmed) and `GetReference()` returns a usable
`Reference`. That makes them the sole viable anchor for rebuilding dimensions. Capturing them is a
pure capture gap with no API obstacle, and it unblocks part of area 8.

Two things to settle before building: the difference between `NewReferencePlane` and
`NewReferencePlane2`, and what the third `XYZ` means (cut vector, or a third point) — both
**unverified**; the reference gives the two methods identical summaries.

Census: **13** reference planes.

### 4. Geometry forms — CAPTURE-ONLY, and the keystone

| | |
|---|---|
| **Create** | `NewExtrusion(Boolean, CurveArrArray, SketchPlane, Double)`, `NewBlend`, `NewRevolution`, `NewSweep`, `NewSweptBlend`, plus the massing `New*Form` family |
| **Needs** | solid/void flag, **profile curve arrays**, **sketch plane**, and per type: offsets, axis `Line`, path `CurveArray`, `SweepProfile` |
| **Captured** | identity, visibility, subcategory, and since G4 of [GEOMETRY-PLAN.md](GEOMETRY-PLAN.md) the resulting solid. For joined or cut forms that is on the geometry combination, which lists its members |
| **Gap** | the sketch: profile, sketch plane, axis, path |

A captured form can be rebuilt as a shape (a free-form element), not as the same parametric form. The
rest of this section is about the parametric form, and was written before any geometry was recorded.

**This is a schema limit, not an API limit** — the distinction matters, because no amount of API
research will fix it. Every form type has a working creator. But `ElementSnapshot` stores forms as a
name plus a flat `Dictionary<string, ParameterValue>`, and there is nowhere in that shape to put a
curve, a profile, a sketch plane or an axis. `NewExtrusion` cannot be called from display strings.

Closing it means adding Revit-free curve and profile POCOs to `FamilyModel.cs`, under that file's
standing rule that no `Autodesk.*` type may ever appear in the assembly. That is a real design
problem, not a transcription job.

**It gates two other areas.** Every `Create*Connector` overload requires a planar-face `Reference`, so
no geometry means no connectors. And any dimension endpoint landing on a solid face has nothing to
reattach to. One gap, three areas.

~~One hazard worth flagging early: `SweepProfile` has **no construction member anywhere in the
references**. Sweeps may be uncreatable from the API even after the schema carries full geometry.~~

**Retracted — this was wrong, and wrong in the direction that makes work look impossible.** The
type has no constructor, which is what the original grep found; the producer is on a different
class. `Creation.Application.NewCurveLoopsProfile(CurveArrArray)`
(`Autodesk.Revit.Creation.md:14`) returns a `CurveLoopsProfile`, and that it satisfies the
`SweepProfile` parameter — an inheritance fact the generated reference cannot express — is settled
by the compiling call at `Dev\ApiSurfaceProbe.cs:256-258`. Sweeps and swept blends are
reproducible. The correction is recorded in [CAPTURE-PLAN.md](CAPTURE-PLAN.md) and the consequences
worked through in [PHASE-4-GEOMETRY.md](PHASE-4-GEOMETRY.md).

The lesson generalises past this one member: **a grep for a type name does not answer "can I
construct one"** when the factory lives on `Creation.Application` rather than on the type. Three
more types in the geometry surface follow the same pattern — `CurveArray`, `CurveArrArray` and
`ReferenceArray` all have no `#ctor` and are built by `New*` members on that class.

The genuinely open construction question is `ReferenceArrayArray`, needed by `NewLoftForm` and
`NewSweptBlendForm`: no `#ctor`, no factory, and an `Append` typed to a namespace that does not
exist. That, plus references not surviving cross-document, is what makes massing forms
capture-only.

Census: **4** `Extrusion`, and **zero** `Blend`, `Revolution`, `Sweep`, `SweptBlend` or `Form` — so
this family cannot exercise the harder five. A family that does is needed before any claim about them.

### 5. Family parameters — PARTIAL

| | |
|---|---|
| **Create** | `AddParameter(String, ForgeTypeId group, ForgeTypeId dataType, Boolean isInstance)`; shared via the `ExternalDefinition` overloads; nested-family-type via the `Category` overloads |
| **Then** | `SetFormula`, `MakeReporting` / `MakeNonReporting`, `ReorderParameters(IList<FamilyParameter>)` |
| **Needs** | name, data type, group, isInstance, formula, shared GUID, isReporting, **ordinal** |
| **Captured** | all of the above **except** ordinal, and `IsReporting` is written `null` unconditionally |
| **Gap** | ordinal; `IsReporting`; built-ins are not creatable |

**A conflict between two goals already in this repository.** `FamilyManager.GetParameters()` is
documented as returning parameters *in order*, and `FamilyDocumentReader.cs:123` sorts them by name so
the canonical bytes stay deterministic. Order is therefore destroyed **at capture time**, before the
writer ever sees it — and `ReorderParameters` exists precisely to restore it.

The resolution keeps both: record an explicit ordinal on `ParameterDef`, and keep sorting the array by
name. Determinism comes from the sort, parity from the field, and they stop competing. This is the
same shape as the type-ordering fix — determinism has to begin at the reader.

`IsReporting` is verified present on 2024 and the census read it cleanly for all 55 parameters
(all `False`). The reader's unconditional `null` discards real data; whether R22/R23 carry the member
is a question a ten-configuration build answers.

**Built-in parameters cannot be created.** No `AddParameter` overload accepts a `BuiltInParameter`.
`ParameterDef.BuiltInId` is a **match key, never a create key**, so the target document must be seeded
from a template of the same category that already provides them. That is a genuine constraint on the
rebuild, and it should be stated in the format rather than discovered at runtime.

Formulas name other parameters as text, so reconstruction is necessarily two-pass: create every
parameter, then set every formula. No API reports a formula's dependencies, so there is no pre-check
available — a formula referencing a parameter the target lacks fails at `SetFormula`.

### 6. Family types and per-type values — ROUND-TRIPS

| | |
|---|---|
| **Create** | `FamilyManager.NewType(String)`, then `Set(FamilyParameter, Double\|Int32\|String\|ElementId)` / `SetValueString` |
| **Needs** | type name; per-parameter value in its storage type |
| **Captured** | **yes, fully** — this is the one area already at parity |
| **Gap** | unset cells, and ElementId-valued parameters |

The strongest area, and the only one needing no capture work.

Two constraints. Every `Set` overload is documented "of the current family type" — there is no
`Set(FamilyType, ...)` — so the type must exist **and be current** before its values can be written.
Types cannot be interleaved.

And there is no `ClearValue`: a `HasValue == false` cell can only be reproduced by *skipping* the
`Set`, which is correct only if a fresh parameter's default is also unset. **Unverified.**

`ParameterValue.AsElementId` carries a raw integer string, and element ids do not survive into another
document. Those values must be re-resolved by name or GUID; the schema has no resolution key beyond
`Display`, which is a parity hole worth closing when the referenced element is a material or a nested
type.

### 7. Nested families — PARTIAL

| | |
|---|---|
| **Create** | `Document.LoadFamily(String path)` → `doc.FamilyCreate.NewFamilyInstance(XYZ, FamilySymbol, StructuralType)` (probe-confirmed reachable) → `FamilySymbol.Activate()` |
| **Needs** | **the source `.rfa` on disk**, placement `XYZ`, symbol, and mirror/flip state |
| **Captured** | name and category only |
| **Gap** | no path, no transform |

**A capture is not self-contained.** Every `LoadFamily` overload takes a file path or an already-open
document. `NestedFamilyRef` carries a name and a category, so reconstruction needs an out-of-band
family library resolving name → file. That is a deployment property of the format, and it deserves to
be stated plainly rather than discovered when a rebuild fails.

Placement is not captured either — no origin, rotation or mirror state. `Mirrored`, `FacingFlipped`
and `HandFlipped` are read-only-looking `P:` entries with no setters found; **unverified** whether
flip state can be restored at all.

The census confirms `PLAN.md`'s standing claim exactly: **13** `FamilyInstance` placed against **7**
`Family` definitions loaded. Two measurements of different things, which is why both
`NestedFamilies[]` and the `"Nested Family"` element snapshots stay in the schema.

### 8. Dimensions and alignments — PARTIAL

| | |
|---|---|
| **Create** | `NewLinearDimension(View, Line, ReferenceArray[, DimensionType])`, `NewAlignment(View, Reference, Reference)`, plus angular/radial/diameter/arc-length variants |
| **Then** | `FamilyLabel`, `IsLocked`, `AreSegmentsEqual` — all probe-confirmed settable |
| **Needs** | a `View`, the **dimension-line geometry** (`Line`/`Arc`), a `ReferenceArray`, a `DimensionType` |
| **Captured** | UniqueId, Kind, StyleType, Label, IsLocked, AreSegmentsEqual, SegmentCount, Value, ValueString, endpoints |
| **Gap** | no view, no dimension-line geometry, and endpoints do not resolve cross-document |

**`RelationEndpoint.StableReference` is meaningless as a reconstruction input.**
`Reference.ParseFromStableRepresentation(Document, String)` resolves against the **target** document's
element ids. A stable string captured from document A only resolves in document B if B was produced
by copying or versioning A — not for a from-scratch rebuild. The field remains valuable as a
within-capture correlation key and as a diff-matching key; it is simply not an input.

Endpoints must therefore be **re-derived by name**. That works for reference planes (area 3) and for
named instance references via `FamilyInstance.GetReferenceByName(String)`. It does **not** work for a
face or edge on a rebuilt form — there is no name-based lookup for those anywhere in the references.
So dimensions anchored to reference planes are reconstructible and dimensions anchored to solid
geometry are not, and the capture should record which kind each endpoint is so the distinction is
visible rather than inferred.

Neither the view nor the dimension line is captured, so placement is approximate by construction.
`Kind == "Alignment"` is a heuristic — zero segments plus two references — not an API discriminator;
`Autodesk.Revit.DB.Alignment` does not exist as a type, and alignments surface as `Dimension`
elements. `NewAlignment` is documented as creating a *locked* alignment with no unlocked variant.

Census: **38** dimensions, in three distinct populations — 19 in `Dimensions`, 13 in `Constraints`
(the alignments), 6 in `Automatic Sketch Dimensions`. The last group is machine-generated and its
capture-worthiness is an open question.

### 9. Connectors — PARTIAL, gated on area 4

| | |
|---|---|
| **Create** | `ConnectorElement.CreateDuctConnector(Document, DuctSystemType, ConnectorProfileType, Reference)`, and the pipe / electrical / cable-tray / conduit equivalents |
| **Needs** | a **planar-face `Reference`**, plus a domain-specific system-type enum |
| **Captured** | flattened strings in `Values`, plus `Associations` |
| **Gap** | the host reference, the typed enums, and placement |

Every creator demands a host `Reference` — a connector cannot be created free-floating. This is the
largest coupling in the schema: **no reconstructed geometry means no reconstructed connectors**.

Domain is chosen by *which factory method is called*, and each takes a different system-type enum. The
schema's flat strings must be parsed back into those enums, and no helper exists for that mapping.

`Origin`, `CoordinateSystem` and `Direction` are read-side properties with no setters and no creation
arguments: a connector lands where its host face is, not where the capture says. **Placement is
capture-only.** Setting `ConnectorElement.Name` is likewise **not in the references**.

Associations are fine — `AssociateElementParameterToFamilyParameter` both associates and
disassociates — but the family parameter must exist first.

## The reconstruction sequence

The ordering constraints above are not independent; together they force a single order. Getting this
wrong produces failures that look like API bugs.

1. **Shared parameter file** — write the scratch `.txt`, create definitions with captured GUIDs
2. **Materials** — must exist before anything references them
3. **Reference planes** — the anchors everything geometric hangs from
4. **Geometry forms** — needed for connector host faces and dimension endpoints
5. **Family parameters, pass 1** — create all, no formulas yet
6. **Family parameters, pass 2** — `SetFormula`, now that every referenced name exists
7. **Family types** — `NewType`, make current, `Set` each value; no interleaving
8. **Nested families** — `LoadFamily` from path, `Activate`, place instances
9. **Connectors** — hosted on the faces from step 4
10. **Dimensions and alignments** — references from steps 3 and 4
11. **Associations** — parameters from 5, elements from 4/8/9
12. **`ReorderParameters`** — last, restoring the captured ordinal

Everything from step 1 onward requires an open `Transaction` on the API thread.

## What can never be reproduced

Ranked by how fundamental, and this list is the honest boundary of the format.

1. **`Element.UniqueId`, for every element class.** There is no `SetUniqueId` anywhere in the 2024
   references — no setter, no constructor argument, no creation option. Every `ElementSnapshot.UniqueId`,
   `DimensionSnapshot.UniqueId` and `RelationEndpoint.ElementUniqueId` is permanently capture-only.
   They are valid as correlation and diff-matching keys and worthless as reconstruction inputs.
   **A rebuilt family resembles the original; it is not the original** — and parity can therefore only
   ever be verified by structural equivalence, never by identity.
2. **Stable geometric references onto solid geometry** (area 8). Reference planes and named instance
   references survive by name; faces and edges do not.
3. **Connector placement** (area 9). No setters for origin, coordinate system or direction.
4. **Built-in parameters** (area 5). Match-only; the target must come from a same-category template.
5. **Material appearance, structural and thermal assets** (area 2). Colour and transparency survive;
   the render appearance almost certainly does not.
6. **Nested-instance mirror and flip state** (area 7). Unverified, and no setters found.

The single exception in the entire schema is a **shared parameter's GUID**, which
`ExternalDefinitionCreationOptions.GUID` can force exactly.

## Consequences for the acceptance test

The round-trip test — serialize A, rebuild B, serialize B, diff — is the right shape, but two things
above constrain what it can prove.

**It must match structurally, not by identity.** Since no UniqueId can be reproduced, the diff engine
falls through to its `Category` + `Name` path by design. Every expected difference must be an explicit,
justified allowlist entry — never a blanket ignore, or the test stops meaning anything.

**And it is circular in exactly the dimension of any coverage gap.** It compares two *captures*. If the
reader does not record extrusion profiles, A lacks them, the rebuild lacks them, B lacks them, and the
diff reports parity. A gap surfaces as silence rather than as a difference. That is why the parity
claim needs oracles independent of the schema — the element census, cross-tool capture, geometry
metrics, flex testing — with human inspection as the outermost layer, and why the report handed to a
human must state plainly what the machine could not check.
