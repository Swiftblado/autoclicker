using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AutoClicker.Input;
using Avalonia;
using Avalonia.Input;

namespace AutoClicker.Core;

/// <summary>Runs every step of a <see cref="Macro"/> once, in order.</summary>
public sealed class MacroAction : IInputAction
{
    static readonly Modifiers[] ModifierOrder = [Modifiers.Control, Modifiers.Shift, Modifiers.Alt, Modifiers.Meta];

    readonly IInputBackend backend;
    readonly List<MacroStep> steps;
    readonly RunControl control;
    readonly LagGovernor? lag;
    readonly Humanizer human;
    /// <summary>Where this macro's lines come from, for the live check view: "" for the macro run, "“name” " for a function.</summary>
    readonly string labelPrefix;
    int currentStepIndex = -1;

    /// <summary>
    /// Index of the step currently executing (or held before, while paused), or -1 between passes
    /// and when not running. Written by the run thread, read by the UI thread.
    /// </summary>
    public int CurrentStepIndex => Volatile.Read(ref currentStepIndex);

    /// <param name="control">Pause, step and go-to-line from outside; a fresh one when not given.</param>
    /// <param name="lag">Told when the macro is only waiting or looking, so lag protection doesn't judge those times.</param>
    /// <param name="human">Human-like input, or <see cref="Humanizer.Off"/> (the default) for exact input.</param>
    public MacroAction(IInputBackend backend, Macro macro, RunControl? control = null, LagGovernor? lag = null, Humanizer? human = null)
        : this(backend, macro, control ?? new RunControl(), lag, human ?? Humanizer.Off, callers: [], arguments: null, callerValues: null, caller: null)
    {
    }

    /// <param name="callers">
    /// For a function: the names of the macros running it, outermost first. A function that would
    /// run one of them again is left out (its line does nothing), so a loop of functions can't
    /// go on for ever. Empty for the macro the run started with.
    /// </param>
    /// <param name="arguments">For a function: the values its Function line gives its parameters.</param>
    /// <param name="caller">For a function: the macro running it, whose window it uses if it has none of its own.</param>
    /// <param name="callerValues">For a function: the parameter values of the macro running it, for "{name}" arguments.</param>
    /// <param name="label">For a trigger's lines: what to call them in the live check view (they run like a function).</param>
    MacroAction(IInputBackend backend, Macro macro, RunControl control, LagGovernor? lag, Humanizer human, IReadOnlyList<string> callers,
        IReadOnlyDictionary<string, string>? arguments, IReadOnlyDictionary<string, string>? callerValues, MacroAction? caller, string? label = null)
    {
        this.backend = backend;
        this.caller = caller;
        window = macro.Window?.Clone();
        this.control = control;
        this.lag = lag;
        this.human = human;
        nested = callers.Count > 0 || label != null;
        labelPrefix = label != null ? label + " " : nested ? "“" + callers[^1] + "” " : "";

        // Parameters get their values now, once; the lines are copies with those values filled in
        // (a copy also keeps edits made in the UI while this runs out of what's executing).
        values = MacroParameters.Resolve(macro.Parameters, arguments, callerValues);
        steps = MacroParameters.Apply(macro.Steps, values);
        blocks = MacroBlocks.Analyze(steps);

        // Functions are read from the library now, once, like the lines themselves.
        IReadOnlyList<string> chain = macro.Name is { Length: > 0 } self && !nested ? [self] : callers;
        foreach (var step in steps)
        {
            if (step.Kind != StepKind.Function || functions.ContainsKey(step)) continue;
            functions[step] = Load(step.MacroName, step.Arguments, chain);
        }

        // Triggers belong to the macro the run started with; a function's own triggers don't run.
        // A trigger's lines run like a function made of them, with this macro's parameter values.
        if (!nested)
            for (int t = 0; t < macro.Triggers.Count; t++)
            {
                var trigger = macro.Triggers[t];
                if (!trigger.Enabled) continue;
                var lines = new Macro
                {
                    Steps = trigger.Steps,
                    Parameters = macro.Parameters.Select(p => new MacroParameter { Name = p.Name, Kind = p.Kind, Default = values.GetValueOrDefault(p.Name, p.Default) }).ToList()
                };
                triggers.Add(new TriggerState(trigger, t + 1, MacroParameters.Apply(trigger.Condition, values),
                    new MacroAction(backend, lines, control, lag, human, chain, null, null, this, "trigger " + (t + 1))));
            }
    }

