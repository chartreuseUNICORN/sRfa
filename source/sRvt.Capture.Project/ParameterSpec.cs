using System;
using Autodesk.Revit.DB;

namespace sRvt.Capture.Project;

/// <summary>Which quantity a parameter's number is.</summary>
internal static class ParameterSpec
{
    /// <summary>
    /// The id of the definition's spec, as Revit gives it. Null when the parameter does not store a double,
    /// and when Revit names no spec that has units: the data type can be empty, also for a built-in parameter.
    /// An id of a form that the format does not allow is left out too, so that it cannot make the file invalid.
    /// </summary>
    public static string? Of(Definition definition, StorageType storage)
    {
        if (storage != StorageType.Double)
            return null;

        try
        {
            var type = definition.GetDataType();
            var spec = type?.TypeId is { } id && TypeIds.IsWellFormed(id) && UnitUtils.IsMeasurableSpec(type) ? id : null;
            GC.KeepAlive(type);
            return spec;
        }
        catch (Exception)
        {
            // An optional extra, like the display: absent means that it is not recorded.
            return null;
        }
    }
}
