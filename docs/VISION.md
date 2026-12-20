# Vision: one canonical family format, three tools that compose

_Last updated: 2026-07-25. This document is shared by FamilyDiff, FamilyForge (RevitForge), and RfaTest. Each repo carries its own `docs\REALIGNMENT.md` describing what it keeps, moves, and removes._

## The problem

Three sibling projects independently solved the same sub-problem. FamilyDiff built a family model, a serializer, and a Revit extractor to power snapshot-and-diff. FamilyForge built a family model, a serializer, and a Revit extractor to power a git+LFS vault. FamilyForge then added a `TestHarness` whose structural assertions and `TestRun`/`AssertionResult` types duplicate RfaTest, which already owns a conformance server and an in-Revit test runner.

The result: two family schemas, two serializers, two extractors, and two test-result vocabularies. Every new feature in any one project deepens the conflict, and the cost of that is why forward progress felt blocked.

## The core idea

**The canonical family JSON is the contract. Everything else is an implementation of it.**

The Unix philosophy of small tools that do one thing well applies here, but the pipe is not stdout — it is a shared, deterministic text format. Unix tools compose because they agree on an interchange format; pipes are merely one transport. A `.rfa` is opaque binary and cannot be diffed, reviewed, or reasoned about. Its canonical JSON projection can be, and that projection is what every tool reads and writes:

```
   Revit ──capture──▶ family.json ──┬──▶ compare      (drift vs a baseline)
   (the only                        ├──▶ conformance  (does it meet its requirements)
    coupled step)                   └──▶ vault        (version it in git + LFS)
```

Two consequences follow, and they shape every decision below:

**The format is versioned; the library is only its reference implementation.** This is what lets each product stay independently useful. FamilyDiff does not depend on RfaTest. FamilyForge does not depend on FamilyDiff. They depend on a schema, and share code only as a convenience.

**Capture is the only Revit-coupled step, so it must stay narrow.** An add-in is a plugin inside a host process; it cannot be piped, hot-reloaded freely, or run in CI. Everything downstream of capture — serialize, validate, compare, evaluate — is Revit-free, testable headlessly, and exposed through CLIs. That boundary is what makes the system explorable at all.

## Product boundaries

| Product | One-line job | Owns |
|---|---|---|
| **FamilyDiff** | The inspector — what changed in this family? | Interactive capture/diff UX, baseline storage (sidecar + Extensible Storage embed), the diff presentation (table + graph) |
| **FamilyForge** | The family-dedicated VCS — where families live and are versioned | The git+LFS vault, repo layout, the modeler check-out / save-progress / submit workflow |
| **RfaTest** | The conformance service — what rules apply, and did they pass? | Requirement and test definitions, payload delivery to maintainers, in-Revit execution, run history across the library |

Each is usable with the other two absent. FamilyDiff needs no server and no vault. FamilyForge needs no test runner. RfaTest needs neither, though it becomes far more useful when it can read captured JSON.

## The shared layer

A new repo, `sRfa`, consumed as versioned local NuGet packages:

- **`sRfa.Model`** (netstandard2.0) — the canonical POCOs, the canonical serializer, schema versioning, and readers for both legacy formats. This *is* the contract.
- **`sRfa.Compare`** (netstandard2.0) — the diff engine over the model.
- **`sRfa.Capture`** (net48 + net8.0-windows, R22–R26) — the single Revit extractor. Deferred to the last phase; it is the only piece needing a live Revit session.
- **`sRfa.Cli`** (net8.0) — `show` / `validate` / `diff` / `migrate` over captured JSON.

`netstandard2.0` because consumers span net48 add-ins and net8 hosts.

## Invariants

These are not preferences. Breaking any of them breaks the premise.

**Byte-identical capture.** Capturing an unchanged family twice must produce identical bytes. This is what makes the format diffable, reviewable, and safe to commit; FamilyForge proved it in its Phase 0 spike and it is a required test, not an aspiration. It is enforced by the canonical serializer: recursive ordinal key ordering, UTF-8 without BOM, invariant-culture doubles, LF line endings with a trailing newline, nulls omitted, camelCase. A `.gz` file holds those bytes compressed, or the same JSON without indentation ([FORMAT.md](FORMAT.md)); identity is defined on the decompressed bytes of one layout, because .NET runtimes compress the same input differently.

**Readers are permissive, writers are strict.** Readers accept legacy FamilyDiff `.famref.json` v1–v4 and FamilyForge `family.json` 0.1.0. Writers emit the current schema only. Captured files already exist on disk and in commits; they must keep loading.

**Shared libraries stay dependency-minimal.** Revit add-ins share a single AppDomain, and on net48 assembly binds unify by simple name with whichever copy loaded first. This has already caused two measured production failures in this codebase — Serilog.Sinks.File 7.0 answering a 6.0 request and killing an add-in's ribbon, and a Roslyn version demanding a framework assembly the .NET 8 Default ALC would never replace. Any package a shared library pulls in reaches every add-in that loads it. `System.Text.Json` is the sanctioned serializer, pinned, because it is already proven inside Revit on net48.

**Capture stays narrow.** If a capability can be computed from the JSON, it does not belong in the extractor.

## Deliberately out of scope

Named here so they stop competing for attention:

- **Ontology / classification-driven rules.** The long-term goal is to derive requirements from what a family *represents* (a rooftop unit is air-moving equipment, therefore these parameters and connectors). That is paused. When it resumes it changes what RfaTest *stores*, not what it *delivers* — the payload contract is the seam that makes it safe to defer.
- **New test features**, including suites-by-reference to replace per-family template copies.
- **Round-tripping JSON back into a family.** Capture is one-way. FamilyForge versions the `.rfa` itself for that.
- **ClickUp integration, CI/Gitea hardening, behavioral and visual assertions.** No code exists; they are off the roadmap rather than pending.

## How we know it works

The realignment is proven when this runs end to end from a terminal:

1. Capture a family in Revit → JSON.
2. `srfa validate <file>` → schema-valid.
3. Capture again with no edits → **byte-identical** to step 1.
4. `srfa diff <before> <after>` → the expected drift, non-zero exit.
5. `rfatest check <file>` → requirement results **with no Revit and no server**, matching an in-Revit run of the same requirements.
6. `srfa migrate` promotes a legacy `.famref.json` and a legacy `family.json` to the current schema.

Step 5 is the payoff. It means a family's conformance can be evaluated in CI, across an entire library, without opening Revit — which is the capability none of the three tools has today and all three were circling.
