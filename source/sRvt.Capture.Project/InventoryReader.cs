using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using sRvt.Reflection;

namespace sRvt.Capture.Project;

/// <summary>Reads a <see cref="ModelInventory"/>. Changes nothing.</summary>
public static class InventoryReader
{
    /// <param name="document">The document.</param>
    /// <param name="activeView">The view a query may name as the active one, or null.</param>
    public static ModelInventory Read(Document document, View? activeView)
    {
        var excluded = ScopeManifest.LoadWide().Excluded ?? new List<ExcludedElements>();
        var labels = new Dictionary<long, (string? Name, string? Label)>();
        var finalizers = new FinalizerWait();
        var elements = new List<InventoryElement>();
        foreach (var element in ProjectCapture.Everything(document))
        {
            finalizers.IfDue();
            var type = element.GetType();
            var (name, label) = Category(element);
            // A capture passes over these whatever is selected, so nobody should be offered one.
            if (!excluded.Exists(e => e.Matches(type.FullName!, () => label is not null)))
                elements.Add(new InventoryElement(element.UniqueId, type, element is ElementType, name, label));
            GC.KeepAlive(element);
        }

        var classes = typeof(Element).Assembly.GetExportedTypes().Where(t => typeof(Element).IsAssignableFrom(t)).ToList();
        return new ModelInventory(elements, typeof(Element), classes, CategoryName, Shown);

        (string? Name, string? Label) Category(Element element)
        {
            try
            {
                if (Held.Call(element, e => e.Category) is not { } category)
                    return (null, null);

                var id = Held.Call(category, c => c.Id);
                var key = CaptureContext.IdValue(id);
                if (!labels.TryGetValue(key, out var found))
                    labels.Add(key, found = (CaptureContext.BuiltInCategoryName(id), Held.Call(category, c => c.Name)));
                return found;
            }
            catch (Exception)
            {
                return (null, null);
            }
        }

        IEnumerable<string>? Shown()
        {
            if (activeView is null || !FilteredElementCollector.IsViewValidForElementIteration(document, activeView.Id))
                return null;

            using var collector = new FilteredElementCollector(document, activeView.Id);
            var shown = new List<string>();
            foreach (var element in collector)
                shown.Add(Held.Call(element, e => e.UniqueId));
            return shown;
        }
    }

    private static string? CategoryName(string name)
    {
        if (!ElementSelection.IsCategoryName<BuiltInCategory>(name))
            return null;

        var category = (BuiltInCategory)Enum.Parse(typeof(BuiltInCategory), name);
        return Autodesk.Revit.DB.Category.IsBuiltInCategoryValid(category) ? EnumNames.Canonical(category) : null;
    }
}