    /// <summary>A saved macro ready to run as a function; null when it can't be (missing, or it would run itself).</summary>
    MacroAction? Load(string? name, IReadOnlyDictionary<string, string>? arguments, IReadOnlyList<string> chain)
    {
        name ??= "";
        bool loops = chain.Contains(name, StringComparer.OrdinalIgnoreCase) || chain.Count >= MaxFunctionDepth;
        var called = loops || name.Length == 0 ? null : MacroLibrary.Load(name);
        return called == null ? null : new MacroAction(backend, called, control, lag, human, [.. chain, name], arguments, values, this);
    }

    /// <summary>How deep functions may run inside functions.</summary>
    public const int MaxFunctionDepth = 16;

    /// <summary>Set for a function's lines: a go-to-line pressed meanwhile is for the macro that ran it.</summary>
    readonly bool nested;

    /// <summary>For a function: the macro running it.</summary>
    readonly MacroAction? caller;

    /// <summary>The window the macro was made for, if any.</summary>
    readonly MacroWindow? window;

    /// <summary>Set once the lines have been fitted to the window (on the first pass).</summary>
    bool placed;

    /// <summary>How the lines were moved to fit the window; null when they weren't.</summary>
    WindowFit? fit;

    /// <summary>Why the run ended early, in words for the user (its window wasn't found, say); null otherwise.</summary>
    public string? EndNote { get; private set; }

    /// <summary>
    /// On the first pass: finds the window the macro was made for, puts it in front and fits every
    /// line, check and trigger to where it is now. A function made for no window of its own takes
    /// the window of the macro running it. False when the window isn't open.
    /// </summary>
    bool Place()
    {
        if (placed) return true;
        if (window != null && WindowFinder.Supported)
        {
            if (WindowFinder.Frontmost(window.Title) is not { } found)
            {
                EndNote = "No " + (window.Title.Length == 0 ? "window" : "window with “" + window.Title + "” in its title") +
                          " is open" + (nested ? " for the function “" + labelPrefix.Trim().Trim('“', '”') + "”" : "") + ".";
                return false;
            }
            fit = new WindowFit(window.Inside, WindowFinder.BringForward(found).Inside);
        }
        else if (window == null) fit = caller?.fit;
        placed = true;
        if (fit is { Unchanged: false } moved)
        {
            moved.Apply(steps);
            foreach (var trigger in triggers) moved.Apply(trigger.Condition);
        }
        return true;
    }

    /// <summary>This macro's parameter values, by name.</summary>
    readonly Dictionary<string, string> values;

    /// <summary>Each Function line's macro, ready to run; null when it can't be (missing, or it would run itself).</summary>
    readonly Dictionary<MacroStep, MacroAction?> functions = new(ReferenceEqualityComparer.Instance);

    /// <summary>Decoded pictures for image checks, by check; decoded once, not on every pass. Shared with watchers.</summary>
    readonly ConcurrentDictionary<MacroStep, ImageTemplate?> templates = new(ReferenceEqualityComparer.Instance);

    readonly MacroBlocks blocks;

    /// <summary>Set when a Stop line ran: the runner ends the run after this pass.</summary>
    public bool EndRun { get; private set; }

    /// <summary>
    /// How long the last pass spent clicking, dragging and pressing keys, in ms; waits, checks and
    /// pauses left out. Lag protection stretches the gap after a pass by this, not by the whole pass.
    /// </summary>
    public double ActiveMs { get; private set; }

    /// <summary>A While or For that's going round: where it starts and how far it's got.</summary>
    sealed class Loop(int start, double now)
    {
        public int Start { get; } = start;
        /// <summary>Times below are on <see cref="MacroAction.Now"/>, which leaves out time spent paused.</summary>
        public double StartMs { get; } = now;
        public int Rounds { get; set; }
        /// <summary>When a While last looked at its condition.</summary>
        public double LastCheckMs { get; set; } = now;
        /// <summary>When the current round began.</summary>
        public double RoundStartMs { get; set; } = now;

        // A While watching its condition while its lines run (see WatchMode).
        /// <summary>Stops the watcher.</summary>
        public CancellationTokenSource? WatchStop { get; set; }
        /// <summary>Stop when found: cancelled by the watcher to cut the loop's lines off. The lines run under its token.</summary>
        public CancellationTokenSource? Cut { get; set; }
        int found;
        /// <summary>Set by the watcher once the condition stopped being true (or a stop-at-once loop ran out of time).</summary>
        public bool Found { get => Volatile.Read(ref found) == 1; set => Volatile.Write(ref found, value ? 1 : 0); }
        public bool Watching => WatchStop != null;
        /// <summary>Its lines were cut off by its own watcher (or by stopping).</summary>
        public bool WasCut => Cut?.IsCancellationRequested == true;

