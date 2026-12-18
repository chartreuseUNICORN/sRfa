# sRfa — shared library build plan

_Companion to [VISION.md](VISION.md). Covers the shared repo only; each consumer's changes are in its own `docs\REALIGNMENT.md`._

## Repo layout

```
sRfa/
  sRfa.sln
  docs/            VISION.md, PLAN.md
  source/
    sRfa.Model      netstandard2.0   POCOs + canonical serializer + legacy readers
    sRfa.Compare    netstandard2.0   diff engine over the model
    sRfa.Cli        net8.0 (Exe)     show / validate / diff / migrate
    sRfa.Addin      net48 + net8.0-windows, R22-R26   the in-Revit bridge
    sRfa.Capture    net48 + net8.0-windows, R22-R26   (not built — see Remaining work)
  tests/
    sRfa.Model.Tests      net8.0  xunit
    sRfa.Compare.Tests    net8.0  xunit
  artifacts/       local NuGet feed output (gitignored)
```

Everything above except `Capture` exists and is packaged.

Naming is a proposal — if `sRfa` is renamed, rename packages and namespaces to match **before** anything else consumes these packages, not after. That window is narrower than it was: RfaTest already references `sRfa.Model`.

## Dependency rules

`Model` takes **one** package reference: `System.Text.Json`, pinned to **8.0.5** (the version RfaTest has proven inside Revit on net48). Nothing else. `Compare` depends on `Model` and nothing else. Both must remain loadable inside a shared net48 AppDomain alongside other vendors' add-ins — see the AppDomain invariant in VISION.md. `Cli` may take whatever it likes; it runs in its own process.

## Schema v1

The unified schema is the union of both existing models, with FamilyDiff supplying coverage and FamilyForge supplying encoding.

**From FamilyDiff `FamilyReference` v4** (`FamilyDiff\DiffEngine\FamilyReference.cs`): envelope (family name, source path, Revit version, category, captured-UTC, schema version); `ParameterDef` (name, `DataTypeId`, `GroupTypeId`, `IsInstance`, formula, storage type, `IsShared`, `SharedGuid`, `BuiltInId`); `FamilyTypeSnapshot`; `ElementSnapshot` (category, name, `UniqueId`, values, **associations**); `DimensionSnapshot` + `RelationEndpoint`; `VisibilitySummary`.

