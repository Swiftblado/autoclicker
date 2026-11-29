using System;
using System.Threading;
using AutoClicker.Input;
using Avalonia;

namespace AutoClicker.Core;

/// <summary>
/// "Human-like input": small, natural-looking differences that keep a run from looking
/// machine-perfect, while it still does exactly what was set up.
/// <list type="bullet">
/// <item>Times (gaps, waits, holds, drag lengths) vary by about ±10%, unevenly: a little longer
/// more often than a little shorter, the way people are. Two gaps in a row are never the same.</item>
/// <item>Clicks land a pixel or two from the exact spot, inside what a screen check found.</item>
/// <item>The cursor glides to each spot on a gently curved path that speeds up and then slows
/// into the target, sometimes overshooting by a hair, instead of jumping there.</item>
/// </list>
/// It makes no attempt to hide that input comes from a program; the OS marks it either way.
/// <see cref="Off"/> does nothing, so callers can use one unconditionally. One per run, on one thread.
/// </summary>
public sealed class Humanizer
{
    /// <summary>Leaves everything exactly as set up.</summary>
    public static readonly Humanizer Off = new(false);

    /// <summary>The cursor isn't glided for moves shorter than this; a jump that small looks like a tremor anyway.</summary>
    const double GlideBelowPx = 4;

    /// <summary>How far a click may land from its spot.</summary>
    const int MaxSpreadPx = 3;

    readonly Random random = new();
    double lastVaried = double.NaN;

    public Humanizer(bool enabled) => Enabled = enabled;

    public bool Enabled { get; }

    /// <summary>
    /// A time of about <paramref name="ms"/>: within roughly -8% / +14%, skewed long (a log-normal
    /// spread). Never the same as the previous varied time. 0 stays 0.
    /// </summary>
    public double Vary(double ms)
    {
        if (!Enabled || ms <= 0) return ms;
        double factor = Math.Exp(Gaussian() * 0.06 + 0.01);
        double varied = ms * Math.Clamp(factor, 0.88, 1.2);
        // A repeat to the millisecond is the giveaway; nudge it off.
        if (Math.Abs(varied - lastVaried) < 0.5) varied += varied >= 1 ? 1 : 0.5;
        lastVaried = varied;
        return varied;
    }

    /// <inheritdoc cref="Vary(double)"/>
    public int Vary(int ms)
    {
        if (ms <= 0 || !Enabled) return ms;
        int varied = Math.Max(1, (int)Math.Round(Vary((double)ms)));
        // Rounding can land two different times on the same whole ms; nudge that off too.
        if (varied == lastWhole) varied += varied > ms ? -1 : 1;
        lastWhole = varied = Math.Max(1, varied);
        return varied;
    }
    int lastWhole = -1;

    /// <summary>
    /// A spot a pixel or two from <paramref name="at"/>, most often within one pixel. With a
    /// <paramref name="box"/> (what a screen check found) it stays inside it.
    /// </summary>
    public PixelPoint Spread(PixelPoint at, PixelRect? box = null)
    {
        if (!Enabled) return at;
        int dx = (int)Math.Round(Math.Clamp(Gaussian() * 1.1, -MaxSpreadPx, MaxSpreadPx));
        int dy = (int)Math.Round(Math.Clamp(Gaussian() * 1.1, -MaxSpreadPx, MaxSpreadPx));
        var spot = new PixelPoint(at.X + dx, at.Y + dy);
        if (box is { Width: > 0, Height: > 0 } b)
            spot = new PixelPoint(Math.Clamp(spot.X, b.X, b.Right - 1), Math.Clamp(spot.Y, b.Y, b.Bottom - 1));
        return spot;
    }

