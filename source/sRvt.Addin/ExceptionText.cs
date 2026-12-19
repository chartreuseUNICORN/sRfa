using System;
using System.Runtime.CompilerServices;
using sRvt.Serialization;

namespace sRvt.Addin;

/// <summary>An exception as the dialogs show it.</summary>
internal static class ExceptionText
{
    /// <summary>The exception, after the loaded assemblies when it is a load failure that does not list them itself.</summary>
    public static string For(Exception exception)
    {
        try
        {
            return Explain(exception) is { } explanation ? explanation + "\n\n" + exception : exception.ToString();
        }
        catch (Exception)
        {
            // An older sRvt.Model is loaded, which has no JsonDependencies.
            return exception.ToString();
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static string? Explain(Exception exception) => JsonDependencies.Explain(exception);
}
