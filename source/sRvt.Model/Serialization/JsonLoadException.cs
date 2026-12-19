using System;

namespace sRvt.Serialization;

/// <summary>
/// JSON could not be read or written because System.Text.Json, or something it needs, did not load
/// correctly. The message lists the loaded copies. See <see cref="JsonDependencies.PinTo"/>.
/// </summary>
public sealed class JsonLoadException(string message, Exception innerException)
    : TypeLoadException(message, innerException)
{
    // TypeLoadException replaces the message with its own when it names a type; keep ours.
    public override string Message { get; } = message;
}