        public void Close()
        {
            var stop = WatchStop;
            WatchStop = null;
            try { stop?.Cancel(); } catch (ObjectDisposedException) { }
            var cut = Cut;
            Cut = null;
            // The watcher may still be finishing a look; it ignores a disposed source.
            if (cut != null) Task.Delay(5_000).ContinueWith(_ => cut.Dispose());
            stop?.Dispose();
        }
    }

    readonly Stopwatch clock = Stopwatch.StartNew();

    /// <summary>Running time in ms, not counting time held by pause.</summary>
    double Now => clock.Elapsed.TotalMilliseconds - control.HeldMs;

    public void Perform(CancellationToken cancel)
    {
        EndRun = false;
        ActiveMs = 0;
        // Badly nested blocks can't run; the editor won't start such a macro, but a key binding
        // saved elsewhere might hold one.
        if (blocks.Problem != null) return;
        if (!Place())
        {
            EndRun = true;
            return;
        }

        var loops = new List<Loop>();
        var watching = StartTriggers(cancel);
        try
        {
            int i = 0;
            while (i < steps.Count)
            {
                if (cancel.IsCancellationRequested) return;
                if (Volatile.Read(ref endRunRequested))
                {
                    // A trigger's Stop line: the go-to-line it left to get out of functions is done with.
                    control.TakeJump();
                    EndRun = true;
                    return;
                }
                // A loop that stops when found was cut off: carry on after its End while.
                int cut = loops.FindIndex(loop => loop.WasCut);
                if (cut >= 0)
                {
                    i = blocks.End[loops[cut].Start] + 1;
                    CloseFrom(loops, cut);
                    continue;
                }
                var token = TokenOf(loops, cancel);
                if (token.IsCancellationRequested) continue;

                Volatile.Write(ref currentStepIndex, i);
                Quiet(true);
                if (!control.BeforeLine(token))
                {
                    if (cancel.IsCancellationRequested) return;
                    if (token.IsCancellationRequested) continue;   // cut off: see the top
                    // A go-to-line names a line of the macro the run started with: leave it for that one.
                    if (nested) return;
                    if (control.TakeJump() is { } jumpTo) i = Jump(loops, jumpTo);
                    continue;
                }
                var step = steps[i];

                switch (step.Kind)
                {
                    case StepKind.If:
                        i = TakeBranch(i, token);
                        continue;

                    // Reached by finishing the part above it: that part ran, so skip the rest of the If.
                    case StepKind.ElseIf or StepKind.Else:
                        i = blocks.End[i] + 1;
                        continue;

                    case StepKind.While:
                    {
                        Drop(loops, i);
                        var loop = new Loop(i, Now);
                        bool holds = Holds(step, token, i);
                        if (token.IsCancellationRequested) continue;
                        loop.LastCheckMs = Now;
                        if (holds)
                        {
                            loops.Add(loop);
                            Watch(loop, step, i, token);
                            i++;
                        }
                        else i = blocks.End[i] + 1;
                        continue;
                    }

                    case StepKind.EndWhile:
                    {
                        int start = blocks.Open[i];
                        var opener = steps[start];
                        var loop = Find(loops, start, Now);
                        double Ran() => Now - loop.StartMs;

                        if (loop.Watching)
                        {
                            // Its watcher looks while the lines run; here only its word counts.
                            if (loop.Found || (opener.LimitMs > 0 && Ran() >= opener.LimitMs))
                            {
                                Close(loops, loop);
                                i++;
                                continue;
                            }
                            // Rounds keep the pace they had when the condition was only looked at
                            // here: none starts sooner than the interval after the last one began
                            // (and never flat out). Found meanwhile, it ends without another round.
                            double pace = Math.Max(1, opener.IntervalMs) - (Now - loop.RoundStartMs);
                            bool cutShort = false;
                            while (pace >= 1 && !loop.Found)
                            {
                                if (!control.Sleep((int)Math.Ceiling(Math.Min(pace, 15)), token)) { cutShort = true; break; }
                                if (opener.LimitMs > 0 && Ran() >= opener.LimitMs) break;
                                pace = Math.Max(1, opener.IntervalMs) - (Now - loop.RoundStartMs);
                            }
                            if (cutShort) continue;   // see the top
                            if (loop.Found || (opener.LimitMs > 0 && Ran() >= opener.LimitMs))
                            {
                                Close(loops, loop);
                                i++;
                                continue;
                            }
                            loop.RoundStartMs = Now;
                            i = start + 1;
                            continue;
                        }

                        if (opener.LimitMs > 0 && Ran() >= opener.LimitMs)
                        {
                            Close(loops, loop);
                            i++;
                            continue;
                        }
                        // Look again no sooner than the loop's interval after the last look.
                        double rest = opener.IntervalMs - (Now - loop.LastCheckMs);
                        if (opener.LimitMs > 0) rest = Math.Min(rest, opener.LimitMs - Ran());
                        if (rest >= 1 && !control.Sleep((int)Math.Ceiling(rest), token)) continue;   // cut short: see the top
                        if (opener.LimitMs > 0 && Ran() >= opener.LimitMs)
                        {
                            Close(loops, loop);
                            i++;
                            continue;
                        }

                        Volatile.Write(ref currentStepIndex, start);
                        bool holds = Holds(opener, token, start);
                        loop.LastCheckMs = Now;
                        if (token.IsCancellationRequested) continue;
                        if (holds)
                        {
                            // Jumped into from outside, a watching loop starts watching now.
                            Watch(loop, opener, start, token);
                            i = start + 1;
                        }
                        else
                        {
                            Close(loops, loop);
                            i++;
                        }
                        continue;
                    }

                    case StepKind.For:
                    {
                        Drop(loops, i);
                        bool none = step.ForSeconds ? step.DurationMs <= 0 : step.Count <= 0;
                        if (none)
                        {
                            i = blocks.End[i] + 1;
                            continue;
                        }
                        loops.Add(new Loop(i, Now));
                        i++;
                        continue;
                    }

                    case StepKind.EndFor:
                    {
                        int start = blocks.Open[i];
                        var opener = steps[start];
                        var loop = Find(loops, start, Now);
                        loop.Rounds++;
                        // Time is only looked at between rounds, so a round is never cut off halfway.
                        bool done = opener.ForSeconds
                            ? Now - loop.StartMs >= opener.DurationMs
                            : loop.Rounds >= opener.Count;
                        if (done)
                        {
                            Close(loops, loop);
                            i++;
                            continue;
                        }
                        // A timed loop whose round takes no time at all would spin flat out.
                        if (opener.ForSeconds && Now - loop.RoundStartMs < 1 && !control.Sleep(1, token)) continue;
                        loop.RoundStartMs = Now;
                        i = start + 1;
                        continue;
                    }

                    case StepKind.GoTo:
                    {
                        int target = Math.Clamp(step.Line, 1, steps.Count) - 1;
                        // A loop made of jumps could otherwise spin flat out; 1 ms costs nothing next to a step.
                        if (target <= i && !control.Sleep(1, token)) continue;
                        i = Jump(loops, target);
                        continue;
                    }

                    case StepKind.Stop:
                        EndRun = true;
                        return;

                    // The function's lines run here, whole; a Stop among them ends the whole run.
                    // A loop around it that stops at once stops the function too.
                    case StepKind.Function:
                        if (functions.GetValueOrDefault(step) is { } function)
                        {
                            function.Perform(token);
                            ActiveMs += function.ActiveMs;
                            if (function.EndRun)
                            {
                                EndRun = true;
                                EndNote ??= function.EndNote;
                                return;
                            }
                        }
                        break;

                    // End if needs nothing; a lone old check can't run (Problem() reports it).
                    case StepKind.EndIf or StepKind.Check:
                        break;

                    // Waits leave the mouse and keyboard free for another run, and can be paused
                    // or cut short by a go-to-line.
                    case StepKind.Wait:
                        if (!control.Sleep(human.Vary(human.Spread(step.DurationMs, step.VaryMs)), token)) continue;
                        break;

                    default:
                        RunInput(step, token, i);
                        break;
                }
                i++;
            }
        }
        finally
        {
            CloseFrom(loops, 0);
            watching?.Dispose();
            Quiet(false);
            Volatile.Write(ref currentStepIndex, -1);
        }
    }

