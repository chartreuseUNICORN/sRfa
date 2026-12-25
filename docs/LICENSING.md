# Licensing

_Read on 2026-12-18. This is a developer's reading of published terms. It is not legal advice._

## This project

sRvt is released under the [MIT licence](../LICENSE). The packages declare it and contain the text,
and each build output contains it as `sRvt.LICENSE.txt`.

## Third-party code

| Where | Source | Licence |
|---|---|---|
| [`sRvt.Reflection`](../source/sRvt.Reflection/THIRD-PARTY.md) | LookupEngine, copied and changed | MIT |
| [`sRvt.Capture.Project`](../source/sRvt.Capture.Project/THIRD-PARTY.md) | RevitLookup, ideas ported | MIT |

`sRvt.Index`, and so `srvt` and `srvt-explorer`, uses these NuGet packages. No code of theirs is in this repository, and none of
them is in the add-in. Whoever distributes a build of `srvt` distributes them too, and must keep their notices:

| Package | Licence |
|---|---|
| `Microsoft.Data.Sqlite` and `Microsoft.Data.Sqlite.Core` | MIT |
| `SQLitePCLRaw`, which holds the compiled SQLite library | Apache-2.0 |
| SQLite itself | Public domain |

A single-file build of `srvt-explorer` also contains the .NET and ASP.NET Core runtimes (MIT). Its page uses no
third-party code.

`Directory.Build.targets` copies every `THIRD-PARTY.md` into the output of its project and of the
projects that use it, including the add-in.

The Revit API assemblies are referenced at build time through the `Nice3point.Revit.Api` packages and
must not be added to sRvt's packages. The MIT licence of those packages is Nice3point's; it is
not evidence of what Autodesk permits for its own assemblies.

## What Autodesk's terms say

Sources:

- [General Terms](https://www.autodesk.com/company/terms-of-use/en/general-terms), last updated
  November 11, 2026: sections 8.3 (Autodesk APIs) and 13 (Autodesk Proprietary Rights)
- [Acceptable Use Policy](https://www.autodesk.com/company/terms-of-use/en/acceptable-use), last
  updated December 8, 2025

We found no Revit-specific rule about its API in the published
[Special Terms](https://www.autodesk.com/company/terms-of-use/en/special-terms). The licence files in
the Revit SDK and any separate agreement were **not** read. An older perpetual licence or a company
agreement may have different terms.

### Reflecting over the API at run time

**Not addressed by name.** Section 8.3 lets a subscriber use the APIs with the product they are
for. Reading the public members of a loaded assembly and calling them looks like ordinary API use, and
RevitLookup does the same in public. However, section 13 also restricts attempts to study the internals
*and externals* of the product, beyond ordinary use. We take public members only to be acceptable, and
this remains our interpretation.

### Shipping a construction route map

**Unsettled, so we do not do it.** A table generated from the API assemblies would be derived from
Autodesk material. Section 13 claims rights in material derived from the APIs and restricts passing on
information about their structure. Compose must therefore find routes by reflection in the user's own
Revit. Ask Autodesk before shipping generated API data.

### Decompiling

**Prohibited.** Section 13 forbids decompiling, disassembling and other reverse engineering of the
products and APIs, except where the law allows it despite the contract. Do not decompile the API
assemblies or Revit's binaries for this project, and do not contribute anything learned that way. Use
the published documentation, public metadata and observed behaviour.

### Distributing add-ins

**Check before relying on this project commercially.** Section 8.3 limits API use under the
General Terms to applications for the subscriber's internal business. Other purposes, including
commercial software, need a separate developer licence under the Autodesk Platform Services Terms.
Whether publishing a free, open-source add-in counts as another purpose is not stated. MIT covers
only sRvt's own code and gives no rights to Autodesk's software.

## Open questions for Autodesk

1. Does publishing a free, open-source Revit library need a developer licence?
2. May a project publish data generated from public API metadata?
