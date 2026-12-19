using System;
using System.Collections.Generic;
using System.Threading;
using AutoClicker.Input;
using Avalonia;
using Avalonia.Input;

namespace AutoClicker.Core;

public interface IInputAction
{
    /// <summary>
    /// Do the thing once. Long actions (drags, macros) should give up promptly when
    /// <paramref name="cancel"/> fires, but must still release anything they are holding.
    /// </summary>
    void Perform(CancellationToken cancel);
}

public sealed class MouseClickAction(
    IInputBackend backend, ClickButton button, int clickCount, int holdMs, bool useFixedPosition,
    PixelPoint position, Humanizer? human = null)
    : IInputAction
{
    readonly Humanizer human = human ?? Humanizer.Off;

    public void Perform(CancellationToken cancel)
    {
        lock (InputGate.Lock)
        {
            IDisposable? aside = null;
            if (useFixedPosition)
            {
                var spot = human.Spread(position);
                human.MoveTo(backend, spot, cancel);
                human.Settle(cancel);
                aside = OwnWindows.StepAside(spot);
            }
            using (aside) backend.SendClick(button, clickCount, human.Vary(holdMs));
        }
    }
}

public sealed class KeyPressAction(IInputBackend backend, Key key, Modifiers modifiers, int holdMs, Humanizer? human = null)
    : IInputAction
{
    static readonly Modifiers[] Order = [Modifiers.Control, Modifiers.Shift, Modifiers.Alt, Modifiers.Meta];
    readonly Humanizer human = human ?? Humanizer.Off;

    public void Perform(CancellationToken cancel)
    {
        lock (InputGate.Lock)
        {
            var held = new List<Key>();
            foreach (var modifier in Order)
            {
                // A lone Shift (say) is the key itself; it isn't also held around itself.
                if (!modifiers.HasFlag(modifier) || KeyMap.ModifierOf(key) == modifier) continue;
                var modifierKey = KeyMap.ModifierKey(modifier);
                backend.SendKey(modifierKey, true);
                held.Add(modifierKey);
            }

            backend.SendKey(key, true);
            int hold = human.Vary(holdMs);
            if (hold > 0) Wait.For(hold, cancel);
            backend.SendKey(key, false);

            for (int i = held.Count - 1; i >= 0; i--)
                backend.SendKey(held[i], false);
        }
    }
}

/// <summary>
/// Presses a mouse button at one point, walks the cursor to another, and releases.
/// The cursor is moved in small steps because apps track drags through motion events;
/// teleporting from start to end reads as a click in most of them.
/// </summary>
public sealed class DragAction(
    IInputBackend backend, ClickButton button, PixelPoint from, PixelPoint to, int durationMs, Humanizer? human = null)
    : IInputAction
{
    const int StepIntervalMs = 10;
    readonly Humanizer human = human ?? Humanizer.Off;

    public void Perform(CancellationToken cancel)
    {
        lock (InputGate.Lock)
        {
            var start = human.Spread(from);
            var end = human.Spread(to);
            human.MoveTo(backend, start, cancel);
            human.Settle(cancel);
            using var aside = OwnWindows.StepAside(start, end);
            backend.SendMouseButton(button, true);
            try
            {
                Glide(backend, start, end, human.Vary(durationMs), cancel);
            }
            finally
            {
                // Always let go, even when stopped mid-drag, or the button stays stuck down.
                backend.SendMouseButton(button, false);
            }
        }
    }

    internal static void Glide(IInputBackend backend, PixelPoint from, PixelPoint to, int durationMs,
        CancellationToken cancel)
    {
        int steps = Math.Max(1, durationMs / StepIntervalMs);
        for (int i = 1; i <= steps; i++)
        {
            if (cancel.IsCancellationRequested) break;
            double progress = (double)i / steps;
            backend.SetCursorPosition(new PixelPoint(
                (int)Math.Round(from.X + (to.X - from.X) * progress),
                (int)Math.Round(from.Y + (to.Y - from.Y) * progress)));
            Wait.For(durationMs / steps, cancel);
        }
        backend.SetCursorPosition(to);
    }
}

/// <summary>
/// Lets runs that go at the same time take turns with the mouse and keyboard: each gesture (a
/// click with its cursor move, a key press, a drag) finishes before another run's starts, so
/// one never lands in the middle of another. Uncontended when only one run is going.
/// </summary>
public static class InputGate
{
    public static readonly object Lock = new();
}

static class Wait
{
    /// <summary>Sleeps, but wakes immediately if the run is cancelled.</summary>
    public static void For(int ms, CancellationToken cancel)
    {
        if (ms <= 0) return;
        try { cancel.WaitHandle.WaitOne(ms); }
        catch (ObjectDisposedException) { Thread.Sleep(ms); }
    }
}
