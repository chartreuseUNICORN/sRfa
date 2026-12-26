# Instructions for coding agents

sRvt serializes Revit documents to deterministic JSON (**Serialize**) and will compose objects from it
(**Compose**). [README.md](README.md) has the layout, and [CONTRIBUTING.md](CONTRIBUTING.md) has the
rules of the format. Both apply to you. Read the entry in
[docs/LESSONS-LEARNED.md](docs/LESSONS-LEARNED.md) for the area you are about to touch.

## Commands

```powershell
dotnet test tests/sRvt.Model.Tests/sRvt.Model.Tests.csproj
dotnet test tests/sRvt.Compare.Tests/sRvt.Compare.Tests.csproj
dotnet test tests/sRvt.Reflection.Tests/sRvt.Reflection.Tests.csproj
dotnet test tests/sRvt.Compose.Tests/sRvt.Compose.Tests.csproj
dotnet test tests/sRvt.Index.Tests/sRvt.Index.Tests.csproj
dotnet test tests/sRvt.Explorer.Tests/sRvt.Explorer.Tests.csproj
dotnet test tests/sRvt.NetFramework.Tests/sRvt.NetFramework.Tests.csproj
dotnet build source/sRvt.Addin/sRvt.Addin.csproj -c Debug.R24 -p:SkipAddinDeploy=true
dotnet build source/sRvt.Addin/sRvt.Addin.csproj -c Debug.R27 -p:SkipAddinDeploy=true
```

**Do not build `sRvt.sln` or `sRvt.Addin` in Debug without `-p:SkipAddinDeploy=true`**, unless you mean
to replace the add-in in the user's Revit. Someone may be testing in it.

## Scope

- In: capture, the file format, validation, composing objects, and an application to browse captured files (`sRvt.Explorer.*`).
- Out: a diff of project captures, other viewers and reports. Applications build those on sRvt.
- `sRvt.Compare` handles family files only. Do not extend it to projects.

## Working rules

- **Read before you edit**, and find one existing example of what you are about to write.
- **Do not write Revit API calls from memory.** Check the signature for each supported year. Mark what
  you could not check as "unverified".
- **Avoid `is SomeRevitType` branches.** Use the generic walker, a descriptor, or a data file.
- **Write Revit enum names with `EnumNames.Canonical`**, never `ToString`.
- **A new property of a project capture** also goes into `docs/schema/project-capture.v2.schema.json`, with what
  it means, its unit and what its absence means. A test compares the two. Rules go in [docs/FORMAT.md](docs/FORMAT.md),
  and not in both.
- **Do not add packages** to `sRvt.Model`, `sRvt.Compare` or `sRvt.Reflection`.
- **Do not reference `sRvt.Index` from anything that ships in the add-in.** It brings a native SQLite library.
- **The explorer is an application of its own,** in `sRvt.Explorer.*`. Nothing else references those projects, and they use only the
  public API of the libraries. What the desktop and terminal share goes into `sRvt.Explorer.Core`, without an interface.
- **A key, command, setting or color of an explorer** goes into `source/sRvt.Explorer.Core/contributions`, never into the
  code. See [docs/EXPLORER.md](docs/EXPLORER.md#adding-to-them).
- **Do not decompile Autodesk software.** See [docs/LICENSING.md](docs/LICENSING.md).
- **Keep private data out of commits, issues and pull requests.** The repository is public, and
  captures hold client names and paths.
- Commit only when asked, on a branch named after the work. Stage files by name.

## Working beside other agents

- Give each agent its own git worktree and branch, and a list of files it owns.
- The stash is shared between worktrees. Do not use `git stash`.
- Only one agent at a time may use Revit or install the add-in.
- Check another agent's result yourself. Run its tests and read its diff.

## Done means

1. It builds and the relevant tests pass.
2. A new test fails without the change.
3. You ran the real behaviour, or you said plainly what nobody has run. Headless tests do not cover
   the Revit projects.

When something surprises you, add it to [docs/LESSONS-LEARNED.md](docs/LESSONS-LEARNED.md).

## More to read

- [docs/REVIT-VERSIONS.md](docs/REVIT-VERSIONS.md): what each Revit release needs, and how to add one
- [docs/DEVLOOP.md](docs/DEVLOOP.md): run changed code inside Revit, using
  [RvtDevHarness](https://github.com/chartreuseUNICORN/RvtDevHarness)
- [docs/PARITY.md](docs/PARITY.md): which family data the creation APIs need
- [Revit API documentation](https://www.revitapidocs.com/)
- [RevitLookup](https://github.com/lookup-foundation/RevitLookup): how others read the same objects
- [Claude Code best practices](https://code.claude.com/docs/en/best-practices) and the
  [AGENTS.md convention](https://agents.md/)
