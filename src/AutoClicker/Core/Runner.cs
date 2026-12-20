using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace AutoClicker.Core;

/// <summary>Repeats an input action on a background thread with millisecond-accurate pacing.</summary>
public sealed class Runner
{
    Thread? thread;
    CancellationTokenSource? cancellation;
    volatile bool stopRequested;
    long count;

    public bool IsRunning
    {
        get { var t = thread; return t != null && t.IsAlive; }
    }

    public long Count => Interlocked.Read(ref count);

    /// <summary>
    /// Starts repeating <paramref name="action"/>. With a <paramref name="lag"/> governor, each cycle
    /// is stretched by its multiplier and late wake-ups are reported to it. <paramref name="startDelay"/>
    /// holds the first action back, e.g. while the lag monitor learns what the target normally looks like.
    /// </summary>
    public void Start(IInputAction action, double intervalMs, int jitterMs, long repeat, LagGovernor? lag = null,
        TimeSpan startDelay = default, RunControl? control = null, Humanizer? human = null)
    {
        Stop();
        stopRequested = false;
        cancellation = new CancellationTokenSource();
        var cancel = cancellation.Token;
        Interlocked.Exchange(ref count, 0);
        thread = new Thread(() => Loop(action, intervalMs, jitterMs, repeat, lag, startDelay, control, human ?? Humanizer.Off, cancel))
        {
            IsBackground = true,
            Priority = ThreadPriority.AboveNormal,
            Name = "AutoClicker.Runner"
        };
        thread.Start();
    }

    public void Stop()
    {
        stopRequested = true;
        // A macro can be mid-sequence; the token lets it abandon its remaining steps.
        try { cancellation?.Cancel(); } catch (ObjectDisposedException) { }
        var t = thread;
        if (t != null && t != Thread.CurrentThread)
            t.Join(2000);
    }

    void Loop(IInputAction action, double intervalMs, int jitterMs, long repeat, LagGovernor? lag,
        TimeSpan startDelay, RunControl? control, Humanizer human, CancellationToken cancel)
    {
        RunActivity.KeepTimersPrecise();
        // Windows' default timer resolution is ~15 ms, too coarse for short intervals.
        bool raisedTimerResolution = OperatingSystem.IsWindows() && WinMm.timeBeginPeriod(1) == 0;
        try
        {
            var rng = new Random();
            var clock = Stopwatch.StartNew();
            double next = 0;
            if (startDelay > TimeSpan.Zero) WaitUntil(clock, startDelay.TotalMilliseconds);
            next = clock.Elapsed.TotalMilliseconds;

            while (!stopRequested)
            {
                // A macro holds itself between lines; anything else is held here, between actions.
                if (control != null && action is not MacroAction)
                {
                    if (lag != null) lag.Quiet = true;
                    control.TakeJump();   // only macros have lines to go to
                    bool go = control.BeforeLine(cancel);
                    if (lag != null) lag.Quiet = false;
                    if (!go) continue;
                }
                double started = clock.Elapsed.TotalMilliseconds;
                action.Perform(cancel);
                if (stopRequested) break;
                long done = Interlocked.Increment(ref count);
                if (repeat > 0 && done >= repeat) break;
                if (action is MacroAction { EndRun: true }) break;   // a Stop line ran

                double delay = intervalMs;
                if (jitterMs > 0) delay += rng.Next(-jitterMs, jitterMs + 1);
                delay = human.Vary(delay);   // the same thread as the action, so it can share the humanizer
                if (delay < 1) delay = 1;
                // A macro says how long it spent sending input; its waits, checks and pauses don't count.
                double performMs = action is MacroAction macro ? macro.ActiveMs : clock.Elapsed.TotalMilliseconds - started;

                // Slowed for lag: stretch the whole cycle, not just the gap after it. With a
                // short interval and a long action (a held click, a macro) the gap is a sliver,
                // and doubling it alone would barely slow anything.
                double Planned(double multiplier) =>
                    multiplier > 1 ? Math.Max(delay, performMs) * multiplier : delay;

                double multiplierNow = lag?.Multiplier ?? 1;

                // If we fell far behind (e.g. a long key hold), don't burst to catch up.
                double now = clock.Elapsed.TotalMilliseconds;
                if (next < now - Planned(multiplierNow)) next = now;
                double cycleStart = next;

                // Only a wait that started ahead of time can wake late; if we were already
                // behind (a long macro, say) that's the action's doing, not lag.
                bool aheadOfTime = cycleStart + Planned(multiplierNow) > now;
                bool multiplierMoved = WaitUntil(clock, cycleStart, Planned, lag, multiplierNow, out next);
                if (aheadOfTime && !multiplierMoved && !stopRequested)
                    lag?.ReportLateness(clock.Elapsed.TotalMilliseconds - next);
            }
            // Ended by itself: a macro's "once the run ends" triggers that went off run now.
            if (!stopRequested && !cancel.IsCancellationRequested && action is MacroAction finished)
                finished.FinishRun(cancel);
        }
        finally
        {
            if (raisedTimerResolution) WinMm.timeEndPeriod(1);
        }
    }

    /// <summary>Waits until <paramref name="target"/> ms on <paramref name="clock"/>, or until stopped.</summary>
    void WaitUntil(Stopwatch clock, double target) =>
        WaitUntil(clock, 0, _ => target, null, 1, out _);

    /// <summary>
    /// Waits until <paramref name="cycleStart"/> plus the planned delay. The plan is re-read as it
    /// waits, so easing off a big slowdown takes effect now rather than after the long wait it set.
    /// Returns whether the multiplier changed meanwhile; <paramref name="target"/> is where it ended.
    /// </summary>
    bool WaitUntil(Stopwatch clock, double cycleStart, Func<double, double> planned, LagGovernor? lag,
        double multiplier, out double target)
    {
        bool moved = false;
        target = cycleStart + planned(multiplier);
        while (!stopRequested)
        {
            double current = lag?.Multiplier ?? 1;
            if (current != multiplier)
            {
                multiplier = current;
                moved = true;
                target = cycleStart + planned(multiplier);
            }

            double remaining = target - clock.Elapsed.TotalMilliseconds;
            if (remaining <= 0) return moved;
            if (remaining > 2)
                Thread.Sleep((int)Math.Min(remaining - 1, 50));
            else
                Thread.Yield();
        }
        return moved;
    }

    static class WinMm
    {
        [DllImport("winmm.dll")]
        public static extern uint timeBeginPeriod(uint uPeriod);

        [DllImport("winmm.dll")]
        public static extern uint timeEndPeriod(uint uPeriod);
    }
}
