# Expanding the capture — the plan

_Companion to [PARITY.md](PARITY.md), which analyses what the API permits. This file is the ordered
plan for closing the gap, with the verification that proves each step._

## Basis

Every number below comes from a census of **all 3,232 families** in
`C:\ProgramData\Autodesk\RVT 2024\Libraries\English`, opened one at a time by
`Dev\LibraryCensusCommand`, measured, and closed. **0 failed to open.** Where a claim rests on the
compile-only `Dev\ApiSurfaceProbe` or on the generated 2024 reference instead, it says so.

This replaces an earlier version of this plan written from a single family. That version was not
merely thinner — it was **wrong in its ordering**, and wrong in one API claim. Both corrections are
recorded below rather than quietly patched, because the reason it was wrong is the interesting part:
a single family cannot tell you which of its properties are typical.

## The inventory, ranked by how many families actually contain the facet

Split by population, because the two are nearly disjoint and any single percentage over the whole
library is close to meaningless (see [Two populations](#two-populations)).

The last column is the state when the census was taken, in July 2026, before any phase below was done.
It is kept as the basis of the order. Since then the reader has come to cover most of these facets, and
G4 of [GEOMETRY-PLAN.md](GEOMETRY-PLAN.md) records the shape of forms. What a capture covers today is
stated in its own warnings.

| Facet | All (3232) | Model (2093) | Annotation (1139) | Schema slot, July 2026 |
|---|---|---|---|---|
| Reference planes | 99.0% | 99.1% | 98.9% | `Elements[]` — **exists, empty** |
| Dimensions | 91.6% | 98.2% | 79.3% | `Dimensions[]` — **exists, empty** |
| Model lines | 67.4% | **95.6%** | 15.7% | **none** |
| Nested family types | 66.1% | **99.0%** | 5.4% | `NestedFamilies[]` — **exists, empty** |
| Parameter associations | 66.0% | **94.8%** | 13.1% | **none** |
| Authored subcategories | 59.4% | 59.6% | 59.2% | **none** |
| Formulas | 52.0% | 68.2% | 22.1% | captured |
| Extrusions | 48.4% | 74.8% | 0.0% | shape exists, cannot hold geometry |
| Tuned form visibility | 41.3% | 63.8% | 0.0% | **none** |
| Model arcs | 38.8% | 59.7% | 0.4% | **none** |
| Connectors | 36.6% | 56.6% | 0.0% | captured |
| Geometry combinations | 33.0% | **51.0%** | 0.0% | **none** |
| Detail lines | 29.1% | 0.0% | **82.4%** | **none** |
| Filled regions | 26.7% | 10.3% | 56.7% | **none** |
| Sweeps | 25.1% | 38.8% | 0.0% | shape exists, cannot hold geometry |
| Symbolic curves | 21.0% | 32.5% | 0.0% | **none** |
| Flip controls | 13.9% | 12.9% | 15.9% | **none** |
| Detail arcs | 13.2% | 0.0% | 37.6% | **none** |
| Nested family instances | 13.1% | 17.7% | 4.7% | `Elements[]` — **exists, empty** |
| Void forms | 12.6% | 19.4% | 0.0% | **none** |
| Form subcategory | 9.4% | 14.5% | 0.0% | **none** |
| Blends | 8.1% | 12.5% | 0.0% | shape exists, cannot hold geometry |
| Text notes | 7.9% | 0.0% | 22.5% | **none** |
| Size lookup tables | 7.1% | 10.9% | 0.0% | **none** |
| Revolutions | 5.6% | 8.7% | 0.0% | shape exists, cannot hold geometry |
| Shared parameters | 3.8% | 4.1% | 3.4% | `SharedParameters[]` — **exists, empty** |
| Openings | 3.3% | 5.2% | 0.0% | **none** |
| Hidden forms | 3.2% | 4.9% | 0.0% | **none** |
| Swept blends | 2.1% | 3.2% | 0.0% | shape exists, cannot hold geometry |
| Reporting parameters | 1.6% | 2.4% | 0.0% | `ParameterDef.IsReporting` — written `null` |
| Forms (massing) | 1.1% | 1.7% | 0.0% | shape exists, cannot hold geometry |
| Image types | 0.4% | — | — | **none** |
| Model text | 0.03% | — | — | **none** |

Volume, for the facets where element counts matter more than family counts: **151,945** dimensions,
**48,742** model lines, **42,603** reference planes, **17,245** detail lines, **10,521** model arcs,
**7,116** extrusions, **10,157** parameter associations, **6,562** authored subcategories,
**1,753** `size_lookup` formula calls.

## What the sweep changed

### Demoted — the previous plan led with the two rarest facets

Phase 1 previously opened with `IsReporting` and shared parameters. They rank **31st and 26th** of
33 facets: 51 families and 124 families respectively. The golden family
(`ME_SingleDuctTerminalUnit_R24`) has 45 shared parameters, which made them look foundational. They
are not; that family is unusual. `IsReporting` still gets done, because it is one line — but leading
with it was an artefact of the sample size, not a judgement about value.

### Promoted — five facets the previous plan did not mention at all

| Facet | Model families | Why it was missed |
|---|---|---|
| **Model lines** | **95.6%** | zero in the golden family |
| **Parameter associations** | **94.8%** | present but never counted |
| **Geometry combinations** | **51.0%** | zero in the golden family |
| **Model arcs** | 59.7% | zero in the golden family |
| **Detail lines / arcs / text / filled regions** | 82.4% / 37.6% / 22.5% / 56.7% *of annotation* | the golden family is not an annotation family |

Model lines are in **95.6% of model families** — more than extrusions, more than connectors, more
than anything except reference planes, dimensions and nested types. The previous plan put all
geometry behind a single Phase 4 "keystone". That is the wrong shape: lines and arcs need only curve
POCOs, not solids, and can ship far earlier than solid geometry.

### Corrected — an API claim that was wrong

The previous plan recorded, as a flagged hazard, that `SweepProfile` has **no construction member
anywhere in the references**, and warned that sweeps might be uncreatable even with full geometry in
the schema.

That is false. `Creation.Application.NewCurveLoopsProfile(CurveArrArray)` builds one. It lives on the
application factory rather than on any sweep-related type, which is why searching around
`SweepProfile` missed it. `ApiSurfaceProbe.PromotedFacets` now compiles

```csharp
SweepProfile profile = create.NewCurveLoopsProfile(loops);
Sweep sweep = doc.FamilyCreate.NewSweep(true, curves, sketchPlane, profile, 0, ProfilePlaneLocation.Start);
```

at 0 errors, which also settles the inheritance question the XML reference cannot answer (it carries
no inheritance data): a `CurveLoopsProfile` does satisfy the `SweepProfile` parameter. **Sweeps are
creatable**, and they are in 812 families — 38.8% of model families. When the count was zero the
hazard was academic; it no longer is.

Also settled at 0 errors in the same probe: `NewModelCurve`, `NewModelCurveArray`, `NewDetailCurve`,
`NewDetailCurveArray` (all reachable through `doc.FamilyCreate`), `FilledRegion.Create` /
`GetBoundaries` / `SetLineStyleId` / `GetValidLineStyleIdsForFilledRegion`, and `TextNote.Create`.
Every promoted facet round-trips.

### Corrected — two facets are not zero

Measured across 1,557 families, `ModelText` and `ImageType` both read zero, and an interim report
called them untestable. Across all 3,232 they are not: **`ModelText` in 1 family**
(`Specialty Equipment\Fire Protection\M_Exit Sign.rfa`, ×2) and **`ImageType` in 12**
(all `Structural Precast\Title Blocks\*`). Barely present, but present — and the difference between
"zero" and "one" is the difference between untestable and testable.

## Two populations

Model families and annotation families have almost disjoint facet profiles:

```
DetailLine        model  0.0%   annotation 82.4%
DetailArc         model  0.0%   annotation 37.6%
TextElement       model  0.0%   annotation 22.5%
tunedVisibility   model 63.8%   annotation  0.0%
Connector         model 56.6%   annotation  0.0%
GeomCombination   model 51.0%   annotation  0.0%
Extrusion         model 74.8%   annotation  0.0%
nestedSymbol      model 99.0%   annotation  5.4%
```

Coverage must therefore be reported **per population**. A capture that handles model families
perfectly and annotation families not at all would score ~65% overall and read as broad progress,
while being unusable for a third of the library. Reference planes (99.1% / 98.9%) and authored
subcategories (59.6% / 59.2%) are the only facets that behave the same in both.

## A decision this forces: schema v1 → v2 — **DONE**

`SchemaVersions.Current = 2`. Both legacy readers promote to it **and record what the source format
could never carry**, which is what makes the bump safe: a famref v1 has no `Elements` because the
2019 schema had no such field, not because the family was empty, and stamping v2 on it without
saying so would convert a gap in an old format into a factual assertion about a family.

- `FamRefReader` names the fields the *declared* version predates (v2 added elements, v3 the
  category, v4 dimensions) plus the three no famref version ever carried — `NestedFamilies`,
  `SharedParameters`, `IsReporting`.
- `ForgeManifestReader` records that 0.1.0 held connectors only and never held dimensions.
- All three legacy fixtures carry **zero** warnings on disk, so every warning a promoted document
  shows demonstrably comes from the promotion code.

**On versioning policy:** v2 marks the one-off change in what *absence means*. Later phases grow
coverage additively, and which collections were read is stated per capture by the coverage warning —
a more precise instrument than a version number, because it travels with the file and names the
specific facets. So phases 2–4 do not each bump the number.

The original rationale follows.

Today `Dimensions[]` is empty **and the capture says why** — `RecordCoverageGaps` writes that
dimensions were not read, so the list is empty regardless of what the family contains. The warning is
what makes the empty list honest. Once dimensions are read, an empty `Dimensions[]` means the family
has none: same field, same JSON, opposite meaning, distinguishable only by the presence of a warning
string. This repo has already been burned by inferring meaning from something other than an explicit
statement (the relation-baseline gate, removed in phase 2).

**Recommendation: `SchemaVersions.Current = 2`,** with the reader promoting v1 → v2 while preserving
"unknown" rather than rewriting it as "none". Precedent: famref's history was "purely additive
(v2 elements, v3 category, v4 dimensions)" and still bumped the number each time.

## The phases

Reordered by measured frequency. Build stays green and the suite passes after each phase.

### Phase 1 — the near-universal facets that already have slots — **DONE**

No schema change. Every one of these landed in a slot that was designed in and left empty.

1. **Reference planes** (99.0%, 42,603 elements) → `Elements[]`. First, because they are the only
   endpoint class re-derivable by name, so they are the anchor dimensions later need. Each records
   the three points `NewReferencePlane(bubbleEnd, freeEnd, cutVec, view)` demands, as numbers.
2. **Nested family types** (99.0% of model) → `NestedFamilies[]`, and **instances** (17.7%) →
   `Elements[]`.
3. **`IsReporting`** (1.6%) — read instead of written as `null`.
4. **Shared parameters** (3.8%) → `SharedParameters[]`.

**Verified:**

| Check | Result |
|---|---|
| Two captures 35s apart | differ in `capturedUtc` **only** |
| Ten configurations | 0 warnings, 0 errors |
| Test suite | 364 pass (was 359) |
| Reference planes vs census | 13 = 13 |
| Nested instances vs census | 13 = 12 Generic Models + 1 Electrical Equipment |
| Nested definitions | 6 = 7 `Family` elements − the document's own `OwnerFamily` |
| Shared parameters vs census | 34 = 34 parameters reporting `IsShared` |
| `IsReporting` vs census | 55 measured `false` = 55 |
| Negative controls | 5 of 5 go red when violated |

**Cross-tool corroboration.** FamilyDiff's independently written extractor found the *same 13
reference planes by name* — including the two the author never named, which both tools render as
Revit's default "Reference Plane" — and the same 13 nested instances. The remaining element gap is
now exactly 76 − 30 = 46 = 42 materials + 4 geometry forms, asserted as an exact category set.

**Two things Phase 1 settled that were previously assumptions:**

- `FamilyParameter.IsReporting` compiles on **R22 through R26**. The reader's old comment — "exposes
  `IsReporting` only on some releases" — was unfounded, and no `#if` guard is needed.
- The typed shared list holds the **34 bindings** the family uses, not the 45
  `SharedParameterElement` definitions the document knows about. The 11-entry difference is
  definitions carried but not bound; a rebuild needs the bindings.

**Coverage is now stated in both directions.** Before Phase 1 every empty collection was declared
unread, so "empty" always meant "unknown". Now the same file carries both meanings — an empty
`Dimensions` means "not read", an empty `SharedParameters` means "the family has none". Identical
bytes, opposite claims. The reader therefore states positively what it *did* read, which is what
lets Phase 1 land without the version bump. **The v2 bump remains the right next step** and is
unblocked; this simply does not depend on it.

### Phase 2 — linework, and the facets with no slot but high frequency — **DONE**

The largest single gain in the plan, and none of it needed solid geometry.

5. **Model lines and arcs** (95.6% / 59.7% of model; 59,263 elements)
6. **Detail lines and arcs** (82.4% / 37.6% of annotation; 17,245 detail lines)
7. **Parameter associations** (94.8% of model; 10,157) — delivered by phase 1's shared
   `ReadElementParameters`, which records associations for every element kind it reads.
8. **Authored subcategories** (59.4%, 6,562) with weight, pattern and material.
9. **Symbolic curves** (32.5% of model) — planned for phase 4, arrived here. See below.

**No new schema types were needed.** Geometry travels as pseudo-values, the shape `ElementSnapshot`
documents for exactly this case and the one phase 1 used for reference-plane endpoints. The recorded
fields are those the rebuild calls demand — `Line.CreateBound(start, end)`,
`Arc.Create(centre, radius, startAngle, endAngle, xAxis, yAxis)` — plus the sketch plane's origin and
normal, because `NewModelCurve` takes a `SketchPlane` and a curve without its plane cannot be placed
however exactly its geometry was recorded. Solid geometry in phase 4 will need real POCOs; lines and
arcs did not.

**One collector serves every curve kind.** `ModelCurve`, `DetailCurve` and `SymbolicCurve` all derive
from `CurveElement` — settled by compiling `ApiSurfaceProbe.CurveReadSurface`, an inheritance fact
the XML reference cannot state. Symbolic curves were scheduled for phase 4, but sharing a base class
meant *excluding* them would have been the extra work, so they landed here.

**Verified:**

| Check | Result |
|---|---|
| Two captures 35s apart | differ in `capturedUtc` **only** |
| Ten configurations | 0 warnings, 0 errors |
| Test suite | 368 pass (was 364) |
| Model curves vs census | 13 = 12 `ModelLine` + 1 `ModelArc` |
| Subcategories | 0 — the family's only one is `<Hidden Lines>`, built-in, correctly filtered |
| Negative controls | 6 of 6 go red (11 across phases 1–2) |

**The cross-tool gap is now bidirectional.** Through phase 1 the famref side was a strict superset.
The add-in now reads 13 model curves FamilyDiff's extractor never captured, so neither side contains
the other: 76 − 43 = 33 = (42 materials + 4 geometry) − 13 model curves. Neither direction of a diff
between them can be dismissed as coverage any more, which is why the test asserts both exact sets.

**A finding worth carrying into phase 4.** This family's 13 model curves all sit in category
`<Sketch>` — they are the *sketch geometry of its extrusions*, not free-standing linework. So
extrusion profiles may be recoverable through each form's sketch curves rather than only through a
solid-geometry API. Worth establishing before committing to a geometry representation.

**And a correctness detail the golden happened to expose.** Its single arc is a full circle —
`IsBound` is false, and asking an unbound curve for `GetEndPoint` throws. The reader records
`Is Bound` and omits endpoints accordingly; without that flag the record would be ambiguous rather
than merely sparse. My first version of the test assumed every curve is bound and failed, correctly.

**Bounds:** this family has no detail curves, no symbolic curves and no author-created subcategories,
so those code paths are exercised only by the library corpus, not by the golden.

### Phase 3 — dimensions, and the facets that change behaviour — **DONE**

The first phase to add members to `sRfa.Model`, and the first whose cross-tool oracle caught a gap in
**FamilyDiff** rather than in this reader.

**Verified:**

| Check | Result |
|---|---|
| Two captures 38s apart | differ in `capturedUtc` **only** |
| Ten configurations | 0 warnings, 0 errors |
| Test suite | 382 pass (291 + 91; was 374) |
| Dimensions vs census | 38 = 19 `Dimensions` + 13 `Constraints` + 6 `Automatic Sketch Dimensions` |
| Alignments vs census | 13 = the 13 `Constraints`, and = FamilyDiff's own 13 |
| Forms vs census | 4 = 4 `Extrusion`, all solid, visible, untuned, no subcategory |
| Size table vs census | 1 table, 8 columns × 7 rows, cells identical |
| Family settings vs census | 17 values = 12 Revit parameters + 5 pseudo-values |
| Parameter ordinals | 0–54, complete, distinct, **not** ascending in array order |
| Negative controls | 12 of 12 go red (23 across phases 1–3) |

**Three cross-tool results, all measured.**

- **famref's 23 dimensions are a strict subset of the capture's 38.** famref-only is **zero** — this
  reader found every dimension FamilyDiff found, plus 15 more. Six of those 15 carry a `Label`, and a
  labelled dimension binds a family parameter to geometry, so they are load-bearing rather than
  decorative. This resolves the 38-vs-23 discrepancy in the direction that matters.
- **On the 23 both tools saw, `Kind`, `Label` and `SegmentCount` agree in every case — 0 mismatches.**
  Two codebases sharing nothing but the Revit API classify all 23 identically.
- **famref's 4 `Geometry` elements and this capture's 4 `Form` elements are the identical `UniqueId`
  set.** The two tools found the same four elements and disagreed only on what to call the category.
  `Form` is kept deliberately: it names the element, whose resulting geometry is recorded beside it
  since G4 of [GEOMETRY-PLAN.md](GEOMETRY-PLAN.md). A test pins the correspondence rather than a rename
  hiding it.

**The alignment rule was validated before it was written.** Revit reports `NumberOfSegments == 0` for
a single-segment dimension *and* for an alignment, so segment count alone cannot separate them — but a
single-segment dimension carries a `Value` and an alignment does not. Applying
`Alignment ⟺ SegmentCount == 0 && Value is null` to FamilyDiff's own 23 records reproduces its
13/10 split exactly (13 with neither, 7 single-segment with a value, 3 multi-segment). Confirmed
against an independent implementation first, then implemented.

**Endpoint anchors cannot be derived from the reference type.** All 81 endpoints were classified by
the *resolved element*, because `REFERENCE_TYPE_SURFACE` turns out to occur under all three anchor
classes:

```
ReferencePlane  SURFACE  39
Geometry        LINEAR   22
Geometry        SURFACE  12
NamedElement    SURFACE   8
```

A classifier keyed on the reference type would put reference planes, extrusion faces and nested
instances in one bucket. The element *name* is no better: an `Extrusion` reports `Name == "Extrusion"`,
so a non-empty name reads as author-given when it is not. The default is `Geometry` deliberately —
claiming re-derivability wrongly is the dangerous error.

**A silent data-loss defect the capture exposed.** Pseudo-values and real Revit parameters share one
`Values` dictionary and the parameter read runs last, so a pseudo-value whose key matches a parameter
name is overwritten. Forms carry Revit parameters literally named `Visible` and `Subcategory`, so both
pseudo-values were being destroyed. This family sets no form subcategory so nothing was actually lost
here — but the census found form subcategories in **14.5% of model families**, and in every one of
those the subcategory *name*, which is what a rebuild needs, was being replaced by Revit's ElementId.
Fixed by prefixing to `Form Visible` / `Form Subcategory`; a test now asserts both keys coexist and
differ. Every other element kind was checked against the real capture and does not collide.

**Bounds.** Determinism was checked **within one session**; the cross-session check that originally
caught the `types` ordering bug has not been run for phase 3. Endpoint order comes straight from
`dimension.References` with no sort, since order distinguishes a dimension's first reference from its
second. **Text notes and filled regions have zero instances in this family**, so their pseudo-value
keys have never been checked against the real parameter names Revit puts on those elements — `Width`
in particular looks like a plausible collision. That is a corpus question and stays open.

The original plan follows.

9. **Dimensions and alignments** (91.6%, 151,945). Record **which endpoints are name-derivable**
   (reference planes, named instance references) versus which land on solid geometry — that
   distinction is the difference between a reconstructible dimension and a decorative one, and it
   must be in the data rather than inferred later.
10. **Family settings** — the 12 `doc.OwnerFamily` parameters plus `FamilyPlacementType`. Invisible
    to every existing check and behavioural after loading.
11. **Size lookup tables** (7.1%, 228 families, 1,753 `size_lookup` calls, up to 30 in one family).
    Capture the values, not a file reference. A rebuild without the table produces a family that
    loads, flexes, passes every parameter comparison, and is **silently the wrong size** — the
    formula text round-trips perfectly; the data it reads does not.
12. **Tuned form visibility** (63.8% of model) and **form subcategory** (14.5%).
13. **Parameter ordinal** — add `ParameterDef.Order` from `GetParameters()` **and keep the name
    sort**. Determinism from the sort, parity from the field.
14. **Filled regions** (56.7% of annotation) and **text notes** (22.5% of annotation).

### Phase 4 — solid geometry

**Planned in full in [PHASE-4-GEOMETRY.md](PHASE-4-GEOMETRY.md)** — schema design, ordered steps
with their verification, and the API evidence behind each verdict. Summary:

15. Revit-free curve and profile POCOs, honouring `FamilyModel.cs`'s rule that no `Autodesk.*` type
    may appear in the assembly. Flat discrimination following `ParameterValue`, not System.Text.Json
    polymorphism — a `$type` key would sort into an arbitrary position under the canonical key sort.
16. **Extrusions** (74.8% of model) first, then **sweeps** (38.8%), **blends** (12.5%),
    **revolutions** (8.7%), **swept blends** (3.2%). All five are reproducible. **Massing forms**
    (1.7%) are not, and are declared capture-only: `ReferenceArrayArray` has no construction path
    anywhere in the reference, and a geometric `Reference` does not survive cross-document.
17. **Geometry combinations** (51.0% of model) — ~~investigate before committing an ordering~~
    **settled**, and the answer is far smaller than the risk implied. They are not a Join/Cut graph:
    `Document.CombineElements(CombinableElementArray)` creates one and `GeomCombination.AllMembers`
    reads it back, so the capture is **a list of UniqueIds**, in `ElementSnapshot.Members`. Since G4 of
    [GEOMETRY-PLAN.md](GEOMETRY-PLAN.md) it is captured, with the resulting shape, which Revit gives to
    the combination and not to its members. The one constraint is
    ordering — `FormCreationInvalidGeomCombination` says a combined form cannot be remade, so
    combination is the last step of any rebuild.
18. **Openings** (5.2%), **symbolic curves** (32.5%), **flip controls** (12.9%) — all reproducible,
    all with readers covering every creation argument.

The phase is capture-side only. Its DONE criterion is an argument-coverage test — every argument of
every creation signature has a non-null captured value — not a rebuild, which is phase 5.

### Phase 5 — reconstruction and the parity loop

19. `CreateSerializedFamily` stops being a stub, following PARITY.md's 12-step order.
20. Round-trip harness: serialize A → rebuild B → serialize B → diff.
21. Schema-independent oracles, because the round-trip diff is circular in exactly the dimension of
    any coverage gap: census diff (already built, and free), cross-tool capture, geometry metrics,
    flex testing.
22. Human QA/QC checklist, handed over **with an explicit list of what the machine could not check**,
    so silence from the automated layers is never mistaken for approval.

## The test corpus

Greedy set cover over 31 facets. **Seven families cover all of them:**

| # | Family | New facets |
|---|---|---|
| 1 | `Specialty Equipment\Domestic\Mid-Range\M_Cooktop-Gas.rfa` | **+20** — reference planes, dimensions, authored subcategories, model lines/arcs, associations, formulas, nested instances + types, connectors, extrusion, blend, revolution, sweep, geometry combination, symbolic curve, void form, hidden form, form subcategory, tuned visibility |
| 2 | `Detail Items\…\M_Clad Wood Sliding Door-Operating Jamb-Section.rfa` | +4 — detail lines, detail arcs, filled region, flip control |
| 3 | `Pipe\Fittings\PVC\Sch 40\Socket-Type\DWV\M_Closet Bend Reducing - PVC - Sch 40 - DWV.rfa` | +2 — swept blend, size table |
| 4 | `Windows\M_Window-Awning-Double-Vertical.rfa` | +2 — opening, reporting parameter |
| 5 | `Annotations\Electrical\M_Photocell Annotation.rfa` | +1 — text note |
| 6 | `Structural Columns\Steel\M_M-Miscellaneous Wide Flange-Column.rfa` | +1 — shared parameter |
| 7 | `Mass\M_Cone.rfa` | +1 — massing form |

One gas cooktop exercises twenty facets the golden family cannot touch, including four of the five
solid form types.

Three supplements for the facets outside the cover set:

| Family | Facet |
|---|---|
| `Specialty Equipment\Fire Protection\M_Exit Sign.rfa` | model text — **the only family in the library with one** |
| `Structural Precast\Title Blocks\Double Wall - A3.rfa` | image type (12 families have one) |
| `Curtain Panel By Pattern\M_1-2 Step Surface.rfa` | reference points + curve-by-points (38 / 23 families) |

Keep `ME_SingleDuctTerminalUnit_R24` as the tracked golden. It stays the provenance-truthful capture,
and its 45 shared parameters make it the best available exercise of a facet the library barely uses.

## Bounds on every claim above

**This is Autodesk's out-of-the-box content.** It skews heavily toward MEP fittings, structural
shapes and annotation. Firm-authored families use shared parameters far more than 3.8% — the golden
family's 45 is itself evidence. So "shared parameters are rare" is a true statement about *this
library* and should not be generalised to families in general. The same caution applies to reporting
parameters and, in the other direction, to size tables (the library's parametric fittings may
over-represent them).

**Frequency is not difficulty.** Reference planes are in 99% of families and are easy; geometry
combinations are in 51% of model families and need only a list of their members to reproduce. The phase order weighs both, but only the frequency half is measured.

**Element counts include template boilerplate.** `GraphicsStyle` alone accounts for 4,661,290
elements across the library. The author-intent inclusion policy is what keeps the capture from
drowning in it, and the per-facet counts above are already filtered to authored classes.

## Negative controls

Every phase needs one, on the standing rule that an oracle nobody has watched fail is not yet an
oracle. The repo already holds this line — "verified to go red: injecting one CRLF fails three
tests", and the reversed-`types` array test that must fail.

Per phase: delete one captured element and confirm the count assertion fails; reverse a new
collection and confirm the determinism test fails; corrupt one size-table cell and confirm the
round-trip diff reports it; drop one parameter association and confirm the graph comparison reports
it.
