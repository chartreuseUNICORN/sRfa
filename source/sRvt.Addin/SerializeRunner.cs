using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using Autodesk.Revit.DB;
using sRvt.Capture;
using sRvt.Compare;
using sRvt.Legacy;
using sRvt.Serialization;

namespace sRvt.Addin;

/// <summary>
/// The whole family capture operation with no user interface: capture the document, write canonical
/// JSON, read it back, diff it, and report what happened — including which assemblies actually served
/// the run.
/// </summary>
/// <remarks>
/// Split out of the ribbon command (now <see cref="Commands.CaptureDocumentCommand"/>, through
/// <see cref="CaptureRunner"/>) so the same work has two entry points that cannot drift: the ribbon
/// button, which wraps this in a save dialog and a TaskDialog, and
/// <see cref="Dev.SerializeHeadlessCommand"/>, which the hot-reload harness drives unattended. A
/// dialog-free path is what lets an agent iterate against a live Revit session; a shared runner is
/// what stops the two paths measuring different things.
/// </remarks>
internal static class SerializeRunner
{
    /// <summary>
    /// Reads <paramref name="doc"/> into a model, or returns <c>null</c> with the failure text in
    /// <paramref name="error"/>. Never throws.
    /// </summary>
    /// <remarks>
    /// Kept separate from <see cref="WriteAndReport"/> because the ribbon path must know the captured
    /// family name before it can suggest a filename in the save dialog. Folding the two together
    /// would force that dialog to guess the name from the document path instead. The behaviour now
    /// lives in <see cref="FamilyDocumentReader.TryRead"/> — it moved out with the capture engine —
    /// and this stays as the name the add-in's two entry points already call.
    /// </remarks>
    public static FamilyReference? TryCapture(Document doc, out string? error) =>
        TryCapture(doc, null, out error);

