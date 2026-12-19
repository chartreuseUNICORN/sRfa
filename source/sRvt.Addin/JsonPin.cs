#if NETFRAMEWORK
using System;
using System.IO;
using System.Runtime.CompilerServices;
using sRvt.Serialization;

namespace sRvt.Addin
{
    /// <summary>
    /// Pins System.Text.Json and its dependencies to this add-in's folder, for Revit 2022 to 2024.
    /// </summary>
    /// <remarks>
    /// A module initializer runs before any other code of this assembly. That covers the ribbon, the dev
    /// commands and code that runs later, and it comes before the toolkit opens the scope in which a new
    /// handler would be lost (see <see cref="JsonDependencies.PinTo"/>). <see cref="AssemblyPin"/> is
    /// compiled in, so that starting Revit does not load sRvt.Model.
    /// </remarks>
    internal static class JsonPin
    {
        // The rule is for libraries, which must not act on their host unasked. This is the add-in itself.
#pragma warning disable CA2255
        [ModuleInitializer]
#pragma warning restore CA2255
        internal static void Install()
        {
            try
            {
                var folder = Path.GetDirectoryName(typeof(JsonPin).Assembly.Location);
                if (!string.IsNullOrEmpty(folder))
                    AssemblyPin.Install(folder!);
            }
            catch (Exception)
            {
                // Throwing here would make the whole add-in unusable.
            }
        }
    }
}

namespace System.Runtime.CompilerServices
{
    /// <summary>The compiler looks for this by name, and .NET Framework does not have it.</summary>
    [AttributeUsage(AttributeTargets.Method)]
    internal sealed class ModuleInitializerAttribute : Attribute;
}
#endif
