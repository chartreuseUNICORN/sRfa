using System;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Threading;
using sRvt.Capture.Project;

/// <summary>
/// A thread like Revit's main thread during a command: a single-threaded apartment that never waits. It drops one COM
/// object of its own, whose release then blocks the finalizer thread.
/// </summary>
static class BlockedFinalizers
{
    private static int _finalized;

    public static void Run()
    {
        var thread = new Thread(Work);
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
    }

    private static void Work()
    {
        DropComObject();
        GC.Collect();
        Thread.Sleep(200); // Lets the finalizer thread reach the object. A sleep serves no COM call.

        // The wait is made here, so that its own object is dropped while finalizers are blocked.
        var wait = new FinalizerWait();
        var before = GC.CollectionCount(0);
        while (GC.CollectionCount(0) < before + 5)
            Drop();
        Console.WriteLine($"finalized without a wait: {Volatile.Read(ref _finalized)}");

        var limit = Stopwatch.StartNew();
        while (Volatile.Read(ref _finalized) == 0 && limit.Elapsed < TimeSpan.FromSeconds(20))
        {
            Drop();
            wait.IfDue();
        }

        Console.WriteLine($"finalized with it: {Volatile.Read(ref _finalized) > 0}");
        Console.WriteLine(wait.Line());
    }

    /// <summary>Scripting.Dictionary is part of Windows and belongs to the thread that creates it (ThreadingModel Apartment).</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void DropComObject() =>
        Activator.CreateInstance(Type.GetTypeFromProgID("Scripting.Dictionary", throwOnError: true));

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Drop() => _ = new Finalizable();

    private sealed class Finalizable
    {
        private readonly byte[] _content = new byte[400];

        ~Finalizable() => Interlocked.Increment(ref _finalized);
    }
}
