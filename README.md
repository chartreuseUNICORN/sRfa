# sRvt

sRvt reads a Revit document through the API and writes it as canonical JSON: elements, types, settings, parameters,
references and exact B-rep geometry. Reading the file back needs neither Revit nor sRvt.

It is a set of .NET libraries. The Revit add-in, the `srvt` command line and the explorers are built on them.

| | Status |
|---|---|
| Capture a project | Works. Reads every element, or a chosen part of the model |
| Capture a family | Works |
| Rebuild geometry in Revit | Works from code, with `sRvt.Geometry` |
| Create elements from a capture | In progress. Levels, level types, text note types, line styles and line patterns have been created in Revit 2024; parameter filters have not been tried ([issue 21](https://github.com/chartreuseUNICORN/sRvt/issues/21)) |

The Revit projects build for 2022 to 2026. Most testing in Revit has been on 2024.

The project was called sRfa until December 2026. If you depend on it under that name, see [Moving from sRfa](docs/MOVING-FROM-SRFA.md).

## What a capture looks like

One wall, from a test file:

```json
"Autodesk.Revit.DB.Wall": {
  "11111111-2222-4333-8444-555555555555-00000001": {
    "category": "OST_Walls",
    "members": {
      "Geometry": "0f0e0d0c0b0a09080706050403020100ffeeddccbbaa99887766554433221100",
      "LevelId": "11111111-2222-4333-8444-555555555555-00000002",
      "Location": { "kind": "denied", "reason": "disabled" }
    },
    "name": "Frozen wall",
    "parameters": [["WALL_USER_HEIGHT_PARAM", 9.8425196850393704, "3000 mm"]]
  }
}
```

- Elements are keyed by `UniqueId`, in one table per class. References are keys too.
- Each shape is stored once, under its hash, however many elements use it.
- Numbers are in Revit's internal units, so lengths are in feet.
- What could not be read is recorded with a reason, as `Location` is here. `coverage` lists what the capture leaves out.
- Keys are sorted, and each element is on one line of the file, so `diff` and `grep` work on it.

Two captures of an unchanged model in one Revit session are identical except for the time. Between sessions, Revit can return
some curve loops and triangles in another order ([issue 43](https://github.com/chartreuseUNICORN/sRvt/issues/43)).

[FORMAT.md](docs/FORMAT.md) has the rules, and [READING.md](docs/READING.md) shows how to read a capture in Python.

## Capture from Revit

Close Revit, then build the add-in for your version. A Debug build also installs it, into `%APPDATA%\Autodesk\Revit\Addins\<year>`:

```powershell
dotnet build source/sRvt.Addin/sRvt.Addin.csproj -c Debug.R24
```

Open a project or family and press **Capture Document**. A family is written to `<name>.family.json`. For a project, a dialog asks:

- **What to read:** every element, project settings and types, chosen classes, or a `FilteredElementCollector` query. With the
  last two, the drill depth sets how far to follow references to types, levels, hosts and materials.
- **Details:** parameters, properties, and full, outline or no geometry.
- **Extras, off by default:** Revit's warnings, the elements each view shows, graphic overrides, and schedule text.
- **What to remove:** client, people, paths, location and similar fields.

The result is a `.project.zip` with one JSON file per class, or a single `.project.json`.

Revit does not respond during a capture. Shapes are written to a temporary file as they are read, which keeps memory down: a full
capture of a sample project in Revit 2024 took 7 minutes, peaked at about 0.9 GB of managed memory and gave 225 MB of JSON.

> **Read a capture before you share it.** It can hold client names, addresses and file paths. Removal covers known fields only;
> [REDACTION.md](docs/REDACTION.md) lists what stays.

## Create elements from a capture

Open a project, press **Create From Serialized** and choose a project capture. A tree lists what can be created, by class. Search it
by name or by the start of an element id, tick elements and press **Create**. The status table above says what has run in Revit.

- Selecting an element shows what it uses and what is not restored.
- An element that the project already has is left alone.
- What a ticked element uses is created only if you ask for it. Otherwise the report names what the project lacks.
- One Undo takes back the whole run.

Views, view templates and placed elements such as walls are not offered yet. In a family, the button only reads a family file.

## Browse a capture

There is a Windows explorer and a terminal one. Both search and follow references. The Windows one also draws geometry and a graph
of relations.

```powershell
dotnet run --project source/sRvt.Explorer.Desktop -c Release -- model.project.zip
dotnet run --project source/sRvt.Explorer.Terminal -c Release -- model.project.zip
```

[EXPLORER.md](docs/EXPLORER.md) has the keys and settings, and how to publish an `.exe` that needs no .NET installed.

## Command line

Run it with `dotnet run --project source/sRvt.Cli -- <command>`. `srvt help` lists every option.

| Command | |
|---|---|
| `show`, `validate` | Summarise or check a family file or project capture |
| `coverage` | List how much of each class a capture holds |
| `query` | Find nodes by class, category, name, parameter or member, using a SQLite index |
| `fetch` | Copy chosen nodes and what they depend on into a smaller capture |
| `convert`, `upgrade` | Change container, layout or geometry level; bring an old capture to the current schema |
| `redact` | Remove known private fields |
| `diff`, `migrate` | Compare two family files; convert an old one |

```powershell
dotnet run --project source/sRvt.Cli -- query model.project.zip --class WallType --param WALL_ATTR_WIDTH_PARAM=0.5..1
```

There is no diff for projects. That is left to applications that use sRvt.

## Use the libraries

Nothing is published on nuget.org. Reference the projects, or pack them into a local feed.

| Library | Target | Purpose |
|---|---|---|
| `sRvt.Model` | netstandard2.0 | The format: types, reader, writer, validation, redaction |
| `sRvt.Compare` | netstandard2.0 | Diff of two family files |
| `sRvt.Compose` | netstandard2.0 | Plans what to create from a capture, and in what order |
| `sRvt.Index` | net8.0 | SQLite index for queries. Do not load it in Revit |
| `sRvt.Reflection` | net48, net8.0 | Object walker, built on [LookupEngine](https://github.com/lookup-foundation/LookupEngine) |
| `sRvt.Capture` | per Revit year | Reads a family |
| `sRvt.Capture.Project` | per Revit year | Reads a project |
| `sRvt.Geometry` | per Revit year | Reads and rebuilds B-rep geometry |
| `sRvt.Compose.Revit` | per Revit year | Carries out a Compose plan |

```csharp
using sRvt;

DocumentCapture capture = DocumentCaptureFile.Read("model.project.zip");

foreach (var (key, node) in capture.Nodes.Where(n => n.Value.Class == "Autodesk.Revit.DB.Material"))
    Console.WriteLine($"{key}: {node.Name}");
```

[LIBRARIES.md](docs/LIBRARIES.md) covers what to set up first: project references with your own configuration names, packing, and
`System.Text.Json` conflicts between add-ins in Revit 2022 to 2024.

## Build and test

You need Windows and the .NET 10 SDK. The Revit API comes from NuGet, so Revit is only needed to run the add-in.

```powershell
dotnet test tests/sRvt.Model.Tests/sRvt.Model.Tests.csproj
dotnet test tests/sRvt.Compare.Tests/sRvt.Compare.Tests.csproj
dotnet test tests/sRvt.Reflection.Tests/sRvt.Reflection.Tests.csproj
dotnet test tests/sRvt.Compose.Tests/sRvt.Compose.Tests.csproj
dotnet test tests/sRvt.Index.Tests/sRvt.Index.Tests.csproj
dotnet test tests/sRvt.Explorer.Tests/sRvt.Explorer.Tests.csproj
dotnet test tests/sRvt.NetFramework.Tests/sRvt.NetFramework.Tests.csproj
```

Building `sRvt.sln` in Debug installs the add-in too. Add `-p:SkipAddinDeploy=true` to prevent that.

[CONTRIBUTING.md](CONTRIBUTING.md) says how to make a change, [DEVLOOP.md](docs/DEVLOOP.md) how to run it in Revit without a restart,
and [LESSONS-LEARNED.md](docs/LESSONS-LEARNED.md) what has gone wrong before. Coding agents start at [AGENTS.md](AGENTS.md).
Planned work is in the [issues](https://github.com/chartreuseUNICORN/sRvt/issues). Some of the plans in `docs` are out of date;
where they disagree with this page, this page is right.

## Licence

[MIT](LICENSE). Third-party notices are in [LICENSING.md](docs/LICENSING.md). Revit is a trademark of Autodesk, Inc., which is not
affiliated with this project and does not endorse it.
