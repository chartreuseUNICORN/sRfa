# Moving from sRfa to sRvt

What a project that uses sRfa has to change. The names changed on 17 December 2026 (commit `a358057`), and the GitHub repository
after that.

## Names

| Was | Is now |
|---|---|
| `github.com/chartreuseUNICORN/sRfa` | `github.com/chartreuseUNICORN/sRvt` |
| Packages, projects and assemblies `sRfa.Model`, `sRfa.Compare`, `sRfa.Capture`, `sRfa.Reflection`, `sRfa.Capture.Project` | `sRvt.` and the same name |
| Namespaces `sRfa`, `sRfa.Serialization`, `sRfa.Compare` and so on | `sRvt`, `sRvt.Serialization`, `sRvt.Compare` |
| `sRfa.sln` | `sRvt.sln` |
| Command `srfa` | `srvt` |
| Package source `srfa-local` | `srvt-local` |
| `%APPDATA%\Autodesk\Revit\Addins\<year>\sRfa.Addin` | `...\sRvt.Addin` |

GitHub redirects the old address for clones, links and issues. To point a clone or a submodule at the new one:

```powershell
git remote set-url origin https://github.com/chartreuseUNICORN/sRvt.git
git submodule set-url <path> https://github.com/chartreuseUNICORN/sRvt.git
```

## Steps

1. Replace `sRfa` with `sRvt` in project files, `using` lines, `nuget.config` and scripts. Leave captured files alone.
2. If you reference `sRvt.Capture` as a project and your configurations are not named like `Release.R24`, also reference `sRvt.Geometry`
   with the same `SetConfiguration`. [LIBRARIES.md](LIBRARIES.md#project-references) has an example. `sRvt.Capture` has used it since the rename.
3. If you use packages, pack them again under the new names, and ask for `0.5.0`, or `2024.0.2` and the like for those built per Revit
   year. `sRvt.Capture` now also needs `sRvt.Reflection` and `sRvt.Geometry`; see
   [LIBRARIES.md](LIBRARIES.md#packages).
4. Fix calls to `ValueNode.FromEnum(memberName)`, which now takes the type name first: `FromEnum(typeName, memberName)`.
5. Delete `sRfa.*.dll` from the output and add-in folders of your application.
6. Rebuild and capture a file again.

Building the sRvt add-in in Debug removes the old sRfa add-in for that Revit year.

## Files

Files that sRfa wrote still open. The extensions are the same.

- **Family files** did not change version.
- **Project captures** are now written as schema 2, usually in a `.project.zip`. sRvt reads schema 1 too. Code that parses the JSON itself
  has to change: see [READING.md](READING.md). `srvt upgrade` rewrites an old file.

## What keeps the old name

- The texts `(sRfa.Capture)` and `(sRfa.Legacy)` in the warnings of family files. Changing them would change the output for an unchanged family.
- Paths and names in committed test captures, and in plans and notes from before the rename.
- The add-in's `ClientId`, so that Revit sees the same add-in.
