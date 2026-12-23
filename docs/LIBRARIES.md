# Using the sRvt libraries

The [README](../README.md#use-the-libraries) lists them.

## Project references

The libraries built per Revit year only have configurations such as `Release.R24`. If yours have other names,
set the configuration on each reference. `sRvt.Capture` and `sRvt.Capture.Project` use `sRvt.Geometry`, so reference that as well,
or it is built under your configuration name and fails with "Target Revit version cannot be resolved":

```xml
<ProjectReference Include="..\sRvt\source\sRvt.Capture\sRvt.Capture.csproj" SetConfiguration="Configuration=Release.R24" />
<ProjectReference Include="..\sRvt\source\sRvt.Geometry\sRvt.Geometry.csproj" SetConfiguration="Configuration=Release.R24" />
```

## Packages

Pack each library you need, and the sRvt libraries it uses, into one folder. Then add that folder as a package source.

```powershell
dotnet pack source/sRvt.Model -c Release -o artifacts
dotnet pack source/sRvt.Reflection -c Release -o artifacts
dotnet pack source/sRvt.Geometry -c Release.R24 -o artifacts
dotnet pack source/sRvt.Capture -c Release.R24 -o artifacts
```

Libraries built per Revit year have the year as the first part of their version, so ask for `2024.*`. NuGet keeps a package by id and
version: if you pack a version again, first delete the old copy from `%USERPROFILE%\.nuget\packages`.

## System.Text.Json in Revit 2022 to 2024

In Revit 2022 to 2024, all add-ins share one process, and another one can load an incompatible `System.Text.Json` first. Pin
yours before any other use of sRvt:

```csharp
JsonDependencies.PinTo(Path.GetDirectoryName(typeof(MyApplication).Assembly.Location)!);
```

With Nice3point.Revit.Toolkit, call it from a static constructor: the toolkit removes handlers that were added in `OnStartup`. The pin
covers only assemblies in your folder. It does not help if another add-in's `sRvt.Model` was loaded first, or if your own code uses
exactly the `System.Text.Json` version that another add-in has loaded.
