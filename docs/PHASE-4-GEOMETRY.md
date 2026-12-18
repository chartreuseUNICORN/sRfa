# Phase 4 — solid geometry

_Companion to [CAPTURE-PLAN.md](CAPTURE-PLAN.md), which ranks the facets, and
[PARITY.md](PARITY.md), which derives the required fields backwards from the creation APIs. This
file is the plan for the phase those two identified as the keystone._

**Status: planned, not started, not approved.** Phases 1–3 shipped at `e1573fd` (packages 0.4.0).
Nothing below has been written. The resulting solids of forms are captured by another plan,
[GEOMETRY-PLAN.md](GEOMETRY-PLAN.md), G4, and so are geometry combinations, with their members and the
shape that results. This plan is about the sketches behind the forms.

## What the reference sweep changed before a line was planned

Three claims that shaped the phase order turned out to be wrong or unsettled. Two of them made the
phase look harder than it is; the third is a genuinely new risk that replaces them.

### Geometry combinations are not a Join/Cut problem — **downgraded from the largest open risk**

`CAPTURE-PLAN.md` recorded geometry combinations at 51.0% of model families with "nothing in the
plan or schema has ever accounted for them. Investigate before committing an ordering here." That
investigation is done, and the answer is much smaller than the risk implied.

`GeomCombination`'s summary says it is "created by Join and Cut operations", which points at
`JoinGeometryUtils` and `SolidSolidCutUtils` and suggests the capture would need to record a graph
of pairwise join and cut relationships. It does not. There is a direct creator:

| Member | Reference |
|---|---|
| `M: Document.CombineElements(CombinableElementArray)` | `Autodesk.Revit.DB.3.D-I.md:792` |
| `M: Document.SeparateElements(CombinableElementArray)` | `:916` |
| `M: Creation.Application.NewCombinableElementArray` | `Autodesk.Revit.Creation.md:11` |
| `P: GeomCombination.AllMembers` | `Autodesk.Revit.DB.3.D-I.md:4145` — the type's **only** member |

Read side is a member list; create side takes a member list. **The capture for this facet is a list
of UniqueIds and nothing else** — no relationship graph, no ordering, no per-pair state, because
the type exposes none. The three `*Utils` classes are a different feature (`InstanceVoidCutUtils`
is explicitly about family instances placed in a host document, not authoring inside a family) and
none of them produces a `GeomCombination`.

One ordering constraint falls out of a failure string:
`BuiltInFailures.FormFailures.FormCreationInvalidGeomCombination` —
"Cannot remake form that is currently cut or joined to other geometry. Please uncut or unjoin
first." (`Autodesk.Revit.DB.1.A-B.md:2051`). **Combination is the last step of a rebuild**, after
every form exists.

**Not probe-verified.** `CombineElements` has zero hits in this repository's source. It is
reference-verified only, and step 1 below adds it to `ApiSurfaceProbe`.

### `SweepProfile` is constructible — the stale hazard

`PARITY.md:136` still carries "`SweepProfile` has **no construction member anywhere in the
references**. Sweeps may be uncreatable from the API even after the schema carries full geometry."
That is stale, and `CAPTURE-PLAN.md:89–107` already records the correction — the two documents
disagree with each other and PARITY.md is the wrong one.

The type genuinely has no constructor, which is what the original grep found. What it missed is
that the producer lives on a different class:

```
M: Creation.Application.NewCurveLoopsProfile(CurveArrArray)   Autodesk.Revit.Creation.md:14
M: Creation.Application.NewFamilySymbolProfile(FamilySymbol)  Autodesk.Revit.Creation.md:31
```

and that `CurveLoopsProfile` satisfies the `SweepProfile` parameter — an inheritance fact the
generated reference cannot express, settled by compiling it at
`source/sRvt.Addin/Dev/ApiSurfaceProbe.cs:256–258`. **Sweeps and swept blends are reproducible.**
Fixing PARITY.md is step 0.

The useful consequence for the schema: `NewCurveLoopsProfile` takes a `CurveArrArray`, the *same*
argument shape as `NewExtrusion`'s profile. A sweep profile needs no capture primitive that
extrusions do not already need.

### The new blocker: `ReferenceArrayArray` has no construction path

