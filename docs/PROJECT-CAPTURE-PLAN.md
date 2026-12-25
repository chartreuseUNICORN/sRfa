# Project documents — a reflection-based capture engine

_Companion to [VISION.md](VISION.md), [CAPTURE-PLAN.md](CAPTURE-PLAN.md) and
[PHASE-4-GEOMETRY.md](PHASE-4-GEOMETRY.md). Written 2026-12-17._

**Status: in progress.** Step 0 results are recorded under Step 0; steps 1 and 2 are on branch `claude/project-thread-lkbqwf` (PR 9). The original status line follows.

~~**Status: planned, not started, not approved.**~~ Nothing below has been written or run. Revit was
not running when this was drafted, so every Revit-side claim is reference- or source-verified only,
and each one that matters has a spike step that settles it before code depends on it.

## The ask

Extend serialization from family documents (`.rfa`) to **project documents** (`.rvt`), using a
reflection-based engine that inspects and records what the API exposes instead of hand-written
extraction paths. Geometry gets special handling: a stable serialized representation of the kind
ACIS provides, **without going through Dynamo** (revised 2026-12-17 after the first draft proposed a
Dynamo route). A limited first scope is fine. The essentials are:

- schedules (structure and representation)
- families, their types, and their instances
- text styles, line styles, object styles
- material definitions
- project settings
- views, specifically view templates
- filters

## What this changes in VISION.md

Two of VISION's invariants are written for families only, and one is in direct tension with
reflection. Recording them here so the amendments are deliberate:

| Invariant | Today | Proposed |
|---|---|---|
| Scope | "one canonical **family** format" | One envelope per document kind. `FamilyReference` stays as is; projects get a new envelope (see *Schema*). |
| **Capture stays narrow** | Each fact is read by code that names it. | The *engine* becomes generic; narrowness moves into a **declarative policy** (which roots, which members are denied, how parametric members expand). The output contract stays canonical and versioned. |
| **Byte-identical capture** | Holds. | **Must still hold.** This is the invariant reflection threatens most (volatile members, unordered collections, exception text), so it is a gate on every phase below, not a later check. |
| Dependency-minimal shared libs | `Model` takes only STJ 8.0.5. | Unchanged. The engine lives in a Revit-side assembly, and is vendored, not package-referenced (see next section). |

## Engine: vendor LookupEngine, port RevitLookup's descriptors — don't fork RevitLookup

RevitLookup is already split in a way that makes a full fork unnecessary. Its decomposition core
is a separate MIT repository, **LookupEngine** (`lookup-foundation/LookupEngine`, pulled into
RevitLookup as a git submodule). It targets `net48;net8.0;net10.0` and is Revit-free. RevitLookup
itself contributes two things on top: about 119 **descriptors** (one per Revit type, in
`source/RevitLookup/Decomposition/Descriptors/`) and the WPF UI. We want the first two and none of
the UI.

**What the descriptors buy us is exactly the "no literal search paths" requirement.** A descriptor
does not say *where* data lives; it says how to treat members of one type when the engine meets
them. For example `ViewDescriptor` declares that `View.GetFilterOverrides(ElementId)` should be
expanded over `view.GetFilters()`, that `View.GetCategoryOverrides(ElementId)` should be expanded
over the document's categories, and that `View.Dispose` must never be called. The engine walks
everything else by plain reflection. That is policy, not paths.

**Why vendor rather than reference the `LookupEngine` NuGet package:**

1. **First-loaded-wins.** Anyone with RevitLookup installed already has a `LookupEngine.dll` in
   Revit's AppDomain. On net48 a second copy under the same simple name binds to whichever loaded
   first — the same hazard DEVLOOP.md and the FamilyDiff incident in PLAN.md already documented.
   Vendoring under a renamed namespace and assembly (`sRvt.Reflection`) removes the collision.
2. **Dependency budget.** On net48 the package references `System.Text.Json` **10.0.12**; this
   ecosystem pins **8.0.5** inside Revit. The engine source does not actually use STJ, so the
   vendored copy drops the reference.
3. **The engine needs changing.** LookupEngine decomposes **one level** and leaves drill-down to the
   UI, and it formats values as display strings with timing and allocation metrics. We need a
   recursive walk, stable keys and no diagnostics. Those are edits to its internals, which a package
   cannot take.

**What we port from RevitLookup:** the descriptors for types in scope, stripped of their
`RevitLookup.UI.Framework`/WPF dependencies (18 descriptor files reference them) and with variant
labels changed from display text (`"{filter.Name}: {result}"`) to stable identity keys. RevitLookup
has **no** descriptors for `ParameterFilterElement`, `FilterRule`, `Material`, `TextNoteType`,
`LinePatternElement`, `FillPatternElement` or `OverrideGraphicSettings`. The generic object path
covers their parameterless members, but their parametric members need new descriptors that we
write.

**Licensing.** Both repos are MIT. Keep their `LICENSE` text in `source/sRvt.Reflection/THIRD-PARTY.md`
and record the upstream commit each file was taken from, so later upstream fixes can be diffed in.

