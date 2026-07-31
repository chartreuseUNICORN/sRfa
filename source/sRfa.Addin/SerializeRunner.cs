using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using Autodesk.Revit.DB;
using sRfa.Capture;
using sRfa.Compare;
using sRfa.Legacy;
using sRfa.Serialization;

namespace sRfa.Addin;

/// <summary>
/// Captures a family document, writes canonical JSON, reads it back, diffs it, and reports the result.
/// </summary>
internal static class SerializeRunner
{
    /// <summary>
    /// Reads <paramref name="doc"/> into a model, or returns <c>null</c> with the failure text in
    /// <paramref name="error"/>. Never throws.
    /// </summary>
    public static FamilyReference? TryCapture(Document doc, out string? error) =>
        FamilyDocumentReader.TryRead(doc, out error);

    /// <summary>
    /// Captures <paramref name="doc"/> to <paramref name="outputPath"/> and returns a human-readable
    /// report. Never throws: every failure is reported through the returned outcome, because the
    /// caller's job is to display the result, not to interpret an exception.
    /// </summary>
    public static RunOutcome Run(Document doc, string outputPath)
    {
        FamilyReference? captured = TryCapture(doc, out string? error);
        return captured is null
            ? RunOutcome.Failed("Capture failed", error ?? "The family document could not be read.")
            : WriteAndReport(captured, outputPath);
    }

    /// <summary>
    /// Writes <paramref name="captured"/> to <paramref name="outputPath"/> as canonical JSON, then
    /// reads it back and diffs it. Never throws.
    /// </summary>
    public static RunOutcome WriteAndReport(FamilyReference captured, string outputPath)
    {
        try
        {
            string? directory = Path.GetDirectoryName(outputPath);
            if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
                Directory.CreateDirectory(directory);

            CanonicalJson.WriteFile(captured, outputPath);
        }
        catch (Exception ex)
        {
            return RunOutcome.Failed("Write failed",
                "Capture succeeded but the file could not be written.\n\n" + ex);
        }

        return RunOutcome.Succeeded("Serialized", BuildReport(captured, outputPath));
    }

    /// <summary>
    /// Re-read the file just written and diff it against the in-memory capture. Any difference is a
    /// real defect — the same model serialized and deserialized must compare equal.
    /// </summary>
    private static string BuildReport(FamilyReference captured, string path)
    {
        var report = new StringBuilder();
        report.Append("Wrote ").AppendLine(path);
        report.AppendLine();
        report.Append("  parameters  ").AppendLine(Count(captured.Parameters.Count));
        report.Append("  types       ").AppendLine(Count(captured.Types.Count));
        report.Append("  connectors  ").AppendLine(Count(captured.Elements.Count));
        report.AppendLine();

        try
        {
            FamilyReference reread = FamRefReader.ReadFile(path);
            FamilyDiffResult diff = FamilyDiffEngine.Compare(captured, reread);

            report.AppendLine(diff.HasChanges
                ? "ROUND TRIP FAILED — the file does not read back as what was captured:"
                : "Round trip verified: the file reads back identical to what was captured.");

            if (diff.HasChanges)
            {
                report.AppendLine();
                report.AppendLine(Truncate(diff.ToDisplayText(), 1500));
            }
            else
            {
                report.AppendLine(
                    "sRfa.Model and sRfa.Compare both loaded and ran in this Revit "
                    + "session.");
            }
        }
        catch (Exception ex)
        {
            report.AppendLine("ROUND TRIP THREW — the file was written but could not be read back:");
            report.AppendLine();
            report.AppendLine(Truncate(ex.ToString(), 1500));
        }

        if (captured.Warnings.Count > 0)
        {
            report.AppendLine();
            report.Append(Count(captured.Warnings.Count)).AppendLine(" capture warning(s):");
            foreach (string warning in captured.Warnings)
                report.Append("  - ").AppendLine(warning);
        }

        report.AppendLine();
        AppendAssemblyProvenance(report);

        return report.ToString();
    }

