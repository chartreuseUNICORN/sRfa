// sRvt: not part of upstream LookupEngine.
using System.Reflection;

namespace sRvt.Reflection.Binding;

/// <summary>How an exception is named in a problem text.</summary>
public static class ExceptionText
{
    /// <summary>The exception on one line, without the wrapper reflection puts around it.</summary>
    /// <param name="exception">What was thrown.</param>
    /// <param name="message">
    /// False gives the type alone, for text that is stored in a capture: a message can carry ids and is
    /// in the language of Revit's interface, so the same model would give different text.
    /// </param>
    public static string Describe(Exception exception, bool message)
    {
        exception = Unwrap(exception);
        // net48 adds "Parameter name: x" on a line of its own.
        return exception.GetType().Name +
               (message ? ": " + exception.Message.Replace("\r", "").Replace('\n', ' ').TrimEnd('.', ' ') : "");
    }

    internal static Exception Unwrap(Exception exception)
    {
        while (exception is TargetInvocationException { InnerException: { } inner })
            exception = inner;
        return exception;
    }
}