This replaces the two above as the phase's real unknown, and it is narrower.

Massing forms are `Reference`-based on both sides. `Form`'s readers return `Reference`s
(`CurveLoopReferencesOnProfile`, `PathCurveReference`) and its creators take them —
`NewExtrusionForm(Boolean, ReferenceArray, XYZ)`, `NewLoftForm(Boolean, ReferenceArrayArray)`,
`NewSweptBlendForm(Boolean, ReferenceArray, ReferenceArrayArray)`. But `ReferenceArrayArray` has
**no `#ctor` and no `New*` factory anywhere in the reference**, and its `Append` is typed
`Autodesk.Revit.Element` — a namespace that does not exist, so the doc comment is defective.

Combined with PARITY.md's established finding that a geometric `Reference` does not survive
cross-document, **massing `Form` is capture-only and must be declared so rather than attempted.**
It is 1.7% of model families — the rarest facet in the phase — so this costs almost nothing, but
it must be stated in the coverage warning rather than left to look like an oversight.

## What is reproducible, and on what evidence

Every row verified against `references/2024/`. "Probed" means a compiling call exists in
`ApiSurfaceProbe`.

| Facet | Model families | Verdict | Evidence |
|---|---|---|---|
| Extrusion | 74.8% | **reproducible** | every `NewExtrusion` argument has a reader; cleanest of the set |
| Sweep | 38.8% | **reproducible** | probed; residual loss below |
| Symbolic curve | 32.5% | **reproducible** | `CurveElement.GeometryCurve` + `.SketchPlane`, probed |
| Geometry combination | 51.0% | **reproducible**, reference-only | `CombineElements`, run in Revit 2024; members captured |
| Blend | 12.5% | **reproducible** | `Top`/`BottomProfile` read directly as `CurveArray` |
| Flip control | 12.9% | **reproducible** | `Control.Origin`/`.Shape`/`.View` cover all three `NewControl` args |
| Revolution | 8.7% | **reproducible** | `Axis`, `StartAngle`, `EndAngle`, `Sketch` — complete |
| Opening | 5.2% | **reproducible** | `BoundaryCurves` + `Host` cover both `NewOpening` args |
| Swept blend | 3.2% | **reproducible** | probed; `SetVertexConnectionMap` covers the non-argument state |
| Massing form | 1.7% | **CAPTURE-ONLY** | `ReferenceArrayArray` unconstructible; references not cross-document |
| Model text | 1 family | **CAPTURE-ONLY** | `NewModelText` needs a `SketchPlane`; `ModelText` has no reader for one |

**Three residual losses to record in the capture rather than paper over:**

1. `NewSweep`'s `Int32` index and `ProfilePlaneLocation` arguments have **no reader on `Sweep`**.
   They must be defaulted on rebuild and the capture must say so.
2. `HermiteSpline.Parameters` is readable but is not a creation argument — knot data is lossy.
3. `SketchPlane` records no trace of which of its three creators made it. A capture reading
   `GetPlane()` can always rebuild geometrically, but silently loses a grid/level/reference-plane
   association. Mitigation in the schema below.

## Schema design

### Typed members, not pseudo-values

Geometry fails the same test size tables failed: a curve cannot be expressed as a flat
name → display-string entry in `ElementSnapshot.Values` without inventing a coordinate key syntax.
`NewExtrusion` cannot be called from display strings. So phase 4 adds types, with
`SizeTableSnapshot` as the precedent and `DimensionSnapshot` behind it.

**Consequence to plan around, not discover:** this is a `sRvt.Model` change, so the first
hot-reload after it lands throws `MissingMethodException` until Revit is restarted. Phases 1 and 2
never hit this because they touched `sRvt.Addin` alone.

### Flat discrimination, following `ParameterValue`

A `CurveDef` is a discriminated union over six concrete types. The house precedent for that is
`ParameterValue` (`FamilyModel.cs:202`) — a flat type with a `Kind`-like set of nullable
`As*` slots rather than polymorphic serialization. Phase 4 follows it: one `CurveDef` with a
`Kind` string and nullable per-kind slots.

The alternative, System.Text.Json's `[JsonDerivedType]` polymorphism, is rejected on the canonical
JSON contract. Key order is a recursive ordinal sort, and a `$type` discriminator would sort into
an arbitrary position among the real properties rather than reading as a header — and the format
has never needed a polymorphic *reader*, which is the only thing that machinery buys.