    /// <summary>Reports which copy of each shared assembly actually served this run.</summary>
    private static void AppendAssemblyProvenance(StringBuilder report)
    {
        report.AppendLine("Assemblies that served this run:");

        AssemblyFacts self = Describe(typeof(SerializeRunner).Assembly);
        var shared = new List<AssemblyFacts>
        {
            Describe(typeof(FamilyReference).Assembly),          // sRfa.Model
            Describe(typeof(FamilyDiffEngine).Assembly),         // sRfa.Compare
            Describe(typeof(FamilyDocumentReader).Assembly),     // sRfa.Capture
            Describe(typeof(System.Text.Json.JsonSerializer).Assembly),
        };

        var all = new List<AssemblyFacts> { self };
        all.AddRange(shared);

        int nameWidth = 0;
        int versionWidth = 0;
        foreach (AssemblyFacts facts in all)
        {
            if (facts.Name.Length > nameWidth) nameWidth = facts.Name.Length;
            if (facts.Version.Length > versionWidth) versionWidth = facts.Version.Length;
        }

        foreach (AssemblyFacts facts in all)
        {
            report.Append("  ")
                  .Append(facts.Name.PadRight(nameWidth))
                  .Append("  ")
                  .Append(facts.Version.PadRight(versionWidth))
                  .Append("  ")
                  .Append(facts.IsStrongNamed ? "signed    " : "unsigned  ")
                  .AppendLine(facts.Directory);
        }

        report.AppendLine();
        AppendVerdict(report, self, shared);
    }

    /// <summary>Decides whether the shared assemblies came from one consistent place, and reports it.</summary>
    private static void AppendVerdict(StringBuilder report, AssemblyFacts self, List<AssemblyFacts> shared)
    {
        var directories = new List<string>();
        foreach (AssemblyFacts facts in shared)
        {
            if (!directories.Contains(facts.Directory, StringComparer.OrdinalIgnoreCase))
                directories.Add(facts.Directory);
        }

        if (directories.Count > 1)
        {
            report.AppendLine("WARNING — the shared assemblies did NOT all come from one folder:");
            foreach (AssemblyFacts facts in shared)
                report.Append("  ").Append(facts.Name).Append("  ").AppendLine(facts.Directory);
            report.AppendLine();
            report.AppendLine(HazardExplanation);
            return;
        }

        string origin = directories[0];

        if (IsHarnessDirectory(origin))
        {
            report.Append("The shared assemblies were HOT-LOADED from ").AppendLine(origin);
            report.AppendLine();
            report.AppendLine(
                "This run does NOT describe the deployment. No harness-visible copy of these "
                + "assemblies was loaded when the first hot-load of this session ran, so the harness "
                + "supplied its own freshly built ones rather than the copies deployed under Addins. "
                + "The code above is the code you just built — which is what you want while "
                + "iterating — but it is no evidence at all about which copy Revit would bind on its "
                + "own.");
            report.AppendLine();
            report.AppendLine(
                "This cannot be corrected within this session. net48 never unloads, so the copies "
                + "the harness supplied stay bound until Revit exits — pressing the ribbon button "
                + "now does NOT displace them (measured: it does not). To measure the deployment: "
                + "restart Revit, press Serialize Family on the ribbon BEFORE any reload-run, and "
                + "only then use the harness. Order is the whole of it.");
            return;
        }

        if (IsHarnessDirectory(self.Directory))
        {
            report.Append("All shared assemblies loaded from ").AppendLine(origin);
            report.AppendLine(
                "This add-in itself was hot-loaded from the harness's temp folder, so its own path "
                + "differs by design. The shared assemblies were already resolved in this session "
                + "and are the DEPLOYED copies, so this run IS evidence about the deployment.");
            return;
        }

        if (string.Equals(origin, self.Directory, StringComparison.OrdinalIgnoreCase))
        {
            report.AppendLine(
                "All shared assemblies loaded from this add-in's own folder, so this report "
                + "describes the build deployed beside it.");
            return;
        }

        report.AppendLine("WARNING — the shared assemblies came from another add-in's folder:");
        report.Append("  loaded from  ").AppendLine(origin);
        report.Append("  expected     ").AppendLine(self.Directory);
        report.AppendLine();
        report.AppendLine(HazardExplanation);
    }

