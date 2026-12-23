# sRvt

sRvt turns a Revit document into plain, deterministic JSON that other programs can read without
Revit, and is being built to compose objects back into a document from that JSON.

It is a library first. The Revit add-in and the `srvt` command line are thin layers over it. The
project was called sRfa, and the GitHub repository still is.

**Two capabilities:**

| | What it does | Status |
|---|---|---|
| **Serialize** | Read a live document into a capture file | Families: working. Projects: settings, object styles, line styles, text styles, materials, filters, levels and geometry. Views are next. |
| **Compose** | Create chosen objects in a document from a capture | Recorded geometry can be rebuilt with `sRvt.Geometry`. `sRvt.Compose` plans and reports on the rest, and `sRvt.Compose.Revit` carries it out, for levels first. That part has not been run in Revit yet, and no button uses it. The design is in [RECONSTRUCTION-PLAN.md](docs/RECONSTRUCTION-PLAN.md) and [issue 21](https://github.com/chartreuseUNICORN/sRfa/issues/21). |

Capturing the same unchanged document twice gives the same bytes, apart from the capture time.
That makes a capture safe to commit, compare and review as text. Comparing project captures is left
to the applications that use sRvt.

## What is in the repository

| Project | Needs Revit | Purpose |
|---|---|---|
| `source/sRvt.Model` | no | The file format: types, canonical JSON reader and writer, validation |
| `source/sRvt.Compare` | no | Comparison of two family files |
| `source/sRvt.Compose` | no | Planning, ordering and reporting for Compose |
| `source/sRvt.Index` | no | A SQLite index of a project capture, for browsing and queries. Not for use inside Revit |
| `source/sRvt.Cli` | no | The `srvt` command line |
| `source/sRvt.Explorer.Core` | no | What the explorers share: reading a capture for browsing. Only they reference it |
| `source/sRvt.Explorer.Desktop` | no | A Windows application to look through a project capture |
| `source/sRvt.Explorer.Terminal` | no | The same in a terminal |
| `source/sRvt.Explorer` | no | The page of the explorer, and a local server to work on it and test it |
| `source/sRvt.Reflection` | no | Reads an object graph by reflection; contains vendored [LookupEngine](https://github.com/lookup-foundation/LookupEngine) code |
| `source/sRvt.Capture` | yes | Reads a family document |
| `source/sRvt.Capture.Project` | yes | Reads a project document, guided by `ScopeManifest.json` |
| `source/sRvt.Geometry` | yes | Reads Revit geometry as exact boundary representations, and rebuilds it |
| `source/sRvt.Compose.Revit` | yes | Carries out Compose in an open document; not yet run in Revit |
| `source/sRvt.Addin` | yes | The add-in, with a **Capture Document** button |

The projects that need Revit build for 2022 to 2026. Most live testing has been on Revit 2024.

## Build and test

You need Windows and the .NET SDK (developed with version 10). The Revit API reference assemblies come from
NuGet, so Revit itself is only needed to run the add-in.

```powershell
dotnet test tests/sRvt.Model.Tests/sRvt.Model.Tests.csproj
dotnet test tests/sRvt.Compare.Tests/sRvt.Compare.Tests.csproj
dotnet test tests/sRvt.Reflection.Tests/sRvt.Reflection.Tests.csproj
dotnet test tests/sRvt.Compose.Tests/sRvt.Compose.Tests.csproj
dotnet test tests/sRvt.Index.Tests/sRvt.Index.Tests.csproj
dotnet test tests/sRvt.Explorer.Tests/sRvt.Explorer.Tests.csproj
dotnet test tests/sRvt.NetFramework.Tests/sRvt.NetFramework.Tests.csproj
```

> **A Debug build of the add-in installs it.** Building `sRvt.Addin`, or the whole solution, in
> Debug copies the add-in into `%APPDATA%\Autodesk\Revit\Addins\<year>`. Add
> `-p:SkipAddinDeploy=true` to build without installing.

To install the add-in for one Revit version, close Revit, then build that version:

```powershell
dotnet build source/sRvt.Addin/sRvt.Addin.csproj -c Debug.R24
```

## Use it

**In Revit.** Open a family or project and press **Capture Document**. A family gives
`<name>.family.json`. A project gives `<name>.project.zip`, a [package](docs/FORMAT.md#packages) with a part for each class, or
`<name>.project.json` if you choose the readable type in the save dialog.

For a project, a dialog first asks what to read (every element, project settings and types, chosen classes, or what a
`FilteredElementCollector` query selects), how much of each element and of the shapes to keep, and whether to remove client,
people, paths and location before the file is written. It starts with every element, full shapes and nothing
removed. A family has no such choice. Revit does not respond while
it reads, and reading every element stops after a time limit that the dialog names.

**Without sRvt.** A capture is JSON, in a ZIP or plain. [Reading a capture](docs/READING.md) has examples in Python, and
[the JSON Schema](docs/schema/project-capture.v1.schema.json) describes every property.

**Looking through a capture.** The explorer lists the objects of a project capture, searches them, and shows the
parameters, members, references and serialized shapes of each. It draws nothing, and nothing leaves the computer:

```powershell
dotnet run --project source/sRvt.Explorer.Desktop -c Release -- model.project.zip
```

[EXPLORER.md](docs/EXPLORER.md) has the details, and how to make a single program that needs no .NET.

**From the command line.** Run these from the repository root:

```powershell
dotnet run --project source/sRvt.Cli -- show model.project.json
dotnet run --project source/sRvt.Cli -- validate model.project.json
dotnet run --project source/sRvt.Cli -- coverage model.project.json
dotnet run --project source/sRvt.Cli -- redact model.project.json -o model.redacted.json
dotnet run --project source/sRvt.Cli -- convert model.project.zip -o model.project.json
dotnet run --project source/sRvt.Cli -- convert model.project.zip -o small.project.zip --geometry none
dotnet run --project source/sRvt.Cli -- query model.project.json --class WallType --param WALL_ATTR_WIDTH_PARAM=0.5..1
dotnet run --project source/sRvt.Cli -- diff before.family.json after.family.json
dotnet run --project source/sRvt.Cli -- migrate old.famref.json -o new.family.json
```

**From code.** No package is published on nuget.org. Reference the projects, or run
`dotnet pack -c Release -o artifacts` on a library project and use that folder as a package source.

```csharp
using sRvt;

DocumentCapture capture = DocumentCaptureFile.Read("model.project.json");

foreach (string problem in DocumentCaptureValidator.Validate(capture))
    Console.WriteLine(problem);

foreach (var (key, node) in capture.Nodes.Where(n => n.Value.Class == "Autodesk.Revit.DB.Material"))
    Console.WriteLine($"{key}: {node.Name}");
```

A large capture takes seconds to load. `sRvt.Index` answers questions about it from a SQLite file that is
made once; see [docs/INDEX.md](docs/INDEX.md).

**Inside Revit 2022 to 2024**, add-ins share one process, and another add-in can supply the wrong copies of
what `System.Text.Json` needs. Pin them to your own folder before any other use of sRvt:

```csharp
JsonDependencies.PinTo(Path.GetDirectoryName(typeof(MyApplication).Assembly.Location)!);
```

This adds a handler for the whole process, so the library never does it by itself. It answers only code
in your folder, so other add-ins keep their own copies. On .NET 8 it does nothing. Two cases stay exposed:
another add-in's `sRvt.Model` was loaded first and is used instead of yours, or your own code uses
`System.Text.Json` directly, in exactly the version another add-in uses. Then one of you can get the
other's copy. The reverse of the first case also exists: an add-in that gets your `sRvt.Model` can read and
write with it, but cannot pass it a `JsonObject` of its own `System.Text.Json` version.

With Nice3point.Revit.Toolkit, call it before `OnStartup`, for example in a static constructor:
the toolkit removes handlers that were added inside `OnStartup`.

Before you share a capture, read it: it can hold client names, addresses and file paths from the
model. Removing them in the dialog or with `srvt redact` covers known fields only:
[REDACTION.md](docs/REDACTION.md) says what stays.

## Documentation

- [CONTRIBUTING.md](CONTRIBUTING.md): how to make a change
- [AGENTS.md](AGENTS.md): instructions for coding agents
- [Lessons learned](docs/LESSONS-LEARNED.md): mistakes already made here, and how to avoid them
- [Reading a capture](docs/READING.md) without sRvt, its [JSON Schema](docs/schema/project-capture.v1.schema.json),
  and the [rules of the format](docs/FORMAT.md)
- [Index](docs/INDEX.md): queries on a project capture
- [Explorer](docs/EXPLORER.md): looking through a project capture without Revit
- [Licensing](docs/LICENSING.md): this project's licence and what Autodesk's terms say
- [Vision](docs/VISION.md), [project capture plan](docs/PROJECT-CAPTURE-PLAN.md),
  [geometry plan](docs/GEOMETRY-PLAN.md) and [in-Revit development loop](docs/DEVLOOP.md). Some plan documents are older than the current
  scope. Where they plan a project diff inside sRvt, this README is right.
- [Open issues](https://github.com/chartreuseUNICORN/sRfa/issues): the planned work

## Licence

[MIT](LICENSE). Third-party code keeps its own notices, listed in [Licensing](docs/LICENSING.md).
Revit is a trademark of Autodesk, Inc. This project is not affiliated with or endorsed by Autodesk.
