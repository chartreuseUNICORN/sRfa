using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace sRvt.Addin.Commands;

/// <summary>
/// Enables a ribbon button only while the active document is a family. Used by
/// <see cref="CreateSerializedFamilyCommand"/>, which builds families only.
/// </summary>
/// <remarks>
/// Revit instantiates this by the full class name set on <c>PushButtonData.AvailabilityClassName</c>,
/// from the button's own assembly, so it must stay public with a parameterless constructor. It is
/// polled often while the ribbon is visible; keep it cheap and never let it throw.
/// </remarks>
public class FamilyDocumentAvailability : IExternalCommandAvailability
{
    public bool IsCommandAvailable(UIApplication applicationData, CategorySet selectedCategories)
    {
        try
        {
            Document? doc = applicationData?.ActiveUIDocument?.Document;
            return doc is not null && doc.IsFamilyDocument;
        }
        catch (System.Exception)
        {
            // A document mid-close can throw on access; a greyed-out button is the right answer.
            return false;
        }
    }
}
