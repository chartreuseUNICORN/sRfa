# Project documents — a reflection-based capture engine

_Companion to [VISION.md](VISION.md), [CAPTURE-PLAN.md](CAPTURE-PLAN.md) and
[PHASE-4-GEOMETRY.md](PHASE-4-GEOMETRY.md). Written 2026-12-17._

**Status: planned, not started, not approved.** Nothing below has been written or run. Revit was
not running when this was drafted, so every Revit-side claim is reference- or source-verified only,
and each one that matters has a spike step that settles it before code depends on it.

## The ask

Extend serialization from family documents (`.rfa`) to **project documents** (`.rvt`), using a
reflection-based engine that inspects and records what the API exposes instead of hand-written
extraction paths. Geometry gets special handling and may be carried as ACIS, which Dynamo can
produce from Revit geometry. A limited first scope is fine. The essentials are:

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
   Vendoring under a renamed namespace and assembly (`sRfa.Reflection`) removes the collision.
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

**Licensing.** Both repos are MIT. Keep their `LICENSE` text in `source/sRfa.Reflection/THIRD-PARTY.md`
and record the upstream commit each file was taken from, so later upstream fixes can be diffed in.

**Language-level risk.** LookupEngine uses recent C# (extension blocks, `init`) plus the `Polyfill`
package on net48. Step 0 confirms it compiles under this repo's SDK and `LangVersion` across R22–R26
before anything depends on it.

## Engine design

### Two halves, so most of it tests headlessly

- **`sRfa.Reflection` (Revit-free core).** The vendored engine, the recursive walker, the value
  encoder and the policy model. It walks *any* object graph, so it is unit-tested against POCO
  fixture graphs with `dotnet test`, exactly as `Model` and `Compare` are today.
- **`sRfa.Capture.Project` (Revit adapter).** The ported descriptors, the Revit value converters
  (`ElementId`, `ForgeTypeId`, `XYZ`, `Color` …), the root collectors and the geometry hook. This is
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

### Member policy, in four layers

Evaluated in order; the first that decides wins.

1. **Global denies.** Anything returning `void`; names starting `Set`, `Delete`, `Create`, `New`,
   `Add`, `Remove`, `Edit`, `Dispose`, `Reload`, `Save`; any member taking a `Transaction`. These
   are the members that can change the model, and the walker runs with no transaction open, so
   anything that slips through throws rather than writes — but deny first anyway.
2. **Descriptors.** Per-type `Disable`, `Resolve` (expand a parametric method into keyed variants)
   and `Extension` (add a computed member, e.g. `Family → GetFamilySymbolIds` as references).
