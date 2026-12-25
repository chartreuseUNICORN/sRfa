using System;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Autodesk.Revit.UI;
// Aliased for the same reason as in the commands: System.Windows.Forms.TaskDialog exists on
// net8.0-windows (R25/R26) and collides there, but not on net48.
using TaskDialog = Autodesk.Revit.UI.TaskDialog;
using Nice3point.Revit.Extensions.UI;
using Nice3point.Revit.Toolkit.External;
using sRvt.Addin.Commands;

namespace sRvt.Addin;

/// <summary>
/// Ribbon entry point. Two buttons, no background work, no event subscriptions — this add-in
/// exists to be run deliberately by a human, not to observe the session.
/// </summary>
public class sRvtApplication : ExternalApplication
{
    public override void OnStartup()
    {
        // Nothing may throw out of OnStartup: Revit responds by reporting "cannot run the external
        // application" and disabling the add-in entirely, which would look identical to the
        // assembly-binding failure this add-in was built to detect. Swallowing here keeps a ribbon
        // problem from masquerading as a binding problem.
        try
        {
            var panel = Application.CreatePanel("sRvt", "sRvt");
            PushButtonData capture = CreatePushButton<CaptureDocumentCommand>("Capture\nDocument");
            capture.AvailabilityClassName = typeof(AlwaysAvailable).FullName;
            capture.ToolTip = "Capture the active family or project document to canonical JSON.";
            capture.LongDescription = "With no document open, choose a folder to capture every family and project in it.";
            SetIcons(capture, "Capture");
            panel.AddItem(capture);

            // Family-only: greyed out while a project (or no document) is active.
            PushButtonData create = CreatePushButton<CreateSerializedFamilyCommand>("Create From\nSerialized");
            create.AvailabilityClassName = typeof(FamilyDocumentAvailability).FullName;
            create.ToolTip = "Read a canonical family JSON file (.family.json). Family documents only.";
            SetIcons(create, "Create");
            panel.AddItem(create);
        }
        catch (Exception ex)
        {
            new TaskDialog("sRvt")
            {
                MainInstruction = "Ribbon creation failed",
                MainContent =
                    "The sRvt panel could not be created, so its buttons are unavailable.\n\n"
                    + "This is a ribbon problem, not an assembly-loading problem — the add-in "
                    + "itself loaded.\n\n" + ex,
            }.Show();
        }
    }

    public override void OnShutdown()
    {
    }

    /// <summary>A button without its icon still works, so a failure here must not cost the panel.</summary>
    private static void SetIcons(PushButtonData button, string name)
    {
        try
        {
            button.LargeImage = Icon(name + "32.png");
            button.Image = Icon(name + "16.png");
        }
        catch (Exception)
        {
            // The label is enough.
        }
    }

    private static ImageSource Icon(string file)
    {
        using Stream stream = typeof(sRvtApplication).Assembly.GetManifestResourceStream("sRvt.Addin.Icons." + file)
                              ?? throw new FileNotFoundException(file);
        // OnLoad, because the stream is closed before the ribbon is drawn.
        BitmapFrame icon = BitmapFrame.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        icon.Freeze();
        return icon;
    }

    private static PushButtonData CreatePushButton<TCommand>(string label) where TCommand : class
    {
        return new PushButtonData(
            typeof(TCommand).Name,
            label,
            typeof(TCommand).Assembly.Location,
            typeof(TCommand).FullName);
    }
}
