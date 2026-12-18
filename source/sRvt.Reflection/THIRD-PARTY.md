# Third-party code in sRvt.Reflection

## LookupEngine

- Repository: https://github.com/lookup-foundation/LookupEngine
- Commit: `355590b7758ab69595bdf0f1bbefb1682f5cc16b` (default branch, shallow clone taken 2026-12-17)
- License: MIT (text below)

Every `.cs` file in this project except `Properties/JetBrainsAnnotations.cs` and the files under
`Walker/` and `Binding/` was copied from that commit. Those two are sRvt's own code (the recursive
walker of docs/PROJECT-CAPTURE-PLAN.md, step 1, and the argument binder of
docs/RECONSTRUCTION-PLAN.md, part 2); the walker uses the vendored descriptor types and changes no
vendored file. Files from `source/LookupEngine.Abstractions/` live under `Abstractions/`; files from
`source/LookupEngine/` keep their upstream folder. Each file keeps its upstream header.

### Changes applied to every file

- Namespace `LookupEngine` became `sRvt.Reflection`, and `LookupEngine.Abstractions` became
  `sRvt.Reflection.Abstractions` (in `namespace` and `using` lines only). The rename is the point
  of vendoring: RevitLookup ships its own `LookupEngine.dll`, and in Revit's shared net48
  AppDomain a second assembly with the same simple name binds to whichever loaded first.

To diff a file against upstream, map the names back first:
`sed -E 's/sRvt\.Reflection/LookupEngine/g' <file> | diff - <upstream file>`.
Files not listed in the next table differ from upstream by the rename and nothing else.

### Files changed beyond the rename

| Vendored file | Upstream file | Change and reason |
|---|---|---|
| `Abstractions/Metadata/DecomposedMember.cs` | `source/LookupEngine.Abstractions/Metadata/DecomposedMember.cs` | Removed `ComputationTime` and `AllocatedBytes` (diagnostics are not used). Removed `[JsonIgnore]` and its `using System.Text.Json.Serialization`, so there is no System.Text.Json reference. |
| `Abstractions/Metadata/DecomposedObject.cs` | `source/LookupEngine.Abstractions/Metadata/DecomposedObject.cs` | Removed `[JsonIgnore]` and its `using`. |
| `Abstractions/Metadata/DecomposedValue.cs` | `source/LookupEngine.Abstractions/Metadata/DecomposedValue.cs` | Removed `[JsonIgnore]` and its `using`. |
| `Engine/LookupComposer.Diagnostic.cs` | `source/LookupEngine/Engine/LookupComposer.Diagnostic.cs` | Removed the `MemoryDiagnoser` and `TimeDiagnoser` fields and their start/stop calls. The four `EvaluateValue` overloads now only evaluate. The file name is kept so that it still diffs against upstream. |
| `Engine/LookupComposer.Evaluation.cs` | `source/LookupEngine/Engine/LookupComposer.Evaluation.cs` | Removed the `ComputationTime` and `AllocatedBytes` assignments. |
| `Engine/LookupComposer.Writer.cs` | `source/LookupEngine/Engine/LookupComposer.Writer.cs` | Removed the `ComputationTime` and `AllocatedBytes` initializers. |
| `Engine/LookupComposer.Settings.cs` | `source/LookupEngine/Engine/LookupComposer.Settings.cs` | Replaced the C# 14 `field` keyword with explicit backing fields in three properties, because the repo's LangVersion is 12. |
| `Options/DecomposeOptions.cs` | `source/LookupEngine/Options/DecomposeOptions.cs` | Replaced `field` with an explicit backing field in `TypeResolver`, for the same reason. |
| `Formaters/ReflexionFormater.cs` | `source/LookupEngine/Formaters/ReflexionFormater.cs` | Changed `FormatTypeName(...).AsSpan()` to a plain `string`. On net48, `string.AsSpan` and `StringBuilder.Append(ReadOnlySpan<char>)` need System.Memory, which is a runtime package. |
| `Exceptions/EngineException.cs` | `source/LookupEngine/Exceptions/EngineException.cs` | The message prefix `LookupEngine internal error` became `sRvt.Reflection internal error`. |

### Upstream files not taken

- `source/LookupEngine/Diagnostic/IEngineDiagnoser.cs`, `MemoryDiagnoser.cs`, `TimeDiagnoser.cs`:
  timing and allocation metrics are not used.
- `tests/**`, `build/**`, and the repository tooling: not engine code.

### Upstream build dependencies replaced

| Upstream | Replacement | Why |
|---|---|---|
| `Polyfill` 11.4.3 (global package reference) | `PolySharp` 1.14.*, `PrivateAssets=all`, the same reference `sRvt.Model` has | Supplies `IsExternalInit`, `RequiredMemberAttribute`, `CompilerFeatureRequiredAttribute`, `System.Index` and the nullable-analysis attributes (`DoesNotReturn`, `NotNullWhen`) as internal types on net48. PolySharp is a source generator and ships no runtime assembly. |
| `JetBrains.Annotations.Sources` (global) | `Properties/JetBrainsAnnotations.cs`: internal `PublicAPI`, `Pure`, `UsedImplicitly` | These are the only three annotations the vendored files use. They are IDE hints. |
| `System.Text.Json` 10.0.12 (net48 only) | none | It was used only for `[JsonIgnore]`, which was removed. |

### Upstream file headers

Some upstream files carry an older header, beginning "Permission to use, copy, modify, and
distribute this software in object code form…". The repository's license is the MIT text below.
The headers are kept as upstream wrote them.

### License

```
The MIT License (MIT)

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