    void Quiet(bool quiet)
    {
        if (lag != null) lag.Quiet = quiet;
    }

    /// <summary>The token the next line runs under: the innermost loop that stops at once when found, or the run's own.</summary>
    static CancellationToken TokenOf(List<Loop> loops, CancellationToken run)
    {
        for (int k = loops.Count - 1; k >= 0; k--)
            if (loops[k].Cut is { } cut)
            {
                try { return cut.Token; }
                catch (ObjectDisposedException) { }
            }
        return run;
    }

    /// <summary>
    /// Starts watching a While's condition while its lines run, unless it only looks after each
    /// round (or already watches). Once the condition stops being true the watcher marks the loop
    /// found, and for "stop when found" cuts its lines off on the spot.
    /// </summary>
    void Watch(Loop loop, MacroStep opener, int line, CancellationToken token)
    {
        if (opener.Watch == WatchMode.AfterRound || loop.Watching) return;
        var stop = new CancellationTokenSource();
        loop.WatchStop = stop;
        if (opener.Watch == WatchMode.StopAtOnce) loop.Cut = CancellationTokenSource.CreateLinkedTokenSource(token);
        var cut = loop.Cut;
        var stopToken = stop.Token;
        Task.Run(() =>
        {
            int gap = Math.Max(1, opener.IntervalMs);   // 0 = nonstop, with a breath between looks
            while (!stopToken.WaitHandle.WaitOne(gap))
            {
                if (control.IsPaused || control.IsServing) continue;   // the loop stands still meanwhile
                bool timeUp = opener.Watch == WatchMode.StopAtOnce && opener.LimitMs > 0 && Now - loop.StartMs >= opener.LimitMs;
                if (!timeUp)
                {
                    bool holds = Holds(opener, stopToken, line);
                    if (stopToken.IsCancellationRequested) return;
                    if (holds) continue;
                }
                loop.Found = true;
                try { cut?.Cancel(); } catch (ObjectDisposedException) { }
                return;
            }
        }, CancellationToken.None);
    }

