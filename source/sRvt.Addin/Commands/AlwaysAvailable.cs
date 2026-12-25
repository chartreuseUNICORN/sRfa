using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace sRvt.Addin.Commands;

/// <summary>
/// Keeps a ribbon button enabled when no document is open, where Revit disables one that has no availability class. Used by
/// <see cref="CaptureDocumentCommand"/>. See <see cref="FamilyDocumentAvailability"/> for how Revit uses such a class.
/// </summary>
public class AlwaysAvailable : IExternalCommandAvailability
{
    public bool IsCommandAvailable(UIApplication applicationData, CategorySet selectedCategories) => true;
}
