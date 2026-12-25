using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using sRvt.Capture.Project;

namespace sRvt.Addin;

/// <summary>Which elements to read.</summary>
internal enum CaptureSubject
{
    /// <summary>Every element of the model.</summary>
    Everything,

    /// <summary>The project settings and types, as <see cref="ScopeManifest.LoadDefault"/> has them.</summary>
    Settings,

    /// <summary>The elements of <see cref="CaptureChoices.Classes"/>.</summary>
    Classes,

    /// <summary>What <see cref="CaptureChoices.Query"/> selects.</summary>
    Query
}

/// <summary>
/// What a person chose to put into a capture, of an open project or family or of the files of a folder. <see cref="CaptureOptionsDialog"/> only shows it.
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

    public CaptureSubject Subject { get; set; }

    /// <summary>Whether projects are captured. What only a project capture can do is offered and used only then.</summary>
    public bool Projects { get; set; } = true;

    /// <summary>Whether families are captured.</summary>
    public bool Families { get; set; }

    /// <summary>Whether these are for the files of a folder, which are not open yet. <see cref="For"/> gives those of one file.</summary>
    public bool Folder { get; set; }

    /// <summary>
    /// Whether something can be removed. The family format has no redaction. For a folder it is not offered, because the names
    /// of the files, which can hold what is to be removed, are the names of the captures.
    /// </summary>
    public bool OffersRemoval => Projects && !Folder;

    /// <summary>The choices for one file of a folder. Shares the chosen classes with these.</summary>
    /// <param name="family">Whether it is a family.</param>
    /// <param name="elements">How many elements it has, or zero for a family, which has no limit.</param>
    /// <param name="inventory">What it has. Needed when <see cref="Narrowed"/>.</param>
    public CaptureChoices For(bool family, int elements, ModelInventory? inventory)
    {
        var choices = (CaptureChoices)MemberwiseClone();
        choices.Folder = false;
        choices.Projects = !family;
        choices.Families = family;
        choices.Elements = elements;
        choices.Inventory = inventory;
        return choices;
    }

    /// <summary>
    /// What to ask of <c>FamilyDocumentReader</c>. Null for everything, as it takes it. Its shapes are then tested by
    /// rebuilding them.
    /// </summary>
    public CaptureScope? ToFamilyScope()
    {
        var scope = new CaptureScope
        {
            AllElements = Subject != CaptureSubject.Settings,
            Geometry = GeometryLevels.Name(Shapes),
            RebuildTested = Shapes == GeometryLevel.Full && !TestRebuild ? false : null
        };
        if (Subject == CaptureSubject.Query)
        {
            scope.Selection = new ScopeSelection { UniqueIds = Selected().OrderBy(id => id, StringComparer.Ordinal).ToList() };
        }
        else if (Subject == CaptureSubject.Classes)
        {
            // A family always has its subcategories, which are its object styles, so those alone leave no element to read.
            List<string> classes = Classes.Where(c => c != ObjectStyles).OrderBy(c => c, StringComparer.Ordinal).ToList();
            scope.AllElements = classes.Count > 0;
            scope.Selection = classes.Count > 0 ? new ScopeSelection { Classes = classes } : null;
        }

        return scope is { AllElements: true, Selection: null, RebuildTested: null } && Shapes == GeometryLevel.Full ? null : scope;
    }

    /// <summary><see cref="CaptureSubject.Everything"/>, or <see cref="CaptureSubject.Settings"/> when set to false.</summary>
    public bool EveryElement
    {
        get => Subject == CaptureSubject.Everything;
        set => Subject = value ? CaptureSubject.Everything : CaptureSubject.Settings;
    }

    /// <summary>Whether only some elements are read, and what defines them.</summary>
    public bool Narrowed => Subject is CaptureSubject.Classes or CaptureSubject.Query;

    /// <summary>
    /// An entry of <see cref="Classes"/> that is no class: the categories, whose colours, line weights and patterns are
    /// the object styles. Revit has no elements for them.
    /// </summary>
    public const string ObjectStyles = "categories";

    /// <summary>Full names of classes, and <see cref="ObjectStyles"/>. Used only with <see cref="CaptureSubject.Classes"/>.</summary>
    public HashSet<string> Classes { get; } = new(StringComparer.Ordinal);

    /// <summary>See <see cref="CollectorQuery"/>. Used only with <see cref="CaptureSubject.Query"/>.</summary>
    public string Query { get; set; } = "";

    /// <summary>
    /// Classes that hold how a project is set up, for a person who wants its standards. Those of them that a model has
    /// are ticked, and <see cref="ObjectStyles"/>.
    /// </summary>
    public static IReadOnlyList<string> Standards { get; } = new[]
    {
        "BrowserOrganization", "DimensionType", "FillPatternElement", "GraphicsStyle", "LinePatternElement", "Material",
        "ParameterFilterElement", "RevisionSettings", "SpotDimensionType", "TextNoteType", "ViewFamilyType",
        "Electrical.CableTraySettings", "Electrical.CableTraySizes", "Electrical.ConduitSettings", "Electrical.ConduitSizeSettings",
        "Electrical.DistributionSysType", "Electrical.ElectricalDemandFactorDefinition", "Electrical.ElectricalLoadClassification",
        "Electrical.ElectricalSetting", "Electrical.VoltageType", "Electrical.WireType",
        "Mechanical.DuctSettings", "Mechanical.DuctSizeSettings", "Plumbing.FluidType", "Plumbing.PipeSettings",
        "Structure.ReinforcementSettings", "Structure.StructuralSettings"
    }.Select(c => "Autodesk.Revit.DB." + c).ToList();

    /// <summary>How many levels of what defines the chosen elements to add (<see cref="ScopeManifest.DrillDepth"/>). Only when <see cref="Narrowed"/>.</summary>
    public int DrillDepth { get; set; } = 1;

    public bool Parameters { get; set; } = true;

    /// <summary>The members of elements, which a person knows as properties.</summary>
    public bool Properties { get; set; } = true;

    /// <summary>The warnings Revit lists for the model (<see cref="ScopeManifest.RevitWarnings"/>).</summary>
    public bool RevitWarnings { get; set; }

    /// <summary>
    /// Which elements each view shows (<see cref="ScopeManifest.ViewElements"/>). This and the two below are off by
    /// default, because they can take long and be large, and are used only when <see cref="ReadsViews"/>.
    /// </summary>
    public bool ViewElements { get; set; }

    /// <summary>What views change or hide of single elements (<see cref="ScopeManifest.ElementOverrides"/>).</summary>
    public bool ElementOverrides { get; set; }

    /// <summary>The texts in the cells of schedules (<see cref="ScopeManifest.ScheduleCells"/>).</summary>
    public bool ScheduleCells { get; set; }

    /// <summary>
    /// Whether views and schedules can be read with their properties, which is where the three above are. The project
    /// settings and types have no views.
    /// </summary>
    public bool ReadsViews => Properties && Subject != CaptureSubject.Settings;

    /// <summary>What the model has. Needed when <see cref="Narrowed"/>, and null until then.</summary>
    public ModelInventory? Inventory { get; set; }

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
    public string? Problem
    {
        get
        {
            if (Remove && Categories.Count == 0)
                return "Tick at least one thing to remove, or untick the removal.";
            if (Projects && !Parameters && !Properties && Shapes == GeometryLevel.None)
                return "Choose at least one of parameters, properties and geometry.";
            // The texts to look for elsewhere are read from those of the project information.
            if (Remove && !Parameters && !Properties)
                return "Removing needs parameters or properties: they say what to look for.";
            return SelectionProblem;
        }
    }

    private string? SelectionProblem
    {
        get
        {
            if (Subject == CaptureSubject.Classes && Classes.Count == 0)
                return "Choose at least one class.";
            if (Subject != CaptureSubject.Query)
                return null;

            try
            {
                return Selected().Count > 0 || !Known.HasModel ? null
                    : Families ? "The query matches no element that a family capture reads."
                    : "The query matches no element of this model.";
            }
            catch (FormatException ex)
            {
                return ex.Message;
            }
        }
    }

    /// <summary>How many elements are chosen, without what defines them. Null when not <see cref="Narrowed"/>, when the query cannot be read, or before a model is open.</summary>
    public int? Matches
    {
        get
        {
            if (!Narrowed || SelectionProblem is not null || !Known.HasModel)
                return null;
            return Subject == CaptureSubject.Query ? Selected().Count : Known.Count(Classes);
        }
    }

    private ModelInventory Known => Inventory ?? throw new InvalidOperationException("Choosing elements needs the inventory of the model.");

    private IReadOnlyList<string> Selected() => CollectorQuery.Select(Query, Known);

    /// <summary>
    /// Classes to read beside the chosen ones when something is to be removed: the texts that are removed wherever they
    /// repeat come from the project information, links and files, so without those a repeat would stay.
    /// </summary>
    internal IReadOnlyList<string> ReadForRemoval()
    {
        if (!Remove || !Narrowed)
            return Array.Empty<string>();

        var sources = new HashSet<string>(RedactionPolicy.LoadDefault().Rules
            .Where(r => r.Sweep is not null && Categories.Contains(r.Category!)).Select(r => r.Class ?? r.NodeName).OfType<string>(), StringComparer.Ordinal);
        return Known.Classes.Where(c => sources.Contains(c.Name)).Select(c => c.FullName).ToList();
    }

    /// <summary>How many elements the document has, types included, for the limit. Zero when not known.</summary>
    public int Elements { get; set; }

    /// <summary>
    /// The limit for <see cref="EveryElement"/>, instead of <see cref="CaptureLimit.ForElements"/>. No dialog
    /// offers it; a test makes it short.
    /// </summary>
    public TimeSpan? EveryElementLimit { get; set; }

    /// <summary>How long Revit may be read. Project settings and types alone, and families, have no limit.</summary>
    public TimeSpan? Limit => Projects && Subject != CaptureSubject.Settings ? EveryElementLimit ?? CaptureLimit.ForElements(Elements) : null;

    /// <summary>The limit and where it comes from, for a person; null without one.</summary>
    public string? LimitText => Limit is not { } limit ? null
        : EveryElementLimit is not null ? CaptureLimit.Minutes(limit)
        : string.Format(CultureInfo.InvariantCulture, "{0} ({1}; this model has {2:N0} elements)",
            CaptureLimit.Minutes(limit), CaptureLimit.Rule, Elements);

    public ScopeManifest ToManifest()
    {
        var manifest = Subject == CaptureSubject.Settings ? ScopeManifest.LoadDefault() : ScopeManifest.LoadWide();
        manifest.Geometry = Shapes;
        if (Narrowed)
            Narrow(manifest);
        // Null and not true, so that a manifest that leaves nothing out stays the one the library has.
        manifest.Parameters = Parameters ? null : false;
        manifest.Members = Properties ? null : false;
        manifest.RevitWarnings = RevitWarnings;
        manifest.ViewElements = ReadsViews && ViewElements;
        manifest.ElementOverrides = ReadsViews && ElementOverrides;
        manifest.ScheduleCells = ReadsViews && ScheduleCells;
        manifest.TestRebuild = TestRebuild && Shapes == GeometryLevel.Full;
        return manifest;
    }

    /// <summary>The units, the document and its worksets stay, because elements are read by them. The other areas are read only where they are chosen.</summary>
    private void Narrow(ScopeManifest manifest)
    {
        IReadOnlyList<string> removal = ReadForRemoval();
        var selection = new ScopeSelection();
        if (Subject == CaptureSubject.Query)
        {
            var known = new HashSet<string>(removal, StringComparer.Ordinal);
            selection.UniqueIds = Selected()
                .Concat(Known.Elements.Where(e => known.Contains(e.Type.FullName!)).Select(e => e.UniqueId))
                .Distinct().OrderBy(id => id, StringComparer.Ordinal).ToList();
        }
        else
        {
            selection.Classes = Classes.Where(c => c != ObjectStyles).Concat(removal)
                .Distinct().OrderBy(c => c, StringComparer.Ordinal).ToList();
        }

        bool anyElement = selection.Given().Any(l => l.Value.Count > 0);
        bool styles = Subject == CaptureSubject.Classes && Classes.Contains(ObjectStyles);
        manifest.Roots.RemoveAll(r => !(r.Source is ScopeSources.Units or ScopeSources.Document or ScopeSources.Worksets
            || (r.Source == ScopeSources.Categories && styles)
            || (r.Source == ScopeSources.Elements && anyElement)));
        manifest.Selection = anyElement ? selection : null;
        // Without a selection the geometry would be that of every element.
        if (!anyElement)
            manifest.Geometry = GeometryLevel.None;
        manifest.DrillDepth = DrillDepth > 0 ? DrillDepth : null;
    }

    public string ScopeText
    {
        get
        {
            string text = Subject switch
            {
                CaptureSubject.Everything => "every element",
                CaptureSubject.Settings => SettingsLabel,
                CaptureSubject.Classes => "elements of chosen classes: " + string.Join(", ", Classes.Select(ClassLabel).OrderBy(c => c, StringComparer.Ordinal)),
                _ => "the elements of a query: " + Query.Trim()
            };
            if (!Projects)
                return text;
            if (Narrowed)
                text += DrillDepth > 0 ? string.Format(CultureInfo.InvariantCulture, "; and {0} level(s) of what defines them", DrillDepth) : "";
            if (ReadForRemoval() is { Count: > 0 } removal)
                text += "; and, to find what to remove, " + string.Join(", ", removal.Select(ClassLabel));
            return text + (Parameters ? "" : "; without parameters") + (Properties ? "" : "; without properties")
                + (RevitWarnings ? "; with the warnings of Revit" : "")
                + (ReadsViews && ViewElements ? "; with the elements each view shows" : "")
                + (ReadsViews && ElementOverrides ? "; with the graphic overrides of single elements" : "")
                + (ReadsViews && ScheduleCells ? "; with the texts in schedule cells" : "");
        }
    }

    /// <summary><see cref="CaptureSubject.Settings"/> in words.</summary>
    public string SettingsLabel => !Projects ? "parameters, types and family settings"
        : Families ? "settings and types" : "project settings and types";

    /// <summary>A class or <see cref="ObjectStyles"/> as the dialog names it.</summary>
    public static string ClassLabel(string name) => name == ObjectStyles ? "Object styles" : name.Substring(name.LastIndexOf('.') + 1);

    public string ShapesText => Shapes switch
    {
        GeometryLevel.Full => TestRebuild ? "full, each tested by rebuilding it" : "full, not tested by rebuilding",
        GeometryLevel.Summary => "outline only",
        _ => "none"
    };

    /// <summary>What to expect while Revit is read.</summary>
    public string Notice => Folder ? FolderNotice : LimitText is { } limit
        ? $"Revit does not respond while it reads {(Narrowed ? "the chosen elements" : "every element")}, and a large model can take long. There is no "
          + $"progress to see and no way to cancel. Reading stops after {limit}, or a little later, and then nothing "
          + "is written. Checking and removing come after that and have no limit."
        : $"Revit does not respond while it reads the {(Projects ? "project." : "family. A family capture never has materials or images.")}";

    private string FolderNotice => "These apply to every file. Revit does not respond while it reads one, and you can stop between two."
        + (Limit is null ? "" : $" Reading a project stops after {CaptureLimit.Rule}, or a little later, and then that project is not written.")
        + " Nothing is removed from the captures of a folder.";

    /// <summary>What the removal does not do. Shown before it and in the report after it.</summary>
    public const string RemovalLimits =
        "Only known fields are removed, and texts that repeat some of them. Names, notes, custom parameters "
        + "and shapes can hold anything, and can still identify the project. Read the file before you share it.";
}
