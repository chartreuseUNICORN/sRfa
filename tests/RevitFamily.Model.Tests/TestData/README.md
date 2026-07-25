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

## The cross-format anchor

`ME_SingleDuctTerminalUnit_R24` is the one family captured by **both** tools, and it is the
fixture that proves the two legacy readers converge on one model:

- `FamRef/ME_SingleDuctTerminalUnit_R24.famref.json` — v4, 55 parameters, category `Mechanical Equipment`
- `ForgeManifest/ME_SingleDuctTerminalUnit_R24.json` — 0.1.0, 55 parameters, category `OST_MechanicalEquipment`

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

The forge manifests are canonical output, and `DeterminismTests` asserts LF-only plus a trailing
LF directly. The famref captures are Newtonsoft `Formatting.Indented` output on Windows, hence
CRLF and no trailing newline. Letting git normalise either set would corrupt the evidence: it
would fake determinism compliance on one side and alter the legacy bytes on the other.
