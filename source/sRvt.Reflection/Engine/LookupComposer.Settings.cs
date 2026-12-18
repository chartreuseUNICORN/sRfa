// Copyright (c) Lookup Foundation and Contributors
//
// Permission to use, copy, modify, and distribute this software in
// object code form for any purpose and without fee is hereby granted,
// provided that the above copyright notice appears in all copies and
// that both that copyright notice and the limited warranty and
// restricted rights notice below appear in all supporting
// documentation.
//
// THIS PROGRAM IS PROVIDED "AS IS" AND WITH ALL FAULTS.
// NO IMPLIED WARRANTY OF MERCHANTABILITY OR FITNESS FOR A PARTICULAR USE IS PROVIDED.
// THERE IS NO GUARANTEE THAT THE OPERATION OF THE PROGRAM WILL BE
// UNINTERRUPTED OR ERROR FREE.

using sRvt.Reflection.Abstractions;
using sRvt.Reflection.Abstractions.Decomposition;
using sRvt.Reflection.Exceptions;

// ReSharper disable once CheckNamespace
namespace sRvt.Reflection;

/// <summary>
///     Static entry point for decomposing any runtime object into a structured, evaluated representation of its members, values, and diagnostic metrics.
///     Pass a <see cref="Type" /> to decompose the static surface of a type.
///     Pass any other value to decompose an instance.
///     A <see langword="null" /> value always produces a well-defined result with no members.
/// </summary>
/// <remarks>
///     Each decomposition call is fully isolated: it creates a dedicated internal instance so concurrent calls are safe without any external synchronization.
///     Decomposition never throws — any reflection failure is captured and surfaced as the member's value.
/// </remarks>
[PublicAPI]
public partial class LookupComposer
{
    private readonly DecomposeOptions _options;
    private protected object Input;
    private DecomposedObject? _decomposedObject;

    private int _depth;

    /// <summary>
    ///     Initialize a new composer instance
    /// </summary>
    private protected LookupComposer(object value, DecomposeOptions options)
    {
        Input = value;
        _options = options;
    }

    // sRvt: explicit backing field instead of the C# 14 `field` keyword (repo LangVersion is 12).
    private List<DecomposedMember>? _decomposedMembers;

    /// <summary>
    ///     Decomposed members of the input object
    /// </summary>
    internal List<DecomposedMember> DecomposedMembers
    {
        get
        {
            if (_decomposedMembers is null)
            {
                EngineException.ThrowIfEngineNotInitialized(nameof(DecomposedMembers));
            }

            return _decomposedMembers;
        }
        set { _decomposedMembers = value; }
    }

    // sRvt: explicit backing field instead of the C# 14 `field` keyword (repo LangVersion is 12).
    private Type? _memberDeclaringType;

    /// <summary>
    ///     The object type for the current hierarchy depth
    /// </summary>
    internal Type MemberDeclaringType
    {
        get
        {
            if (_memberDeclaringType is null)
            {
                EngineException.ThrowIfEngineNotInitialized(nameof(MemberDeclaringType));
            }

            return _memberDeclaringType;
        }
        set { _memberDeclaringType = value; }
    }

    // sRvt: explicit backing field instead of the C# 14 `field` keyword (repo LangVersion is 12).
    private Descriptor? _memberDeclaringDescriptor;

    /// <summary>
    ///     The object descriptor for the current hierarchy depth
    /// </summary>
    internal Descriptor MemberDeclaringDescriptor
    {
        get
        {
            if (_memberDeclaringDescriptor is null)
            {
                EngineException.ThrowIfEngineNotInitialized(nameof(MemberDeclaringDescriptor));
            }

            return _memberDeclaringDescriptor;
        }
        set { _memberDeclaringDescriptor = value; }
    }
}
