# RevitFamily — shared library build plan

_Companion to [VISION.md](VISION.md). Covers the shared repo only; each consumer's changes are in its own `docs\REALIGNMENT.md`._

## Repo layout

```
RevitFamily/
  RevitFamily.sln
  docs/            VISION.md, PLAN.md
  source/
    RevitFamily.Model      netstandard2.0   POCOs + canonical serializer + legacy readers
    RevitFamily.Compare    netstandard2.0   diff engine over the model
    RevitFamily.Cli        net8.0 (Exe)     show / validate / diff / migrate
    RevitFamily.Capture    net48 + net8.0-windows, R22-R26   (phase 5, deferred)
  tests/
    RevitFamily.Model.Tests      net8.0  xunit
    RevitFamily.Compare.Tests    net8.0  xunit
  artifacts/       local NuGet feed output (gitignored)
```

Naming is a proposal — if `RevitFamily` is renamed, rename packages and namespaces to match before phase 3, not after.

## Dependency rules

`Model` takes **one** package reference: `System.Text.Json`, pinned to **8.0.5** (the version RfaTest has proven inside Revit on net48). Nothing else. `Compare` depends on `Model` and nothing else. Both must remain loadable inside a shared net48 AppDomain alongside other vendors' add-ins — see the AppDomain invariant in VISION.md. `Cli` may take whatever it likes; it runs in its own process.

## Schema v1

The unified schema is the union of both existing models, with FamilyDiff supplying coverage and FamilyForge supplying encoding.

**From FamilyDiff `FamilyReference` v4** (`FamilyDiff\DiffEngine\FamilyReference.cs`): envelope (family name, source path, Revit version, category, captured-UTC, schema version); `ParameterDef` (name, `DataTypeId`, `GroupTypeId`, `IsInstance`, formula, storage type, `IsShared`, `SharedGuid`, `BuiltInId`); `FamilyTypeSnapshot`; `ElementSnapshot` (category, name, `UniqueId`, values, **associations**); `DimensionSnapshot` + `RelationEndpoint`; `VisibilitySummary`.

**From FamilyForge `FamilyMetadata` 0.1.0** (`RevitForge\platform\source\FamilyForge.Core\Models\`): `CategoryId`; `IsReporting` on parameters; typed `NestedFamilyRef` (name + category); `SharedParameterRef` (name, guid, data type, group); a `Warnings` list for capture-time problems that should not fail the capture.

**Connectors keep FamilyDiff's shape.** They are `ElementSnapshot`s carrying an `Associations` map, because RfaTest's `ConnectorParamAssociated` requirement depends on that association data and FamilyForge's flat `ConnectorSpec` does not carry it. Fold FamilyForge's typed fields (domain, direction, system classification, shape) in as additional properties on the connector element rather than replacing the element shape.

**Serializer** is FamilyForge's `CanonicalJsonSerializer` (`FamilyForge.Core\Manifest\CanonicalJsonSerializer.cs`), ported verbatim where possible. Its settings are the specification: recursive ordinal property sort over the whole tree, `WriteIndented`, `UnsafeRelaxedJsonEscaping`, `DefaultIgnoreCondition.WhenWritingNull`, camelCase naming, a custom invariant-culture double converter, UTF-8 without BOM, CRLF normalized to LF with a single trailing LF.

**Versioning.** Writers emit v1 only. Readers accept famref v1–v4 and family.json 0.1.0 and promote them. Legacy fields with no v1 equivalent are preserved where cheap and dropped with a documented note where not — decide per field and record the decision in a table in this file as you go.

## Phase 1 — repo + Model

1. `git init`; solution scaffold; `artifacts/` folder feed; add a `nuget.config` in each consumer repo pointing at it. Confirm a trivial package packs, publishes to the folder, and restores from a consumer before writing real code.
2. Port `CanonicalJsonSerializer` **first**, with FamilyForge's determinism tests, before touching the model. Determinism is the property most easily lost during a schema merge; establish it as a passing gate up front.
3. Define the v1 POCOs per the merge rules above.
4. Port legacy readers; port FamilyDiff's serializer tests.

**Verify:** double-serialize of an unchanged model is byte-identical; `Deserialize(Serialize(x))` equals `x`; a real legacy `.famref.json` and a real legacy `family.json` both load — use actual captured files from the two repos, not synthetic fixtures.

## Phase 2 — Compare + CLI

1. Move `FamilyDiffEngine.Compare(reference, current) -> FamilyDiffResult` and `FamilyDiffResult` into `RevitFamily.Compare`, retargeted at the v1 model. Preserve its semantics exactly: formula-first cell evaluation, `UniqueId`-then-`Category`+`Name` element matching, endpoint-signature relation matching.
2. Migrate the corresponding cases out of FamilyDiff's `Tests.Unit` (`FamilyDiffEngineTests`, `ElementDiffTests`, `RelationDiffTests`, `CategoryDiffTests`, `DefinitionDetailTests`) into `RevitFamily.Compare.Tests`.
3. Build the CLI: `show <file>` (human summary), `validate <file>`, `diff <a> <b>`, `migrate <file> [-o out]`. `diff` exits non-zero when the result is non-empty so it composes in a shell.

**Verify:** the migrated diff tests are green in their new home; the CLI diffs two real captured files and reports the same result the add-in does.

## Phase 3 — consumers switch

Each consumer replaces its local copies with package references; details live in each repo's `REALIGNMENT.md`. Do them one at a time, in this order, so a failure is attributable: **RfaTest** (lowest risk — it only adds a reference), then **FamilyForge** (stale, aggressive), then **FamilyDiff** (largest suite, highest care).

**Verify:** all three solutions build; FamilyDiff's 277 unit and 30 in-Revit tests and RfaTest's 236 headless tests do not regress.

## Phase 5 — Capture (deferred)

Merge `FamilyDiff\DiffEngine\FamilyReferenceExtractor.cs` and `FamilyForge.Extraction\RevitFamilyMetadataExtractor.cs` into one multi-targeted extractor, then switch both add-ins to it. This needs a live Revit session and redeployment of two add-ins, so it waits until FamilyDiff's M18 work has landed and FamilyForge's Bridge has settled. Until then both add-ins keep their own extractor and simply write the shared model.

Known divergences to reconcile when it happens: FamilyDiff captures materials, images, reference planes, geometry forms, dimensions and alignments; FamilyForge captures nested-family and shared-parameter detail and collects warnings rather than throwing. The union is the target. FamilyForge's notes also flag `ElementId.IntegerValue` deprecation (use `.Value` on 2024+) and that `ConnectorElement` exposes no `ConnectorType` — carry both forward.
