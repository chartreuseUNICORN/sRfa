# Test data — provenance

These are **real captured artifacts**, copied from the consumer repos. `docs/PLAN.md` phase 1
requires that: *"use actual captured files from the two repos, not synthetic fixtures."* A
serializer that round-trips hand-written JSON proves nothing about families Revit actually wrote.

They are tracked with `-text` in `.gitattributes`, so git never rewrites their line endings in
either direction. That is deliberate and load-bearing — see **Encoding** below.

Do not reformat, re-indent, or re-sort anything in this directory. If a golden must change,
recapture it and record the new provenance here.

## `ForgeManifest/` — FamilyForge `family.json`, schema 0.1.0

Copied from `RevitForge\platform\tests\FamilyForge.Core.Tests\TestData\` at commit `522f0de`.
These are the goldens `FamilyForge.Core.Tests\Manifest\DeterminismTests.cs` runs against, and
they are the byte-identity baseline the canonical serializer must keep reproducing.

| File | Category | Params | Types | Connectors | Nested | Shared | Warnings |
|---|---|---:|---:|---:|---:|---:|---:|
| `AT_SupplyDiffuser.json` | OST_DuctTerminal | 32 | 1 | 1 | 7 | 8 | 0 |
| `GA_RefLoc_R22.json` | OST_GenericAnnotation | 0 | 1 | 0 | 1 | 0 | 0 |
| `GA_RotFam-Stage2_R24.json` | OST_GenericAnnotation | 3 | 1 | 0 | 1 | 0 | 0 |
| `GA_Target_R22.json` | OST_GenericAnnotation | 0 | 1 | 0 | 1 | 0 | 0 |
| `GA_Triangle_R23.json` | OST_GenericAnnotation | 5 | 1 | 0 | 1 | 0 | 0 |
| `MC_Sensor_R24.json` | OST_MechanicalControlDevices | 18 | 5 | 1 | 10 | 2 | 0 |
| `ME_BuiltUpAHU_R20.json` | OST_MechanicalEquipment | 122 | 1 | 9 | 14 | 110 | 0 |
| `ME_SingleDuctTerminalUnit_R24.json` | OST_MechanicalEquipment | 55 | 1 | 4 | 7 | 34 | 0 |

`GA_RefLoc_R22` and `GA_Target_R22` are the degenerate case — zero parameters — and are worth
keeping precisely because empty collections are where a serializer's null/empty handling breaks.
`ME_BuiltUpAHU_R20` is the heavy one and the useful canary for ordering bugs at scale.

Byte-identical copies of these eight also exist under
`FamilyForge.TestHarness.Tests\TestData\<family>\family.json` (verified by SHA-256). That project
is slated for deletion by `RevitForge\docs\REALIGNMENT.md`; **the goldens are not at risk from it**,
because the copies the determinism tests actually read live in `Core.Tests`, which stays.

## `FamRef/` — FamilyDiff `.famref.json`

Copied from `FamilyDiff\res\` and `FamilyDiff\TestAssets\` at commit `fa9e3bb` (branch `dev`).
All captured on Revit 2024.

| File | Schema | Category | Params | Types | Elements | Dimensions | Source |
|---|---:|---|---:|---:|---:|---:|---|
| `ME_SingleDuctTerminalUnit_R24.0001.famref.json` | **v1** | *(none)* | 55 | 1 | 0 | 0 | `res\` |
| `ME_SingleDuctTerminalUnit_R24.famref.json` | v4 | Mechanical Equipment | 55 | 2 | 76 | 23 | `res\` |
| `small.famref.json` | v4 | Generic Models | 15 | 1 | 10 | 1 | `TestAssets\` |
| `medium.famref.json` | v4 | Generic Models | 18 | 3 | 10 | 1 | `TestAssets\` |
| `large-many-types.famref.json` | v4 | Generic Models | 14 | 25 | 10 | 1 | `TestAssets\` |
| `relations.famref.json` | v4 | Generic Models | 13 | 1 | 13 | 3 | `TestAssets\` |
| `perf.famref.json` | v4 | Generic Models | 112 | 20 | 10 | 1 | `TestAssets\` |

The `.0001` in the v1 filename is Revit's backup-file numbering, not a schema marker. It is kept
so the file can be traced back to `FamilyDiff\res\`, and it happens to be the **only v1 capture
that exists anywhere in the ecosystem** — note its empty `Category` and its empty `Elements` and
`Dimensions` collections, which is exactly the v1 shape the promotion path has to cope with.

### Coverage gap: no v2 or v3 capture exists

`docs/VISION.md` requires readers to accept famref v1–v4. Only **v1** and **v4** captures exist on
disk, in this repo or any other. v2 and v3 coverage can therefore only be synthetic.

**No `*.synthetic.json` files were created, and none should be.** The phase plan called for stored
down-conversions; `FamRefReaderTests.DownConvert` derives them at runtime from the real v4 golden
instead — dropping `Category` + `Dimensions` for v2, `Dimensions` for v3 — which is what
FamilyDiff's own `Tests.Unit` serializer tests already did. That is strictly better evidence: the
input is captured data rather than something hand-authored, the transformation is visible in the
test that depends on it, and there is no second file to drift out of step with the golden it came
from. `DownConvert` asserts each key it removes was actually present, so a golden that changed
shape fails loudly instead of silently turning the down-conversion into a no-op.

## `Capture/` — canonical v2, written by this library

The only fixture here that **sRfa produced itself**. Everything else was copied from a
consumer repo; this one came out of `sRfa.Addin` running inside a live **Revit 2024** session,
reading `res\ME_SingleDuctTerminalUnit_R24.rfa` — the same `.rfa` behind the famref golden.

> **Recaptured 2026-12-18 21:58 UTC**, read-only, from the open and unmodified family in Revit 2024,
> by a build of the reader that records geometry (docs/GEOMETRY-PLAN.md, G4). Against the capture of
> 2026-08-06 it adds the `geometry` table and the `geometry` of 6 elements, has a new `capturedUtc`,
> and has other coverage warnings: 2 new ones, and 2 reworded for forms and filled regions. Nothing
> else differs. The file went from 196 kB to 570 kB (14 kB to 24 kB zipped).
> It was taken twice more that day, last at 22:22 UTC, when the reader began to record geometry combinations
> and the geometry warning was corrected. The family has no combination, so only `capturedUtc` and the
> text of 2 coverage warnings changed.
>
> Every earlier capture is superseded and must not be restored: the first recorded Revit's raw
> enumeration order (see below) and is not reproducible at all, the ones after it carry no element
> ids, so an id-aware diff against them reports the whole family as changed, the 2026-07-29 one has no
> connector `Domain` at all, and the 2026-08-06 one has no geometry.

| File | Schema | Category | Params | Types | Elements | Dimensions | Nested | Shared | Warnings |
|---|---:|---|---:|---:|---:|---:|---:|---:|---:|
| `ME_SingleDuctTerminalUnit_R24.family.json` | **v2 canonical** | Mechanical Equipment | 55 | 2 | 48 | 38 | 6 | 34 | **10** |

It is kept because it is the only evidence in this repository that the canonical writer produces
conforming output *from Revit* rather than from a model a test constructed. `CanonicalCaptureTests`
runs the determinism gate against it for exactly that reason.

### It is still a PARTIAL capture — read the warnings before diffing it

No column above is zero any more, but the capture is still partial and says so itself. It carries
**ten** warnings in four kinds, and telling them apart is the whole point:

> - **Coverage claims (2)** — what *is* read. One lists the collections; one lists the identity
>   built-in parameters (`Type Id`, `Host Id`, `Family`, `Family and Type`, and duct/pipe connector
>   `System Classification`) recovered by explicit `get_Parameter` lookups, because
>   `GetOrderedParameters` omits parameters with no UI slot. Where these apply, an empty slot is a
>   fact about the family.
> - **Partial-capture refusals (4)** — materials and images unread; forms and filled regions recorded
>   with their resulting geometry but without the sketches it comes from; and the built-ins whose
>   display names each map to more than one `BuiltInParameter` member (`Category`, `Design Option`,
>   `Family Name`, `Type Name`, `Type`, `Area`) left unread rather than guessed at. For these an absent key means **unknown**, not "the
>   element has none".
> - **Caveats on things fully read (3)** — every element, dimension and dimension endpoint records
>   its Revit `ElementId`: read in full, but document-scoped, so not stable across a reload into a
>   project, a version upgrade, or a rebuild from this record. And every connector records `Domain`
>   and `System Classification`, with the caveat that the latter is *not encoded the same way on
>   every connector* — see below. And every element's geometry is read, but as Revit shows it for one
>   family type, the one current at capture (`SingleDuctTerminalUnit`).
> - **Counts (1)** — how many elements have geometry: 6 of 48, the 4 forms and 2 nested instances,
>   each one solid that rebuilds from its exact form. The other 11 nested instances gave none.

The middle group is why guessing was refused. A wrong `BuiltInParameter` member returns null, and a
null is indistinguishable from an absent parameter — so a wrong guess would look exactly like
success. Declaring the refusal is what keeps those keys honestly unknown.

### The connectors carry one key with two encodings

Electrical `System Classification` used to be in that middle group. It is read now, and the route is
what changed rather than the lookup table: `ReadConnectors` binds `ConnectorElement` instead of
`Element`, so the typed members are in scope. There is no `BuiltInParameter` for it in the
electrical domain and never was.

The consequence is visible in this fixture and is deliberate. `System Classification` on the two
duct connectors is `{"asInteger": 29, "display": "Global"}` — Revit's own built-in, left exactly as
it was — while on the two electrical connectors it is `{"asString": "PowerUnBalanced"}` and
`{"asString": "Controls"}`, the enum member names. The pseudo-value is written only where the
parameter passes left the key empty, so nothing that was already captured changed value. **Compare
this key as a display string, not as a storage slot.** `Domain` has no built-in on any connector, so
it is an enum member name on all four.

The values were checked against the famref golden of the same family, captured by FamilyDiff's
independently written extractor: all eight cells agree.

The producer string inside the warnings now reads **`sRfa.Capture`**. Earlier revisions of this
fixture said `RevitFamily.Addin`, transcribed verbatim from a capture taken before the rename and
deliberately left alone: the name inside a capture is provenance, and the determinism gate compares
the file against its own bytes, so editing the string would have broken the very test the fixture
exists for. That mismatch resolved itself the only way it legitimately could — by recapturing from
Revit under the current assembly name.

The famref golden of the *same family* records **76 elements and 23 dimensions**, and neither side
contains the other any more. Diff the two (`srvt diff`, literal) and the engine reports:

| | count | what it is |
|---|---:|---|
| removed elements | 42 | materials — the one category famref still reads and this capture does not |
| added elements | 14 | 13 model curves + 1 family settings, which famref's extractor never captured |
| added relations | 15 | this capture's 38 dimensions are a strict superset of famref's 23 |
| unchanged elements | 34 | including the 4 forms — see below |

Both directions are statements about coverage, not about the family, which is why neither "removals"
nor "additions" can be waved away without checking which categories they name.

The 4 forms are the detail worth knowing. famref files them under `Geometry` and this capture under
`Form`, but they are the **same four elements by UniqueId**, so they pair and come back changed
rather than as 4 removals plus 4 additions. That is also why the element totals reconcile as
76 − 48 = 28 = 42 − 14 with the forms cancelling out on both sides. `CrossToolCaptureTests` pins
each half — the category-name divergence, the per-direction category sets, and the arithmetic — so
the distinction survives in code and not only in prose.

`capturedUtc` is a real timestamp, so this file cannot be regenerated byte-for-byte. That is fine:
the tests read the stored golden and never re-capture. `sourcePath` is kept verbatim, as an absolute
path on the capturing machine, because it is genuine provenance and this directory's rule is not to
edit captured bytes.

### The ordering defect this fixture caught

Worth recording, because promoting this file to a golden is what found it and the failure was almost
invisible.

The same unchanged family was captured **three times** on Revit 2024 across three separate sessions.
All three files were **38,796 bytes** and contained identical data. They were not identical — the
`types` array order varied arbitrarily, and every apparent value difference was that swap:

| Capture | `types` order |
|---|---|
| 12:02 | `[SingleDuctTerminalUnit_NoHeat, SingleDuctTerminalUnit]` |
| 13:32 | `[SingleDuctTerminalUnit, SingleDuctTerminalUnit_NoHeat]` |
| 13:52 | `[SingleDuctTerminalUnit_NoHeat, SingleDuctTerminalUnit]` |

`FamilyManager.Types` offers no ordering guarantee, and it does not merely differ once — it flips
unpredictably between sessions.

Two captures of an unchanged family producing different bytes is exactly what this format exists to
prevent. The canonical serializer sorts object *keys* recursively but deliberately preserves *array*
order — array order can carry meaning — so a capture that hands it a non-deterministic sequence
defeats byte-identity no matter how correct the writer is. Determinism has to start at the source.

`FamilyDocumentReader` now sorts **types and parameters by name** and **connectors by `UniqueId`**
(the last because this family has two connectors both named "Global", so a name is not a unique key).
Verified after the fix: two captures 18 seconds apart are identical apart from `capturedUtc`, and —
the retrospective proof — applying the same sort to all **three** pre-fix captures above makes them
identical to each other, so type order was the entire cross-session variance.

`CanonicalCaptureTests.Capture_arrays_are_in_deterministic_order` guards it here, since the reader
itself needs Revit and cannot be exercised headlessly.

## The cross-format anchor

`ME_SingleDuctTerminalUnit_R24` is the one family captured by **all three** tools, and it is the
fixture that proves the readers converge on one model:

- `FamRef/ME_SingleDuctTerminalUnit_R24.famref.json` — v4, 55 parameters, category `Mechanical Equipment`
- `ForgeManifest/ME_SingleDuctTerminalUnit_R24.json` — 0.1.0, 55 parameters, category `OST_MechanicalEquipment`
- `Capture/ME_SingleDuctTerminalUnit_R24.family.json` — canonical v1, 55 parameters, category `Mechanical Equipment`

Same family, same parameter count, **different category encoding** — display name on one side,
`OST_` identifier on the other. Reconciling that is `ForgeManifestReader`'s job and is the reason
schema v1 carries `CategoryId` alongside `Category`.

What the two captures actually agree and disagree on, measured through both readers
(`ForgeManifestReaderTests`, the cross-format section):

| | famref v4 | manifest 0.1.0 | |
|---|---|---|---|
| Parameter names | 55 | 55 | **identical sets**, zero difference either way |
| Shared parameters | 34 (via `IsShared`) | 34 (listed) | agree on the count, encode it differently |
| Connectors | 4 | 4 | agree on the count; only famref has names and ids |
| Types | 2 | 1 | **differ** — captured at different moments |
| Nested families | 13 | 7 | **differ by definition**, see below |

Two independently written extractors reading the same `.rfa` producing identical parameter sets is
the strongest single piece of evidence that one merged schema can serve both tools.

**And it is stronger than "identical sets".** Measured through the diff engine
(`CrossToolCaptureTests`), the famref capture and this library's own canonical capture — with the
known coverage gap set aside — are *indistinguishable*: 55 parameter rows, every one `Unchanged`, not
one differing cell across either family type. FamilyDiff's extractor and
`sRfa.Addin`'s `FamilyDocumentReader` share no code; they agree because they are both reading
Revit correctly.

The nested-family divergence is not a discrepancy to fix: FamilyDiff records the instances
*placed* in the document (13, with one family repeated 10 times), FamilyForge the families
*loaded* into it (7, including annotation families never placed). Placed implies loaded; the
reverse does not. Schema v1 keeps both lists because neither is derivable from the other.

## Encoding

Verified at copy time, and the reason for the `-text` attribute:

| Set | Line endings | BOM | Trailing newline |
|---|---|---|---|
| `ForgeManifest/` | LF only | no | **yes** |
| `FamRef/` | **CRLF** only | no | **no** |
| `Capture/` | LF only | no | **yes** |

The forge manifests are canonical output, and `DeterminismTests` asserts LF-only plus a trailing
LF directly. The famref captures are Newtonsoft `Formatting.Indented` output on Windows, hence
CRLF and no trailing newline. The `Capture/` file is this library's own canonical output and matches
the forge manifests' shape by construction — `CanonicalCaptureTests` asserts it at the byte level.
Letting git normalise any of these would corrupt the evidence: it would fake determinism compliance
on two sides and alter the legacy bytes on the third.

## `ProjectCapture/` — project-capture envelope, schema 1 (synthetic)

`small.capture.json` is the **one synthetic file here**, and that is deliberate: no project
capture exists yet (the adapter is plan step 3), and step 2 needs a file to run `srvt show` and
`srvt validate` against. It is the canonical serialization of `SampleCapture.Populated()` — LF
only, no BOM, trailing LF — and `CliTests` asserts byte equality with a fresh serialization, so
the file and the sample cannot drift apart. If the sample changes, regenerate the file with
`DocumentCaptureFile.Write(SampleCapture.Populated(), path)`; replace it with a real capture once
step 3 produces one.

Its wall has a placement and a shape, and the shape holds one edge of every curve kind and one face
of every surface kind (docs/GEOMETRY-PLAN.md), so every geometry slot appears at least once. It is
not a real solid and must not be used to test rebuilding. The geometry key and the placement hash
are real hashes, which `srvt validate` recomputes. The expected values are the constants in
`SampleCapture`, so a change to the sample's geometry means updating those too.
