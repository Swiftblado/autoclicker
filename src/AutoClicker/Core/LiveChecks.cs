using System;
using System.Diagnostics;
using Avalonia;

namespace AutoClicker.Core;

/// <summary>One look a running macro took, for the live check view.</summary>
/// <param name="Key">The check looked for; the same check looked for again replaces its last look.</param>
/// <param name="Label">Where it comes from, like "line 4" or "“Step around” line 2".</param>
/// <param name="Searched">Where it looked, in screen pixels.</param>
/// <param name="Box">What it saw there (even if it failed a requirement), or null.</param>
/// <param name="Found">Whether the check counted as found.</param>
/// <param name="Note">Extra detail: an image's likeness or a measured value, or null.</param>
public sealed record LiveCheck(object Key, string Label, PixelRect Searched, PixelRect? Box, bool Found, string? Note, long AtMs);

/// <summary>
/// Where running macros report each screen check they make, while the live check view is on.
/// Reporting costs nothing while it's off.
/// </summary>
public static class LiveChecks
{
    static readonly Stopwatch Clock = Stopwatch.StartNew();
    static volatile bool enabled;

    /// <summary>Set by the window when "Show checks on screen" is on.</summary>
    public static bool Enabled { get => enabled; set => enabled = value; }

    /// <summary>Raised on the thread that looked; handlers must hop to the UI thread themselves.</summary>
    public static event Action<LiveCheck>? Seen;

    public static long NowMs => Clock.ElapsedMilliseconds;

    public static void Report(MacroStep check, LookResult result, string label)
    {
        if (!enabled) return;
        string? note = null;
        if (result.Score is { } score) note = Math.Round(score * 100) + "% alike";
        if (result.Measured is { } value)
            note = (note == null ? "" : note + ", ") + check.Measure switch
            {
                CheckMeasure.Across => "across " + value,
                CheckMeasure.UpDown => "up/down " + value,
                CheckMeasure.Width => "width " + value,
                CheckMeasure.Height => "height " + value,
                _ => value.ToString()
            };
        Seen?.Invoke(new LiveCheck(check, label, result.Searched, result.Seen?.Box, result.Hit != null, note, NowMs));
    }
}