An unrecognised curve type takes `Kind = "Unsupported"` and keeps its `Tessellate` points. Silent
dropping is what the dimension work already rejected: over-capture is visible in a diff, absence
is not.

### The types

Derived backwards from the creation arguments, not forwards from what is readable.

| Type | Carries | Serves |
|---|---|---|
| `PointDef` | `X`, `Y`, `Z` | every `XYZ` |
| `CurveDef` | `Kind`, `IsBound`, `StartParameter`, `EndParameter`, plus per-kind slots | `Line`/`Arc`/`Ellipse`/`NurbSpline`/`HermiteSpline`/`CylindricalHelix` |
| `CurveLoopDef` | `List<CurveDef>` | one `CurveArray` |
| `ProfileDef` | `List<CurveLoopDef>` | one `CurveArrArray` |
| `SketchPlaneDef` | `Origin`, `XVec`, `YVec`, `HostName`, `HostKind` | `Plane.CreateByOriginAndBasis` + the host mitigation |
| `SweepProfileDef` | `Kind` (`CurveLoops`\|`FamilySymbol`), `Loops`, `SymbolName`, `Angle`, `IsFlipped`, `XOffset`, `YOffset` | `NewCurveLoopsProfile` / `NewFamilySymbolProfile` |
| `FormSnapshot` | `Kind`, `IsSolid`, `Subcategory`, `Visibility`, and the per-kind argument slots | the five sketch-based creators |

Three design points worth stating because they are each a decision, not a transcription:

**`Plane.CreateByOriginAndBasis`, never `CreateByNormalAndOrigin`.** The latter's own summary says
the X and Y axes "will be defined **arbitrarily**". Capturing a normal and rebuilding from it
produces a plane that is geometrically correct and whose basis does not match, which silently
rotates every profile drawn on it. Capture `Origin` + `XVec` + `YVec`; `Normal` is derived and is
not stored.

**`SketchPlaneDef.HostName` is the mitigation for residual loss 3.** `SketchPlane.Create` has a
host-preserving overload taking an `ElementId` of a grid, reference plane or level, and PARITY.md
area 3 already established that reference planes are the one class re-derivable by name. So when a
sketch plane sits on a named reference plane, record the name and rebuild through the host
overload; fall back to the geometric overload otherwise. `HostKind` records which path a rebuild
should take, so phase 5 does not have to re-derive the decision.

**Internal units, converted nowhere.** Every `XYZ`, radius, offset and angle is captured in Revit
internal units — feet and radians. The capture is a rebuild source, not a display, and the one
place a unit conversion could be introduced is the one place it would silently corrupt geometry.

### No schema v3

v2 marked a one-off change in what *absence means*. Phase 4 grows coverage additively and states it
per-capture through the coverage warning, exactly as phases 2 and 3 did. **Do not bump the number**
— a version bump that does not change the meaning of a document teaches consumers to ignore
version bumps.

## Steps

Ordered so the build and tests are green after each. Split into 4a and 4b because 4a is the 74.8%
facet and can ship alone.

### Step 0 — corrections, no new capability

Fix the stale `SweepProfile` hazard in `PARITY.md:136` and point its area 4 at this file. Add
`Document.CombineElements`, `Creation.Application.NewCombinableElementArray` and
`Plane.CreateByOriginAndBasis` to `ApiSurfaceProbe` so the combination path is compile-verified
rather than reference-verified.
**Verify:** `dotnet build -c Debug.R24 -p:DeployAddin=false -p:PublishAddin=false` at 0 warnings.

### Step 1 — a golden that can exercise the phase

`ME_SingleDuctTerminalUnit_R24` contains 4 `Extrusion` and **zero** `Blend`, `Revolution`, `Sweep`,
`SweptBlend` and `Form`, so it cannot test four of the five form types. Acquire
`Specialty Equipment\Domestic\Mid-Range\M_Cooktop-Gas.rfa` — CAPTURE-PLAN.md's set-cover computed
it as +20 facets including four solid form types and a geometry combination — and capture it at
**current** coverage first, as a second tracked golden.