    /// <summary>As the other overload, for what <paramref name="scope"/> asks for. Null for everything.</summary>
    public static FamilyReference? TryCapture(Document doc, CaptureScope? scope, out string? error) =>
        FamilyDocumentReader.TryRead(doc, scope, out error);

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
                "Capture succeeded but the file could not be written.\n\n" + ExceptionText.For(ex));
        }

        try
        {
            string report = BuildReport(captured, outputPath, out bool verified);
            return RunOutcome.Succeeded("Serialized", report, verified);
        }
        catch (Exception ex)
        {
            // An older sRvt.Model can lack a member the report uses. The file is there all the same.
            return RunOutcome.Succeeded("Serialized",
                "Wrote " + outputPath + "\n\nThe report could not be made.\n\n" + ExceptionText.For(ex), verified: false);
        }
    }

    /// <summary>
    /// Re-read the file just written and diff it against the in-memory capture. Any difference is a
    /// real defect — the same model serialized and deserialized must compare equal.
    /// </summary>
    private static string BuildReport(FamilyReference captured, string path, out bool verified)
    {
        verified = false;
        var report = new StringBuilder();
        report.Append("Wrote ").AppendLine(path);
        report.AppendLine();
        report.Append("  parameters  ").AppendLine(Count(captured.Parameters.Count));
        report.Append("  types       ").AppendLine(Count(captured.Types.Count));
        report.Append("  elements    ").AppendLine(Count(captured.Elements.Count));
        report.AppendLine();

        try
        {
            FamilyReference reread = FamRefReader.ReadFile(path);
            FamilyDiffResult diff = FamilyDiffEngine.Compare(captured, reread);

            verified = !diff.HasChanges;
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
                    "sRvt.Model and sRvt.Compare both loaded and ran in this Revit "
                    + "session.");
            }
        }
        catch (Exception ex)
        {
            // Distinguished from a diff failure on purpose: an exception here most likely means an
            // assembly failed to resolve, which is exactly the condition this add-in exists to
            // surface.
            report.AppendLine("ROUND TRIP THREW — the file was written but could not be read back:");
            report.AppendLine();
            report.AppendLine(Truncate(ExceptionText.For(ex), 3000));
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

    /// <summary>
    /// Report which copy of each shared assembly actually served this run.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A successful round trip proves the shared assemblies loaded. It does NOT prove they were
    /// <b>ours</b>. Revit 2024 runs every add-in in one net48 AppDomain, and an assembly with no
    /// strong name is identified by simple name alone — version and path are ignored — so whichever
    /// add-in first triggers a load of "sRvt.Model" has its copy serve every add-in for the
    /// rest of the session. A sibling repo shipping an older build silently supplies it to us, and
    /// the round trip still passes right up until we call a member that build lacks, which surfaces
    /// as a <c>MissingMethodException</c> mid-operation rather than as a load error.
    /// </para>
    /// <para>
    /// So this section is the difference between "it worked" and "it worked, and here is what ran".
    /// </para>
    /// </remarks>
    private static void AppendAssemblyProvenance(StringBuilder report)
    {
        report.AppendLine("Assemblies that served this run:");

        AssemblyFacts self = Describe(typeof(SerializeRunner).Assembly);
        var shared = new List<AssemblyFacts>
        {
            Describe(typeof(FamilyReference).Assembly),          // sRvt.Model
            Describe(typeof(FamilyDiffEngine).Assembly),         // sRvt.Compare
            Describe(typeof(FamilyDocumentReader).Assembly),     // sRvt.Capture
        };
        if (JsonCopy.UsedBy(typeof(FamilyReference).Assembly) is { } json)
            shared.Add(Describe(json));
        else
            report.AppendLine("  (the System.Text.Json of this sRvt.Model was not found)");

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

    /// <summary>
    /// Decide whether the shared assemblies came from one consistent place, and say so plainly.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The obvious test — "did each shared assembly load from the same folder as the running
    /// add-in?" — is wrong under the hot-reload harness, which loads this assembly from a run-scoped
    /// temp folder. Comparing against that moving baseline reports a conflict on every harness run
    /// and would train the reader to ignore the warning that matters.
    /// </para>
    /// <para>
    /// But the harness case is not one case, it is two, and telling them apart is the whole value of
    /// this section. The harness's resolve handler only answers for an assembly the AppDomain has
    /// not <i>already</i> loaded. So if the deployed add-in has run in this session — someone pressed
    /// the ribbon button — the shared assemblies are already present and the hot-loaded copy binds to
    /// those DEPLOYED ones; the run is then real evidence about the deployment. In a fresh session
    /// where nothing has touched them, the harness serves its own temp copies and the run says
    /// nothing whatsoever about what Revit would bind. Both were measured on Revit 2024 within an
    /// hour of each other, and the reports looked identical apart from these paths.
    /// </para>
    /// </remarks>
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

        // The case that must never be mistaken for a deployment result.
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
                + "restart Revit, press Capture Document (on a family) on the ribbon BEFORE any reload-run, and "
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
    /// True when <paramref name="directory"/> belongs to the hot-reload harness rather than to a
    /// deployed add-ins folder.
    /// </summary>
    /// <remarks>
    /// Tests membership of the harness's temp <i>root</i>, not equality with the current run's
    /// folder, and the difference is not academic. The harness gives every run a fresh
    /// <c>…\RvtDevHarness\run-XXXXXXXX\</c> directory, but net48 cannot unload an assembly: whichever
    /// run first supplied <c>sRvt.Model</c> keeps serving it for the rest of the session, from
    /// that run's folder. Measured — the add-in reported <c>run-d8628003</c> while the assemblies it
    /// depends on reported <c>run-584f87ea</c>, one run older. An equality check calls that
    /// "deployed" and reports the exact opposite of the truth.
    /// </remarks>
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
            // A directory that cannot be resolved to a full path is not one we can claim is the
            // harness's, and guessing "deployed" here is the safer error: it produces a loud
            // mismatch warning rather than a quiet false reassurance.
            return false;
        }
    }

    private static AssemblyFacts Describe(Assembly assembly)
    {
        AssemblyName name = assembly.GetName();
        byte[]? token = name.GetPublicKeyToken();

        // Location is empty for assemblies loaded from a byte stream — the normal case under the
        // hot-reload harness on .NET 8, not a fault. Reading it can also throw for dynamic
        // assemblies, so it is guarded rather than trusted.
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
/// The result of one <see cref="SerializeRunner.WriteAndReport"/>: whether it succeeded, a short instruction
/// suitable for a dialog heading, and the full report body.
/// </summary>
internal sealed class RunOutcome
{
    private RunOutcome(bool ok, string instruction, string report, bool verified)
    {
        Ok = ok;
        Verified = verified;
        Instruction = instruction;
        Report = report;
    }

    public bool Ok { get; }

    /// <summary>Whether the written file was read back and is what was captured.</summary>
    public bool Verified { get; }

    public string Instruction { get; }
    public string Report { get; }

    public static RunOutcome Succeeded(string instruction, string report, bool verified) =>
        new RunOutcome(true, instruction, report, verified);

    public static RunOutcome Failed(string instruction, string report) =>
        new RunOutcome(false, instruction, report, false);
}