**Language-level risk.** LookupEngine uses recent C# (extension blocks, `init`) plus the `Polyfill`
package on net48. Step 0 confirms it compiles under this repo's SDK and `LangVersion` across R22–R26
before anything depends on it.

## Engine design

### Two halves, so most of it tests headlessly

- **`sRvt.Reflection` (Revit-free core).** The vendored engine, the recursive walker, the value
  encoder and the policy model. It walks *any* object graph, so it is unit-tested against POCO
  fixture graphs with `dotnet test`, exactly as `Model` and `Compare` are today.
- **`sRvt.Capture.Project` (Revit adapter).** The ported descriptors, the Revit value converters
  (`ElementId`, `ForgeTypeId`, `XYZ`, `Color` …), the root collectors and the B-rep reader. This is
  the only part that needs a live session.

### Roots are declared by type, not by path

A **scope manifest** (JSON, checked in) lists root *classes* and *categories*. The adapter feeds each
one to a `FilteredElementCollector`. Adding coverage means adding a type name, not writing a reader.
The first manifest is in *Scope* below.

### Graph, not tree: elements are nodes, everything else is inlined

- Every `Element` reached becomes **one top-level node keyed by `UniqueId`**, emitted once.
- Any member value that is an `Element` or a resolvable `ElementId` becomes a **reference**
  `{ "kind": "ref", "ref": "<UniqueId>" }`. That is what turns the capture into a structure (an
  instance points at its type, the type at its family, a view at its template, a template at its
  filters) and it is what breaks cycles.
- Negative `ElementId`s resolve to their `BuiltInCategory` / `BuiltInParameter` name.
- Non-element API objects (`ScheduleDefinition`, `OverrideGraphicSettings`, `CompoundStructure`,
  `FilterRule`, `TableSectionData` …) are **inlined** recursively under a depth limit, with a
  reference-identity cycle guard.
- Values reflect on the **runtime** type, not the declared one. `ElementParameterFilter.GetRules()`
  returns `IList<FilterRule>`; the useful members live on `FilterStringRule`/`FilterDoubleRule`.

### Member policy, in six layers

Evaluated in order; the first that decides wins.

1. **Global denies.** Anything returning `void`; names starting `Set`, `Delete`, `Create`, `New`,
   `Add`, `Remove`, `Edit`, `Dispose`, `Reload`, `Save`; any member taking a `Transaction`. These
   are the members that can change the model, and the walker runs with no transaction open, so
   anything that slips through throws rather than writes — but deny first anyway.
2. **Descriptors.** Per-type `Disable`, `Resolve` (expand a parametric method into keyed variants)
   and `Extension` (add a computed member, e.g. `Family → GetFamilySymbolIds` as references).