Doing this before any schema change is deliberate: it separates "the harness handles a second
family" from "the new schema works", so a failure in step 2 has one candidate cause instead of two.
**Verify:** new golden committed, byte-identity round-trip test green, existing 382 still green.

### Step 2 — the POCOs, no reader yet

`FamilyModel.cs`, `FamilyReferenceComparer.cs`, both legacy readers' `Normalize`, and
`SampleFamily.cs`'s mutation map. The comparer is the one that gets forgotten — phase 3's three new
members each failed a test for exactly this reason, which is what the mutation map exists to catch.
**Verify:** `dotnet test` green including a new mutation entry per added member.
**Then restart Revit** before any harness run.

### Step 3 — curves and planes

`CurveDef` from `Curve`, `SketchPlaneDef` from `SketchPlane.GetPlane()`. Note the one asymmetry
that will otherwise produce wrong output: for a bounded `Line`, the readable properties are
`Origin` and `Direction`, but `CreateBound` wants two endpoints — go through the base-class
`GetEndPoint(0)`/`GetEndPoint(1)`. Same shape for `Arc`, whose angles come from
`GetEndParameter`, not from any `Arc` property.
**Verify:** capture the cooktop; assert every curve resolves to a known `Kind`, and report the
`Unsupported` count rather than asserting it is zero.

### Step 4a — extrusions, blends, revolutions

The three sketch-based forms whose profiles come back as curves. All three route through
`Sketch.Profile` and `Sketch.SketchPlane` except `Blend`, which exposes `TopProfile`/`BottomProfile`
directly. `Blend` and `SweptBlend` also carry `GetVertexConnectionMap`, which is state no `New*`
argument covers and which a rebuild must reapply.
**Verify:** an argument-coverage test — for each captured form, assert every argument of its
creation signature has a non-null captured value. That is the phase's real DONE criterion.

### Step 4b — paths, combinations, and the rest

Sweeps and swept blends (discriminate `ProfileSketch` vs `ProfileSymbol` to pick the
`SweepProfileDef` kind), geometry combinations as a member list (done, with G4), openings, symbolic curves, flip
controls. Massing forms captured by identity only, with the coverage warning saying outright that a
`Form` listed cannot be rebuilt.
**Verify:** argument-coverage test extended; coverage warnings updated to name what is read and
what is bounded.

### Step 5 — the gates every phase passes

Negative controls, on the standing rule that an oracle nobody has watched fail is not yet an
oracle. At minimum: corrupt one curve's endpoint and confirm the round-trip test fails; reverse a
`ProfileDef`'s loops and confirm the determinism test fails; drop one `GeomCombination` member and
confirm the count assertion fails; change a `SketchPlaneDef`'s `XVec` and confirm the comparer
notices. Then the cross-session determinism check, which has not run since phase 1.

## What phase 4 deliberately does not do

**It does not rebuild anything.** Every step above is capture-side. The DONE criterion is that the
capture carries every argument the creation APIs demand — verified by the argument-coverage test,
not by calling a creator. Reconstruction is phase 5, and keeping them apart is what gives phase 4
a criterion that can actually be met and measured.

## Bounds

**This is the 2024 reference only.** Every signature above is from `references/2024/`. The add-in
builds ten configurations across R22–R26 and nothing here has been checked against the others.

**The reference carries no inheritance data and no setter markers.** Every "settable" claim not
backed by a compiling probe call is unverified. The repo has been wrong this way before — a
`GetSpecTypeId` guard selected a deprecated call on 2022 on the strength of an assumption marked
"unverified (no local refs)".

**Frequencies are Autodesk's out-of-the-box content**, which skews toward MEP fittings, structural
shapes and annotation. They rank the work; they do not describe firm-authored families.

**`CombineElements` is reference-verified only** until step 0 probes it, and the `Curve` subclass
list cannot be proven exhaustive from a reference with no inheritance data — a seventh concrete
type would be missed, which is why `Kind = "Unsupported"` exists.

**Text notes and filled regions still have zero instances in any tracked golden**, so their
phase-3 pseudo-value keys have never been checked against the real Revit parameter names on those
elements. `Width` is a plausible collision of exactly the kind that silently corrupted form
subcategories. The cooktop does not fix this; CAPTURE-PLAN.md's corpus entry 2 does.
