using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using sRvt.Capture.Project;

namespace sRvt.Addin;

/// <summary>
/// What a person chose to put into a project capture. <see cref="CaptureOptionsDialog"/> only shows it.
/// Free of Revit and of WinForms, so the headless tests compile it in.
/// </summary>
internal sealed class CaptureChoices
{
    private static readonly (string Category, string Label)[] Labels =
    {
        (RedactionCategories.Client, "Client name"),
        (RedactionCategories.Organization, "Organization name and description"),
        (RedactionCategories.Person, "People (author, last editor, who drew, checked, approved or issued)"),
        (RedactionCategories.Project, "Project name, building name, number, status and issue date"),
        (RedactionCategories.Location, "Address, coordinates and other fields for the location"),
        (RedactionCategories.Path, "File paths, and names of the model and of linked and imported files")
    };

    /// <summary>The categories the default policy can remove, in the order to show them.</summary>
    public static IReadOnlyList<string> AvailableCategories { get; } = RedactionPolicy.LoadDefault().Rules
        .Select(r => r.Category!).Distinct()
        .OrderBy(c => Array.FindIndex(Labels, l => l.Category == c) is var i && i < 0 ? int.MaxValue : i)
        .ThenBy(c => c, StringComparer.Ordinal)
        .ToList();

    /// <summary>False reads the project settings and types only, as <see cref="ScopeManifest.LoadDefault"/> does.</summary>
    public bool EveryElement { get; set; } = true;

    public GeometryLevel Shapes { get; set; } = GeometryLevel.Full;

    /// <summary>
    /// Rebuild each shape from what is recorded and compare it with Revit's, as <see cref="ScopeManifest.TestRebuild"/>
    /// does. Off by default: it reads every shape a second time. Only with <see cref="GeometryLevel.Full"/> shapes.
    /// </summary>
    public bool TestRebuild { get; set; }

    /// <summary>Whether to remove <see cref="Categories"/> before anything is written.</summary>
    public bool Remove { get; set; }

    /// <summary>Used only with <see cref="Remove"/>. All of them, until someone chooses less.</summary>
    public HashSet<string> Categories { get; } = new(AvailableCategories, StringComparer.Ordinal);

    /// <summary>In words, or the name in the policy when nobody has written any yet.</summary>
    public static string Label(string category) =>
        Labels.FirstOrDefault(l => l.Category == category).Label ?? category;

    /// <summary>Why these choices cannot be carried out, or null.</summary>
    public string? Problem =>
        Remove && Categories.Count == 0 ? "Tick at least one thing to remove, or untick the removal." : null;

    /// <summary>How many elements the document has, types included, for the limit. Zero when not known.</summary>
    public int Elements { get; set; }

    /// <summary>
    /// The limit for <see cref="EveryElement"/>, instead of <see cref="CaptureLimit.ForElements"/>. No dialog
    /// offers it; a test makes it short.
    /// </summary>
    public TimeSpan? EveryElementLimit { get; set; }

    /// <summary>How long Revit may be read. Project settings and types alone have no limit.</summary>
    public TimeSpan? Limit => EveryElement ? EveryElementLimit ?? CaptureLimit.ForElements(Elements) : null;

    /// <summary>The limit and where it comes from, for a person; null without one.</summary>
    public string? LimitText => Limit is not { } limit ? null
        : EveryElementLimit is not null ? CaptureLimit.Minutes(limit)
        : string.Format(CultureInfo.InvariantCulture, "{0} ({1}; this model has {2:N0} elements)",
            CaptureLimit.Minutes(limit), CaptureLimit.Rule, Elements);

    public ScopeManifest ToManifest()
    {
        var manifest = EveryElement ? ScopeManifest.LoadWide() : ScopeManifest.LoadDefault();
        manifest.Geometry = Shapes;
        manifest.TestRebuild = TestRebuild && Shapes == GeometryLevel.Full;
        return manifest;
    }

    public string ScopeText => EveryElement ? "every element" : "project settings and types";

    public string ShapesText => Shapes switch
    {
        GeometryLevel.Full => TestRebuild ? "full, each tested by rebuilding it" : "full, not tested by rebuilding",
        GeometryLevel.Summary => "outline only",
        _ => "none"
    };

    /// <summary>What to expect while Revit is read.</summary>
    public string Notice => LimitText is { } limit
        ? "Revit does not respond while it reads every element, and a large model can take long. There is no "
          + $"progress to see and no way to cancel. Reading stops after {limit}, or a little later, and then nothing "
          + "is written. Checking and removing come after that and have no limit."
        : "Revit does not respond while it reads the project.";

    /// <summary>What the removal does not do. Shown before it and in the report after it.</summary>
    public const string RemovalLimits =
        "Only known fields are removed, and texts that repeat some of them. Names, notes, custom parameters "
        + "and shapes can hold anything, and can still identify the project. Read the file before you share it.";
}
