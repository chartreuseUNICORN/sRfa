using System;
using System.Collections;
using System.Runtime.CompilerServices;

namespace sRvt.Reflection.Tests;

/// <summary>
/// Only optimized code lets the collector take an object that is still in scope, so without the holding
/// these fail on net48 in Release, and pass in Debug and in the first, unoptimized code of net8.0.
/// </summary>
public class HeldTests
{
    private sealed class Native : IEnumerable
    {
        private readonly bool[] _freed;

        public Native(bool[] freed) => _freed = freed;

        ~Native() => _freed[0] = true;

        // The iterator does not refer to the collection, as one over a native collection need not.
        public IEnumerator GetEnumerator() => Read(_freed);

        private static IEnumerator Read(bool[] freed)
        {
            yield return Use(freed);
            yield return Use(freed);
        }
    }

    /// <summary>What a native call does with the part that the finalizer frees.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool Use(bool[] freed)
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        return !freed[0];
    }

    [Fact]
    public void An_object_is_not_freed_during_a_call_on_it()
    {
        var freed = new bool[1];
        Held.Call(new Native(freed), _ => Use(freed)).Should().BeTrue();
    }

    [Fact]
    public void A_collection_is_not_freed_while_its_items_are_read()
    {
        Held.Items<bool>(new Native(new bool[1])).Should().Equal(true, true);
    }
}