**From FamilyForge `FamilyMetadata` 0.1.0** (`RevitForge\platform\source\FamilyForge.Core\Models\`): `CategoryId`; `IsReporting` on parameters; typed `NestedFamilyRef` (name + category); `SharedParameterRef` (name, guid, data type, group); a `Warnings` list for capture-time problems that should not fail the capture.

**Connectors keep FamilyDiff's shape.** They are `ElementSnapshot`s carrying an `Associations` map, because RfaTest's `ConnectorParamAssociated` requirement depends on that association data and FamilyForge's flat `ConnectorSpec` does not carry it. Fold FamilyForge's typed fields (domain, direction, system classification, shape) in as additional properties on the connector element rather than replacing the element shape.

**Serializer** is FamilyForge's `CanonicalJsonSerializer` (`FamilyForge.Core\Manifest\CanonicalJsonSerializer.cs`), ported verbatim where possible. Its settings are the specification: recursive ordinal property sort over the whole tree, `WriteIndented`, `UnsafeRelaxedJsonEscaping`, `DefaultIgnoreCondition.WhenWritingNull`, camelCase naming, a custom invariant-culture double converter, UTF-8 without BOM, CRLF normalized to LF with a single trailing LF.

**Versioning.** Writers emit v1 only. Readers accept famref v1–v4 and family.json 0.1.0 and promote them. Legacy fields with no v1 equivalent are preserved where cheap and dropped with a documented note where not — decide per field and record the decision in a table in this file as you go.

### Legacy field decisions

Settled in phase 1 while building `Legacy\FamRefReader.cs` and `Legacy\ForgeManifestReader.cs`.

**famref v1–v4 → v1.** No mapping layer, no famref read model. The famref schema was purely additive (v2 elements, v3 category, v4 dimensions) and v1 is a superset of famref v4, so an older sidecar leaves what it never had at its default. The two things that make that work are case-insensitive property matching — famref is PascalCase from Newtonsoft, canonical output is camelCase — and pre-initialized collections. The only transforms are promoting `SchemaVersion` to 1 and replacing explicitly-null collections with empty ones (Newtonsoft's `NullValueHandling.Include` can write `"Elements": null`, which System.Text.Json assigns straight over the field initializer).

**family.json 0.1.0 → v1.** A real mapping; 0.1.0 is a different shape, not an earlier version of the same one.

| 0.1.0 | v1 | Decision |
|---|---|---|
| `schemaVersion` `"0.1.0"` | `SchemaVersion` `1` | Promoted. |
| `familyName`, `category`, `categoryId` | same | Direct. `category` is the enum name (`OST_MechanicalEquipment`) where famref writes the display name (`Mechanical Equipment`) — this is why `CategoryId` exists. |
| `filePath` | `SourcePath` | Renamed. |
| — | `RevitVersion`, `CapturedUtc` | **Null.** 0.1.0 recorded neither. `CapturedUtc` was made `DateTime?` for this: leaving `default(DateTime)` would stamp every promoted manifest with 0001-01-01 and let a sentinel reach a diff as data. |
| `parameters[].dataType` / `.parameterGroup` / `.sharedParameterGuid` | `DataTypeId` / `GroupTypeId` / `SharedGuid` | Renamed. |
| `parameters[].isReporting` | `IsReporting` | Direct. Nullable in v1, so famref-sourced models can say "not recorded" rather than "false". |
| — | `ParameterDef.BuiltInId` | **Null.** 0.1.0 never captured built-in parameter identity. |
| `types[].parameterValues[].storageType` | — | **Dropped.** Duplicates `ParameterDef.StorageType`. Verified, not assumed: across all 8 captured manifests and all 235 values, every key resolves to a parameter definition and every per-value storage type matches it. `ForgeManifestReaderTests.Per_value_storage_type_is_redundant_in_every_golden` re-checks this on each run, so the drop stops being silent the day a manifest breaks it. |
| `types[].parameterValues[].elementIdValue` (`int?`) | `AsElementId` (`string?`) | Converted with invariant formatting — v1 carries element ids as strings to stay Revit-free, and a digit-grouping locale would otherwise write `1,351,264`. |
| — | `ParameterValue.Display` | **Null.** 0.1.0 captured no human-readable form. |
| `connectors[]` | `Elements[]`, `Category` `"Connector"` | Typed fields fold into `Values` under FamilyDiff's key names — `Domain`, `System Classification`, `Shape`. |
| `connectors[].direction` | `Values["Direction"]` | **Deliberately not `Flow Direction`.** 0.1.0's `direction` is a geometric vector (`"(0.000000000, -1.000000000, 0.000000000)"`); FamilyDiff's `Flow Direction` is an in/out enum. Mapping one onto the other by name would diff a vector against an enum and report every connector as changed. |
| — | `ElementSnapshot.Name`, `.UniqueId` | **Name synthesized** as `"{domain} {1-based index}"`; **`UniqueId` null.** 0.1.0 recorded no connector identity. Consequence: a promoted manifest cannot be matched connector-for-connector against a famref capture. That is a limit of what 0.1.0 captured, not something a mapping can repair. |
| — | `Elements[]` (non-connector), `Dimensions[]` | **Empty.** 0.1.0 had no material, image, reference-plane, geometry or dimension coverage. |

### Two things the numbering and the data make awkward

**"Schema v1" is ambiguous** — it names both the oldest famref and the current canonical format. It is harmless in practice, because a famref v1 document *is* a valid canonical v1 document; the formats are genuinely nested and reading either way produces the same model. But `FamRefReader` cannot report which one it was handed, and its promotion of 1 to 1 is a no-op. (Mutation testing confirms this directly: with the promotion line deleted, every famref case fails except the v1 ones.)

**Nested families are two different measurements, not two encodings of one.** FamilyDiff records the instances *placed* in the document; FamilyForge records the families *loaded* into it. On the one family both tools captured, that is 13 instances against 7 loaded definitions — the loaded set includes annotation families never placed, and the placed set repeats one family 10 times. `NestedFamilies` and the `"Nested Family"` element snapshots therefore both stay in v1; neither can be derived from the other.

## Phase 1 — repo + Model

1. `git init`; solution scaffold; `artifacts/` folder feed; add a `nuget.config` in each consumer repo pointing at it. Confirm a trivial package packs, publishes to the folder, and restores from a consumer before writing real code.
2. Port `CanonicalJsonSerializer` **first**, with FamilyForge's determinism tests, before touching the model. Determinism is the property most easily lost during a schema merge; establish it as a passing gate up front.
3. Define the v1 POCOs per the merge rules above.
4. Port legacy readers; port FamilyDiff's serializer tests.

**Verify:** double-serialize of an unchanged model is byte-identical; `Deserialize(Serialize(x))` equals `x`; a real legacy `.famref.json` and a real legacy `family.json` both load — use actual captured files from the two repos, not synthetic fixtures.

### Phase 1 outcome — done 2026-07-26

All four steps landed, plus a packaging proof into RfaTest that was not in the original list. **267 tests** green in `sRfa.Model.Tests`, build clean at 0 warnings.

**The dependency budget survived contact with a real consumer.** Adding `sRfa.Model` to `RfaTest.Engine` changed the resolved dependency graph by exactly **one line** and pulled in **zero** new transitive assemblies — the package's `System.Text.Json 8.0.5` unified with the pin Engine already had. RfaTest's three non-negotiables were unmoved: Roslyn 4.11.0, `System.Collections.Immutable` 8.0.0, no logging package. Its suite went 236 → 237, and `Debug.R24`/`R25`/`R26` build clean with `sRfa.Model.dll` deploying into the add-in output beside `System.Text.Json` 8.0.0.5 and `System.Collections.Immutable` 8.0.0.0.

**Bump `Version` on every pack a consumer is meant to pick up.** NuGet extracts a package by id+version under `%USERPROFILE%\.nuget\packages` and never re-reads the feed for a version it already has. This is not hypothetical — `0.1.0` was still cached as the 14 KB step-1 scaffold when the 54 KB real library was ready, and repacking `0.1.0` would have silently served RfaTest a build with no `FamRefReader` in it. Hence `0.2.0`.

**`.gitattributes` needs `tests/**/TestData/** -text`.** The famref captures are CRLF with no trailing newline; the forge manifests are LF with one. Under a blanket `*.json text eol=lf` git rewrites the famrefs on commit, corrupting the exact artifacts that prove the legacy readers work. Note also that the determinism tests read through `File.ReadAllText`, which is line-ending agnostic and would keep passing against rewritten bytes — so there is a separate raw-byte test guarding the fixtures themselves.

**Deviation from the step list: no `*.synthetic.json` files exist.** v2/v3 famref coverage is derived at runtime from the real v4 golden instead of being stored as hand-authored files. Rationale is in `tests\sRfa.Model.Tests\TestData\README.md`.

**Not proven, and not provable in this phase:** anything inside Revit. Every test here is headless. The R2x builds show the shared assembly *deploys*; they say nothing about a manifest-loaded add-in resolving it in a live AppDomain shared with other vendors' assemblies. That needs a **deployed** add-in, so it falls to whichever consumer adopts these packages — the Serilog failure this ecosystem already hit was deployed-only and invisible to hot-reload.

## Phase 2 — Compare + CLI

1. Move `FamilyDiffEngine.Compare(reference, current) -> FamilyDiffResult` and `FamilyDiffResult` into `sRfa.Compare`, retargeted at the v1 model. Preserve its semantics exactly: formula-first cell evaluation, `UniqueId`-then-`Category`+`Name` element matching, endpoint-signature relation matching.
2. Migrate the corresponding cases out of FamilyDiff's `Tests.Unit` (`FamilyDiffEngineTests`, `ElementDiffTests`, `RelationDiffTests`, `CategoryDiffTests`, `DefinitionDetailTests`) into `sRfa.Compare.Tests`.
3. Build the CLI: `show <file>` (human summary), `validate <file>`, `diff <a> <b>`, `migrate <file> [-o out]`. `diff` exits non-zero when the result is non-empty so it composes in a shell.

**Verify:** the migrated diff tests are green in their new home; the CLI diffs two real captured files and reports the same result the add-in does.

### Phase 2 outcome — done 2026-07-26

`sRfa.Compare` and `sRfa.Cli` exist; both packages are at **0.3.0**. **346 tests** green (267 Model, 79 Compare), build clean at 0 warnings. The dependency budget holds exactly: Compare depends on Model and nothing else, Model still on `System.Text.Json 8.0.5` alone, and a scratch **net48** consumer restores `sRfa.Compare` from the folder feed and runs it.

**"Move" was read as "copy".** Step 1 says move the engine and migrate the tests *out of* FamilyDiff. Deleting them there would break that repo today — `Tests.Unit` link-compiles `FamilyDiffEngine.cs` into its ViewModel and Session tests, and the UI calls `ToDisplayText()`. Consumers switch on their own schedule, so FamilyDiff keeps its copy, exactly as phase 1 left FamilyForge's `CanonicalJsonSerializer` in place.

#### The relation-baseline gate is gone, deliberately

FamilyDiff set `RelationBaselineMissing = reference.SchemaVersion < 4` and, on that basis, suppressed the whole relation diff and filtered the v4-new element categories (Reference Plane, Geometry) out of the element diff. The intent was sound: a pre-v4 sidecar has no dimension data, so reporting every current dimension as "added" would be a false flood.

**That inference cannot survive phase 1.** `FamRefReader` promotes every famref version to canonical v1, so `SchemaVersion < 4` is true for every model this library produces — the dimension diff would report nothing, silently, and the migrated tests would not have caught it because they all build their models in memory with an explicit `SchemaVersion`.

Decision: **the engine analyses the data it is given.** A difference in the data is reported as a difference. The cost is accepted — diffing against a capture that predates a coverage area reads as an add/remove flood rather than being suppressed — on the grounds that the formats are still in development and a silently empty diff is far worse than a noisy one. `RelationBaselineMissing` is deleted rather than left always-false, so nothing can read it and infer meaning.

#### Evidence the port is faithful

A differential harness ran FamilyDiff's **original** engine and the port over the same real captures and compared `ToDisplayText()` character for character:

| | Result |
|---|---|
| 11 pairs of v4 captures, up to ~100 KB of report text each | **character-identical** |
| v1 → v4 of the same family — element diffs | original 59 (17 suppressed) vs port **76** |
| v1 → v4 of the same family — relations reported changed | original **0 of 23** vs port **23 of 23** |

The v1 pair is a deliberate negative control: it must diverge, or the deviation above would not actually be in effect. The harness lives in the session scratchpad, not the repo — it depends on FamilyDiff's copy of the engine, which disappears whenever that repo adopts the package.

#### Two defects found while porting, both now pinned by tests

**Control characters in the source.** `RelationSignature` joins its parts with NUL and SOH — control characters chosen because they cannot occur in a Revit stable reference, element UniqueId or reference-type name. FamilyDiff embeds them **raw** in its source, where they are invisible in an editor and make the file read as *binary* to `grep` and `diff`. The first port silently replaced them with a space and an empty string; joining endpoint identities with `""` makes `["ab","c"]` and `["a","bc"]` produce the same signature, so `CompareRelations` would pair unrelated relations. They are now `((char)0)`/`((char)1)` constants — unambiguous at every layer — and `DelimiterTests` fails if either collapses.

**No test covered the reader-to-engine seam.** Every one of FamilyDiff's 71 diff tests constructs its models in memory. `RealCaptureDiffTests` reads real files through `FamRefReader`; its self-diff of a 341 KB capture with 76 elements and 23 relations asserting "No differences." is the strongest single invariant in the suite.

#### Test migration

69 of FamilyDiff's 71 diff-test sites migrated, NUnit → xunit + FluentAssertions. Two did not:

| Case | Why |
|---|---|
| `CategoryDiffTests.CategoryRow_ViewModel_HasNoDefinition_SoNoChevron` | asserts on `DiffRowViewModel`/`ParameterNameCue` — FamilyDiff UI types. It covers the UI's reaction to the row, not the row, so it stays with the UI. |
| `RelationDiffTests.PreV4Reference_GatesRelations_AndExcludesV4NewElementCategories` | asserts the gate that no longer exists. Replaced by two tests pinning the opposite behaviour. |

#### `validate` is defined here, not in the step list

The plan names the verb without saying what it checks. It is: the document parsed, it declares a known schema, and its **internal cross-references hold** — no duplicate parameter/type names or element UniqueIds, every per-type value names a declared parameter, every dimension has endpoints and every endpoint carries an identity, and `capturedUtc` is UTC-kind. Emptiness is never an error: `GA_RefLoc_R22` and `GA_Target_R22` are real families with zero parameters. All 15 goldens validate clean, and a deliberately broken file reports all 7 injected problems.

## Remaining work in this repository

Nothing here is committed to; this is the honest list of what is unfinished, in rough order of value.

| | Work | Notes |
|---|---|---|
| 0 | **Rebrand to `sRfa` / "Serialized Revit Family" — IN PROGRESS.** `sRfa` is too generic and collides with Autodesk's own nomenclature. Prose, identity and descriptions become *Serialized Revit Family*; namespaces, assembly names, package ids, folders and in-code markers become `sRfa`. | Touches everything, so it comes **first** — before the README, CI, and the multi-version verification, all of which would otherwise be done twice. Two constraints: the committed golden in `TestData\Capture\` carries the literal string `Partial capture (sRfa.Addin)` inside its warnings and is byte-locked, so changing that text means **re-capturing from Revit, not editing the file**; and consumers reference `sRfa.Model` by assembly name, which is their migration to schedule (see *Out of scope*). Upside: renaming dissolves the first-loaded-wins conflict with RfaTest's deployed `sRfa.Model.dll` 0.2.0.0 outright, because the names stop colliding — a real fix where freezing the dev session is only a workaround. |
| 1 | **A README.** The repo has `VISION.md` and this file and no entry point. Someone arriving cold has to infer what to build and how to consume it. | Small, and the highest ratio of value to effort left. Worth writing *after* the rebrand so it is not written twice. |
| 2 | **Move the format-sniffing loader into `Model`.** `sRfa.Cli\FamilyFile.cs` picks a reader by inspecting `SchemaVersion`'s JSON type (number → famref, string → forge manifest) rather than trusting the file name. It was kept in the CLI to avoid widening the shared package during phase 2. | Anything that reads a family file needs this. Leaving it in the CLI guarantees the next reader reimplements it — the exact duplication this repo exists to end. |
| 3 | **CI.** Nothing runs the suite except a human. The determinism and byte-identity invariants are precisely the kind that rot silently. | Also the natural place to enforce the zero-warning bar. |
| 4 | **`sRfa.Capture`.** The *complete* extractor — materials, images, nested families, reference planes, geometry, dimensions and alignments. | `sRfa.Addin` already carries a partial reader (envelope, parameters, types, connectors) that declares its own gaps in `Warnings`, so this is no longer blocking; it is the merged, complete replacement. Still the one item that **cannot be verified headlessly**. See the note below. |

Item 5 was housekeeping: four pre-rename packages — `RevitFamily.Model` 0.1.0/0.2.0/0.3.0 and
`RevitFamily.Compare` 0.3.0 — left in the local feed at `artifacts\`. Deleted. The entry had drifted
from reality twice over: the rebrand rewrote its text to name `sRfa.Model.0.1.0.nupkg`, a file that
never existed under that name, and by the time it was cleared the whole `RevitFamily.*` set was
stale rather than just the 0.1.0 scaffold. `artifacts\` now holds `sRfa.Model` and `sRfa.Compare`
0.4.0 and nothing else.

### On `sRfa.Capture`

Worth stating plainly because it is the one place this plan's scope and reality diverge. The *project* would live here, but its source material is the two existing extractors — `FamilyDiff\DiffEngine\FamilyReferenceExtractor.cs` and `FamilyForge.Extraction\RevitFamilyMetadataExtractor.cs` — and its value only lands when an add-in adopts it. Reading those two files to build one is in bounds; changing either add-in is not.

Known divergences to reconcile if it happens: FamilyDiff captures materials, images, reference planes, geometry forms, dimensions and alignments; FamilyForge captures nested-family and shared-parameter detail and collects warnings rather than throwing. The union is the target. FamilyForge's notes also flag `ElementId.IntegerValue` deprecation (use `.Value` on 2024+) and that `ConnectorElement` exposes no `ConnectorType` — carry both forward.

## Out of scope — changes to other repositories

**Migrating consumers onto these packages is no longer planned work in this repo.** RfaTest, FamilyForge and FamilyDiff each own that decision and its timing; this repo's job is to publish a package worth adopting. What follows is kept as a **record of consequences discovered while building**, so that whoever does adopt it is not surprised — not as a task list.

Phase 1 already proved the shape of that adoption once: RfaTest took `sRfa.Model` and its resolved dependency graph changed by exactly one line, with no new transitive assemblies. That remains the evidence that adoption is cheap.

### What a consumer inherits

**FamilyDiff would lose its relation-baseline notice.** `RelationBaselineMissing` does not exist on the shared `FamilyDiffResult` (see the phase 2 outcome above). Switching FamilyDiff to the package therefore also removes:

| Site | What it does |
|---|---|
| `FamilyDiff\UI\ViewModels\GraphViewModel.cs:296` | sets `NoticeText` from the flag — the "refresh to re-baseline" banner |
| `Tests.Unit\ViewModels\GraphProjectionTests.cs` | two cases: `RelationBaselineMissing_NoticeTextSet_AllRelationEdgesUnchanged`, `NoRelationBaselineMissing_NoticeTextEmpty` |
| `Tests\RelationDiffInRevitTests.cs`, `Tests\RelationExtractionTests.cs` | five in-Revit assertions of `RelationBaselineMissing == false` — these become dead references, not failures |

The banner told a user "your baseline is old, refresh". That is real information, and dropping the flag drops it. If it is worth keeping, the honest replacement is for the **capture** side to record what it captured rather than for the diff to infer it from a version number — not something to rebuild in `Compare`.

**`FamilyForge.Core\Diff\` is now redundant.** `RevitForge\docs\REALIGNMENT.md` already records the decision to delete it; `sRfa.Compare` now exists, so nothing blocks that whenever FamilyForge chooses to act.

### The headless gap, and the add-in that closes it

Every test in phases 1 and 2 is **headless**. They say nothing about a manifest-loaded add-in resolving these assemblies inside Revit's shared AppDomain, where binds unify by simple name with whichever copy loaded first. Only a **deployed** add-in can answer that — the Serilog failure this ecosystem already hit was deployed-only and invisible to hot-reload.

`sRfa.Addin` exists to answer it, without waiting on any consumer.

**`SerializeFamily`** reads the active family document, writes canonical JSON to a path chosen in a save dialog, then **reads that file back and diffs it against what it captured**. The round trip is the point: writing alone would only show that `sRfa.Model` loaded, whereas re-reading and comparing exercises the serializer, the legacy reader and `sRfa.Compare` — so a clean run is evidence that *both* shared assemblies resolved and executed in a live session. The result is reported in a `TaskDialog`, and an exception during the round trip is reported distinctly from a diff, because an exception there most likely *is* the assembly-binding failure this add-in was built to detect.

**`CreateSerializedFamily`** is a deliberate stub. It reads a file and reports what it would have to construct, then says plainly that it does not. It exists because the canonical format is only genuinely a contract if it can be written *and* read back into a document, and naming the missing half keeps it visible. What stands in the way is design rather than typing: parameters have creation order and formula dependencies, types must exist before their values can be set, connectors need host geometry the model does not describe, and no captured `UniqueId` can be reproduced — a rebuilt family would resemble the original rather than be it.

**Capture coverage is partial and says so.** `FamilyDocumentReader` reads the envelope, parameters, types with values, and connectors with associations. It does not read materials, images, nested families, reference planes, geometry or dimensions — and it writes that fact into `Warnings` on every capture. Without it, a file from this reader would be indistinguishable from a family that genuinely has no dimensions, and a diff against a fuller capture would report deletions that never happened. That is the same mistake as the relation-baseline gate: inferring what a file means from something other than what it says.

#### What building it established

Ten configurations (`Debug`/`Release` × R22–R26) build clean at **0 warnings**, across both runtime worlds — net48 for R22–R24 and net8.0-windows for R25/R26. Three things fell out of that which single-version targeting would have hidden:

| Finding | Detail |
|---|---|
| `TaskDialog` is ambiguous on net8 only | `System.Windows.Forms.TaskDialog` exists on net8.0-windows but not on net48, so the bare name compiles on R22–R24 and fails on R25/R26. Aliased explicitly. |
| FamilyDiff's `GetSpecTypeId` guard is wrong for 2022 | Its extractor branches to the older `Definition.GetSpecTypeId()` on R21/R22 with the comment "GetDataType() not yet present", marked *"unverified (no local 2021/2022 refs)"*. With the 2022 reference assemblies restored: `GetDataType()` exists and compiles clean, while `GetSpecTypeId()` is already `[Obsolete]` there and raises CS0618. The guard did not just add nothing — it selected the deprecated call. No guard is used here. (2021 is untested and out of range; the claim may hold there.) |
| The 8.0.5 pin is a floor on net8, not an exact version | The R25/R26 deploy contains **no** `System.Text.Json.dll`, correctly: it is part of the .NET 8 shared framework (8.0.28/8.0.29 installed here), so the runtime supplies it. RfaTest's own R25 deploy, which has run in Revit 2025, likewise omits it while carrying its non-framework Roslyn closure. The "pinned to 8.0.5" AppDomain invariant therefore holds **literally only on net48**; on net8 it is a minimum and the framework wins. |

### VERIFIED IN REVIT 2024 — 2026-07-26

The binding question is **answered for Revit 2024**. Deployed to `%AppData%\Autodesk\Revit\Addins\2024\`, opened `ME_SingleDuctTerminalUnit_R24.rfa`, ran **Serialize Family**. The dialog reported:

> Round trip verified: the file reads back identical to what was captured.
> sRfa.Model and sRfa.Compare both loaded and ran in this Revit session.

**Both shared assemblies resolved and executed inside a live, shared net48 AppDomain.** That is what none of the 346 headless tests could establish, and it is no longer an assumption.

The conditions make it a strong result rather than a lucky one:

- **Roughly nine other add-ins were co-resident** — FamilyDiff, RfaTest, PowerBuilder, RevitLookup, RevitDBExplorer, RevitAddinManager and two MCP plugins. FamilyDiff brings Newtonsoft, Serilog and MSAGL; RfaTest brings the Roslyn closure. This is the hostile environment the dependency budget exists for, not a clean room.
- **A second, different build of `sRfa.Model` was already deployed** — 0.2.0.0 under `RfaTest.Addin\`, against 0.3.0.0 under `sRfa.Addin\`. Neither is strong-named, so the CLR binds by simple name and ignores version: whichever loaded first served both. It worked because the two builds are byte-identical source (verified: `git diff 5a175c2..HEAD -- source/sRfa.Model` is empty). **This will not stay true** — see the hazard note below.

#### What the captured file independently confirms

`artifacts\outputs\ME_SingleDuctTerminalUnit_R24.family.json`, 38,796 bytes, written by Revit:

| Check | Result |
|---|---|
| Canonical bytes | no BOM, **0 CR bytes**, trailing LF, keys ordinally sorted, camelCase |
| `srfa validate` | ok |
| Capture warnings present | all 3 |
| **Diff vs FamilyDiff's own capture of the same family** | **0 added, 0 removed, 0 definition-changed, 0 changed value(s)** |

That last row is the important one. Two independently written extractors — FamilyDiff's and this one — produce *identical* data for all 55 parameters across both types: every definition field, every per-type value, every display string. The only differences are the 76 elements and 23 relations this reader does not capture, which its own warnings declare.

Incidentally confirming the schema design: this capture records `"Mechanical Equipment"` with `categoryId -2001140`, while the FamilyForge manifest for the same family records `"OST_MechanicalEquipment"` with the same id — exactly the divergence the legacy-field table predicts, and the reason `CategoryId` exists.

#### The other releases — DEFERRED until after the rebrand

Only **2024** has been verified, and per this ecosystem's convention that is the base: develop and verify on 2024, then iterate outward. R22/R23/R25/R26 compile clean but have never been run. Each is a separate AppDomain with a different set of co-resident add-ins, and R25/R26 additionally take `System.Text.Json` from the .NET 8 shared framework rather than the pinned 8.0.5 — the one place the dependency budget is enforced by the runtime instead of by us.

**Deliberately postponed until the `sRfa` rename lands.** Verifying a release is not a build — it is a deploy, a Revit restart, a human click and a reading, times four. Every one of those would have to be redone under the new assembly names, and re-verification after a rename is not optional: the rename changes the exact thing these checks measure, which is what resolves at load time. Doing it first would mean doing it twice, and the second pass would be the only one that counted.

To verify a release, once the names are settled: `dotnet build source\<Addin> -c Debug.R2x` (Debug deploys automatically; add `-p:SkipAddinDeploy=true` to build without deploying, which is required while that Revit version is open), restart Revit, **run Capture Document (formerly Serialize Family) on a family from the ribbon before touching the harness**, then read the report. A `ROUND TRIP THREW` carrying a `FileNotFoundException` or `MissingMethodException` is the binding failure, caught where it should be.

## Hardening the deployment and the dev loop — 2026-07-26

Three follow-ups to the verification above, all of which turned assumptions into observations.

### The bind is now reported, not inferred

The 26th's dialog said both shared assemblies loaded. It did **not** say *whose copy*, and two builds were deployed. `SerializeRunner` now ends every report with the name, version, strong-name status and folder of `sRfa.Model`, `sRfa.Compare`, `System.Text.Json` and the add-in itself, plus a verdict.

**Measured twice, and the two results mean different things:**

| Session | Conditions | `sRfa.Model` served from |
|---|---|---|
| pid 50188 | all nine add-ins active, `RfaTest.Addin`'s 0.2.0.0 deployed and loadable | `…\Addins\2024\sRfa.Addin\` at **0.3.0.0** |
| pid 43180 | **frozen** — seven manifests stashed, including `RfaTest.Addin` | `…\Addins\2024\sRfa.Addin\` at **0.3.0.0** |

The first is the interesting one: a genuine contest — both DLLs are on disk — that our copy won. The second had no opponent, so it confirms the freeze works rather than that we win. Neither is a **guarantee**: load order decides the unfrozen case and load order is not ours to fix. That is what makes the report worth having rather than a one-time answer.

The first version of the verdict was wrong in an instructive way. It compared each shared assembly against *the running assembly's* folder, which under hot-reload is a temp directory — so it cried wolf on every harness run. A warning that fires when nothing is wrong stops being read. It now detects the harness explicitly via `HOTRELOAD_IMPL_DIR` and asks the question that actually matters: do the shared assemblies agree with **each other**?

### The dev loop no longer costs a restart

`hotreload.json` + `build\HotReload.targets` (both **gitignored** — see `docs\DEVLOOP.md`) wire this repo into RvtDevHarness. `SerializeRunner` was extracted so `SerializeFamilyCommand` keeps its dialogs while `Dev\SerializeHeadlessCommand` runs with none, writing its report to `%LOCALAPPDATA%\sRfa\last-run.report.txt`.

Two things worth knowing, both measured:

- **Revit redirects its process TEMP** to a per-session GUID folder (`…\Temp\7a0b8d38-…\`). Anything written via `Path.GetTempPath()` lands somewhere unpredictable from outside the process, which is why the report goes to `LocalApplicationData`.
- **A harness run is only *sometimes* evidence about the deployment**, and the two cases look almost identical. The harness's resolve handler answers only for assemblies the AppDomain has not already loaded. In a fresh session it therefore supplies its own temp copies and the run says nothing about what Revit would bind; once the **ribbon** command has run, the shared assemblies are resident and every later `reload-run` reports the deployed ones. Both measured on 2024 within an hour. So the protocol for verifying R22/R23/R25/R26 is: start Revit, **press Capture Document (formerly Serialize Family) on a family once**, then iterate with the harness. The report states which case it is in rather than leaving it to be inferred.

The dev Revit session is also now **frozen**: seven unrelated manifests moved to `Addins\2024\_inactive\` (logged in `_stash-log.txt`), leaving only this add-in, the harness shim and the test listener. Freezing makes the session deterministic; it does not fix the underlying condition, which is why the report exists.

### The first capture this library produced is now a golden

`tests\sRfa.Model.Tests\TestData\Capture\ME_SingleDuctTerminalUnit_R24.family.json` — previously gitignored under `artifacts\`. Provenance and its three partial-capture warnings are recorded in that directory's README; `CanonicalCaptureTests` runs the determinism gate against it, proving the canonical writer conforms on output that came *from Revit* rather than from a constructed model. Verified to go red: injecting one CRLF fails three tests.

`CrossToolCaptureTests` then measures the two extractors against each other properly. The earlier claim was "identical parameter sets"; through the diff engine it is stronger than that. With the known coverage gap set aside, FamilyDiff's capture and this library's are **indistinguishable** — 55 rows, every one `Unchanged`, not one differing cell across either type, from two codebases sharing nothing but the Revit API.

### It immediately caught a determinism defect

The point of a golden is to fail. This one did so within the hour, and the failure was nearly
invisible.

The same unchanged family, captured **three times** on Revit 2024 across three separate sessions,
produced three files of **identical length — 38,796 bytes — containing identical data that were not
identical**. The `types` array order flipped arbitrarily (`NoHeat` first, then second, then first
again); every apparent value difference was that swap. `FamilyManager.Types` guarantees no ordering,
and it does not vary once — it varies unpredictably.

That is a direct breach of the format's central promise. The canonical serializer sorts object *keys*
recursively but preserves *array* order deliberately, since array order can carry meaning — so a
capture feeding it a non-deterministic sequence defeats byte-identity however careful the writer is.
Determinism has to begin at the reader.

`FamilyDocumentReader` now sorts types and parameters by name, and connectors by `UniqueId` — the
last because this family has two connectors both named "Global", so name is not a unique key, and
because the fallback `"Connector <n>"` numbering would otherwise shift with enumeration order too.

| Evidence | Result |
|---|---|
| Two captures 18 s apart, post-fix | identical apart from `capturedUtc` |
| All three **pre-fix** captures from separate sessions, with the new sort applied retrospectively | **identical** — type order was the entire cross-session variance |
| `Capture_arrays_are_in_deterministic_order` against a reversed `types` array | fails, as it must |

The golden was recaptured after the fix. The reader needs Revit and cannot be exercised headlessly,
so that test against the fixture is the only available guard — which is precisely the argument for
having promoted the capture in the first place.

Suite: **359 tests**, 0 warnings, ten add-in configurations clean.

### DEPLOYED AND VERIFIED IN REVIT 2024 — 2026-07-26, 14:15

Everything above was measured through hot-loaded code. This closes it on the deployed path: the add-in was rebuilt from clean and deployed to `%AppData%\Autodesk\Revit\Addins\2024\`, Revit restarted, and **Serialize Family run from the ribbon** as a manifest-loaded add-in.

| Check | Result |
|---|---|
| Ribbon capture ordering | `types`, `parameters` and `elements` all sorted — the deterministic reader works in the deployed path |
| Ribbon capture vs the committed golden | **identical** apart from `capturedUtc` and `sourcePath` |
| Byte count 38,812 vs 38,796 | fully accounted for: the `.rfa` was opened from a path 15 characters longer with one extra backslash, escaped as `\\` — 15 + 1 = 16 |
| Provenance, all three shared assemblies | `…\Addins\2024\sRfa.Addin\` at 0.3.0.0 |
| Deployed binaries vs built | byte-identical, and the new string literals confirmed present in the deployed DLL |

The provenance reading was taken with the session **frozen**, so `RfaTest.Addin`'s 0.2.0.0 could not load at all. Together with the earlier unfrozen measurement — where our copy won a genuine race against it — Revit 2024 is settled on both counts: we win when contested, and the freeze works when we would rather not be.

Note what made the ordering defect findable at all. Two captures of the same family differing by 16 bytes is a signal only if something is comparing them; the golden is what turned an invisible variance into a diff. Accounting for a byte-count difference *exactly*, rather than accepting "close enough", is the same discipline that surfaced the bug in the first place.

## ElementId capture and the two diff modes — 2026-07-28

Closes the reference-graph half of issue #1. Two changes that only make sense together.

**Capture records ElementIds.** `ElementSnapshot`, `DimensionSnapshot` and `RelationEndpoint` each
gained a `string? ElementId`. It is a string, not an int, so it compares directly against
`ParameterValue.AsElementId` with no parse step and no 32-vs-64-bit divergence across the 2024
`ElementId.Value` widening. Additive, so **no schema bump** — nulls are omitted on write and older
captures round-trip unchanged.

Alone this would only add noise. Its point is that an id-valued parameter — a nested instance's
`Type Id`, an element's `Host Id` — stores a bare number naming some element in the same document,
and until now nothing in the file said *which* captured element that was. The ids are what turn
those numbers from dangling pointers into edges.

**`Compare` gained modes.** `FamilyDiffEngine.Compare(reference, current, DiffMode)`, surfaced as
`srfa diff [--s|--l] <a> <b>`. The two-argument overload still exists and still means literal, so
nothing that already called it changed behaviour.

| | Pairs elements by | Id-valued parameters | Identity drift |
|---|---|---|---|
| `--l` literal (default) | `UniqueId`, then `Category`+`Name` | raw number, ordinal | reported as `Element Id` / `Element UniqueId` rows |
| `--s` structure | `Category`+`Name` only | resolved to the target element's identity | absorbed |

Structure mode's fallback chain for an id-valued cell, in order: ids ≤ 0 compare literally
(`-1` is `InvalidElementId`, and the negatives below it are built-in category ids — all stable
across documents, so a difference there is a real change); otherwise both sides resolve through an
`ElementId` → element index and compare the target's category and name; otherwise the `Display`
string, which for an id-valued parameter is Revit's own `AsValueString()` and is already structural.

There is deliberately **no "the two id strings are equal, so they match" shortcut** at the top of
that chain, and the omission is load-bearing. It was there in the first cut, and a verification pass
built the case that breaks it: across a rebuild that reassigns ids, two documents routinely store
the *same* number for *different* elements. Swap two nested types' ids and rewire the instance
between them and both captures read `Type Id = "500"` — the shortcut called that unchanged, making a
genuine retarget invisible in the one mode whose stated purpose is catching retargets. Resolve
first, always. `StructureModeTests.Colliding_ids_that_name_different_targets_are_a_change_not_drift`
pins it, and the older retarget test was strengthened to assert the changed *cell* rather than
`HasChanges` — it had been passing for an unrelated reason.

A null `ElementId` is likewise **not** a difference in either mode. Absence means "this capture did
not record one", which is not the claim "it changed"; treating it as a change made every capture
taken before this work report all of its elements as modified the moment it met a current one.

**The `Element UniqueId` row is deliberate, and it is a behaviour change against `main`.** Literal
mode now emits one when a matched pair's UniqueIds differ. Because pass 1 pairs *by* UniqueId, such a
pair can only have been matched in pass 2 by `Category`+`Name` — so the row appears exactly when an
element was deleted and recreated, which is a real event that nothing else in the report names. It
was raised as a candidate for suppression on the grounds that it changes existing output, and kept:
literal mode's definition is "diff every recorded aspect", and a recorded field that no row can ever
surface is the silent-false-negative class this whole change exists to close.

### What the two modes are actually for, and a limit worth knowing

Structure mode is **not** "literal mode but quieter". Run against the two goldens in `res\` it is
*noisier* — 98 changed elements against literal's 90 — and the reason is instructive. That pair is
two **different extractors** capturing the **same document**: UniqueIds match (so literal pairs
everything), but the extractors disagree on names and categories — the retired one calls a connector
`Hvac connector 1` where `sRfa.Capture` calls it `Global`, and labels forms `Geometry` where the
current reader says `Form`. Structure mode pairs on exactly those disagreeing fields, so it splits
four matched connectors into four removed plus four added.

The inverse case is the one structure mode exists for: **one extractor, a rebuilt document**, where
every UniqueId is fresh and literal mode would report the entire family as removed-and-added.

Neither mode dominates. That is why literal stayed the default: it is the safe answer when the two
files' provenance is unknown.

### Identity built-ins: what is read, and what is refused

`ReadElementParameters` now runs a second pass over an explicit `BuiltInParameter` list after the
`GetOrderedParameters()` loop, write-if-absent so it can never clobber a pseudo-value. Read:
`SYMBOL_ID_PARAM`, `HOST_ID_PARAM`, `ELEM_FAMILY_PARAM`, `ELEM_FAMILY_AND_TYPE_PARAM`, and the duct
and pipe connector `System Classification` members. All six compile against R22–R26.

Deliberately **not** read, and declared in `Warnings` rather than left silent: `Category`, `Design
Option`, `Family Name`, `Type Name`, `Type` and `Area`. Each display name maps to more than one
`BuiltInParameter` member and the reference does not say which one an element answers to. A guess
that lands wrong returns `null`, which is indistinguishable from the parameter being genuinely
absent — so a wrong entry would look exactly like success while capturing nothing. The bar for this
list is *the reference pins exactly one member*, and these do not clear it.

The electrical-connector `System Classification` gap that opened issue #1 is **not** fixed here, and
the original hypothesis for it was wrong. It is not two different enum members: no
`BuiltInParameter` exposes System Classification in the electrical domain at all. Only the typed
`ConnectorElement.SystemClassification` property reaches it. Declared as an open gap — and closed
below.

## Typed connector properties — 2026-08-05

Closes issue #5, the residual gap from #1. The distance between the two was one word:
`ReadConnectors` filtered on `typeof(ConnectorElement)` and then materialised `List<Element>`, so
every read went through the parameter API and the typed surface was never in scope. A *route*
problem, not a lookup-table problem — which is why no amount of work on `IdentityBuiltIns` could
have reached it.

Binding the loop variable as `ConnectorElement` makes two properties available. Both are now
recorded on every connector, as pseudo-values under the key names `FamRefReader` and
`ForgeManifestReader` already use, so the ecosystem keeps one name per fact.

**They are written after the parameter passes, and only where the key is absent.** That inverts the
ordering rule in `ReadElementParameters`' remarks, and does so without weakening it. The rule exists
because a pseudo-value written *first* is overwritten with no error and no warning; an explicit
absence check (`AddStringIfAbsent`) leaves a real parameter with exactly the same precedence and
makes the outcome legible at the call site. The alternative — shadowing, as FamilyDiff's retired
extractor did — was considered and rejected: it would have rewritten the duct rows' captured
integers, which are correct.

| | Duct / pipe | Electrical |
|---|---|---|
| `Domain` | `DomainHvac` | `DomainElectrical` |
| `System Classification` | `{asInteger: 29, display: "Global"}` — built-in, untouched | `PowerUnBalanced`, `Controls` — typed property |

So **one key carries two encodings**, and the coverage warning says so rather than leaving it to be
discovered. `RecordCoverage`'s refusal became a claim; the count stays at 8, with the refusals
dropping 5 → 4. The two RBS members stay in `IdentityBuiltIns` and are not redundant: they are read
first, so duct and pipe keep Revit's own display string, and they are the fallback if the typed read
throws. `SystemClassification` gets a catch that names the connector in a warning rather than
`SafeRead`'s silent null, because a swallowed throw would be indistinguishable from "this connector
has none" — the exact condition that made the original gap invisible.

### Evidence

Captured live on Revit 2024 against the same golden family. The delta against the previous golden is
`capturedUtc`, six value blocks and one warning — **+879 bytes, accounted for line by line**, with
the two duct connectors' existing values unmoved. Eight warnings, not nine, so neither typed read
threw.

The values were then checked against the famref golden of the same family — FamilyDiff's
independently written extractor, sharing nothing with this one but the Revit API. **All eight cells
agree**, including `Domain` reading `DomainHvac`/`DomainElectrical` rather than the unprefixed
`ConnectorDomainType` members the local API reference lists. Suite: **413 tests**, 0 warnings, ten
add-in configurations clean.

### The bind was being lost to a consumer, silently

Worth recording because it nearly produced a false negative and the run that produced it exited 0
with the canary green. The first capture attempt came back with no `Domain` and four warnings where
the code emits eight. The run report named the cause: `sRfa.Model`, `sRfa.Compare` **and
`sRfa.Capture`** had all resolved from `…\Addins\2024\FamilyDiff\`. FamilyDiff has adopted these
packages and deploys its own copies; its manifest sorts first, so its build of `FamilyDocumentReader`
served the whole AppDomain.

This is the first-loaded-wins hazard `DEVLOOP.md` describes, arriving from a direction the freeze did
not cover — `FamilyDiff.addin` was deployed on 7/29, one day *after* the 7/28 session stash, so it
was never in `_inactive\`. Stashing it and restarting produced the correct capture immediately. The
general fix is strong names on the shared assemblies; the freeze is a workaround, and the report
saying *which folder* served each assembly is what made a five-minute diagnosis out of what would
otherwise have looked like the new code not working.
