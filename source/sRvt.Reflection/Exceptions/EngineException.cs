using System.Diagnostics.CodeAnalysis;

namespace sRvt.Reflection.Exceptions;

/// <summary>
///     The exception that is thrown when engine fails with an unexpected error
/// </summary>
public sealed class EngineException(string message) : Exception(message)
{
    [DoesNotReturn]
    internal static void ThrowIfEngineNotInitialized(string propertyName)
    {
        throw new EngineException($"sRvt.Reflection internal error. {propertyName} must be initialized before accessing it.");
    }
}