3. **Determinism overlay.** Members whose value changes without a model edit are excluded and
   listed in the capture's warnings: `Document.PathName`, `IsModified`, `Element.VersionGuid`,
   `GetHashCode`, worksharing ownership/checkout state, timestamps. This list grows from evidence
   (step 2's double-capture test), not from guessing.
4. **Budget.** Max depth, max collection size (truncate and warn), a per-member timeout. A truncation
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

A new envelope in `sRfa.Model`, **not** an extension of `FamilyReference`:

```
DocumentCapture
  kind            "project"            (room for "family" later — see step 9)
  schemaVersion   1
  source, revitVersion, capturedUtc, scopeManifestHash
  nodes           map<UniqueId, Node>
  geometry        map<sha256, GeometryBlob>    (deduplicated)
  warnings        list<string>

Node
  class           runtime type name, e.g. "Autodesk.Revit.DB.ViewSchedule"
  category        BuiltInCategory name or null
  name
  members         map<string, ValueNode>
  parameters      list<ParameterEntry>
```

The body is schema-light by design, because reflection decides what is in it. What the schema
fixes is the **envelope and the value encoding**, and that is what `validate` checks: every `ref`
resolves to a node or a built-in, every `geometry` hash resolves to a blob, and no key is
duplicated.

**Size.** Projects are large. The canonical serializer is in-memory today. Plan for a streaming
writer that keeps the same canonical rules, and an optional **split layout**
(`<capture>/nodes/<class>/<UniqueId>.json`, `geometry/<sha256>.sat`) that diffs and versions
far better in git than one multi-megabyte file. Single-file stays the default for small scopes.

## Geometry

Two layers, so that geometry is always diffable and optionally reproducible.

### Layer 1 — a canonical summary, always, Revit-native

Per `GeometryElement`: solid count, volume, surface area, bounding box, centroid, face and edge
counts, and a histogram of face surface types. Curves reuse PHASE-4's `PointDef`/`CurveDef`.
Nothing here needs Dynamo, and it is what `diff` reads. Doubles are rounded to a stated tolerance
so that kernel noise does not show up as a change.

### Layer 2 — ACIS (SAT), nested in the capture

**The Dynamo route, read from DynamoRevit's source:**
`Revit.GeometryConversion.RevitToProtoSolid.ToProtoType(Solid, performHostUnitConversion)`
converts each Revit face to Dynamo surfaces and rejoins them with `Solid.ByJoinedSurfaces`.
`Autodesk.DesignScript.Geometry.Geometry.ExportToSAT(geometries, path)` then writes SAT. DynamoRevit
itself uses exactly this pair to push Dynamo solids into Revit (`ProtoToRevitSolid.cs`,
`ImportInstance.CreateSATFile`).

Known costs to plan around:

- **Lossy and fallible.** The conversion rebuilds solids from faces, so `ByJoinedSurfaces` can fail
  (DynamoRevit returns `null` when it does). On failure, record a Layer-1-only entry plus a
  triangulated mesh from `Solid`/`Face.Triangulate`, and a warning. It never fails the capture.
- **Units.** Pass `performHostUnitConversion: false` to stay in feet, and record the unit in the
  blob. The one place a unit conversion could slip in is the one place it silently corrupts geometry
  (PHASE-4's rule).
- **Runtime dependency.** ProtoGeometry needs Dynamo's geometry kernel loaded in the session. Keep it
  in a separate optional assembly, `sRfa.Capture.Acis`, late-bound to `RevitNodes.dll` and
  `ProtoGeometry.dll` from the Revit install. If Dynamo is absent the capture still runs and says so
  in its warnings. `sRfa.Capture.Project` must compile without any Dynamo reference.
- **Determinism.** The SAT header carries a product string and a **timestamp**. Normalise the header
  before hashing; then the spike must show whether the body is byte-stable across sessions. If it
  is not, the content hash cannot be the identity, and Layer 1 carries `diff` alone.

**A native alternative to spike alongside it:** `Document.Export(folder, name, viewIds,
SATExportOptions)` exports a 3D view to SAT with Revit's own kernel, no Dynamo and no face rejoin.
Isolating one element means a temporary 3D view in a rolled-back transaction, and whether export is
allowed inside an open transaction is unverified. If it works, it is the better source; if not, the
Dynamo route stands.

**Encoding.** As asked, nested: a `geometry` value is `{ format: "acis-sat", unit: "ft", sha256 }`
and the blob table at the envelope root carries `data` as base64. In the split layout the blob is a
`.sat` file named by its hash instead. Either way the JSON body stays readable.

**What geometry to capture.** Per **type**, not per instance: `FamilySymbol` geometry in symbol
coordinates, captured once and deduplicated by hash, with each instance carrying only its transform.
Instance geometry is captured separately only when it differs from the symbol's — joins, cuts,
`FamilyInstance.HasModifiedGeometry()`. Project-wide geometry for system families (walls, floors) is
**out of the first scope**: their types are captured, their instances' geometry is not.

## Scope — the first manifest

| Area | Roots | Members that need a descriptor (parametric or non-obvious) |
|---|---|---|
| Project settings | `ProjectInfo`, `doc.GetUnits()`, `ProjectLocation`/`SiteLocation`, `Phase`, `GlobalParameter`, base points | `Units.GetFormatOptions(ForgeTypeId)` expanded over `UnitUtils.GetAllMeasurableSpecs()` |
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

## Steps

Ordered so the build and tests are green after each, in this repo's existing style.

### Step 0 — spikes, nothing kept

Settle the four unknowns that can change the plan:

1. Vendored LookupEngine compiles for all ten add-in configurations at 0 warnings.
2. It runs in Revit **alongside an installed RevitLookup** with no binding conflict (the run report
   names which folder served each assembly).
3. Dynamo-route SAT: convert one solid from the golden family, export twice in two sessions, compare
   bytes after header normalisation.
4. Native-route SAT: is `Document.Export` with `SATExportOptions` allowed inside a rolled-back
   transaction?

**Verify:** a short written result for each, added to this file. Steps 6–7 wait on 3 and 4 only.

### Step 1 — `sRfa.Reflection`, Revit-free

Vendor the engine under the new namespace, drop the diagnosers and STJ reference, add the recursive
walker, cycle guard, budget and the `ValueNode` encoder.
**Verify:** headless tests over POCO graphs — cycles terminate, depth and size limits truncate *and
say so*, an unordered set serialises identically under shuffled input, a throwing getter yields
`error` and does not abort the walk.

### Step 2 — the envelope in `sRfa.Model`

`DocumentCapture`, `Node`, `ValueNode`, `ParameterEntry`, `GeometryBlob`; comparer and mutation-map
entries; `validate` rules; `srfa show`/`validate` learn the new kind. A `sRfa.Model` change, so
**restart Revit** before the next harness run (PHASE-4 note).
**Verify:** round-trip and determinism tests; a hand-built capture with a dangling `ref` fails
`validate`.

### Step 3 — adapter and the non-view scope

Root collectors driven by the manifest; Revit value converters; ported or new descriptors for
project settings, object styles, line styles, text styles, materials and filters.
**Verify:** capture a purpose-built small project twice → **byte-identical**. Every `ref` resolves.
The determinism overlay is seeded from whatever differs between those two captures.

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

### Step 7 — geometry Layer 2 (ACIS)

The route chosen in step 0, in `sRfa.Capture.Acis`.
**Verify:** with Dynamo absent the capture still completes and warns; with it present every blob
hash resolves, and a SAT round-trips through `SATImportOptions` into a scratch family to a solid
whose volume matches Layer 1.

### Step 8 — graph diff

`sRfa.Compare` gains a node-graph diff: match by `UniqueId`, fall back to class + name (the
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
2. **ACIS inline (base64) vs sidecar files** — the plan does inline as you described, with the
   split layout as an option for large projects.
3. **Dynamo as an optional runtime dependency** — capture works without it and records the gap.
4. **Generic body vs typed schema** — this plan keeps the project body reflection-shaped and
   schema-light, and keeps `FamilyReference` typed. The alternative is to type every project facet
   the way families are typed, which is far more work per facet and defeats the purpose of
   reflection.

## Bounds

- Nothing here ran in Revit. The RevitLookup, LookupEngine and DynamoRevit claims come from reading
  their current `main` branches on 2026-12-17; API claims are from those sources and the existing
  2024 references, and are unverified on R22, R23, R25 and R26.
- Reflection captures **what the API exposes**, not what the model contains. Anything Revit keeps
  internal (some schedule formatting, browser organisation, certain view settings) is absent, and
  the capture can only say so where the policy knows to look.
- Projects are one-way, like families: this plan does not rebuild a project from its capture.
