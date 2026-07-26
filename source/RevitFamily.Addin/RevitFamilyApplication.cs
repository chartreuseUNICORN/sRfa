using System;
using Autodesk.Revit.UI;
// Aliased for the same reason as in the commands: System.Windows.Forms.TaskDialog exists on
// net8.0-windows (R25/R26) and collides there, but not on net48.
using TaskDialog = Autodesk.Revit.UI.TaskDialog;
using Nice3point.Revit.Extensions.UI;
using Nice3point.Revit.Toolkit.External;
using RevitFamily.Addin.Commands;

namespace RevitFamily.Addin;

/// <summary>
/// Ribbon entry point. Two buttons, no background work, no event subscriptions — this add-in
/// exists to be run deliberately by a human, not to observe the session.
/// </summary>
public class RevitFamilyApplication : ExternalApplication
{
    public override void OnStartup()
    {
        // Nothing may throw out of OnStartup: Revit responds by reporting "cannot run the external
        // application" and disabling the add-in entirely, which would look identical to the
        // assembly-binding failure this add-in was built to detect. Swallowing here keeps a ribbon
        // problem from masquerading as a binding problem.
        try
        {
            var panel = Application.CreatePanel("RevitFamily", "RevitFamily");
            panel.AddItem(CreatePushButton<SerializeFamilyCommand>("Serialize\nFamily"));
            panel.AddItem(CreatePushButton<CreateSerializedFamilyCommand>("Create From\nSerialized"));
        }
        catch (Exception ex)
        {
            new TaskDialog("RevitFamily")
            {
                MainInstruction = "Ribbon creation failed",
                MainContent =
                    "The RevitFamily panel could not be created, so its buttons are unavailable.\n\n"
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
