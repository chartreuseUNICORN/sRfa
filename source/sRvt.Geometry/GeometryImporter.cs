using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using sRvt.Reflection;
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
    /// <param name="faceMaterials">
    /// See <see cref="FaceMaterialIds"/>. Every face of an exact shape keeps its own. A shape that is only
    /// approximate keeps a material that all its faces share; different ones are left out and reported, as
    /// is a material the document does not have.
    /// </param>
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
        var objects = Rebuild(document, rebuilder, blob, placement, faceMaterials, result)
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
            document.Delete(Held.Call(shape, s => s.Id));
            return result;
        }

        shape.SetShape(valid);
        if (!string.IsNullOrEmpty(name))
            shape.SetName(name);
        result.Created.Add(shape.Id);
        GC.KeepAlive(shape);
        GC.KeepAlive(objects);
        GC.KeepAlive(document);
        return result;
    }

    /// <summary>
    /// One <see cref="FreeFormElement"/> per solid of the blob. Anything that is not a solid is left
    /// out and reported. Regenerates the document when there are face materials.
    /// </summary>
    /// <param name="familyDocument">A family document.</param>
    /// <param name="blob">The recorded geometry.</param>
    /// <param name="placement">Null leaves it in the shape's own coordinates.</param>
    /// <param name="faceMaterials">
    /// See <see cref="FaceMaterialIds"/>. Revit drops the materials of the solid it is given, so they are
    /// set on the element: as its material parameter when all faces share one, else by painting each face
    /// that has one. They are then read back, and what did not arrive is reported. A shape that is only
    /// approximate keeps only a material that all its faces share.
    /// </param>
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

        var created = new List<(FreeFormElement Element, Solid Solid)>();
        foreach (var item in Rebuild(familyDocument, new GeometryRebuilder(), blob, placement, faceMaterials, result))
        {
            if (item is not Solid solid || !(Held.Call(solid, s => s.Volume) > 0))
            {
                result.Problems.Add($"A {item.GetType().Name} that encloses no volume cannot be a free-form element and was left out.");
                continue;
            }

            try
            {
                var element = FreeFormElement.Create(familyDocument, solid);
                result.Created.Add(element.Id);
                created.Add((element, solid));
            }
            catch (Autodesk.Revit.Exceptions.ArgumentException exception)
            {
                result.Problems.Add("Revit refused a solid as a free-form element: " + ExceptionText.Describe(exception, message: true));
            }
        }

        SetMaterials(familyDocument, created, result);
        GC.KeepAlive(created);
        GC.KeepAlive(familyDocument);
        return result;
    }

    /// <summary>Gives free-form elements the face materials of the solids they were made from.</summary>
    private static void SetMaterials(Document document, IEnumerable<(FreeFormElement Element, Solid Solid)> created, ImportResult result)
    {
        var wanted = created
            .Select(c => (c.Element, Faces: Boundary.Faces(c.Solid)))
            .Select(c => (c.Element, c.Faces, Materials: c.Faces.Select(Material).ToList()))
            .Where(c => c.Materials.Exists(m => m is not null))
            .ToList();
        if (wanted.Count == 0)
            return;

        // An element has no faces before this, and shows no new material before the next.
        document.Regenerate();
        var refusals = wanted.Select(w => SetMaterials(document, w.Element, w.Faces, w.Materials)).ToList();

        document.Regenerate();
        for (var i = 0; i < wanted.Count; i++)
        {
            var (element, faces, materials) = wanted[i];
            var geometry = Geometry(element);
            var now = Faces(geometry);
            var lost = Enumerable.Range(0, faces.Count).Count(f => materials[f] != Shown(faces[f], now, f));
            GC.KeepAlive(now);
            GC.KeepAlive(geometry);
            if (lost > 0)
                result.Problems.Add($"{lost} of the {faces.Count} faces of a free-form element do not show their material" +
                                    (refusals[i] is { } refusal ? ": " + refusal : "."));
            else if (refusals[i] is { } refused)
                // Revit can split a face, and only one of its pieces is looked at above.
                result.Problems.Add("Part of a free-form element could not be given its material: " + refused);
        }
    }

    /// <returns>Why the first face that could not be painted could not, or null.</returns>
    private static string? SetMaterials(Document document, FreeFormElement element, List<Face> faces, List<ElementId?> materials)
    {
        if (FaceMaterials.Shared(materials, out _) is { } shared &&
            element.get_Parameter(BuiltInParameter.MATERIAL_ID_PARAM) is { } parameter && Held.Call(parameter, p => !p.IsReadOnly && p.Set(shared)))
            return null;

        var geometry = Geometry(element);
        var made = Faces(geometry);
        string? refusal = null;
        for (var i = 0; i < made.Count; i++)
        {
            try
            {
                if (FaceMaterials.Find(made[i], faces, i) is { } source && materials[source] is { } material)
                    document.Paint(element.Id, made[i], material);
            }
            catch (Exception exception) when (exception is Autodesk.Revit.Exceptions.ApplicationException or InvalidOperationException)
            {
                refusal ??= ExceptionText.Describe(exception, message: true);
            }
        }

        GC.KeepAlive(made);
        GC.KeepAlive(geometry);
        return refusal;
    }

    /// <summary>The material of the face of an element that a face lies on.</summary>
    private static ElementId? Shown(Face face, List<Face> faces, int likely)
    {
        try
        {
            return FaceMaterials.Find(face, faces, likely) is { } found ? Material(faces[found]) : ElementId.InvalidElementId;
        }
        catch (Exception exception) when (exception is Autodesk.Revit.Exceptions.ApplicationException or InvalidOperationException)
        {
            // It cannot be looked up, so it counts as lost. No wanted material is this one.
            return ElementId.InvalidElementId;
        }
    }

    private static ElementId? Material(Face face) =>
        Held.Call(face, f => f.MaterialElementId) is { } id && id != ElementId.InvalidElementId ? id : null;

    /// <summary>With references, which painting a face needs.</summary>
    private static GeometryElement Geometry(Element element)
    {
        // Not disposed: the solids use the options again when their faces are read.
        var options = new Options { ComputeReferences = true };
        var geometry = element.get_Geometry(options);
        GC.KeepAlive(options);
        GC.KeepAlive(element);
        return geometry;
    }

    private static List<Face> Faces(GeometryElement geometry) =>
        geometry.OfType<Solid>().SelectMany(Boundary.Faces).ToList();

    /// <summary>
    /// The materials of a placed shape as ids in <paramref name="document"/>, for the calls here and
    /// for <see cref="GeometryRebuilder"/>. A material the document does not have becomes
    /// <see cref="ElementId.InvalidElementId"/>, which the calls here report and treat as none. A family
    /// document does not have the materials of a project, so there the caller maps them.
    /// </summary>
    public static IReadOnlyList<ElementId?>? FaceMaterialIds(Document document, PlacedShape shape)
    {
        if (document is null) throw new ArgumentNullException(nameof(document));
        if (shape is null) throw new ArgumentNullException(nameof(shape));
        return shape.FaceMaterials?
            .Select(r => r is null ? null : document.GetElement(r) is Material material ? Held.Call(material, m => m.Id) : ElementId.InvalidElementId)
            .ToList();
    }

    private static IEnumerable<GeometryObject> Rebuild(
        Document document, GeometryRebuilder rebuilder, GeometryBlob blob, TransformDef? placement,
        IReadOnlyList<ElementId?>? faceMaterials, ImportResult result)
    {
        var materials = FaceMaterials.Known(faceMaterials, id => document.GetElement(id) is Autodesk.Revit.DB.Material, result.Problems);
        result.Geometry = rebuilder.Rebuild(blob, placement, materials);
        foreach (var shape in result.Geometry.Shapes)
        {
            if (shape.Route != RebuildRoute.Exact)
                result.Problems.Add((shape.Route == RebuildRoute.Mesh ? "A shape is only approximate: " : "A shape is missing: ") + shape.Reason);
            if (shape.Unproven is not null)
                result.Problems.Add("A shape could not be fully checked: " + shape.Unproven);
            if (shape.MaterialsLost)
                result.Problems.Add("The faces of a shape have different materials, which are left out because it is made of triangles.");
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
