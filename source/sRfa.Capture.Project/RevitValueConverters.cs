using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using Autodesk.Revit.DB;
using sRfa.Reflection.Walker;

namespace sRfa.Capture.Project;

/// <summary>
/// The Revit value converters (docs/PROJECT-CAPTURE-PLAN.md, "Engine design"): values the walker
/// cannot encode generically, or must not walk.
/// </summary>
/// <remarks>
/// Fixed member sets for the geometric value types, so that their computed methods
/// (<c>XYZ.GetLength</c>, <c>Transform.Inverse</c> and the like) never reach the capture.
/// </remarks>
internal sealed class RevitValueConverter : IValueConverter
{
    /// <summary>Reason written for a <see cref="Document"/> reached as a value.</summary>
    public const string DocumentReason = "document";

    private readonly CaptureContext _context;

    public RevitValueConverter(CaptureContext context)
    {
        _context = context;
    }

    public bool TryConvert(object value, [NotNullWhen(true)] out ValueNode? node)
    {
        node = value switch
        {
            // Descriptor handlers return ready-made nodes (a null or an error inside a keyed map).
            ValueNode ready => ready,
            // The whole document, reachable from every element: never walked.
            Document => ValueNode.Denied(DocumentReason),
            ElementId id => _context.EncodeId(id),
            // Before the walker's scalar path, whose Enum.ToString picks an unspecified alias.
            Enum e => ValueNode.FromEnum(CaptureContext.EnumName(e)),
            ForgeTypeId typeId => ValueNode.FromTypeId(typeId.TypeId ?? ""),
            XYZ xyz => Xyz(xyz),
            UV uv => Object("Autodesk.Revit.DB.UV", ("U", ValueNode.FromDouble(uv.U)), ("V", ValueNode.FromDouble(uv.V))),
            Color color => EncodeColor(color),
            Transform transform => EncodeTransform(transform),
            BoundingBoxXYZ box => Object("Autodesk.Revit.DB.BoundingBoxXYZ",
                ("Enabled", ValueNode.FromBool(box.Enabled)),
                ("Min", Xyz(box.Min)),
                ("Max", Xyz(box.Max)),
                ("Transform", box.Transform is null ? ValueNode.Null() : EncodeTransform(box.Transform))),
            BoundingBoxUV box => Object("Autodesk.Revit.DB.BoundingBoxUV",
                ("Min", box.Min is null ? ValueNode.Null() : Object("Autodesk.Revit.DB.UV", ("U", ValueNode.FromDouble(box.Min.U)), ("V", ValueNode.FromDouble(box.Min.V)))),
                ("Max", box.Max is null ? ValueNode.Null() : Object("Autodesk.Revit.DB.UV", ("U", ValueNode.FromDouble(box.Max.U)), ("V", ValueNode.FromDouble(box.Max.V))))),
            _ => null
        };

        return node is not null;
    }

    private static ValueNode Xyz(XYZ? xyz) =>
        xyz is null
            ? ValueNode.Null()
            : Object("Autodesk.Revit.DB.XYZ",
                ("X", ValueNode.FromDouble(xyz.X)),
                ("Y", ValueNode.FromDouble(xyz.Y)),
                ("Z", ValueNode.FromDouble(xyz.Z)));

    private static ValueNode EncodeTransform(Transform transform) =>
        Object("Autodesk.Revit.DB.Transform",
            ("Origin", Xyz(transform.Origin)),
            ("BasisX", Xyz(transform.BasisX)),
            ("BasisY", Xyz(transform.BasisY)),
            ("BasisZ", Xyz(transform.BasisZ)));

    /// <summary>An invalid color throws from its channel getters, so it carries only <c>IsValid</c>.</summary>
    private static ValueNode EncodeColor(Color color)
    {
        if (!color.IsValid)
            return Object("Autodesk.Revit.DB.Color", ("IsValid", ValueNode.FromBool(false)));

        return Object("Autodesk.Revit.DB.Color",
            ("IsValid", ValueNode.FromBool(true)),
            ("Red", ValueNode.FromInteger(color.Red)),
            ("Green", ValueNode.FromInteger(color.Green)),
            ("Blue", ValueNode.FromInteger(color.Blue)));
    }

    private static ValueNode Object(string typeName, params (string Name, ValueNode Value)[] members)
    {
        var map = new Dictionary<string, ValueNode>(StringComparer.Ordinal);
        foreach (var (name, value) in members)
            map[name] = value;
        return ValueNode.FromObject(typeName, map);
    }
}
