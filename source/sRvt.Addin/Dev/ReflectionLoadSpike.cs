using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Nice3point.Revit.Toolkit.External;
using sRvt.Reflection;
using sRvt.Reflection.Abstractions;

namespace sRvt.Addin.Dev;

/// <summary>
/// Spike 0.2 of docs\PROJECT-CAPTURE-PLAN.md: does the vendored sRvt.Reflection engine run inside
/// Revit beside an installed RevitLookup with no binding conflict? Decomposes a couple of Revit
/// objects and records which file served each relevant assembly. Report goes to
/// <c>%LOCALAPPDATA%\sRvt\reflection-spike.txt</c>. Development-only, headless, no transaction and no
/// model change; it overwrites its output.
/// </summary>
[Transaction(TransactionMode.Manual)]
public class ReflectionLoadSpike : ExternalCommand
{
    private static readonly string[] AssemblyPrefixes =
    {
        "sRvt", "LookupEngine", "RevitLookup", "System.Text.Json",
    };

    public static string ReportPath => Path.Combine(DefaultDirectory, "reflection-spike.txt");

    private static string DefaultDirectory =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "sRvt");

    public override void Execute()
    {
        Document? doc = Application.ActiveUIDocument?.Document;
        if (doc is null)
        {
            Result = Autodesk.Revit.UI.Result.Failed;
            ErrorMessage = "No active document.";
            return;
        }

        var report = new StringBuilder();
        int projectInfoMembers = -1;
        string summary;

        try
        {
            report.AppendLine("=== REFLECTION LOAD SPIKE ===");
            report.AppendLine("title    : " + doc.Title);
            report.AppendLine("revit    : " + doc.Application.VersionNumber);
            report.AppendLine("runtime  : " + System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription);
            report.AppendLine();

            projectInfoMembers = Decompose(report, "doc.ProjectInformation", doc.ProjectInformation);

            Category? firstCategory = null;
            try
            {
                firstCategory = doc.Settings.Categories.Cast<Category>().FirstOrDefault();
            }
            catch (Exception ex)
            {
                report.AppendLine("doc.Settings.Categories enumeration failed: " + ex.GetType().FullName + ": " + ex.Message);
                report.AppendLine();
            }

            if (firstCategory is not null)
            {
                Decompose(report, "doc.Settings.Categories[0]", firstCategory);
            }

            report.AppendLine("--- loaded assemblies (sRvt*, LookupEngine*, RevitLookup*, System.Text.Json*) ---");
            foreach (Assembly asm in AppDomain.CurrentDomain.GetAssemblies()
                         .Where(a => AssemblyPrefixes.Any(p =>
                             (a.GetName().Name ?? "").StartsWith(p, StringComparison.OrdinalIgnoreCase)))
                         .OrderBy(a => a.GetName().Name, StringComparer.OrdinalIgnoreCase))
            {
                report.AppendLine(Describe(asm));
            }

            report.AppendLine();
        }
        catch (Exception ex)
        {
            report.AppendLine("SPIKE ABORTED: " + ex.GetType().FullName + ": " + ex.Message);
            report.AppendLine(ex.StackTrace);
            Result = Autodesk.Revit.UI.Result.Failed;
        }

        string reflectionPath = LocationOf(typeof(LookupComposer).Assembly);
        report.AppendLine("typeof(sRvt.Reflection.LookupComposer).Assembly.Location : " + reflectionPath);

        Assembly? lookupEngine = AppDomain.CurrentDomain.GetAssemblies()
            .FirstOrDefault(a => string.Equals(a.GetName().Name, "LookupEngine", StringComparison.OrdinalIgnoreCase));
        string lookupText = lookupEngine is null ? "no" : "yes from " + LocationOf(lookupEngine);

        summary = $"decomposed {projectInfoMembers} members; sRvt.Reflection from {reflectionPath}; " +
                  $"LookupEngine loaded: {lookupText}";
        report.AppendLine("summary  : " + summary);

        Directory.CreateDirectory(DefaultDirectory);
        File.WriteAllText(ReportPath, report.ToString());

        // ErrorMessage is the only string channel an ExternalCommand has back to its caller;
        // capped at 1023 characters, so keep it to one line.
        ErrorMessage = summary.Length > 1000 ? summary.Substring(0, 1000) : summary;
    }

    private static int Decompose(StringBuilder report, string label, object target)
    {
        report.AppendLine("--- decompose " + label + " (" + target.GetType().FullName + ") ---");
        try
        {
            DecomposedObject result = LookupComposer.Decompose(target, DecomposeOptions.Default);
            report.AppendLine("members: " + result.Members.Count);
            foreach (DecomposedMember member in result.Members.Take(8))
            {
                report.AppendLine("  " + member.Name);
            }

            report.AppendLine();
            return result.Members.Count;
        }
        catch (Exception ex)
        {
            report.AppendLine("EXCEPTION: " + ex.GetType().FullName + ": " + ex.Message);
            report.AppendLine();
            return -1;
        }
    }

    private static string Describe(Assembly asm)
    {
        string text = asm.FullName + " | " + LocationOf(asm);
#if NET
        text += " | alc=" + (System.Runtime.Loader.AssemblyLoadContext.GetLoadContext(asm)?.Name ?? "(null)");
#endif
        return text;
    }

    private static string LocationOf(Assembly asm)
    {
        if (asm.IsDynamic)
        {
            return "dynamic";
        }

        try
        {
            return string.IsNullOrEmpty(asm.Location) ? "(empty)" : asm.Location;
        }
        catch (Exception ex)
        {
            return "(location failed: " + ex.GetType().Name + ")";
        }
    }
}