3. **Determinism overlay.** Members whose value changes without a model edit are excluded and
   listed in the capture's warnings:
   `GetHashCode`, worksharing ownership/checkout state, timestamps. This list grows from evidence
   (step 2's double-capture test), not from guessing.
4. **Stored state only.** Properties are read. A method `GetX` is read if the object has a public
   `SetX`, whatever its parameters. Any other method, and so every `Is`, `Has`, `Can`, `As`, `Count`,
   `Lookup` and `Find`, is left out unless a descriptor resolves it or `keptMethods` in
   `ScopeManifest.json` lists it with a reason. An entry can name a check of the API with `when`, for a method
   that throws where it does not apply, and `appliesWhen` does the same for any member. What is left out is named in `coverage.notCaptured`.
   So is a member that needs an argument and that no descriptor reads, unless `capturedElsewhere` lists it.
   **When you add a root, read that list**: the exceptions were reviewed for the current roots only.
   Views, for example, need `View.GetFilters`. Geometry has its own walker without this rule, and
   Compose reads a target without it, because older captures hold more.
5. **Only the model.** The walker goes into an object only if its type is in the API's namespace. Any other
   object is `denied`/`unsupported`, alone or as an item of a collection, and `coverage.notCaptured` names the
   member. [FORMAT.md](FORMAT.md) says which values are not affected. An API object that lists only the
   `PropertyInfo` of its own properties is read as an object: `StructuralSection` does that.
6. **Budget.** Max depth, max collection size (truncate and warn), a per-member timeout. A truncation
   is always recorded; silent loss is what this repo has already rejected for dimensions and curves.

### Value encoding — flat, following `ParameterValue`

One `ValueNode` type with a `Kind` string and nullable per-kind slots, the same choice PHASE-4 made
for `CurveDef` and for the same reason: `$type` discriminators fight the recursive key sort.

| Kind | Carries |
|---|---|
| `double` / `int` / `bool` / `string` | the value. Doubles in **internal units**, invariant culture. |
| `enum` | the member name |
| `typeId` | a `ForgeTypeId.TypeId` string |
| `ref` | target `UniqueId`, or a built-in name |
| `object` | runtime type name + `members` map |
| `list` | items, with `ordered: true/false` |
| `map` | keyed variants from a descriptor `Resolve` |
| `geometry` | see *Geometry* |
| `error` | exception type name only (messages can carry ids and locale text) |
| `denied` / `truncated` | why the member was not read |

**Collection order.** Default is API order. A descriptor marks a collection unordered (category
sets, `GetFilters()` before 2021's ordered variant) and the encoder sorts it by identity. Order that
carries meaning — schedule fields, filter order on a view, compound structure layers, filter rules —
is preserved.

**Parameters** are captured as their own list on each node, keyed by definition identity
(`BuiltInParameter` name, shared GUID, or name for project parameters), value by `StorageType`.
The display string is kept as an optional extra, because it depends on project units.

## Schema

A new envelope in `sRvt.Model`, **not** an extension of `FamilyReference`:

```
DocumentCapture
  kind            "project"            (room for "family" later — see step 9)
  schemaVersion   1
  source, revitVersion, capturedUtc, scopeManifestHash
  nodes           map<UniqueId, Node>
  geometry        map<sha256, GeometryBlob>    (deduplicated)
  types           map<type name, TypeDef>      (optional; see FORMAT.md)
  coverage        CaptureCoverage              (optional; see FORMAT.md)
  warnings        list<string>

Node
  class           runtime type name, e.g. "Autodesk.Revit.DB.ViewSchedule"
  category        BuiltInCategory name or null
  name
  members         map<string, ValueNode>
  parameters      list<ParameterEntry>

TypeDef
  base            full name of the base type, or absent
  values          map<enum member name, number>, for an enum

CaptureCoverage
  classes         map<class name, { present, captured, geometryOnly, stub }>
  notCaptured     list<{ area, reason }>
```

The body is schema-light by design, because reflection decides what is in it. What the schema
fixes is the **envelope and the value encoding**, and that is what `validate` checks: every `ref`
resolves to a node or a built-in, every `geometry` hash resolves to a blob, and no key is
duplicated.

**Size.** Projects are large. `CanonicalJson.WriteFile` streams, and writes gzip to a path ending in
`.gz`. The **split layout** once planned here is the package, a ZIP with a part for each class
([FORMAT.md](FORMAT.md#packages)). It is not split by object: a large project has tens of thousands, which are slow to
write as files and compress badly on their own.

## Geometry

**No Dynamo.** The requirement is a stable, serialized, open representation of the kind ACIS
provides. That means an exact boundary representation (B-rep): faces carrying analytic or NURBS
surfaces, bounded by loops of edges carrying exact curves. A mesh does not count, and neither does
a summary. The Revit API exposes that structure directly, and it has a matching *writer*, so the
plan serialises Revit's own B-rep rather than routing it through another kernel.

Three layers, cheapest first.

### Layer 1 — a canonical summary, always

Per `GeometryElement`: solid count, volume, surface area, bounding box, centroid, face and edge
counts, and a histogram of face surface types. It is cheap, it never fails, and it is what `diff`
reads first. Doubles are rounded to a stated tolerance so that kernel noise does not show up as a
change.

### Layer 2 — exact B-rep in canonical JSON (the stable representation)

**Read side.** `Solid.Faces` → `Face.GetSurface()` (Plane, CylindricalSurface, ConicalSurface,
RevolvedSurface, RuledSurface, HermiteSurface) plus `Face.OrientationMatchesSurfaceOrientation`
→ `Face.EdgeLoops` → `Edge.AsCurveFollowingFace(face)` and the edge's curve. Curves reuse PHASE-4's
`CurveDef`/`PointDef` unchanged, so one curve encoding serves sketches, sweeps and solids.

**Write side, which is what makes it more than a description.** `BRepBuilder` (Revit 2018+) takes
exactly this shape: `AddFace(BRepBuilderSurfaceGeometry, bool)`, `AddLoop`, `AddEdge(BRepBuilderEdgeGeometry)`,
`AddCoEdge`, with surfaces built from the same Plane/Cylindrical/Conical/Revolved/Ruled types or as
NURBS. The schema is therefore derived backwards from `BRepBuilder`'s arguments, the method PARITY.md
and PHASE-4 already use: if `BRepBuilder` can take it, the capture must carry it.

New types, following PHASE-4's flat-discrimination rule:

| Type | Carries |
|---|---|
| `SurfaceDef` | `Kind` + per-kind slots: frame (origin, basis X/Y/Z), radius, half-angle, profile `CurveDef` + axis (revolved), two `CurveDef` rails (ruled), or NURBS degree/knots/control points/weights |
| `EdgeDef` | `Id` (index within the solid), `CurveDef` |
| `CoEdgeDef` | `EdgeId`, `Reversed` |
| `LoopDef` | ordered `List<CoEdgeDef>` |
| `FaceDef` | `SurfaceDef`, `OrientationMatchesSurface`, `List<LoopDef>`, material ref |
| `BRepDef` | `Kind` (`Solid`\|`OpenShell`), `List<EdgeDef>`, `List<FaceDef>` |

**Determinism is ours to enforce, because Revit's face and edge order is not a contract.** Faces are
sorted by a geometric key (surface kind, then rounded centroid and area); edges are numbered in
first-use order over the sorted faces; each loop starts at its lowest-keyed co-edge. Doubles are
written at full precision (this layer is a rebuild source; only Layer 1 rounds). The determinism
gate is: capture twice, and the B-rep bytes match.

**Where it is lossy, said up front.** `HermiteFace` exposes points and tangents but not always a
clean NURBS form; some faces may only be readable as tessellation. Those faces take
`Kind = "Unsupported"` and carry `Face.Triangulate()` output, with a warning naming the element.
The step-6 report counts them per surface type rather than asserting zero, as PHASE-4 does for
curves.

**Why this rather than ACIS itself.** ACIS SAT is a proprietary format with a published but
versioned text grammar, and Revit has no API that writes SAT for an arbitrary solid; its only SAT
writer is view-based export (below). A JSON B-rep is open by construction, diffs face by face in
git, uses the same canonical serializer as everything else, and rebuilds through a supported API.

### Layer 3 — native ACIS interchange, optional and spiked

For consumers that want an actual `.sat`: `Document.Export(folder, name, viewIds, SATExportOptions)`
is Revit's own ACIS writer, no Dynamo involved. It exports *views*, so isolating one type's
geometry needs a temporary 3D view inside a rolled-back transaction, and whether export is allowed
inside an open transaction is unverified. The SAT header carries a timestamp, so the blob is
normalised before hashing, and its body's byte-stability across sessions is also unverified.
If the spike fails either test, Layer 3 is dropped and nothing else changes, because Layer 2 is the
stable representation.

**Encoding.** A `geometry` value is `{ brep: <BRepDef>, summary: <Layer 1> }` deduplicated into
the envelope's blob table by the sha256 of the canonical `BRepDef` bytes. A Layer 3 SAT, when
present, sits beside it as `{ format: "acis-sat", sha256, data: <base64> }`. In the split layout
each blob is its own file named by its hash.

**What geometry to capture.** Per **type**, not per instance: `FamilySymbol` geometry in symbol
coordinates, captured once and deduplicated by hash, with each instance carrying only its transform.
Instance geometry is captured separately only when it differs from the symbol's — joins, cuts,
`FamilyInstance.HasModifiedGeometry()`. Project-wide geometry for system families (walls, floors) is
**out of the first scope**: their types are captured, their instances' geometry is not.
_Superseded by [GEOMETRY-PLAN.md](GEOMETRY-PLAN.md): every element that has geometry is captured._

## Scope — the first manifest

| Area | Roots | Members that need a descriptor (parametric or non-obvious) |
|---|---|---|
| Project settings | `ProjectInfo`, `doc.GetUnits()`, `ProjectLocation`/`SiteLocation`, `Phase`, `GlobalParameter`, base points | `Units.GetFormatOptions(ForgeTypeId)` expanded over `UnitUtils.GetAllMeasurableSpecs()`, keyed by the spec's `TypeId` without its version: one session gives the same spec different versions. Two specs that differ only in version are both kept, and a warning names them |
| Levels (added 2026-12-18) | `Level`, `LevelType` | None. The types are roots because a stub lacks the family name that finds a type in another document |
| Object styles | `doc.Settings.Categories` and subcategories (not elements — keyed by `BuiltInCategory` or parent/name) | `Category.GetLineWeight(GraphicsStyleType)`, `GetLinePatternId(GraphicsStyleType)` for projection and cut |
| Line styles | `OST_Lines` subcategories, their `GraphicsStyle`s, `LinePatternElement` | `LinePattern.GetSegments()` |
| Text styles | `TextNoteType`, plus dimension and tag types later | Mostly parameters; generic path suffices |
| Materials | `Material`, `AppearanceAssetElement`, `PropertySetElement`, `FillPatternElement` | `GetRenderingAsset()` → asset properties (RevitLookup's `AssetProperty*` descriptors port directly) |
| Filters | `ParameterFilterElement`, `SelectionFilterElement` | `GetElementFilter()` → logical filter tree → `GetRules()` → rule subclasses (`GetRuleParameter`, evaluator, value) |
| View templates | `View` where `IsTemplate` | `GetCategoryOverrides`/`GetCategoryHidden` over categories, `GetFilterOverrides`/`GetFilterVisibility`/`GetIsFilterEnabled` over `GetOrderedFilters()`, `GetTemplateParameterIds`, `GetNonControlledTemplateParameterIds`, view range (`PlanViewRange` descriptor exists) |
| Schedules | `ViewSchedule` | `ScheduleDefinition.GetField(i)`, `GetFilter(i)`, `GetSortGroupField(i)` by count; `TableData`/`TableSectionData` for appearance; cell text opt-in only, since it changes with the model |
| Families | `Family` | `GetFamilySymbolIds` as refs. **Opt-in:** `doc.EditFamily(family)` and run the existing `FamilyDocumentReader`, linking the typed family capture by hash |
| Types | `FamilySymbol`, and `ElementType` generally | `WallType.GetCompoundStructure()` and kin (descriptors exist) |
| Instances | `FamilyInstance` | Symbol, host, location, transform, facing/hand orientation, mirrored, sub-components, geometry per the policy above |

Non-template views, sheets, rooms, MEP systems and links are explicitly out of the first manifest.

### Every element (added 2026-12-18)

`ScopeManifest.Wide.json` holds only what is added to `ScopeManifest.json`, so the two cannot drift apart.
`ScopeManifest.LoadWide()` merges them: lists are appended, and other values replace those of the default.
It stays separate until a run in Revit has measured its time and size. It adds:

- **The root `elements`**: every element that no root before it yielded, types included.
- **`excluded`**: elements that are not read, by exact class, with a reason.
- **`deniedMembers`**: members that are never called, with a reason for each group. They need a transaction,
  recalculate, show a state of the session, the machine or the API object, or lead back to where the walk came from.
- **More `keptMethods`** and unordered members, for the classes that are new.

Both lists show in `coverage` ([FORMAT.md](FORMAT.md)). The API was reviewed for 2022 to 2026 by
reflection over the reference assemblies and the documentation, not in Revit.

`selection` narrows either manifest by `classes`, `categories`, `views` and `uniqueIds`. It is data, so the
manifest's hash covers it. A name that the API or the document does not have fails the capture, and so does a
type that is not a class of element, `INVALID` or an obsolete category.

Known gaps are in [FORMAT.md](FORMAT.md), "Known losses". `notCaptured` in the manifest names them in each file.

### Memory of a large capture (issue 20, step 5, added 2026-12-20)

The add-in no longer holds the capture's nodes, its text or a second copy of it. Without a removal, each node
is written to a temporary file as it is read (`NodeSpool`), and only its key, class and place in the file stay in
memory. The shapes go to the same file, below. `SpooledCapture` writes the nodes in key order by sorting those keys and reading each node back; geometry
found after its node was written is put in its place among the node's properties then. The checked text is a
compact file in the temporary folder, which `DocumentCaptureValidator.ValidateFile` reads twice, an entry at a time:
first the keys, then the checks. The file that is saved is that text with its white space changed. Anything a
file as sRvt writes it would not have, such as a repeated key or a name in another case, sends the validator back
to reading the whole text, so the problems are the same either way. With a removal the graph is needed whole, so
the nodes and shapes stay in memory; only the text and the second graph are gone.

**The shapes** (added 2026-12-23) go to the file of the nodes as each element is recorded. They were held in two
places, and both let go:

- `GeometryTable` puts them into the `NodeSpool` in two steps. First everything that can fail: they are converted and
  written. Then the element is recorded, and only then does the spool have them, so an element is still recorded whole
  or not at all. A shape that takes the place of one with its key is written after it; the old text stays, unused.
- `GeometryReader` holds a shape until the capture says that it has it (`Recorded`). It keeps what the shape's test
  found, so it still tests each distinct one once, and leaves the shape out of what it gives for later elements.

The writer reads the shapes back by sorted key in both of its passes, and makes no second file for them. The type table
reads each back once more at the end of the capture. A temporary file that cannot be written or read back throws a
`SpoolFileException`, which fails the geometry as a whole and is not a warning of one element: with a full disk, the
capture would otherwise look complete. `ProjectCaptureRun` captures to disk in the same way, and reports the memory
before and after the first capture.

Measured outside Revit on .NET Framework, 2026-12-23, managed memory held after everything was read, with the nodes on
disk in both cases. The written files are byte for byte those of the source:

| Capture | Shapes held | Shapes on disk |
|---|---|---|
| 27,372 nodes, 3,232 shapes (219 MB file) | 1,537 MB | 69 MB |
| 10,495 nodes, 769 shapes (57 MB file) | 190 MB | 8 MB |

Reading the shapes back for the type table took 11 s for the larger one. A shape too deeply nested to have JSON is now
a warning of its element; it used to fail the whole write.

What still grows: about 250 bytes for each node (its key and where it is), the key and place of each shape, and the
problems and tests the reader keeps of it. `srvt validate` and `srvt convert` stream the same way;
`convert --geometry` and `redact` read the whole capture; the index was already built a node at a time.

Measured outside Revit on the full capture of 10,495 nodes (304 MB indented, 769 shapes), in one process with
workstation garbage collection. Peak managed memory, with the process's peak working set in brackets:

| Stage | Before, .NET Framework 4.8 | After | Before, .NET 8 | After |
|---|---|---|---|---|
| Add-in: graph, check, write `.gz` | 2,076 MB (2,098) | 203 MB (242) | 2,350 MB (2,389) | 297 MB (345) |
| The same, nodes repeated four times | — | 210 MB (250) | — | 294 MB (338) |
| Validate a file | 1,801 MB (1,751) | 113 MB | 2,518 MB (2,255) | 193 MB |
| Convert | about as validate | 106 MB (149) | about as validate | 255 MB (313) |
| Redact (graph read whole) | 5,396 MB (5,234) | 1,362 MB (1,492) | 6,509 MB (6,293) | 1,475 MB (1,945) |

The add-in rows start from nodes that arrive one at a time, as from Revit, with the shapes still held then; the before rows
held the graph from the start. Of the 203 MB after, about 180 MB are the shapes, which
have gone to disk since: the table is from before that. The four-times capture is the
same document with each node also written under three new keys. The written files are byte for byte those of the
earlier writer on both runtimes, plain and zipped. Revit's own memory is not in these numbers; only a run in
Revit shows what the capture costs there beside the model.

## Steps

Ordered so the build and tests are green after each, in this repo's existing style.

### Step 0 — spikes, nothing kept

Settle the four unknowns that can change the plan:

1. Vendored LookupEngine compiles for all ten add-in configurations at 0 warnings.
2. It runs in Revit **alongside an installed RevitLookup** with no binding conflict (the run report
   names which folder served each assembly).
3. B-rep round trip: read every solid in the golden family to `BRepDef`, rebuild each through
   `BRepBuilder` into a scratch family, and compare volume and area. Add `Face.GetSurface`,
   `BRepBuilder.AddFace/AddEdge/AddCoEdge` and `BRepBuilderSurfaceGeometry.Create*` to
   `ApiSurfaceProbe` so the read and write sides are compile-verified on R22–R26. Count faces that
   only tessellate, by surface type.
4. Native SAT (Layer 3): is `Document.Export` with `SATExportOptions` allowed inside a rolled-back
   transaction, and is the body byte-stable across sessions after header normalisation?

**Verify:** a short written result for each, added to this file. Step 7 waits on 3; step 7's Layer 3
part waits on 4.

#### Step 0 results (2026-12-17)

Run on Revit 2024 against *Snowdon Towers Sample HVAC*, through `revit_eval`, which invoked the dev
commands in `source/sRfa.Addin/Dev/`. Spike 2 was repeated on Revit 2025 (the net8 build).

1. **Vendored engine builds: pass.** Built from LookupEngine `355590b` as `sRfa.Reflection`
   (`net48;net8.0`). All ten add-in configurations build at 0 warnings. No runtime package is
   added; PolySharp is compile-time only. Changes from upstream are recorded per file in
   `THIRD-PARTY.md`: the C# 14 `field` keyword at 4 sites, one `AsSpan`, the diagnosers, and
   4 `[JsonIgnore]` attributes (so the engine did use STJ, but only for those attributes).
2. **Runs beside RevitLookup: pass on 2024.** `ProjectInfo` decomposed to 52 members.
   `sRfa.Reflection` was served from `Addins\2024\sRfa.Addin\`. RevitLookup loads its engine
   lazily, so it was not in the AppDomain at first. A second run loaded RevitLookup's
   `LookupEngine` 2024.2.0.0 explicitly, and both engines then ran side by side with no binding
   conflict. That is expected, since the simple names differ.
   **Pass on 2025 too** (.NET 8.0.34): the same 52 members, `sRfa.Reflection` 0.4.0.0 from
   `Addins\2025\sRfa.Addin\`, and RevitLookup's `LookupEngine` 2025.1.0.0 loaded beside it. All of
   these assemblies sit in the default `AssemblyLoadContext`, with no conflict.
3. **B-rep round trip: works for most solids; three fixes needed before step 7.**
   - Scale: 2,987 non-empty solids (1,620 empty ones skipped). 2,948 (98.7%) rebuilt through
     `BRepBuilder`, and 2,847 (95.3%) matched volume and area within a relative 1e-6.
   - Faces read: Plane 11,619, Cylindrical 7,786, Revolved 3,128, Ruled 132, Conical 18. No
     Hermite faces, and **0 tessellation-only faces**. Every face had an analytic rebuild route.
   - Edges read: Line 22,772, Arc 22,738, HermiteSpline 1,832 (rebuilt as `NurbSpline`).
   - **Out of tolerance (~100 solids, deltas 1e-5 to 2e-4):** these cluster on flex ducts, whose
     edges are `HermiteSpline`. `NurbSpline.Create(HermiteSpline)` is an approximation, so step 7
     must carry Hermite edges as Hermite data (points, tangents, parameters), not convert them.
   - **Failures (39):**
     - 29 `Finish` outcomes of `Failure`.
     - "Gap between last and first edges" (loop orientation) on 10-face flex fittings.
     - "BRep doesn't have enough faces" on 1-face solids. These are open shells, so they need
       `BRepType.OpenShell`, which the plan's `BRepDef.Kind` already allows for.
     - One edge referenced by more than two co-edges (non-manifold, 126 faces).
     - Two reads threw `ArgumentsInconsistentException` (a curve shorter than
       `ShortCurveTolerance`).
   - **Determinism:** two reads gave identical canonical bytes for every solid except the two that
     threw on read. But 190 faces tied on the plan's sort key (kind, rounded centroid, area), so
     the order for those depended on read order. **Step 7 needs a stronger face key**, e.g. adding
     the surface frame and the sorted loop-vertex list as tie-breakers, and the gate must fail on
     any remaining tie instead of passing by luck.
4. **Native SAT: allowed inside a rolled-back transaction; body stable within and across sessions.**
   `Document.Export(…, SATExportOptions)` returned true inside an open transaction that was then
   rolled back, and `doc.IsModified` stayed false. Two exports of one isolated flex duct (22 KB)
   had byte-identical bodies (lines 3 on). Line 2 carries a ctime-style timestamp
   (`… NT 24 Thu Dec 17 16:17:50 2026`), so hash from line 3. **Stable across a Revit restart:** a third export after restarting
   Revit 2024 (new process) had the same body SHA-256, `764a4e37…`. Only line 2 differed. One fix is needed: the `sat-spike` command's isolation (hide all but one
   instance) exported an empty 201-byte SAT. `IsolateElementTemporary` +
   `ConvertTemporaryHideIsolateToPermanent` with `DetailLevel = Fine` produced real geometry.
   Layer 3 stays optional; it is not dropped.

### Step 1 — `sRvt.Reflection`, Revit-free

Vendor the engine under the new namespace, drop the diagnosers and STJ reference, add the recursive
walker, cycle guard, budget and the `ValueNode` encoder.
**Verify:** headless tests over POCO graphs — cycles terminate, depth and size limits truncate *and
say so*, an unordered set serialises identically under shuffled input, a throwing getter yields
`error` and does not abort the walk.

### Step 2 — the envelope in `sRvt.Model`

`DocumentCapture`, `Node`, `ValueNode`, `ParameterEntry`, `GeometryBlob`; comparer and mutation-map
entries; `validate` rules; `srvt show`/`validate` learn the new kind. A `sRvt.Model` change, so
**restart Revit** before the next harness run (PHASE-4 note).
**Verify:** round-trip and determinism tests; a hand-built capture with a dangling `ref` fails
`validate`.

### Step 3 — adapter and the non-view scope

Root collectors driven by the manifest; Revit value converters; ported or new descriptors for
project settings, object styles, line styles, text styles, materials and filters.
**Verify:** capture a purpose-built small project twice → **byte-identical**. Every `ref` resolves.
The determinism overlay is seeded from whatever differs between those two captures.

#### Step 3 results (2026-12-17)

Run on Revit 2024 against *Snowdon Towers Sample HVAC*, through `revit_eval`. The capture code was
compiled into one uniquely named scratch assembly, so it shared no identity with the deployed
add-in.

- **Counts.** 2,129 nodes and 4,341 parameters, 11.7 MB. By area: project settings 10, object
  styles 777, line styles 87, text styles 7, materials 179, filters 13. Another 1,056 nodes are
  stubs: elements and categories reached by reference outside the roots. They now carry
  `"stub": true` (a new optional `Node.Stub`; the validator rejects a stub with members or
  parameters, and an explicit `false`).
- **Double capture: byte-identical, 0 validator problems, 0 root failures.** `srfa validate`
  passes on the result.
- **Across sessions.** The unchanged step-3 code captured the model in two Revit processes, before
  and after a restart. The files differed only in `capturedUtc`, which the caller sets. Thumbnail
  paths, `IsModifiable`, `VersionGuid` and every other value were stable.
- **The overlay therefore rests on meaning, not on movement.** Denied for determinism:
  - `Element.IsModifiable`: worksharing ownership and read-only state, not design data.
  - The appearance-asset `thumbnail` property: a PNG path in the temp folder of whoever last
    rendered the preview, with their user name and a process id in it.
  - `GetHashCode`, `ToString`, `Document.PathName`, `Document.IsModified`, `Element.VersionGuid`,
    as before.
- **Renumbering-safe values.**
  - Built-in line patterns were raw negative ids. They are now `BuiltInLinePattern.<member>` refs:
    `Solid` for `GetSolidPatternId`, and `Id<negated id>` (`Id3000012`) for every other id that
    `LinePatternElement.GetLinePattern(doc, id)` resolves. The pattern's name is not used: it is the
    UI's, so it changes with the UI language.
  - Id-valued parameters no longer carry a `display` string.
  - `ElementType.GetSimilarTypes` is unordered.
  - Aliased enum values (24 on `BuiltInParameter`, 7 more on other enums, 2023 to 2026) are
    written with the name pinned in `sRfa.EnumNames`. `Enum.ToString` was measured to pick a
    different alias by runtime and by release (22 of the 24 groups disagree somewhere; the same
    2024 RevitAPI.dll gives `WINDOW_THICKNESS` on .NET Framework 4.8 and `FURNITURE_THICKNESS` on
    .NET 8). Each pin is Revit 2024's net48 `ToString` choice, which the family goldens already
    carry (`SYMBOL_NAME_PARAM`, `ALL_MODEL_COST`). An aliased value missing from the table gets
    the ordinal-smallest name. The family reader still writes `ToString`.
  - `Source` is the document name without `.rvt`. A workshared model is named by its central file.
- **Failures fail.** A root that throws, or a required root that yields no nodes, now fails
  `ProjectCaptureRun` and the dev command. `GlobalParameter` and `SelectionFilterElement` are
  marked optional.
- **F4: the two empty roots.** Snowdon Towers has no global parameters and no selection filters.
  One of each was created inside a transaction, captured, and then rolled back
  (`doc.IsModified` stayed false). The global parameter's node holds its definition and
  `GetValue` (a `DoubleParameterValue` of 3.5). The selection filter's `GetElementIds` holds
  three refs to node keys in an unordered list. Both roots reported 1 node.
- **Errors left.** 4 values: `Material.GetThermalAsset` threw `InternalException` on 4
  materials. The 885 `InvalidOperationException` values from the external-reference getters are
  gone: those getters are now skipped on elements that are not external file references.
- **Known gaps.**
  - Not run on R22, R23, R25 or R26. Those builds compile at 0 warnings, and that is all.
  - The purpose-built corpus project from "Test corpus" does not exist yet. Snowdon Towers
    stands in for it, so the "purpose-built small project" in Verify is still open.
  - Category names, subcategory keys, built-in line pattern names and `display` strings come
    from the UI, so they may differ by UI language. Only one language was tested.
  - The overlay negative control from "Gates on every step" cannot pass yet. The control removes
    one overlay entry and expects the double capture to fail. Removing `GetHashCode` or
    `Element.IsModifiable` still gave byte-identical captures, in one process and across a
    restart. No overlay entry is needed for determinism on this model; each one is there by
    policy. The control needs a model that has a value which really moves, such as a workshared
    model or one with a value that changes over time.

### Step 4 — view templates and schedules

**Verify:** capture, change one category override on one template, capture again → the diff is that
one value. Same for reordering two schedule fields.

### Step 5 — families, types, instances (no geometry yet)

Including the opt-in `EditFamily` path into `FamilyDocumentReader`.
**Verify:** every instance's symbol `ref` resolves; each opted-in family capture validates as a
`FamilyReference`.

### Step 6 — geometry Layer 1

**Verify:** two captures agree within tolerance; moving one instance changes only its transform,
not its symbol's summary.

### Step 7 — geometry Layer 2 (exact B-rep), then Layer 3 if the spike allows

`SurfaceDef`, `EdgeDef`, `CoEdgeDef`, `LoopDef`, `FaceDef`, `BRepDef` in `sRvt.Model` (restart
Revit after), the reader in the adapter, and the canonical face/edge ordering.
**Verify:** two captures are byte-identical; every captured B-rep rebuilds through `BRepBuilder`
to a solid whose volume and area match Layer 1 within tolerance; the tessellation-only count is
reported. Negative controls: perturb one control point and confirm the hash changes; shuffle face
order before canonicalisation and confirm it does not.

### Step 8 — graph diff

`sRvt.Compare` gains a node-graph diff: match by `UniqueId`, fall back to class + name (the
equivalent of today's structure mode), report member-level changes and broken references.
**Verify:** the controlled edits from steps 4–6 each produce exactly one reported change; a
self-diff of a full capture reports none.

### Step 9 — families on the same engine (later)

Run the generic engine on `.rfa` documents and compare it, fact for fact, against the existing
typed `FamilyDocumentReader` on the goldens. The typed reader stays the ground truth until the two
agree; this is the differential-harness method PLAN.md used to port the diff engine.

### Gates on every step

Negative controls, per the standing rule: remove one entry from the determinism overlay and confirm
the double-capture test fails; break one `ref` and confirm `validate` fails; reverse an ordered
list and confirm the diff reports it; shuffle an unordered one and confirm it does not.

## Test corpus

There is no project golden. Build one **in Revit via the harness**, sized to the manifest: two
text styles, three line styles, a few object-style overrides, three materials (one with an
appearance asset), two filters (one nested logical filter), two view templates, two schedules
(one with filters and grouping), three loadable families with types and instances, including one
cut or joined instance. Small enough to commit, every scope row exercised. Autodesk's sample
projects are a later stress test, not a golden; their licence and size both argue against
committing them.

## Decisions for you

1. **Vendor LookupEngine instead of forking RevitLookup** — recommended for the three reasons
   above. This differs from your starting idea, so flagging it.
2. **Geometry as our own exact B-rep in JSON, built to `BRepBuilder`'s shape**, instead of ACIS
   itself. Revit cannot write SAT for an arbitrary solid; its native SAT export is view-based and
   kept as an optional Layer 3 behind a spike. No Dynamo anywhere.
3. **Blobs inline (base64/JSON) vs sidecar files** — inline by default as you described, with the
   split layout as an option for large projects.
4. **Generic body vs typed schema** — this plan keeps the project body reflection-shaped and
   schema-light, and keeps `FamilyReference` typed. The alternative is to type every project facet
   the way families are typed, which is far more work per facet and defeats the purpose of
   reflection.

## Bounds

- Nothing here ran in Revit. The RevitLookup and LookupEngine claims come from reading their
  current `main` branches on 2026-12-17; API claims are from those sources and the existing
  2024 references, and are unverified on R22, R23, R25 and R26.
- Reflection captures **what the API exposes**, not what the model contains. Anything Revit keeps
  internal (some schedule formatting, browser organisation, certain view settings) is absent, and
  the capture can only say so where the policy knows to look.
- Projects are one-way, like families: this plan does not rebuild a project from its capture.