    void Close(List<Loop> loops, Loop loop)
    {
        int at = loops.IndexOf(loop);
        if (at >= 0) CloseFrom(loops, at);
        else loop.Close();
    }

    /// <summary>Ends the loop at <paramref name="from"/> and every loop inside it.</summary>
    static void CloseFrom(List<Loop> loops, int from)
    {
        for (int k = loops.Count - 1; k >= from; k--)
        {
            loops[k].Close();
            loops.RemoveAt(k);
        }
    }

    /// <summary>
    /// Carries on from line <paramref name="target"/> (from 0). Leaving a loop ends it; loops the
    /// target is inside keep going. Returns the target.
    /// </summary>
    int Jump(List<Loop> loops, int target)
    {
        target = Math.Clamp(target, 0, Math.Max(0, steps.Count - 1));
        for (int k = loops.Count - 1; k >= 0; k--)
        {
            var loop = loops[k];
            if (target >= loop.Start && target <= blocks.End[loop.Start]) continue;
            loop.Close();
            loops.RemoveAt(k);
        }
        return target;
    }

    /// <summary>
    /// Works out an If: tries its condition, then each Else if in turn, and returns the first line
    /// of the part that runs, or the line after End if when none does.
    /// </summary>
    int TakeBranch(int index, CancellationToken cancel)
    {
        // The If and its Else ifs all look at the same moment, with one grab of each area.
        using var once = ScreenCapture.Share();
        int part = index;
        while (true)
        {
            var step = steps[part];
            switch (step.Kind)
            {
                case StepKind.If or StepKind.ElseIf:
                    Volatile.Write(ref currentStepIndex, part);
                    if (Holds(step, cancel, part)) return part + 1;
                    if (cancel.IsCancellationRequested) return index;   // cut off before deciding: the top sorts it out
                    part = blocks.Next[part];
                    break;
                default:
                    // Else runs its part; End if means nothing matched.
                    return part + 1;
            }
        }
    }

    ImageTemplate? TemplateOf(MacroStep check) =>
        templates.GetOrAdd(check, c => c.Target == CheckTarget.Image ? ImageTemplate.FromBase64(c.ImagePng) : null);

    /// <summary>Whether a line's condition is true on screen right now.</summary>
    bool Holds(MacroStep step, CancellationToken cancel, int line) =>
        step.Condition != null && Holds(step.Condition, cancel, labelPrefix + "line " + (line + 1));

    bool Holds(Condition condition, CancellationToken cancel, string label)
    {
        // One grab of each area for the whole condition: its checks see the same moment.
        using var once = ScreenCapture.Share();
        return condition.Evaluate(check => !cancel.IsCancellationRequested && See(check, label, measure: false) != null);
    }

