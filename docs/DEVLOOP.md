# The in-Revit development loop

**Optional.** Nothing in this repository requires what follows. The build, the test suite and every
verification in `PLAN.md` run headless with `dotnet build` and `dotnet test`. This document is for
the one case those cannot cover: changing code that has to run *inside* a live Revit session.

That case is `sRvt.Addin`, and it exists precisely because it is the only thing here that can
answer a question the headless tests cannot — whether `sRvt.Model` and `sRvt.Compare`
resolve and execute inside Revit's shared AppDomain, and *which copy of them* did.

## Why a loop rather than restarts

Revit reads `.addin` manifests once, at startup, and holds add-in assemblies locked for the life of
the process. The naive cycle is therefore: close Revit, build, reopen, approve the unsigned-add-in
dialog, reopen the family, click the button. Several minutes per change, most of it waiting.

[RvtDevHarness](../../RvtDevHarness) replaces that with a shim add-in that hot-loads a freshly built
DLL on demand and runs a named command in the live session. Edit, run, read the result — no restart
and no security prompt.

## Setup

The harness is driven by a `hotreload.json` at the repository root. **That file is gitignored**: it
describes one machine's Revit installation, so it is not something this repository asks anyone to
adopt. Copy the following to `hotreload.json` if you want the loop.

```json
{
  "version": 1,
  "revitVersion": "2024",
  "commands": {
    "serialize": {
      "assemblyPath": "source/sRvt.Addin/bin/Debug.R{rv}/sRvt.Addin.dll",
      "fullClassName": "sRvt.Addin.Dev.SerializeHeadlessCommand",
      "project": "source/sRvt.Addin/sRvt.Addin.csproj",
      "configuration": "Debug.R{rv}"
    },
    "serialize-ui": {
      "assemblyPath": "source/sRvt.Addin/bin/Debug.R{rv}/sRvt.Addin.dll",
      "fullClassName": "sRvt.Addin.Commands.CaptureDocumentCommand",
      "project": "source/sRvt.Addin/sRvt.Addin.csproj",
      "configuration": "Debug.R{rv}"
    }
  },
  "lastRun": "serialize"
}
```

Notes on the shape, since it differs from the harness's own sample:

- `assemblyPath` has **no `{tfm}` segment**. `Nice3point.Revit.Sdk` writes to `bin/<Configuration>/`
  directly when the configuration name carries the version, so the sample's
  `bin/{configuration}/{tfm}/` would not resolve here.
- `configuration` is `Debug.R{rv}` with a **dot**, matching `<Configurations>` in
  `sRvt.Addin.csproj`. The harness sample uses a space (`Debug R{rv}`); both are legal, and
  the value simply has to match the project.
- There is **no `testRunner` key**. This repository's suite is headless and Revit-free, so
  `dotnet test` is already the right command and routing it through the harness would add a layer
  without adding anything.

### The freshness canary

Also copy the harness's `templates\HotReload.targets` to `build\HotReload.targets` in this
repository. `sRvt.Addin.csproj` imports it **only if it exists**, so it is another opt-in
file, gitignored for the same reason as the config.

Without it `reload-run` exits **6** — not because anything is broken, but because the harness cannot
prove the assembly it just ran was the one it just built, and it refuses to report a green result it
cannot vouch for. With it, every run ends in `Canary OK` and a matching stamp.

The cost, and the reason it is not committed: the stamp changes on every build, which invalidates the
compiler's up-to-date check, so **every build recompiles**. That is the right trade for a hot-reload
loop and the wrong one for CI.

## The loop

```
rvtharness status                  # discovery + shim freshness; always safe to run
rvtharness reload-run serialize    # build, hot-load, execute — the main command
```

`serialize` runs `SerializeHeadlessCommand`, which captures the active family document with no
dialogs and writes:

| Path | Contents |
|---|---|
| `%LOCALAPPDATA%\sRvt\<familyName>.family.json` | the canonical capture |
| `%LOCALAPPDATA%\sRvt\<familyName>.report.txt` | the run report |
| `%LOCALAPPDATA%\sRvt\last-run.report.txt` | the same report, at a fixed path |

Set `REVITFAMILY_OUTPUT` to send the JSON somewhere else. The report still lands at
`last-run.report.txt` regardless — a fixed location so the result can be read without parsing it out
of the command's output. It is a file rather than a returned message because
`ExternalCommand.ErrorMessage` truncates at 1023 characters and Revit only surfaces it on failure,
and the report's most useful section is at the end.

