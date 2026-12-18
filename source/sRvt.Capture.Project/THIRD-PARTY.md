# Third-party code in sRvt.Capture.Project

## RevitLookup descriptors

- Repository: https://github.com/lookup-foundation/RevitLookup
- Commit: `b9dda7d03db48b630f5038e05a98fcdd7c83674f` (default branch, read 2026-12-17)
- License: MIT (`LICENSE.md` in that repository; text below)

No file was copied. Three descriptors in `Descriptors/Descriptors.cs` port the *member policy* of
an upstream descriptor (which parametric members to expand, and over which arguments) onto
sRvt.Reflection's descriptor types. The code is rewritten, because upstream resolves to
RevitLookup's UI variants and display strings, and a capture needs stable keys.

| sRvt class | Upstream file | What was taken | What changed and why |
|---|---|---|---|
| `CategoryDescriptor` | `source/RevitLookup/Decomposition/Descriptors/CategoryDescriptor.cs` | `GetLineWeight`, `GetLinePatternId`, `GetGraphicsStyle` expanded over `GraphicsStyleType.Projection` and `Cut` | Keyed by the enum member name, not display text. The active-view members (`Visible`, `AllowsVisibilityControl`) are not ported: they read UI state, not the document. |
| `UnitsDescriptor` | `source/RevitLookup/Decomposition/Descriptors/UnitsDescriptor.cs` | `GetFormatOptions` expanded over specs | Upstream enumerates the static properties of `SpecTypeId`; this uses `UnitUtils.GetAllMeasurableSpecs()`. Keyed by `ForgeTypeId.TypeId` without its version. |
| `AssetPropertiesDescriptor` | `source/RevitLookup/Decomposition/Descriptors/AssetPropertiesDescriptor.cs` | `Get(int)` expanded over `Size` | Keyed by `AssetProperty.Name` instead of index, so reordering is not a change. Upstream's `FindByName` expansion is dropped: it repeats the same properties. |

`ElementDescriptor` and `AssetPropertyDescriptor` are sRvt's own. Upstream's `ElementDescriptor`
was read and not ported. Its policy covers active-view reads (`CanBeHidden`, `IsHidden`),
geometry and bounding boxes, material quantities, per-phase status, and extension reads through
utility classes (joins, cuts, worksharing, export ids). None of that is in the non-view scope of
this step. The per-phase expansions are the likeliest to be wanted later.

### License

```
MIT License

Copyright (c) Lookup Foundation and Contributors

Permission is hereby granted, free of charge, to any person obtaining a copy of
this software and associated documentation files (the "Software"), to deal in
the Software without restriction, including without limitation the rights to
use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies of
the Software, and to permit persons to whom the Software is furnished to do so,
subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS
FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR
COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER
IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN
CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.
```
