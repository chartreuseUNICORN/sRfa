using System;
using System.Reflection;

namespace sRvt.Serialization;

/// <summary>
/// Sets <c>Encoder</c> to <c>JavaScriptEncoder.UnsafeRelaxedJsonEscaping</c> without naming that type.
/// </summary>
/// <remarks>
/// Naming it makes sRvt.Model reference System.Text.Encodings.Web in exactly the version that ships.
/// .NET Framework then uses any loaded copy of that version without asking <see cref="AssemblyPin"/>,
/// and its encoder does not fit our System.Text.Json. sRvt.Model asks for System.Text.Json in a version
/// other than the shipped one, so that request always reaches the pin.
/// </remarks>
internal static class RelaxedEscaping
{
    /// <exception cref="MissingMemberException">The loaded System.Text.Json has no such member.</exception>
    /// <param name="options">A <c>JsonSerializerOptions</c> or a <c>JsonWriterOptions</c>.</param>
    internal static T WithRelaxedEscaping<T>(this T options) where T : notnull
    {
        // Boxed once, because JsonWriterOptions is a struct.
        object target = options;
        var encoder = Property(typeof(T), "Encoder");
        encoder.SetValue(target, Property(encoder.PropertyType, "UnsafeRelaxedJsonEscaping").GetValue(null));
        return (T)target;
    }

    private static PropertyInfo Property(Type type, string name) =>
        type.GetProperty(name) ?? throw new MissingMemberException(type.FullName, name);
}