    private const string HazardExplanation =
        "On net48 all add-ins share one AppDomain, and an assembly with no strong name binds by "
        + "simple name only — version and path are ignored — so whichever copy loaded first serves "
        + "them all. The results above describe THAT copy, not necessarily the one shipped beside "
        + "this add-in. Treat them as evidence about the other build until the conflict is resolved.";

    /// <summary>
    /// True when <paramref name="directory"/> is inside the hot-reload harness's temp root, rather
    /// than a deployed add-ins folder.
    /// </summary>
    private static bool IsHarnessDirectory(string directory)
    {
        string? implDir;
        try
        {
            implDir = Environment.GetEnvironmentVariable("HOTRELOAD_IMPL_DIR");
        }
        catch (Exception)
        {
            return false;
        }

        if (string.IsNullOrEmpty(implDir)) return false;

        try
        {
            // …\RvtDevHarness\run-XXXXXXXX  ->  …\RvtDevHarness
            string? harnessRoot = Path.GetDirectoryName(
                Path.GetFullPath(implDir!).TrimEnd(Path.DirectorySeparatorChar));

            if (string.IsNullOrEmpty(harnessRoot)) return false;

            string candidate = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar);
            harnessRoot = harnessRoot!.TrimEnd(Path.DirectorySeparatorChar);

            return candidate.Equals(harnessRoot, StringComparison.OrdinalIgnoreCase)
                || candidate.StartsWith(harnessRoot + Path.DirectorySeparatorChar,
                       StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static AssemblyFacts Describe(Assembly assembly)
    {
        AssemblyName name = assembly.GetName();
        byte[]? token = name.GetPublicKeyToken();

        // Location is empty for stream-loaded assemblies; reading it can also throw for dynamic ones.
        string location;
        try
        {
            location = assembly.Location ?? string.Empty;
        }
        catch (Exception)
        {
            location = string.Empty;
        }

        string directory = string.IsNullOrEmpty(location)
            ? "(stream-loaded; no location)"
            : Path.GetDirectoryName(location) ?? location;

        return new AssemblyFacts(
            name.Name ?? assembly.FullName ?? "(unknown)",
            name.Version?.ToString() ?? "(no version)",
            directory,
            token != null && token.Length > 0);
    }

    private static string Count(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static string Truncate(string text, int max) =>
        text.Length <= max ? text : text.Substring(0, max) + "\n… (truncated)";

    private sealed class AssemblyFacts
    {
        public AssemblyFacts(string name, string version, string directory, bool isStrongNamed)
        {
            Name = name;
            Version = version;
            Directory = directory;
            IsStrongNamed = isStrongNamed;
        }

        public string Name { get; }
        public string Version { get; }
        public string Directory { get; }
        public bool IsStrongNamed { get; }
    }
}

/// <summary>
/// The result of one <see cref="SerializeRunner.Run"/>: whether it succeeded, a short instruction
/// suitable for a dialog heading, and the full report body.
/// </summary>
internal sealed class RunOutcome
{
    private RunOutcome(bool ok, string instruction, string report)
    {
        Ok = ok;
        Instruction = instruction;
        Report = report;
    }

    public bool Ok { get; }
    public string Instruction { get; }
    public string Report { get; }

    public static RunOutcome Succeeded(string instruction, string report) =>
        new RunOutcome(true, instruction, report);

    public static RunOutcome Failed(string instruction, string report) =>
        new RunOutcome(false, instruction, report);
}