    /// <summary>One look for a check, reported to the live view.</summary>
    Found? See(MacroStep check, string label, bool measure)
    {
        var result = ScreenCheck.Look(check, TemplateOf(check), measure);
        LiveChecks.Report(check, result, label);
        return result.Hit;
    }

    /// <summary>The running loop that starts at <paramref name="start"/>. One jumped into from outside starts now.</summary>
    static Loop Find(List<Loop> loops, int start, double now)
    {
        int at = loops.FindLastIndex(loop => loop.Start == start);
        if (at >= 0)
        {
            // Anything opened after it and still listed was left without finishing.
            CloseFrom(loops, at + 1);
            return loops[at];
        }
        var fresh = new Loop(start, now);
        loops.Add(fresh);
        return fresh;
    }

    /// <summary>Forgets the loop starting at <paramref name="start"/>, so reaching its first line again starts it over.</summary>
    static void Drop(List<Loop> loops, int start)
    {
        for (int k = loops.Count - 1; k >= 0; k--)
            if (loops[k].Start == start)
            {
                loops[k].Close();
                loops.RemoveAt(k);
            }
    }

    // ---------------------------------------------------------------- triggers

    /// <summary>A trigger as this run uses it.</summary>
    sealed class TriggerState(MacroTrigger trigger, int number, Condition? condition, MacroAction action)
    {
        public MacroTrigger Trigger { get; } = trigger;
        public int Number { get; } = number;
        public Condition? Condition { get; } = condition;
        /// <summary>Its lines, ready to run.</summary>
        public MacroAction Action { get; } = action;
        /// <summary>When it last ran (Every), on the action's clock.</summary>
        public double LastMs { get; set; } = double.NaN;
        /// <summary>When seen: ready to fire again (its condition has been false since it last fired).</summary>
        public bool Armed { get; set; } = true;
        /// <summary>After the run: it went off, so its lines run once the run has ended. Set on a watcher thread, read by the runner's.</summary>
        public bool Pending { get => Volatile.Read(ref pending) == 1; set => Volatile.Write(ref pending, value ? 1 : 0); }
        int pending;
        /// <summary>Resume or restart: it went off and waits for the run's thread to run its lines.</summary>
        public bool Wanted { get => Volatile.Read(ref wanted) == 1; set => Volatile.Write(ref wanted, value ? 1 : 0); }
        int wanted;
        /// <summary>Set once the run's thread has run (or dropped) its lines.</summary>
        public ManualResetEventSlim Done { get; } = new(false);
    }

    readonly List<TriggerState> triggers = [];
    /// <summary>Set by a trigger whose lines ran a Stop line: the macro ends.</summary>
    bool endRunRequested;

    /// <summary>
    /// Starts the triggers' watchers for this pass, and lets them interrupt it; disposing stops
    /// them and waits for them.
    /// </summary>
    IDisposable? StartTriggers(CancellationToken cancel)
    {
        if (triggers.Count == 0) return null;
        Volatile.Write(ref endRunRequested, false);
        foreach (var state in triggers) state.Wanted = false;
        control.SetInterrupts(() => ServeTriggers(cancel));
        var stop = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        var tasks = triggers.Select(t => Task.Run(() => WatchTrigger(t, stop.Token), CancellationToken.None)).ToArray();
        return new Stopper(() =>
        {
            control.SetInterrupts(null);
            stop.Cancel();
            try { Task.WaitAll(tasks, 10_000); } catch (AggregateException) { }
            stop.Dispose();
        });
    }

    sealed class Stopper(Action stop) : IDisposable
    {
        public void Dispose() => stop();
    }

