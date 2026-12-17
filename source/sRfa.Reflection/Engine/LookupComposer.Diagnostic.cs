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

using System.Reflection;

// ReSharper disable once CheckNamespace
namespace sRfa.Reflection;

public partial class LookupComposer
{
    /// <summary>
    ///     Evaluate value (sRfa: upstream timing/allocation diagnostics removed)
    /// </summary>
    private object? EvaluateValue(FieldInfo member)
    {
        return member.GetValue(Input);
    }

    /// <summary>
    ///     Evaluate value (sRfa: upstream timing/allocation diagnostics removed)
    /// </summary>
    private object? EvaluateValue(PropertyInfo member)
    {
        return member.GetValue(Input);
    }

    /// <summary>
    ///     Evaluate value (sRfa: upstream timing/allocation diagnostics removed)
    /// </summary>
    private object? EvaluateValue(MethodInfo member)
    {
        return member.Invoke(Input, null);
    }

    /// <summary>
    ///     Evaluate value (sRfa: upstream timing/allocation diagnostics removed)
    /// </summary>
    private protected object? EvaluateValue(Func<object?> handler)
    {
        return handler.Invoke();
    }
}
