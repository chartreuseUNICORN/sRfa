using System;
using System.Linq;
using System.Reflection;

namespace sRvt.Addin;

/// <summary>Finds the System.Text.Json that an sRvt.Model uses, also an older one.</summary>
internal static class JsonCopy
{
    /// <summary>
    /// Read from the base type of sRvt.Model's converters, which every version has. A lookup by name could
    /// return another add-in's copy, because several can be loaded. Null when nothing is found. Never throws.
    /// </summary>
    public static Assembly? UsedBy(Assembly model)
    {
        try
        {
            return Types(model).Select(BaseAssembly).FirstOrDefault(a => a?.GetName().Name == "System.Text.Json");
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static Type?[] Types(Assembly model)
    {
        try
        {
            return model.GetTypes();
        }
        catch (ReflectionTypeLoadException ex)
        {
            return ex.Types;
        }
    }

    private static Assembly? BaseAssembly(Type? type)
    {
        try
        {
            return type?.BaseType?.Assembly;
        }
        catch (Exception)
        {
            return null;
        }
    }
}
