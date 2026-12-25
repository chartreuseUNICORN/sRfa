using System;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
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

    /// <summary>
    /// The types, codes and call stack, without any message: a message can quote the document, a path
    /// or the user's name.
    /// </summary>
    public static string WithoutMessages(Exception exception)
    {
        var text = new StringBuilder();
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current != exception) text.AppendLine("caused by");
            text.Append(current.GetType().FullName).Append(" (0x").Append(current.HResult.ToString("X8", CultureInfo.InvariantCulture)).AppendLine(")");
            foreach (StackFrame frame in new StackTrace(current, fNeedFileInfo: false).GetFrames() ?? Array.Empty<StackFrame>())
            {
                if (frame.GetMethod() is { } method)
                    text.Append("   at ").Append(method.DeclaringType?.FullName).Append('.').AppendLine(method.Name);
            }
        }
        return text.ToString();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static string? Explain(Exception exception) => JsonDependencies.Explain(exception);
}
