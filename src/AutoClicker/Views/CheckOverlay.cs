using System;
using System.Collections.Generic;
using System.Linq;
using AutoClicker.Core;
using AutoClicker.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;

namespace AutoClicker.Views;

/// <summary>
/// The live check view: a see-through, click-through layer over the screen that draws where each
/// screen check of a running macro looks and what it found. Screen checks don't see it (Windows).
/// </summary>
sealed class CheckOverlay : Window
{
    /// <summary>How long a look stays drawn after it was taken.</summary>
    const int ShowMs = 1500;

    static readonly IBrush SearchBrush = new SolidColorBrush(Color.FromArgb(150, 160, 170, 190));
    static readonly IBrush FoundBrush = new SolidColorBrush(Color.FromRgb(74, 222, 128));
    static readonly IBrush MissBrush = new SolidColorBrush(Color.FromRgb(248, 113, 113));
    static readonly IBrush LabelBack = new SolidColorBrush(Color.FromArgb(190, 17, 20, 27));
    static readonly Typeface Face = new("Segoe UI");

    readonly Dictionary<object, LiveCheck> looks = new(ReferenceEqualityComparer.Instance);
    readonly object gate = new();
    readonly DispatcherTimer redraw = new() { Interval = TimeSpan.FromMilliseconds(66) };
    readonly PixelRect area;
    readonly double scaling;
    bool dirty;

    public static bool Supported => OperatingSystem.IsWindows();

    /// <summary>Shows the layer over every screen; null where it can't be done.</summary>
    public static CheckOverlay? Open()
    {
        if (!Supported) return null;
        var bounds = ScreenCapture.ScreenBounds;
        if (bounds.Width <= 0 || bounds.Height <= 0) return null;
        var overlay = new CheckOverlay(bounds);
        overlay.Show();
        if (!ScreenGlass.LeaveOutOfGrabs(overlay) || !ScreenGlass.ClickThrough(overlay))
        {
            // Without both it would get in the way of the checks or the clicks it's showing.
            overlay.Close();
            return null;
        }
        return overlay;
    }

    CheckOverlay(PixelRect bounds)
    {
        area = bounds;
        SystemDecorations = SystemDecorations.None;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        CanMinimize = false;
        CanResize = false;
        Background = Brushes.Transparent;
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
        WindowStartupLocation = WindowStartupLocation.Manual;
        IsHitTestVisible = false;
        Position = bounds.Position;
        // Sizes are in device-independent units: the main screen's scaling is close enough for a guide.
        scaling = Screens.Primary?.Scaling ?? 1;
        Width = bounds.Width / scaling;
        Height = bounds.Height / scaling;

        LiveChecks.Seen += OnSeen;
        redraw.Tick += (_, _) =>
        {
            lock (gate)
            {
                long now = LiveChecks.NowMs;
                foreach (var key in looks.Where(l => now - l.Value.AtMs > ShowMs).Select(l => l.Key).ToList())
                {
                    looks.Remove(key);
                    dirty = true;
                }
            }
            if (!dirty) return;
            dirty = false;
            InvalidateVisual();
        };
        redraw.Start();
        Closed += (_, _) =>
        {
            LiveChecks.Seen -= OnSeen;
            redraw.Stop();
        };
    }

    void OnSeen(LiveCheck look)
    {
        lock (gate)
        {
            looks[look.Key] = look;
            dirty = true;
        }
    }

    Rect ToLocal(PixelRect r) =>
        new((r.X - area.X) / scaling, (r.Y - area.Y) / scaling, Math.Max(1, r.Width / scaling), Math.Max(1, r.Height / scaling));

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        List<LiveCheck> now;
        lock (gate) now = looks.Values.ToList();
        var searchPen = new Pen(SearchBrush, 1, DashStyle.Dash);
        foreach (var look in now)
        {
            var searched = ToLocal(look.Searched);
            if (look.Searched.Width > 1 || look.Searched.Height > 1) context.DrawRectangle(null, searchPen, searched);
            var brush = look.Found ? FoundBrush : MissBrush;
            var spot = look.Box is { } box ? ToLocal(box).Inflate(1) : searched.Inflate(3);
            context.DrawRectangle(null, new Pen(brush, 2), spot);

            string text = look.Label + (look.Found ? "  found" : "  not found") + (look.Note == null ? "" : "  · " + look.Note);
            var formatted = new FormattedText(text, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Face, 11, brush);
            var at = new Point(spot.X, Math.Max(0, spot.Y - formatted.Height - 3));
            context.DrawRectangle(LabelBack, null, new Rect(at.X - 2, at.Y - 1, formatted.Width + 4, formatted.Height + 2));
            context.DrawText(formatted, at);
        }
    }
}