    void WatchTrigger(TriggerState state, CancellationToken stop)
    {
        var trigger = state.Trigger;
        bool afterRun = trigger.Then == TriggerThen.AfterRun;
        int gap = Math.Max(1, trigger.IntervalMs);
        if (trigger.Kind == TriggerKind.Every && double.IsNaN(state.LastMs)) state.LastMs = Now;
        while (!stop.IsCancellationRequested)
        {
            // Gone off already: it runs once, when the run ends, however often it's seen.
            if (afterRun && state.Pending) return;
            int wait = trigger.Kind == TriggerKind.Every
                ? (int)Math.Clamp(state.LastMs + gap - Now, 1, gap)
                : gap;
            if (stop.WaitHandle.WaitOne(wait)) return;
            // Paused, or another trigger's lines running: the macro stands still, and so does this.
            if (control.IsPaused || control.IsServing) continue;

            bool fire;
            if (trigger.Kind == TriggerKind.Every) fire = Now - state.LastMs >= gap;
            else
            {
                bool holds = state.Condition != null && Holds(state.Condition, stop, "trigger " + state.Number);
                if (stop.IsCancellationRequested) return;
                fire = holds && state.Armed;
                state.Armed = !holds;
            }
            if (!fire) continue;
            if (afterRun)
            {
                state.Pending = true;
                return;
            }

            // The run's thread runs the lines, wherever it is: see RunControl.RequestInterrupt.
            state.Done.Reset();
            state.Wanted = true;
            control.RequestInterrupt();
            WaitHandle.WaitAny([state.Done.WaitHandle, stop.WaitHandle]);
            if (stop.IsCancellationRequested)
            {
                state.Wanted = false;
                return;
            }
            state.LastMs = Now;
        }
    }

    /// <summary>
    /// The run's thread, called from wherever it is (between lines, in a Wait, inside a function):
    /// runs the lines of each trigger that went off. Then the macro carries on where it was, or
    /// starts the pass over (a go-to-line to its first line takes it out of any function and loop).
    /// </summary>
    void ServeTriggers(CancellationToken run)
    {
        bool restart = false;
        foreach (var state in triggers)
        {
            if (!state.Wanted) continue;
            if (!run.IsCancellationRequested && !Volatile.Read(ref endRunRequested))
            {
                state.Action.Perform(run);
                if (state.Action.EndRun)
                {
                    EndNote ??= state.Action.EndNote;
                    Volatile.Write(ref endRunRequested, true);
                }
                else if (state.Trigger.Then == TriggerThen.Restart) restart = true;
            }
            state.Wanted = false;
            state.Done.Set();
        }
        // After all of them, or the go-to-line would cut the next one's lines short.
        if ((restart || Volatile.Read(ref endRunRequested)) && !run.IsCancellationRequested) control.JumpTo(0);
    }

    /// <summary>
    /// Once the run has ended by itself (its repeats done, or a Stop line): runs the lines of each
    /// "after the run ends" trigger that went off during it, once each, in order. Not when it was stopped.
    /// </summary>
    public void FinishRun(CancellationToken cancel)
    {
        foreach (var state in triggers)
        {
            if (!state.Pending) continue;
            state.Pending = false;
            if (cancel.IsCancellationRequested) continue;
            state.Action.Perform(cancel);
            // A Stop line among them skips the rest.
            if (state.Action.EndRun)
            {
                EndNote ??= state.Action.EndNote;
                return;
            }
        }
    }

    // ---------------------------------------------------------------- input

    /// <summary>
    /// A click, drag, move, scroll or key press. Any screen check aiming it looks first, outside
    /// the input lock; if it finds nothing the line is skipped. Then the gesture runs whole, before
    /// another run's gesture can start (a loop that stops at once can cut a held key or drag short).
    /// </summary>
    void RunInput(MacroStep step, CancellationToken cancel, int line)
    {
        var from = step.From;
        var to = step.To;
        PixelRect? fromBox = null, toBox = null;
        if (step.Kind is StepKind.Click or StepKind.Drag)
        {
            string label = labelPrefix + "line " + (line + 1);
            if (step.FromCheck != null)
            {
                if (See(step.FromCheck, label, measure: true) is not { } found) return;
                from = ScreenCheck.SpotIn(step.FromCheck, found.Box);
                fromBox = found.Box;
            }
            if (step.Kind == StepKind.Drag && step.ToCheck != null)
            {
                if (See(step.ToCheck, label, measure: true) is not { } found) return;
                to = ScreenCheck.SpotIn(step.ToCheck, found.Box);
                toBox = found.Box;
            }
        }
        if (cancel.IsCancellationRequested) return;

        Quiet(false);
        // A trigger going off lets go of a held key or button at once (the hold isn't redone).
        using var holds = control.CutHolds(cancel);
        long started = Stopwatch.GetTimestamp();
        try
        {
            lock (InputGate.Lock)
            {
                switch (step.Kind)
                {
                    case StepKind.Move when step.MoveBy:
                        RunMoveBy(step.ToX, step.ToY, step.DurationMs, holds.Token);
                        break;

                    case StepKind.Move:
                        human.MoveTo(backend, to, cancel);
                        break;

                    case StepKind.Click:
                    {
                        // A click where the mouse already is goes wherever the user put it.
                        IDisposable? aside = null;
                        if (!step.AtCursor || step.FromCheck != null)
                        {
                            var spot = human.Spread(from, fromBox);
                            human.MoveTo(backend, spot, cancel);
                            human.Settle(cancel);
                            aside = OwnWindows.StepAside(spot);
                        }
                        using (aside)
                            backend.SendClick(step.Button, Math.Max(1, step.ClickCount),
                                human.Vary(human.Spread(Math.Max(0, step.HoldMs), step.VaryMs)));
                        break;
                    }

                    case StepKind.Scroll:
                    {
                        IDisposable? aside = null;
                        if (!step.AtCursor)
                        {
                            human.MoveTo(backend, from, cancel);
                            human.Settle(cancel);
                            aside = OwnWindows.StepAside(from);
                        }
                        int notches = Math.Max(0, step.Notches);
                        using (aside)
                            backend.SendScroll(
                                step.ScrollDirection switch { ScrollDirection.Up => notches, ScrollDirection.Down => -notches, _ => 0 },
                                step.ScrollDirection switch { ScrollDirection.Right => notches, ScrollDirection.Left => -notches, _ => 0 });
                        break;
                    }

                    case StepKind.Drag:
                        RunDrag(step.Button, human.Spread(from, fromBox), human.Spread(to, toBox),
                            human.Vary(human.Spread(step.DurationMs, step.VaryMs, floor: 10)), cancel, holds.Token);
                        break;

                    case StepKind.Key:
                        RunKey(step, holds.Token);
                        break;
                }
            }
        }
        finally
        {
            ActiveMs += Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        }
    }