    /// <summary>
    /// Puts the cursor on <paramref name="to"/>. Off, it jumps there. On, it glides from where it
    /// is: 80–250 ms depending on the distance (further is slower, but not in proportion), along
    /// a slight arc, fast in the middle and slow at the ends, now and then overshooting a little
    /// and settling back. Always ends exactly on <paramref name="to"/>, even when cancelled.
    /// </summary>
    public void MoveTo(IInputBackend backend, PixelPoint to, CancellationToken cancel)
    {
        if (!Enabled) { backend.SetCursorPosition(to); return; }
        var from = backend.GetCursorPosition();
        double dx = to.X - from.X, dy = to.Y - from.Y;
        double distance = Math.Sqrt(dx * dx + dy * dy);
        if (distance < GlideBelowPx) { backend.SetCursorPosition(to); return; }

        // Fitts-like: time grows with the log of the distance.
        double totalMs = Math.Clamp(70 + 32 * Math.Log2(1 + distance / 12), 80, 250) * Math.Clamp(1 + Gaussian() * 0.12, 0.8, 1.25);

        // A control point off to one side bends the path into a gentle arc.
        double bend = Math.Clamp(Gaussian() * 0.12, -0.25, 0.25) * distance;
        double nx = -dy / distance, ny = dx / distance;
        double cx = from.X + dx * 0.5 + nx * bend, cy = from.Y + dy * 0.5 + ny * bend;

        // Sometimes overshoot by a few percent, then settle back onto the target.
        bool overshoot = distance > 120 && random.NextDouble() < 0.2;
        double endX = to.X, endY = to.Y;
        if (overshoot)
        {
            double past = Math.Clamp(distance * 0.03, 2, 10);
            endX += dx / distance * past;
            endY += dy / distance * past;
        }

        // Paced by the clock rather than by counting steps: on Windows a short sleep can take a
        // whole 15.6 ms timer tick, which would otherwise stretch the glide to twice its length.
        const int stepMs = 8;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            while (!cancel.IsCancellationRequested)
            {
                double t = Math.Min(1, clock.Elapsed.TotalMilliseconds / totalMs);
                double s = t * t * t * (10 - 15 * t + 6 * t * t);   // minimum-jerk easing
                double u = 1 - s;
                double x = u * u * from.X + 2 * u * s * cx + s * s * endX;
                double y = u * u * from.Y + 2 * u * s * cy + s * s * endY;
                backend.SetCursorPosition(new PixelPoint((int)Math.Round(x), (int)Math.Round(y)));
                if (t >= 1) break;
                Wait.For(stepMs, cancel);
            }
            if (overshoot && !cancel.IsCancellationRequested)
            {
                Wait.For(random.Next(25, 70), cancel);
                for (int i = 1; i <= 4 && !cancel.IsCancellationRequested; i++)
                {
                    double t = i / 4.0;
                    backend.SetCursorPosition(new PixelPoint(
                        (int)Math.Round(endX + (to.X - endX) * t), (int)Math.Round(endY + (to.Y - endY) * t)));
                    Wait.For(stepMs, cancel);
                }
            }
        }
        finally
        {
            backend.SetCursorPosition(to);
        }
    }

    /// <summary>A moment's pause before pressing, as when a hand settles on the spot. 0 when off.</summary>
    public void Settle(CancellationToken cancel)
    {
        if (Enabled) Wait.For(random.Next(15, 45), cancel);
    }

    /// <summary>
    /// <paramref name="ms"/> moved by up to ±<paramref name="plusMinusMs"/> at random (a line's own
    /// "±"), never below <paramref name="floor"/>. Applies whether or not human-like input is on.
    /// </summary>
    public int Spread(int ms, int plusMinusMs, int floor = 0)
    {
        if (plusMinusMs <= 0) return ms;
        // Random.Shared: this one is also used through the shared Off instance, from any run's thread.
        return Math.Max(floor, ms + Random.Shared.Next(-plusMinusMs, plusMinusMs + 1));
    }

    double Gaussian()
    {
        double u1 = 1 - random.NextDouble(), u2 = random.NextDouble();
        return Math.Sqrt(-2 * Math.Log(u1)) * Math.Cos(2 * Math.PI * u2);
    }
}
