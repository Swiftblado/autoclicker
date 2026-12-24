using System;
using System.Diagnostics;
using System.Threading;

namespace AutoClicker.Core;

/// <summary>
/// Pause, step and go-to-line for a run, pressed from the window or a key while the run goes on
/// its own thread, and turns for triggers that interrupt it. A run is only ever held between lines
/// (or inside a Wait), never halfway through a click, drag or key press, so nothing is left held
/// down; a trigger cuts a key or button hold short first.
/// </summary>
public sealed class RunControl
{
    readonly object gate = new();
    readonly ManualResetEventSlim wake = new(false);
    readonly Stopwatch clock = Stopwatch.StartNew();
    bool paused;
    int steps;
    int? jump;
    double resumeAtMs;

    /// <summary>
    /// The line currently allowed to run while paused, because Step was pressed for it. Only
    /// touched by the run's own thread.
    /// </summary>
    bool stepping;

    /// <summary>
    /// Run thread: how long it has spent held by pause or a resume delay, in ms, so loop timers
    /// (a While's limit, a timed For) don't count time spent paused.
    /// </summary>
    public double HeldMs { get; private set; }

    public bool IsPaused { get { lock (gate) return paused; } }

    /// <summary>How long until a resume takes effect, in ms; 0 when not waiting to resume.</summary>
    public double ResumeLeftMs
    {
        get { lock (gate) return paused ? 0 : Math.Max(0, resumeAtMs - clock.Elapsed.TotalMilliseconds); }
    }

    public void Pause() => Change(() => { paused = true; steps = 0; });

    /// <summary>Carries on after <paramref name="delayMs"/>; pressing Pause again in that time stays paused.</summary>
    public void Resume(int delayMs) => Change(() =>
    {
        paused = false;
        steps = 0;
        resumeAtMs = clock.Elapsed.TotalMilliseconds + Math.Max(0, delayMs);
    });

    /// <summary>While paused: lets exactly one more line run. Does nothing otherwise.</summary>
    public void Step() => Change(() => { if (paused) steps++; });

    /// <summary>Carries on from line <paramref name="index"/> (counted from 0), cutting short any Wait in progress.</summary>
    public void JumpTo(int index) => Change(() => jump = index);

    /// <summary>Back to running, with nothing pending; for a fresh start.</summary>
    public void Reset() => Change(() => { paused = false; steps = 0; jump = null; resumeAtMs = 0; });

    void Change(Action change)
    {
        lock (gate)
        {
            change();
            wake.Set();
        }
    }

    /// <summary>Takes a pending go-to-line, if there is one.</summary>
    public int? TakeJump()
    {
        lock (gate)
        {
            var target = jump;
            jump = null;
            return target;
        }
    }

    /// <summary>
    /// Run thread, before each line: runs any trigger waiting for a turn, holds while paused (until
    /// Resume, or Step lets this one line through) and through a resume delay. Returns false when
    /// a go-to-line is waiting instead (a trigger that restarts the run leaves one), or the run was stopped.
    /// </summary>
    public bool BeforeLine(CancellationToken cancel)
    {
        stepping = false;
        double started = clock.Elapsed.TotalMilliseconds;
        double served = 0;
        try { return HoldBeforeLine(cancel, ref served); }
        // Serve already counted the time triggers took.
        finally { HeldMs += clock.Elapsed.TotalMilliseconds - started - served; }
    }

    bool HoldBeforeLine(CancellationToken cancel, ref double served)
    {
        while (true)
        {
            if (cancel.IsCancellationRequested) return false;
            served += Serve();
            int waitMs;
            lock (gate)
            {
                wake.Reset();
                if (jump != null) return false;
                if (Volatile.Read(ref interruptWanted) == 1 && serving == 0 && interruptHandler != null) continue;
                if (paused)
                {
                    if (steps > 0)
                    {
                        steps--;
                        stepping = true;
                        return true;
                    }
                    waitMs = Timeout.Infinite;
                }
                else
                {
                    double left = resumeAtMs - clock.Elapsed.TotalMilliseconds;
                    if (left <= 0) return true;
                    waitMs = (int)Math.Ceiling(left);
                }
            }
            WaitHandle.WaitAny([wake.WaitHandle, cancel.WaitHandle], waitMs);
        }
    }