    /// <summary>
    /// Relative mouse motion, as a real mouse sends it: at once, or spread over
    /// <paramref name="durationMs"/> in small pieces (about one every 8 ms) that add up exactly.
    /// </summary>
    void RunMoveBy(int right, int down, int durationMs, CancellationToken cancel)
    {
        if (right == 0 && down == 0) return;
        int pieces = durationMs <= 0 ? 1 : Math.Clamp(durationMs / 8, 1, Math.Max(Math.Abs(right), Math.Abs(down)));
        int sentX = 0, sentY = 0;
        long start = Stopwatch.GetTimestamp();
        for (int i = 1; i <= pieces; i++)
        {
            if (i > 1)
            {
                // keep to the clock, not to the sleeps, so the whole move takes the time asked
                double due = (double)durationMs * (i - 1) / pieces - Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                if (due > 0) Wait.For((int)Math.Ceiling(due), cancel);
                if (cancel.IsCancellationRequested) return;
            }
            int x = (int)Math.Round((double)right * i / pieces) - sentX, y = (int)Math.Round((double)down * i / pieces) - sentY;
            if (x != 0 || y != 0) backend.SendMouseMove(x, y);
            sentX += x; sentY += y;
        }
    }

    /// <param name="hold">Cuts the drag short once the button is down: it jumps to the end and lets go.</param>
    void RunDrag(ClickButton button, PixelPoint from, PixelPoint to, int durationMs, CancellationToken cancel, CancellationToken hold)
    {
        human.MoveTo(backend, from, cancel);
        human.Settle(cancel);
        using var aside = OwnWindows.StepAside(from, to);
        backend.SendMouseButton(button, true);
        try
        {
            DragAction.Glide(backend, from, to, durationMs, hold);
        }
        finally
        {
            // Always let go, even when stopped mid-drag, or the button stays stuck down.
            backend.SendMouseButton(button, false);
        }
    }

    void RunKey(MacroStep step, CancellationToken cancel)
    {
        if (step.Key == Key.None) return;

        var held = new List<Key>();
        try
        {
            foreach (var modifier in ModifierOrder)
            {
                // A lone Shift (say) is the key itself; it isn't also held around itself.
                if (!step.Modifiers.HasFlag(modifier) || KeyMap.ModifierOf(step.Key) == modifier) continue;
                var modifierKey = KeyMap.ModifierKey(modifier);
                backend.SendKey(modifierKey, true);
                held.Add(modifierKey);
            }

            backend.SendKey(step.Key, true);
            Wait.For(human.Vary(human.Spread(step.DurationMs, step.VaryMs)), cancel);
            backend.SendKey(step.Key, false);
        }
        finally
        {
            // Always release, even if a send above threw or the hold was cancelled.
            for (int i = held.Count - 1; i >= 0; i--)
                backend.SendKey(held[i], false);
        }
    }
}
