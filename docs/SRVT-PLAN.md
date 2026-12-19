# Document-agnostic add-in, and the rename to sRvt

**Status: approved (2026-12-17).** Nothing here is implemented yet.

The project started as a family serializer, so the add-in and part of the CLI assume a family
document. With project capture (PROJECT-CAPTURE-PLAN.md) the tool now covers any Revit document,
so two things follow: the commands should work on whatever document is open, and the name should
stop saying "family". This file plans both and proposes when each lands.

## Part 1 — commands that work on any document

### Where the family assumption lives today

| Surface | Today | Family assumption |
|---|---|---|
| Ribbon "Serialize Family" (`Commands/SerializeFamilyCommand.cs`) | writes `<name>.family.json` | refuses non-family documents at line 51 |
| Ribbon "Create From Serialized" (`Commands/CreateSerializedFamilyCommand.cs`) | reads a file, then says "not implemented" | wording and reader are family-only |
| Ribbon panel (`sRfaApplication.cs`) | panel "sRfa" with the two buttons | button names say "Family" |
| `FamilyDocumentReader` (`sRfa.Capture`) | the typed family reader | throws unless `IsFamilyDocument`; correct for what it is, stays family-only |
| Dev `ProjectCaptureCommand` | double project capture | refuses family documents |
| Dev `WideCaptureCommand` | the same for every element, see [DEVLOOP.md](DEVLOOP.md) | refuses family documents |
| CLI `show`, `validate` | detect the file kind by the top-level `kind` key | already agnostic |
| CLI `diff`, `migrate` | family files only | refuse project captures |

### Design

The document decides the path; the user sees one set of commands.

1. **One "Capture Document" button** replaces "Serialize Family". It dispatches on
   `doc.IsFamilyDocument`:
   - family → the typed `FamilyDocumentReader`, writing `<name>.family.json` exactly as today
     (byte-identical output; the family goldens are the check);
   - project → `ProjectCapture.Run`, writing `<name>.project.json` (a `DocumentCapture` with
     `kind: "project"`).
   The file kind stays self-describing through `kind`, so the extension is a convenience, not a
   contract.
2. **A shared runner** in the add-in (`CaptureRunner`, the analog of today's `SerializeRunner`)
   owns the save dialog, the output path and the report dialog for both paths, so the two
   commands' UI code does not fork.
3. **"Create From Serialized"** stays family-only (rebuilding a project is out of scope). It gets
   an availability class so the button greys out when a project is active, and its text stops
   implying it can take a project capture. Its general, reflection-driven successor, which handles
   any document and dependent components, is designed in RECONSTRUCTION-PLAN.md.
4. **CLI.** `show` and `validate` need nothing. `diff` on two project captures arrives with step 8
   (graph diff) of the project plan; until then it keeps its clear refusal. `migrate` has nothing to
   migrate for captures (schema 1) and keeps refusing them.
5. **Step 9 convergence.** When the generic engine matches the typed family reader fact for fact,
   the family branch of the dispatch can switch engines with no UI change.

### Steps

- **A1. Shared runner and dispatch.** Add `CaptureRunner`; route the family path through it
  unchanged. *Verify:* builds on all ten configs; serializing the golden family produces a file
  byte-identical to the committed golden.
- **A2. Project branch and button rename.** "Capture Document" on a project writes
  `<name>.project.json`. *Verify:* run on Snowdon Towers via the harness; `srfa validate` exits 0;
  a family document still produces the golden bytes.
- **A3. Availability for Create From Serialized** and wording fixes. *Verify:* builds; manual check
  that the button greys out in a project (manual-verification list for you).

**When:** after the step 3 fixes land and before step 4, because it only needs step 3's
`ProjectCapture.Run`, and every later step is easier to test from a real button. About half a day
of agent work.

## Part 2 — renaming sRfa to sRvt

### What the rename touches

- **Code:** 13 projects; assembly names and root namespaces `sRfa.*` → `sRvt.*`; the CLI
  executable `srfa` → `srvt`; NuGet ids `sRfa.Model`, `sRfa.Compare`, `sRfa.Capture` and the local
  feed key `srfa-local`; `Directory.Build.props` product, company and repository URL; dialog titles
  and the ribbon panel name; `sRfa.sln` → `sRvt.sln`.
- **Revit manifest:** `sRfa.Addin.addin` (name, assembly path, VendorId) and the add-in folder
  `%APPDATA%\Autodesk\Revit\Addins\<year>\sRfa.Addin\`.
- **Disk paths:** dev reports under `%LOCALAPPDATA%\sRfa\`.
- **Tests:** three test projects; type-name assertions (e.g. `ObjectWalkerRegressionTests`);
  `CliTests` loads the `srfa` assembly by name.
- **Docs and tooling:** docs/*.md, the gitignored `hotreload.json` and `build/HotReload.targets`,
  the RvtDevHarness bridge configuration that points at sRfa paths, and project memory notes.
- **Outside the repo:** the GitHub repository name (`chartreuseUNICORN/sRfa`) and the local folder
  `…\vibe-coding\sRfa`.

### What must not change

- **Wire formats.** `kind: "project"`, the family schema, and the `.family.json` / `.famref.json`
  extensions carry no brand and are present in existing files. They stay.
- **Committed test data.** Fixtures embed old paths such as `\sRfa\res\` in `sourcePath`. They are
  recorded facts about where a file was captured and stay as they are; tests that compare them must
  not depend on the brand.
- **The add-in ClientId** (`9fe68497-…`). Keep it, so Revit sees the same add-in under its new name.
  The deploy step then has to remove the old `sRfa.Addin.addin` and `sRfa.Addin\` folder, or Revit
  finds two manifests with the same ClientId and reports a duplicate instead of loading both.

### Approach

One mechanical PR, no behaviour change, done by script, not by hand:

- **R1. Repo-internal rename.** `git mv` projects and folders; replace `sRfa` → `sRvt` and
  `srfa` → `srvt` in code, csproj, sln and docs with an explicit exclusion list (test fixtures,
  `THIRD-PARTY.md` upstream text, historical notes in docs that quote old output). *Verify:* all ten
  configs build at 0 warnings; every suite passes with the same counts as before; the family
  goldens are byte-identical; `git grep -i srfa` lists only the excluded files.
- **R2. Deploy migration.** The deploy target removes the old manifest and folder for each year
  before copying the new ones. *Verify:* a deploying build on a machine with the old add-in leaves
  exactly one manifest per year (checked by listing the Addins folders).
- **R3. Outside the repo,** done by you or with your go-ahead: rename the GitHub repository
  (GitHub redirects the old URL), rename the local folder, and update the RvtDevHarness bridge
  config and project memory. *Verify:* `git remote -v` points at the new name and a harness
  `harness_status` call succeeds.

### When

**Recommended: right after PR 9 merges, before step 4 starts.** Reasons:

- A rename on top of an open PR conflicts with every in-flight file; after the merge there is
  nothing in flight.
- Every step after 3 adds code with the old name, so the rename only gets bigger the longer it
  waits.
- The document-agnostic commands (Part 1) can land in the same window, so the first release under
  the new name already has the "Capture Document" button.

Order: the step 3 fixes, then Part 1 (A1–A3) on the old name, both in PR 9; merge PR 9; then
R1–R2 as one PR; then R3; then step 4 under the new name.
