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

## `Capture/` — canonical v1, written by this library

The only fixture here that **sRfa produced itself**. Everything else was copied from a
consumer repo; this one came out of `sRfa.Addin`'s Serialize Family command running inside a
live **Revit 2024** session on **2026-07-26**, reading
`FamilyDiff\res\ME_SingleDuctTerminalUnit_R24.rfa` — the same `.rfa` behind the famref golden.

> **Recaptured 2026-07-26 18:36 UTC**, after the ordering fix described below. The first capture is
> superseded and must not be restored: it recorded Revit's raw enumeration order and is not
> reproducible.

| File | Schema | Category | Params | Types | Elements | Dimensions | Nested | Shared | Warnings |
|---|---:|---|---:|---:|---:|---:|---:|---:|---:|
| `ME_SingleDuctTerminalUnit_R24.family.json` | **v1 canonical** | Mechanical Equipment | 55 | 2 | 4 | 0 | 0 | 0 | **3** |

It is kept because it is the only evidence in this repository that the canonical writer produces
conforming output *from Revit* rather than from a model a test constructed. `CanonicalCaptureTests`
runs the determinism gate against it for exactly that reason.

### It is a PARTIAL capture — read the warnings before diffing it

The zeros above are gaps in the add-in's reader, **not** facts about the family. The file says so
itself, in three warnings it carries:

> - Partial capture (RevitFamily.Addin): materials, images, nested families, reference planes and
>   geometry forms were not read, so Elements contains connectors only.
> - Partial capture (RevitFamily.Addin): dimensions and alignments were not read, so Dimensions is
>   empty regardless of what the family contains.
> - Partial capture (RevitFamily.Addin): NestedFamilies and SharedParameters were not read and are
>   empty. Do not diff this capture against a fuller one and read the absences as deletions.

Those quotes say **`RevitFamily.Addin`**, not `sRfa.Addin`, and that is not an oversight. They are
transcribed verbatim from a file captured before the rename, and the file is byte-locked — the
determinism gate compares it against its own bytes, so editing the string would break the very test
the fixture exists for. The name inside a capture records which reader produced it, which is exactly
the kind of provenance that must not be retconned.

It will say `sRfa.Addin` when the fixture is next **recaptured from Revit** under the new assembly
name. Until then this mismatch is the honest state, and `CanonicalCaptureTests` asserts only the
substring `Partial capture`, so it survives the rename either way.

The famref golden of the *same family* records **76 elements and 23 dimensions**. Diff the two and
the engine will correctly report 72 removals — which is a statement about coverage, not about the
family. `CrossToolCaptureTests` pins both halves of this so the distinction survives in code and not
only in prose.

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
