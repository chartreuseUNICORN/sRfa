# Revit versions

What each Revit release needs, what has been checked, and how to add the next one. Checked in December 2026.

| Revit | Runtime | Our build | Compiles | Run in Revit |
|---|---|---|---|---|
| 2022, 2023 | .NET Framework 4.8 | `net48` | yes | no |
| 2024 | .NET Framework 4.8 | `net48` | yes | yes, where most testing is |
| 2025 | .NET 8, and .NET 10 from 2025.5 | `net8.0-windows` | yes | no |
| 2026 | .NET 8, and .NET 10 from 2026.5 | `net8.0-windows` | yes | no |
| 2027 | .NET 10 | `net10.0-windows` | yes | no |

One source builds them all. The configuration names the year, such as `Debug.R27`, and `Nice3point.Revit.Sdk` turns that into the
runtime, the Revit API package and symbols such as `REVIT2027_OR_GREATER`.

- **2025 and 2026 stay on `net8.0-windows`.** Autodesk says that add-ins for .NET 8 run on .NET 10 in most cases, and that the
  reverse does not work ([forum](https://forums.autodesk.com/t5/revit-api-forum/revit-2025-2026-migration-to-net-10-compatibility-and-deployment/td-p/14116833)).
  A `net10.0` build would not load in 2025.4 or 2026.4.
- **The shared libraries need no build for .NET 10.** `sRvt.Reflection` has `net48` and `net8.0`, and the others are
  `netstandard2.0`. The tests of Model, Compare, Compose and Reflection run on .NET 8 and .NET 10.

## What changed in 2027

Found by comparing the public names in the reference assemblies of 2022 to 2027, and from Autodesk's
[list of changes](https://rvtdocs.com/2027/whats-new/).

- **Nothing sRvt calls was removed.** The code compiles without a `#if` for 2027.
- **Every enum value with several names is pinned** in `EnumNames`, for all six releases.
- **Values renamed:** `Hosted` is `HOSTED`, `ANALYTICAL_HEAT_TRANSFER_COEFFICIENT` is `ANALYTICAL_THERMAL_TRANSMITTANCE`, and
  `ViewType.PresureLossReport` is `PressureLossReport`. See [below](#captures-of-another-release).
- **Values renumbered:** `gbXMLSpaceType` and `Mechanical.SpaceType` from 115 on. Compare them by name.
- **New members that do not always apply** have a check in `ScopeManifest.Wide.json`: `SpatialElementTag.LeaderStart`,
  `PropertyLine.GetBoundary` and `PropertyLine.GetPropertyTable`. Other new properties are read without any change.
- **`ElectricalSystem.VoltageDrop` is gone**, which the capture left out already.
- **Add-ins for all users** moved from `C:\ProgramData` to `C:\Program Files`. A Debug build installs for one user, in
  `%APPDATA%\Autodesk\Revit\Addins\2027`, which still works.

## Captures of another release

A capture has the names of the release that made it. Revit renamed 31 built-in parameters between 2022 and 2027, among them
`UNIFORMAT_CODE`, which is `ASSEMBLY_CODE` since 2026. `EnumNames.RenamedValues` lists them, with other enums.

- **Compose** finds a renamed category, parameter or enum value under either name. A reference to a renamed parameter *inside* a value,
  such as a filter's rule, is still reported as a difference when it is read back, although it was set.
- **A comparison** of captures of two releases should use the number in `types` for built-in parameters and categories, not the name.
  `sRvt.Compare` still reports a renamed `BuiltInId` as a change.

## Still to do

1. Run 2027: build with `-c Debug.R27`, start Revit, press **Capture Document** on a family and on a project, and read the report.
   Then the same for 2025.5 or 2026.5, and for 2022 and 2023.
2. Decide on isolation. From 2026, a manifest can give an add-in its own copies of its dependencies (`UseRevitContext`). sRvt does
   not ask for it, so it shares them with other add-ins. Changing that needs a test in Revit beside other add-ins.

## Add the next release

1. Raise `Nice3point.Revit.Sdk` in the five projects built per year, if the version in use does not know the release.
2. Add `Debug.R28` and `Release.R28` to `Configurations` in those projects, and to `sRvt.sln`.
3. Build it. Then compare the reference assemblies with the year before: enum values with several names, renamed values, and
   the members named in both scope manifests.
4. Add new names to `EnumNames`, and checks for members that do not always apply to `ScopeManifest.Wide.json`.
5. If the runtime is new, add it to `TargetFrameworks` of the tests.