> `%LOCALAPPDATA%` and not `%TEMP%`, deliberately. Revit redirects its process TEMP to a
> per-session GUID folder — measured at `%LOCALAPPDATA%\Temp\7a0b8d38-…\` — so anything written
> through `Path.GetTempPath()` lands somewhere that changes every session and cannot be predicted
> from outside the process. A fixed report path that nobody can find is not a fixed report path.

`serialize-ui` runs the ribbon command instead, dialogs and all. Useful for checking the human path;
useless for unattended iteration, since it blocks on a save dialog.

### Capturing every element

`sRvt.Addin.Dev.WideCaptureCommand` captures the active project twice with `ScopeManifest.LoadWide()`, then
200 of the elements once more by a selection, and compares. Add it to `commands` in `hotreload.json` in the
same shape as `serialize`. It writes to `%LOCALAPPDATA%\sRvt\wide`; read `project-capture.txt` there. Besides
the verdict it has the time of each area, the slowest classes and members, nodes, shapes, file size and memory. The
time of a member is that of its own call, without the members then read from its result.

**Close the harness's gate first.** The harness calls `Execute` itself, so `[Transaction(ReadOnly)]` does
nothing there. This command and `ProjectCaptureCommand` have the harness's `[HarnessQuery]` marker instead,
which it finds by name:

| Gate | What happens |
|---|---|
| closed | the command runs in a transaction that is always rolled back, and cannot start one of its own |
| open | no protection. `WideCaptureCommand` refuses to run; `ProjectCaptureCommand` runs |

Both refuse a document with unsaved changes, because `IsModified` could not then show that the capture changed
something. Not yet known: whether `IsModified` shows a change while that transaction is still open.

The two files are compared as they are read, whatever their size, and the first difference is reported with its
path. The single elements are compared whatever the size too. Two steps need whole files in memory: reading the
first file back, and, when the files differ, reading both to list the differences by member.

A check that throws, for example because a file is too large or is not valid JSON, is a `check failed : FAIL` line
with the reason. The report is then `FAIL`, and the results of the other checks stay. If the first file cannot be
read back, no sRvt tool can read it.

Each capture may take `CaptureLimit.ForElements` of the document's element count, types included: 15 minutes plus
0.1 second for each element, at most 4 hours, rounded up to a whole minute. That whole number is what is enforced
and what every message says. A model of 28,551 elements gets 63 minutes, against an estimate of 22. The Capture Document button uses the same rule, says the limit in its notice, in the report and in
the message when it is passed, and shows no progress and offers no cancel while Revit is read. One that takes
longer is dropped and no other is started. The report is then `FAIL`, with the times so far and the number of elements left. The limit is checked
between members, so one slow call into Revit can pass it.

**The CLI stops waiting before the command ends.** `reload-run` waits 120 seconds by default and never more than
10 minutes, whatever `--timeout` says. It then reports a timeout and may blame a dialog, while the command goes on
in Revit. Do not retry: wait until `project-capture.txt` is written, which is the last thing the command does, and
check that its time is after the start of your run. A report that says `ABORTED` or `timed out` also names the JSON
files that are left from an earlier run.

Timings by command: `wide-capture` and `project-capture` record the areas (`time by area`), the slowest classes and members
and the counts of elements read. They do not time the geometry stage by stage, because that wraps every edge and every
create in a clock reading. Only `capture-profile` (and `capture-profile-repeats`) switch that on, with
`CaptureTimings.StageGeometry`, and only for the first pass of the sample.

In a profile the report also has a section `time in geometry by stage`, after `time by area`. Each stage has its own time: when
one stage runs inside another, its time counts only for the inner one. So the stages add up, and `other` is the
rest of the geometry area. The loop over the collector has a stage of its own, `capture: collector, selection and waits`, and
each element read has `element (rest)`, so `other` is only what lies outside both. `Solid.Volume (once per solid)` and
`Solid.SurfaceArea (once per solid)` are Revit computing them: each is asked once per solid of a shape and kept for
the read, the summary and the rebuild test. The summary is split into `summary: bounding box`,
`summary: Solid.ComputeCentroid`, `summary: surface type of each face` (only for a solid whose edges could not be read;
otherwise the read names them) and `summary (rest)`. A shape whose earlier test stands takes that shape's summary
and computes none. Under the stages are counts (shapes, solids,
faces, reused tests, solids that needed triangles), the slowest classes, and the 10 slowest single elements. Those
are named only by class, so the report can go into a public issue. A capture that hits the time limit prints the
stages it got through.

### Timing how a capture is saved

`sRvt.Addin.Dev.PackageCheckCommand` (`package-check`) captures every element by the steps of the button, with its
dialogs answered, saves a package, validates it, and times each step. `PackageFileCheckCommand` (`package-file`) times
the saving alone, from the last file of `wide-capture`, in about a minute. Both write
`%LOCALAPPDATA%\sRvt\package\package-check.txt`. Close the gate first, as for `wide-capture`.

### Profiling a capture

`sRvt.Addin.Dev.WideCaptureCommand` (`wide-capture`) captures without the rebuild test, as the button does by default;
`WideCaptureTestedCommand` is the same with the test on.

`sRvt.Addin.Dev.CaptureProfileCommand` measures where the time goes in a capture of every element, using a sample, in a
few minutes. It writes no capture. Add it to `commands` in `hotreload.json` as `capture-profile`, in the same shape as
`serialize`. Close the gate, open the project, and run:

```
rvtharness reload-run capture-profile --timeout 600
```

It writes `%LOCALAPPDATA%\sRvt\wide\capture-profile.txt`. The steps:

1. The sample is one element in every N, by ascending id, types included. N is the smallest step that keeps the
   sample at 1,500 elements or fewer. The `sample` line gives N.
2. The first pass is the real capture with `ScopeManifest.LoadWide()`. A selection narrows it to the sample, and the
   rebuild test is on (`ScopeManifest.TestRebuild`), though a capture by the button has it off. It reports areas, geometry stages, the slowest 25 classes and the slowest 40 members.
3. The second pass reads the geometry of the same elements again, with a new reader and
   `GeometryReadOptions.TestRebuild = false`, as a capture has by default. Comparing the two passes shows what the
   rebuild test costs. Its `profile: collector and the sample (not reading)` stage is going through every element
   of the document to find the sample.

How to read it:

- The `ESTIMATE` lines multiply the time of the sampled elements by N. They are not a measurement. One rare,
  slow element in the sample counts N times, and one missed counts not at all. Work beside the estimate from the
  slowest classes and elements. `rest of the first pass` is not multiplied: categories, collecting and coverage
  already go over the whole document.
- The first pass still enumerates every element to apply the selection, and builds coverage for all of them.
  Those costs are in `other` and in `stubs, coverage and types`, and they do not shrink with the sample.
- A stage with a high `x` and low ms costs little per call. A few slow calls show up in the slowest elements.
- Each geometry stage table is followed by two binder blocks, one for `reading: check the record suffices` and one
  for `rebuild test`: objects asked for and how they ended (proven, unproven, failed), nested objects made along the
  way, factories called and rejected, read-backs per object, and read-backs left out because a bool property
  contradicted the record. `rebuild creates served by the object reading made` counts the curves and surfaces the
  rebuild test took from the reading instead of creating them again.
- `first-chance exceptions by stage and type` counts every exception thrown on Revit's thread while the first and
  second passes run, by the innermost geometry stage open and the exception's type name. An exception costs far
  more inside Revit than outside, so a stage with many is worth a look even when it is caught.
- `document` must say `not modified`. Otherwise the result is `FAIL`, as it is when a pass passes its limit of
  10 minutes (`CaptureProfile.Limit`). The CLI stops waiting before the command ends, as for `wide-capture`: check
  that the `started` time is yours.

`sRvt.Addin.Dev.CaptureProfileCheckRepeatsCommand` (as `capture-profile-repeats`) adds a fourth pass. It reads the
geometry of every element with shapes twice, once plainly and once with `GeometryReadOptions.RecogniseRepeats`, with
no rebuild test, and compares the nodes, shapes and problems as text. The two reading times are the readers alone;
`writing both as text to compare them` is the check's own cost, kept out of both. `nodes differ` and `shapes differ` must both
be 0, or the result is `FAIL`. It reads the whole model, so give it the time of a capture without the rebuild test.
`RecogniseRepeats` stays off by default until this has passed on real models: see its remarks for why it cannot be
proven safe.

### Checking Compose

`sRvt.Addin.Dev.ComposeCheckCommand` composes the levels, level types, text note types, line styles and
line patterns of a capture into new documents, which it closes without saving: once, again with the
returned remap, the levels alone with what they refer to, with one planted failure of each
kind, and all or nothing. Add it to `commands` in `hotreload.json` in the same shape as `serialize`. It reads:

| Variable | Meaning | Without it |
|---|---|---|
| `SRVT_COMPOSE_SOURCE` | a project capture with at least two levels the new document lacks | the active project is captured, without geometry |
| `SRVT_COMPOSE_REPORT` | where the report goes | `%LOCALAPPDATA%\sRvt\compose-check.txt` |

Revit sees a variable only if it was set before Revit started. The report's first line starts with
`PASS` or `FAIL`, says how many of each kind were created, and counts the differences and unmet
references. Those are listed and do not fail the check, except in the values it reads directly: a
level's name, elevation and type, the writable parameters of a level type or text note type, a line
style's weight, colour and pattern, and a line pattern's segments.

A kind that the source has but the check could not prove is a `FAIL`, marked `not proven`. Either none
was created, because the new document has them all already (use a capture with line styles of its own),
or no value had to change, so a setter that does nothing would not show. To avoid the second, the check
first gives the type it will duplicate other values. A kind that the source lacks is only named. Objects
of one kind that share a name are listed as a `limit` and do not count as proof: Revit may refuse a name
that is in use.

The command itself always succeeds, because Revit shows a failed command's message in a dialog. The first line ends with the time the check started: if it is not
the time of your run, the report could not be written and this is an older one.

## What cannot hot-reload

Command bodies always can. **Ribbon setup cannot** — `sRvtApplication.OnStartup` runs once
during Revit startup, so changing the panel, the buttons or anything else in `IExternalApplication`
needs a genuine restart. Same for the `.addin` manifest and the shim itself. In practice this is
rarely a constraint: the interesting code is in the commands.

The harness verifies freshness with a build-stamp canary. If a run exits 6, it did **not** execute
the build you just made and the result is void — rebuild and rerun rather than believing it.

## Freezing the session

Revit 2024 loads every installed add-in into one net48 AppDomain. On this ecosystem's machines that
is around nine of them, several sharing assemblies with each other.

That matters here more than it usually would, because **`sRvt.Model` is not strong-named**. An
unsigned assembly is identified by simple name alone — version and path are ignored — so if another
deployed add-in ships its own copy of `sRvt.Model.dll`, whichever loads first serves them all,
and this repository's add-in may silently run someone else's build.

Before an iteration session, move unrelated `.addin` manifests into
`%APPDATA%\Autodesk\Revit\Addins\<version>\_inactive\` so only the harness shim, the test listener and
this repository's own add-in load. Move them back when you are done. Full procedure, including which
manifests must never be stashed, is in the `rvtharness` skill.

Freezing makes the session deterministic; it does not make the underlying condition go away.
`SerializeHeadlessCommand`'s report ends with the folder and version each shared assembly actually
loaded from, which is how you confirm the freeze worked — and how you would find out on a machine you
do not control.

### A harness run is only *sometimes* evidence about the deployment

This one is genuinely counter-intuitive, and getting it wrong is easy — the two cases produce reports
that are identical apart from a directory path.

The harness's resolve handler only answers for an assembly the AppDomain has **not already loaded**.
So:

| Session state | What `reload-run` reports | Worth |
|---|---|---|
| Nothing has touched the shared assemblies yet | the harness's own **temp copies** | tests your fresh build; says **nothing** about the deployment |
| The ribbon command has run at least once | the **deployed copies**, already resident | real evidence about what Revit binds |

Both were measured on Revit 2024 within an hour. In the first case every assembly reported
`…\RvtDevHarness\run-584f87ea`; in the second, `sRfa.Model` and friends reported
`…\Addins\2024\sRfa.Addin` while only the add-in itself sat in temp.

**So the protocol for a deployment check is: after starting Revit, press Capture Document (with a
family open) on the ribbon BEFORE any `reload-run`.** That makes the manifest-loaded add-in resolve the shared assemblies
from its own folder; they then stay loaded, and every later `reload-run` reports them. Skipping the
step does not produce a wrong answer — it produces a *different question's* answer, which is worse.

**The order is not a suggestion, and it cannot be corrected mid-session.** net48 never unloads, so
once the harness has supplied those assemblies they stay bound for the life of the process — pressing
the ribbon button afterwards does *not* displace them. Measured: a session where `reload-run` ran
first kept reporting `…\RvtDevHarness\run-584f87ea` even after the ribbon command had run. Getting a
deployment reading out of such a session takes a Revit restart, not another click.

The report distinguishes the two explicitly and says outright when a run does not describe the
deployment. Two traps are baked into that check, both found the hard way:

- Comparing a shared assembly's folder against **the running add-in's** folder is wrong under the
  harness, where the latter is always a temp directory. That version cried wolf on every run.
- Testing equality with the **current** run's temp folder is also wrong. net48 cannot unload, so
  whichever harness run first supplied an assembly keeps serving it from *that* run's folder for the
  rest of the session — measured, the add-in was in `run-d8628003` while its dependencies were still
  in `run-584f87ea`. The check tests membership of the harness's temp **root** instead.
