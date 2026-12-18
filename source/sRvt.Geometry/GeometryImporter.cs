using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using sRvt.Reflection.Binding;

namespace sRvt.Geometry;

/// <summary>What a <see cref="GeometryImporter"/> call created.</summary>
public sealed class ImportResult
{
    /// <summary>Empty when nothing could be created; <see cref="Problems"/> then says why.</summary>
    public List<ElementId> Created { get; } = new();

    /// <summary>Everything that was left out or is only approximate.</summary>
    public List<string> Problems { get; } = new();

    /// <summary>How each part of the blob was rebuilt. Null when it did not get that far.</summary>
    public RebuiltGeometry? Geometry { get; internal set; }
}

/// <summary>
/// Puts recorded geometry into a document as elements. <b>The caller owns the transaction</b>, which
/// must be open. What Revit would refuse is checked first and reported, not thrown.
/// </summary>
public static class GeometryImporter
{
    /// <summary>One <see cref="DirectShape"/> with everything in the blob.</summary>
    /// <param name="document">A document that can hold direct shapes.</param>
    /// <param name="blob">The recorded geometry.</param>
    /// <param name="placement">Null leaves it in the shape's own coordinates.</param>
    /// <param name="categoryId">A category that direct shapes may have.</param>
    /// <param name="name">The element's name, or null for Revit's default.</param>
    /// <param name="faceMaterials">See <see cref="FaceMaterialIds"/>.</param>
    public static ImportResult CreateDirectShape(
        Document document, GeometryBlob blob, TransformDef? placement, ElementId categoryId, string? name,
        IReadOnlyList<ElementId?>? faceMaterials = null)
    {
        if (document is null) throw new ArgumentNullException(nameof(document));
        if (categoryId is null) throw new ArgumentNullException(nameof(categoryId));

        var result = new ImportResult();
        if (!DirectShape.IsSupportedDocument(document))
        {
            result.Problems.Add("This document cannot hold direct shapes.");
            return result;
        }

        if (!DirectShape.IsValidCategoryId(categoryId, document))
        {
            result.Problems.Add($"Category {categoryId} is not one a direct shape may have.");
            return result;
        }

        var rebuilder = new GeometryRebuilder();
        var objects = Rebuild(rebuilder, blob, placement, faceMaterials, result)
            .SelectMany(o => GeometryCatalog.Points(o) is { Joined: true } form ? Segments(rebuilder, form.Read(o), result) : new[] { o })
            .ToList();
        if (objects.Count == 0)
        {
            result.Problems.Add("There is nothing to create.");
            return result;
        }

        var shape = DirectShape.CreateElement(document, categoryId);
        var valid = new List<GeometryObject>();
        foreach (var item in objects)
        {
            if (shape.IsValidShape(new List<GeometryObject> { item }))
                valid.Add(item);
            else
                result.Problems.Add($"A {item.GetType().Name} is not valid in a direct shape and was left out.");
        }

        if (valid.Count == 0)
        {
            document.Delete(shape.Id);
            return result;
        }

        shape.SetShape(valid);
        if (!string.IsNullOrEmpty(name))
            shape.SetName(name);
        result.Created.Add(shape.Id);
        return result;
    }

    /// <summary>
    /// One <see cref="FreeFormElement"/> per solid of the blob. Anything that is not a solid is left
    /// out and reported.
    /// </summary>
    /// <param name="familyDocument">A family document.</param>
    /// <param name="blob">The recorded geometry.</param>
    /// <param name="placement">Null leaves it in the shape's own coordinates.</param>
    /// <param name="faceMaterials">See <see cref="FaceMaterialIds"/>.</param>
    public static ImportResult CreateFreeForm(
        Document familyDocument, GeometryBlob blob, TransformDef? placement, IReadOnlyList<ElementId?>? faceMaterials = null)
    {
        if (familyDocument is null) throw new ArgumentNullException(nameof(familyDocument));

        var result = new ImportResult();
        if (!familyDocument.IsFamilyDocument)
        {
            result.Problems.Add("Free-form elements can only be created in a family document.");
            return result;
        }

        foreach (var item in Rebuild(new GeometryRebuilder(), blob, placement, faceMaterials, result))
        {
            if (item is not Solid { Volume: > 0 } solid)
            {
                result.Problems.Add($"A {item.GetType().Name} that encloses no volume cannot be a free-form element and was left out.");
                continue;
            }

            try
            {
                result.Created.Add(FreeFormElement.Create(familyDocument, solid).Id);
            }
            catch (Autodesk.Revit.Exceptions.ArgumentException exception)
            {
                result.Problems.Add("Revit refused a solid as a free-form element: " + ExceptionText.Describe(exception, message: true));
            }
        }

        return result;
    }

    /// <summary>
    /// The materials of a placed shape as ids in <paramref name="document"/>, for the calls here and
    /// for <see cref="GeometryRebuilder"/>. A material the document does not have becomes null.
    /// </summary>
    public static IReadOnlyList<ElementId?>? FaceMaterialIds(Document document, PlacedShape shape)
    {
        if (document is null) throw new ArgumentNullException(nameof(document));
        if (shape is null) throw new ArgumentNullException(nameof(shape));
        return shape.FaceMaterials?.Select(r => r is null ? null : document.GetElement(r)?.Id).ToList();
    }

    private static IEnumerable<GeometryObject> Rebuild(
        GeometryRebuilder rebuilder, GeometryBlob blob, TransformDef? placement, IReadOnlyList<ElementId?>? faceMaterials, ImportResult result)
    {
        result.Geometry = rebuilder.Rebuild(blob, placement, faceMaterials);
        foreach (var shape in result.Geometry.Shapes)
        {
            if (shape.Route != RebuildRoute.Exact)
                result.Problems.Add((shape.Route == RebuildRoute.Mesh ? "A shape is only approximate: " : "A shape is missing: ") + shape.Reason);
            if (shape.Unproven is not null)
                result.Problems.Add("A shape could not be fully checked: " + shape.Unproven);
        }

        return result.Geometry.Objects;
    }

    /// <summary>A direct shape takes curves but not polylines.</summary>
    private static IEnumerable<GeometryObject> Segments(GeometryRebuilder rebuilder, IList<XYZ> points, ImportResult result)
    {
        var segments = rebuilder.Segments(points).OfType<GeometryObject>().ToList();
        var missing = points.Count - 1 - segments.Count;
        if (missing > 0)
            result.Problems.Add($"{missing} segments of a polyline are too short to create.");
        return segments;
    }
}
