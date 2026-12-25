using System;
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
            capture.ToolTip = "Capture the active family or project document to canonical JSON.";
            panel.AddItem(capture);

            PushButtonData create = CreatePushButton<CreateFromSerializedCommand>("Create From\nSerialized");
            create.ToolTip = "In a project, choose elements of a project capture and create them. "
                + "In a family, read a family JSON file and say what is in it.";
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

    private static PushButtonData CreatePushButton<TCommand>(string label) where TCommand : class
    {
        return new PushButtonData(
            typeof(TCommand).Name,
            label,
            typeof(TCommand).Assembly.Location,
            typeof(TCommand).FullName);
    }
}