    /// <summary>
    /// Run thread: waits <paramref name="ms"/> of running time. Time spent paused (or waiting to
    /// resume, or running a trigger's lines) doesn't count, so a Wait picks up where it left off.
    /// Returns false when cut short by a go-to-line (a trigger that restarts the run leaves one) or by stopping.
    /// </summary>
    public bool Sleep(int ms, CancellationToken cancel)
    {
        double left = ms;
        double last = clock.Elapsed.TotalMilliseconds;
        // Whether the time since `last` was running time. It's decided when each stretch starts,
        // since a pause or resume pressed during it only takes effect from then on.
        bool counted = true;
        while (true)
        {
            if (cancel.IsCancellationRequested) return false;
            if (Volatile.Read(ref interruptWanted) == 1 && serving == 0)
            {
                // Settle the time so far, then let the trigger run; its time isn't the Wait's.
                lock (gate)
                {
                    double before = clock.Elapsed.TotalMilliseconds;
                    if (counted) left -= before - last;
                    else HeldMs += before - last;
                }
                Serve();
                last = clock.Elapsed.TotalMilliseconds;
            }
            int waitMs;
            lock (gate)
            {
                wake.Reset();
                if (jump != null) return false;
                if (Volatile.Read(ref interruptWanted) == 1 && serving == 0 && interruptHandler != null) continue;
                double now = clock.Elapsed.TotalMilliseconds;
                if (counted) left -= now - last;
                else HeldMs += now - last;
                last = now;
                if (counted && left <= 0) return true;

                if (paused && !stepping && steps > 0)
                {
                    // Step pressed while this line was frozen: let it finish.
                    steps--;
                    stepping = true;
                }
                bool counting = (!paused || stepping) && now >= resumeAtMs;
                counted = counting;
                if (counting && left <= 0) return true;
                waitMs = counting ? (int)Math.Ceiling(left)
                    : paused && !stepping ? Timeout.Infinite
                    : (int)Math.Ceiling(resumeAtMs - now);
            }
            WaitHandle.WaitAny([wake.WaitHandle, cancel.WaitHandle], waitMs == Timeout.Infinite ? Timeout.Infinite : Math.Max(1, waitMs));
        }
    }

    // ---------------------------------------------------------------- triggers that interrupt

    /// <summary>Runs the triggers waiting for a turn; set by the macro the run started with, for as long as it runs.</summary>
    Action? interruptHandler;
    /// <summary>1 while a trigger waits for its lines to run.</summary>
    int interruptWanted;
    /// <summary>1 while the run's thread is running triggers' lines (in <see cref="Serve"/>).</summary>
    int serving;
    /// <summary>Cancelled when a trigger asks for a turn, so a held key or drag lets go at once.</summary>
    CancellationTokenSource holdCut = new();

    /// <summary>Run thread: what to call when a trigger wants a turn; null when nothing does.</summary>
    public void SetInterrupts(Action? handler)
    {
        lock (gate)
        {
            interruptHandler = handler;
            Volatile.Write(ref interruptWanted, 0);
            if (holdCut.IsCancellationRequested) holdCut = new();
        }
    }

    /// <summary>
    /// Any thread: a trigger wants its lines run. The run's thread runs them at its next line or
    /// during the Wait it's in, at any depth (inside a function too), and a key or button it holds
    /// lets go at once. Then it carries on where it was.
    /// </summary>
    public void RequestInterrupt()
    {
        Volatile.Write(ref interruptWanted, 1);
        CancellationTokenSource cut;
        lock (gate)
        {
            cut = holdCut;
            wake.Set();
        }
        try { cut.Cancel(); } catch (ObjectDisposedException) { }
    }

    /// <summary>True while the run's thread is running a trigger's lines: what it was doing stands still.</summary>
    public bool IsServing => Volatile.Read(ref serving) == 1;

    /// <summary>
    /// A token for holding a key or button down: cancelled when the run is stopped or a trigger
    /// wants a turn. Dispose it after the hold.
    /// </summary>
    public CancellationTokenSource CutHolds(CancellationToken cancel)
    {
        lock (gate) return CancellationTokenSource.CreateLinkedTokenSource(cancel, holdCut.Token);
    }

    /// <summary>
    /// Run thread: runs the lines of the triggers waiting for a turn, if any (not when already
    /// running a trigger's). The time it takes counts as held, so loop timers and the Wait it
    /// interrupted don't count it. Returns that time, in ms.
    /// </summary>
    double Serve()
    {
        if (Volatile.Read(ref interruptWanted) == 0 || Volatile.Read(ref serving) == 1) return 0;
        Action? handler;
        lock (gate) handler = interruptHandler;
        if (handler == null) return 0;

        bool wasStepping = stepping;
        double held = HeldMs;
        double started = clock.Elapsed.TotalMilliseconds;
        Volatile.Write(ref serving, 1);
        try
        {
            while (true)
            {
                // A fresh one for the next hold; one asked for after this point cancels it again.
                lock (gate)
                    if (holdCut.IsCancellationRequested) holdCut = new();
                if (Interlocked.Exchange(ref interruptWanted, 0) == 0) break;
                handler();
            }
        }
        finally
        {
            Volatile.Write(ref serving, 0);
            stepping = wasStepping;
        }
        double spent = clock.Elapsed.TotalMilliseconds - started;
        HeldMs = held + spent;
        return spent;
    }
}
