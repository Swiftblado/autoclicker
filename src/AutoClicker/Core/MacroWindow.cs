using System;
using System.Collections.Generic;
using Avalonia;

namespace AutoClicker.Core;

/// <summary>
/// A macro made for one window: its positions were set with the inside of that window (without
/// its title bar and borders) at <see cref="X"/>, <see cref="Y"/>, <see cref="Width"/> ×
/// <see cref="Height"/>. When it runs, the window in front whose title has <see cref="Title"/> in
/// it is found and brought forward, and every position moves (and grows or shrinks) to fit where
/// that window is now: see <see cref="WindowFit"/>.
/// </summary>
public sealed class MacroWindow
{
    /// <summary>Text the window's title has in it, like "Roblox"; any case. Empty takes the window in front.</summary>
    public string Title { get; set; } = "";
    public int X { get; set; }
    public int Y { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }

    public PixelRect Inside => new(X, Y, Width, Height);

    public MacroWindow Clone() => (MacroWindow)MemberwiseClone();

    /// <summary>Why it can't be used, in words for the user; null when it can.</summary>
    public string? Problem() => Width < 1 || Height < 1 ? "The window it was made for has no size. Open Window… and pick it again." : null;

    /// <summary>"the “Roblox” window", for the editor.</summary>
    public string Describe() => Title.Length == 0 ? "the window in front" : "the “" + Title + "” window in front";
}

/// <summary>
/// Moves a macro's positions from where its window was when the macro was made (<see cref="From"/>,
/// the window's inside) to where it is now (<see cref="To"/>). Positions keep their place from the
/// middle of the window and grow or shrink with its height, the way a game's 3D view does when its
/// window is resized; sizes (areas, measured widths and heights, solid patches, aim offsets) grow
/// or shrink the same. Areas are kept inside the window. Mouse moves by an amount, times and keys
/// stay as they are, and so do pictures and checks that look anywhere on screen.
/// </summary>
public readonly record struct WindowFit(PixelRect From, PixelRect To)
{
    public double Scale => From.Height > 0 && To.Height > 0 ? (double)To.Height / From.Height : 1;

    /// <summary>Nothing moves: the window is where, and as big as, it was.</summary>
    public bool Unchanged => From == To;

    public int X(int x) => Round(To.X + To.Width / 2.0 + (x - (From.X + From.Width / 2.0)) * Scale);
    public int Y(int y) => Round(To.Y + To.Height / 2.0 + (y - (From.Y + From.Height / 2.0)) * Scale);
    public int Length(int length) => Round(length * Scale);

    static int Round(double value) => (int)Math.Round(value, MidpointRounding.AwayFromZero);

    /// <summary>Fits every line and every screen check inside them, in place. Each check is fitted once.</summary>
    public void Apply(IEnumerable<MacroStep> steps)
    {
        var done = new HashSet<MacroStep>(ReferenceEqualityComparer.Instance);
        foreach (var step in steps)
            foreach (var part in MacroParameters.WithChecks(step))
                if (done.Add(part)) Fit(part);
    }

    /// <summary>Fits the screen checks of a condition, in place.</summary>
    public void Apply(Condition? condition)
    {
        if (condition == null) return;
        var done = new HashSet<MacroStep>(ReferenceEqualityComparer.Instance);
        foreach (var check in condition.Checks())
            if (done.Add(check)) Fit(check);
    }

    void Fit(MacroStep step)
    {
        switch (step.Kind)
        {
            case StepKind.Click or StepKind.Drag or StepKind.Scroll when !step.AtCursor:
                (step.FromX, step.FromY) = (X(step.FromX), Y(step.FromY));
                break;
        }
        switch (step.Kind)
        {
            case StepKind.Drag:
            case StepKind.Move when !step.MoveBy:
                (step.ToX, step.ToY) = (X(step.ToX), Y(step.ToY));
                break;
            case StepKind.Check:
                FitCheck(step);
                break;
        }
    }

    void FitCheck(MacroStep check)
    {
        if (check.Target == CheckTarget.Colors)
            foreach (var point in check.Points)
                (point.X, point.Y) = (X(point.X), Y(point.Y));
        else if (check.Target == CheckTarget.Color && check.Where == CheckArea.Point)
            (check.FromX, check.FromY) = (X(check.FromX), Y(check.FromY));

        if (check.Where == CheckArea.Area && check.AreaWidth > 0 && check.AreaHeight > 0)
        {
            int left = X(check.AreaX), top = Y(check.AreaY);
            int right = X(check.AreaX + check.AreaWidth), bottom = Y(check.AreaY + check.AreaHeight);
            // Kept inside the window: a wider view than the window has would look into whatever is beside it.
            left = Math.Max(left, To.X);
            top = Math.Max(top, To.Y);
            right = Math.Min(right, To.Right);
            bottom = Math.Min(bottom, To.Bottom);
            check.AreaX = left;
            check.AreaY = top;
            check.AreaWidth = Math.Max(1, right - left);
            check.AreaHeight = Math.Max(1, bottom - top);
        }

        if (check.Target == CheckTarget.Color && check.Where != CheckArea.Point)
            check.PatchSize = Math.Clamp(Length(check.PatchSize), 1, MacroStep.MaxPatchSize);
        if (check.Measure != CheckMeasure.None)
        {
            check.MeasureMin = Length(check.MeasureMin);
            check.MeasureMax = Length(check.MeasureMax);
        }
        if (check.Spot == CheckSpot.OffsetPixels)
        {
            check.OffsetX = Length(check.OffsetX);
            check.OffsetY = Length(check.OffsetY);
        }
    }
}
