using System;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Threading;

namespace sRvt.Capture.Project;

/// <summary>
/// Looks every so often during a capture whether finalizers still run, and if not waits briefly on the thread of the
/// API, which lets them. Revit-free.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why.</b> All finalizers of a process run on one thread. When that thread releases a COM object that belongs to a
/// single-threaded apartment, it calls the apartment's thread and waits until that serves the call. Revit's main
/// thread does so when idle, but not during a capture, which is one long command. One such object is enough: from
/// then on nothing is finalized, every released API object keeps its handle, and each collection is slower than the last.
/// </para>
/// <para>
/// <b>How.</b> A small object, the marker, is dropped. Once a collection that happened by itself has found it, its
/// finalizer should run at once. If it has not, this waits for it: a blocking wait on such a thread serves COM calls.
/// The wait ends when the marker is finalized, or after <see cref="Limit"/>. While finalizers run there is no wait,
/// but heavy collection by many threads can delay them too, and then this waits without need. So a wait in the
/// report does not prove a blocked COM object, and one that reached the limit can still have helped.
/// It never starts a collection. <c>GC.WaitForPendingFinalizers</c> has no limit, and never returns if a finalizer does not.
/// </para>
/// <para>
/// <b>What can run during a wait.</b> COM calls to this thread from any other, and messages sent to its windows by
/// other threads (<c>SendMessage</c>, not <c>PostMessage</c>), and the painting of a visible window that needs it.
/// Measured outside Revit: posted messages, input and timers stay in the queue. So no click, no idling and no external
/// event is expected, but another add-in's COM server or window procedure, and the paint code of any window, can run.
/// That is why <see cref="IfDue"/> is called only between elements,
/// where the capture has nothing half done. <see cref="Limit"/> bounds the wait, not a call that is served during it.
/// </para>
/// </remarks>
internal sealed class FinalizerWait
{
    /// <summary>
    /// The least time from the end of one check to the start of the next. The capture that this is for gained about
    /// a million handles in some ten minutes, so about a thousand in this time.
    /// </summary>
    public static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(500);

    /// <summary>
    /// The longest wait. If finalizers stay blocked by something that waiting does not help, each check costs this
    /// much, about a tenth of the time.
    /// </summary>
    public static readonly TimeSpan Limit = TimeSpan.FromMilliseconds(50);

    private static readonly long IntervalTicks = (long)(Interval.TotalSeconds * Stopwatch.Frequency);

    private readonly Func<bool?> _check;
    private readonly Func<long> _clock;
    private long _last;
    private long _ticks;
    private int _checks;
    private int _waits;
    private int _inVain;

    public FinalizerWait() : this(new Marker().Check, Stopwatch.GetTimestamp)
    {
    }

    /// <param name="check">Null when no wait was needed, else whether finalizers ran before the wait ended.</param>
    /// <param name="clock">In <see cref="Stopwatch"/> ticks.</param>
    internal FinalizerWait(Func<bool?> check, Func<long> clock)
    {
        _check = check;
        _clock = clock;
        _last = _clock();
    }

    /// <summary>Check, and wait if needed, unless the last check was less than <see cref="Interval"/> ago.</summary>
    public void IfDue()
    {
        var start = _clock();
        if (start - _last < IntervalTicks)
            return;

        var ran = _check();
        _last = _clock();
        _checks++;
        if (ran is null)
            return;

        _waits++;
        _ticks += _last - start;
        if (ran == false)
            _inVain++;
    }

    /// <summary>One line for the report of a run.</summary>
    public string Line() =>
        string.Format(CultureInfo.InvariantCulture,
            "  blocked finalizers: {0} waits in {1} checks, {2:0} ms, which the areas include; {3} waits reached the limit",
            _waits, _checks, _ticks * 1000.0 / Stopwatch.Frequency, _inVain);

    /// <summary>Drops an object and tells whether its finalizer has run.</summary>
    private sealed class Marker
    {
        private Flag _flag = new();
        private int _collections;

        public Marker() => Drop();

        public bool? Check()
        {
            bool? ran = null;
            lock (_flag)
            {
                if (!_flag.Set)
                {
                    // Without a collection since the object was dropped, nothing has asked for its finalizer.
                    if (GC.CollectionCount(0) == _collections)
                        return null;
                    if (!Monitor.Wait(_flag, Limit))
                        return false;
                    ran = true;
                }
            }

            Drop();
            return ran;
        }

        /// <summary>Not inlined, so that no local of a caller keeps the object.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private void Drop()
        {
            _flag = new Flag();
            _collections = GC.CollectionCount(0);
            _ = new Dropped(_flag);
        }

        private sealed class Flag
        {
            public bool Set;
        }

        private sealed class Dropped(Flag flag)
        {
            ~Dropped()
            {
                lock (flag)
                {
                    flag.Set = true;
                    Monitor.PulseAll(flag);
                }
            }
        }
    }
}
