using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AutoClicker.Input;
using Avalonia;

namespace AutoClicker.Core;

/// <summary>Hex color codes and how close two colors must be to count as the same.</summary>
public static class ColorMatch
{
    /// <summary>Games shade and blend; a little slack per channel catches that without false hits.</summary>
    public const int DefaultTolerance = 10;

    /// <summary>Reads "#RGB", "#RRGGBB" or the same without "#". False for anything else.</summary>
    public static bool TryParse(string? text, out byte r, out byte g, out byte b)
    {
        r = g = b = 0;
        if (text == null) return false;
        string hex = text.Trim().TrimStart('#');
        if (hex.Length == 3) hex = new string([hex[0], hex[0], hex[1], hex[1], hex[2], hex[2]]);
        if (hex.Length != 6 || !int.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int value))
            return false;
        r = (byte)(value >> 16);
        g = (byte)(value >> 8);
        b = (byte)value;
        return true;
    }

    /// <summary>"#RRGGBB" in capitals, or null if <paramref name="text"/> isn't a color.</summary>
    public static string? Normalize(string? text) =>
        TryParse(text, out byte r, out byte g, out byte b) ? Format(r, g, b) : null;

    public static string Format(byte r, byte g, byte b) => "#" + r.ToString("X2") + g.ToString("X2") + b.ToString("X2");

    /// <summary>Whether the BGRA pixel at <paramref name="offset"/> is within tolerance of r, g, b.</summary>
    internal static bool Near(byte[] bgra, int offset, byte r, byte g, byte b, int tolerance) =>
        Math.Abs(bgra[offset + 2] - r) <= tolerance &&
        Math.Abs(bgra[offset + 1] - g) <= tolerance &&
        Math.Abs(bgra[offset] - b) <= tolerance;
}


/// <summary>
/// Where a check found its target. <see cref="At"/> is the spot it has always reported (the found
/// pixel, the pattern's first point, or the middle of the image); <see cref="Box"/> is the whole
/// thing found, in screen coordinates.
/// </summary>
public readonly record struct Found(PixelPoint At, PixelRect Box);

/// <summary>
/// Everything one look turned up: what counts as found (<see cref="Hit"/>, null when not found or
/// when it failed the check's size or position requirement), where it looked, and for the live
/// view and Test, how alike an image got and what was measured.
/// </summary>
public sealed record LookResult(Found? Hit, PixelRect Searched, Found? Seen = null, double? Score = null, int? Measured = null);

/// <summary>
/// Does the looking for a screen check: grabs the part of the screen it watches and searches it.
/// Used by a running macro and by the editors' Test buttons.
/// </summary>
public static class ScreenCheck
{
    /// <summary>
    /// Whether the check's target is on screen right now (and meets any size or position
    /// requirement), and where; null if it isn't there. <paramref name="template"/> is the decoded
    /// image for image checks. With <paramref name="measure"/>, a single color's
    /// <see cref="Found.Box"/> is the whole patch of that color around the spot found (slower, so
    /// only done when a click needs it); otherwise it's just the one pixel.
    /// </summary>
    public static Found? Find(MacroStep step, ImageTemplate? template, bool measure = false) => Look(step, template, measure).Hit;

    /// <summary>One look for the check, with what it saw; see <see cref="LookResult"/>.</summary>
    public static LookResult Look(MacroStep step, ImageTemplate? template, bool measure = false)
    {
        int tolerance = Math.Clamp(step.Tolerance, 0, 255);
        switch (step.Target)
        {
            case CheckTarget.Color:
            {
                var none = new LookResult(null, step.Where == CheckArea.Point ? new PixelRect(step.FromX, step.FromY, 1, 1) : SearchArea(step));
                if (!ColorMatch.TryParse(step.Color, out byte r, out byte g, out byte b)) return none;
                if (step.Where == CheckArea.Point && measure)
                {
                    // The patch can spread well past the point, so look at the whole screen around it.
                    var screen = ScreenCapture.Grab(ScreenCapture.ScreenBounds);
                    if (screen == null) return none;
                    int x = (int)((step.FromX - screen.Area.X) * screen.Scale), y = (int)((step.FromY - screen.Area.Y) * screen.Scale);
                    if (x < 0 || y < 0 || x >= screen.Width || y >= screen.Height) return none;
                    if (!ColorMatch.Near(screen.Bgra, (y * screen.Width + x) * 4, r, g, b, tolerance)) return none;
                    var found = new Found(step.From, Patch(screen, x, y, r, g, b, tolerance));
                    return none with { Hit = found, Seen = found };
                }
                var area = step.Where == CheckArea.Point ? new PixelRect(step.FromX, step.FromY, 1, 1) : SearchArea(step);
                var image = ScreenCapture.Grab(area);
                if (image == null) return none;
                int patch = step.Where == CheckArea.Point ? 1 : Math.Clamp(step.PatchSize, 1, MacroStep.MaxPatchSize);
                if (step.HasMeasure)
                {
                    // Checks sharing a grab often ask about the same color (where it is, how big): find it once.
                    var key = (image, r, g, b, tolerance, patch);
                    Found? biggest;
                    if (ScreenCapture.Memo is { } memo && memo.TryGetValue(key, out var kept)) biggest = (Found?)kept;
                    else
                    {
                        biggest = Biggest(image, r, g, b, tolerance, patch);
                        ScreenCapture.Memo?.Add(key, biggest);
                    }
                    return Measured(step, area, biggest);
                }
                var hit = FindColor(image, r, g, b, tolerance, measure, patch);
                return none with { Hit = hit, Seen = hit };
            }

            case CheckTarget.Colors:
            {
                var area = step.Where == CheckArea.Point ? PointsBox(step.Points) : SearchArea(step);
                if (step.Points.Count == 0) return new LookResult(null, area);
                var hit = step.Where == CheckArea.Point
                    ? CheckFixedPoints(step.Points, tolerance)
                    : FindPattern(step.Points, area, tolerance);
                return step.HasMeasure ? Measured(step, area, hit) : new LookResult(hit, area, hit);
            }

            default:
            {
                var area = SearchArea(step);
                if (template == null) return new LookResult(null, area);
                var image = ScreenCapture.Grab(area);
                if (image == null) return new LookResult(null, area);
                double wanted = Math.Clamp(step.MatchPercent, 1, 100) / 100.0;
                if (ImageMatch.Best(image, template, wanted) is not { } best) return new LookResult(null, area);
                var seen = new Found(image.ToScreen(best.X + template.Width / 2.0, best.Y + template.Height / 2.0),
                    ScreenBox(image, best.X, best.Y, best.X + template.Width - 1, best.Y + template.Height - 1));
                var result = new LookResult(best.Score >= wanted - 1e-9 ? seen : null, area, seen, best.Score);
                if (!step.HasMeasure || result.Hit == null) return result;
                var measured = Measured(step, area, seen);
                return measured with { Score = best.Score };
            }
        }
    }

    /// <summary>The look's result once <paramref name="step"/>'s size or position requirement is applied to <paramref name="seen"/>.</summary>
    static LookResult Measured(MacroStep step, PixelRect area, Found? seen)
    {
        if (seen is not { } found) return new LookResult(null, area);
        int value = MeasureOf(step.Measure, area, found.Box);
        return new LookResult(step.MeasureFits(value) ? found : null, area, found, Measured: value);
    }

    /// <summary>The value <paramref name="measure"/> takes for <paramref name="box"/> found in <paramref name="area"/>.</summary>
    public static int MeasureOf(CheckMeasure measure, PixelRect area, PixelRect box) => measure switch
    {
        CheckMeasure.Across => (int)Math.Round(box.X + box.Width / 2.0 - (area.X + area.Width / 2.0), MidpointRounding.AwayFromZero),
        CheckMeasure.UpDown => (int)Math.Round(area.Y + area.Height / 2.0 - (box.Y + box.Height / 2.0), MidpointRounding.AwayFromZero),
        CheckMeasure.Width => box.Width,
        CheckMeasure.Height => box.Height,
        _ => 0
    };

    static PixelRect PointsBox(List<ColorPoint> points)
    {
        if (points.Count == 0) return default;
        int left = points.Min(p => p.X), top = points.Min(p => p.Y), right = points.Max(p => p.X), bottom = points.Max(p => p.Y);
        return new PixelRect(left, top, right - left + 1, bottom - top + 1);
    }

    /// <summary>
    /// The biggest patch of the color in the grab: the pixels that lie in some solid
    /// <paramref name="patch"/>-wide square of it, joined up where they touch, and the largest
    /// such group by pixel count. Found at its middle; its box is around the whole group.
    /// </summary>
    [ThreadStatic] static bool[]? coveredBuffer, seenBuffer;
    [ThreadStatic] static int[]? sideBuffer, markBuffer;

    /// <summary>This thread's array, grown to at least <paramref name="size"/>; its contents are left over from before.</summary>
    static T[] Buffer<T>(ref T[]? kept, int size)
    {
        if (kept == null || kept.Length < size) kept = new T[size];
        return kept;
    }

    static Found? Biggest(ScreenImage image, byte r, byte g, byte b, int tolerance, int patch)
    {
        int width = image.Width, height = image.Height;
        var bgra = image.Bgra;
        int n = width * height;
        // Working space is kept per thread: a big grab would otherwise mean megabytes of fresh arrays per look.
        var covered = Buffer(ref coveredBuffer, n);
        if (patch <= 1)
        {
            for (int i = 0; i < n; i++) covered[i] = ColorMatch.Near(bgra, i * 4, r, g, b, tolerance);
        }
        else
        {
            // side[i]: the widest solid square of the color with its bottom-right corner at i.
            var side = Buffer(ref sideBuffer, n);
            // mark: +1/-1 at the corners of every square that's wide enough; summed up, > 0 means covered.
            var mark = Buffer(ref markBuffer, (width + 1) * (height + 1));
            Array.Clear(mark, 0, (width + 1) * (height + 1));
            for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                int i = y * width + x;
                if (!ColorMatch.Near(bgra, i * 4, r, g, b, tolerance)) { side[i] = 0; continue; }
                int s = x == 0 || y == 0 ? 1 : 1 + Math.Min(side[i - 1], Math.Min(side[i - width], side[i - width - 1]));
                side[i] = s;
                if (s < patch) continue;
                int x0 = x - patch + 1, y0 = y - patch + 1, w1 = width + 1;
                mark[y0 * w1 + x0]++;
                mark[y0 * w1 + x + 1]--;
                mark[(y + 1) * w1 + x0]--;
                mark[(y + 1) * w1 + x + 1]++;
            }
            int stride = width + 1;
            for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                int k = y * stride + x;
                if (x > 0) mark[k] += mark[k - 1];
                if (y > 0) mark[k] += mark[k - stride];
                if (x > 0 && y > 0) mark[k] -= mark[k - stride - 1];
                covered[y * width + x] = mark[k] > 0;
            }
        }

        // Join touching covered pixels; keep the biggest group.
        var seen = Buffer(ref seenBuffer, n);
        Array.Clear(seen, 0, n);
        var pending = new Stack<int>();
        int bestCount = 0, bestLeft = 0, bestTop = 0, bestRight = 0, bestBottom = 0;
        for (int start = 0; start < n; start++)
        {
            if (!covered[start] || seen[start]) continue;
            int count = 0, left = int.MaxValue, top = int.MaxValue, right = -1, bottom = -1;
            seen[start] = true;
            pending.Push(start);
            while (pending.Count > 0)
            {
                int i = pending.Pop();
                int x = i % width, y = i / width;
                count++;
                if (x < left) left = x;
                if (x > right) right = x;
                if (y < top) top = y;
                if (y > bottom) bottom = y;
                if (x > 0 && covered[i - 1] && !seen[i - 1]) { seen[i - 1] = true; pending.Push(i - 1); }
                if (x < width - 1 && covered[i + 1] && !seen[i + 1]) { seen[i + 1] = true; pending.Push(i + 1); }
                if (y > 0 && covered[i - width] && !seen[i - width]) { seen[i - width] = true; pending.Push(i - width); }
                if (y < height - 1 && covered[i + width] && !seen[i + width]) { seen[i + width] = true; pending.Push(i + width); }
            }
            if (count > bestCount)
            {
                bestCount = count;
                bestLeft = left; bestTop = top; bestRight = right; bestBottom = bottom;
            }
        }
        if (bestCount == 0) return null;
        var box = ScreenBox(image, bestLeft, bestTop, bestRight, bestBottom);
        return new Found(image.ToScreen((bestLeft + bestRight) / 2.0, (bestTop + bestBottom) / 2.0), box);
    }
    /// <summary>
    /// Where a click aimed by <paramref name="check"/> goes right now: the spot of what it finds,
    /// chosen by the check's <see cref="MacroStep.Spot"/>. Null when it finds nothing.
    /// </summary>
    public static PixelPoint? Aim(MacroStep check, ImageTemplate? template) =>
        Find(check, template, measure: true) is { } found ? SpotIn(check, found.Box) : null;

    /// <summary>
    /// The spot <paramref name="check"/> picks in <paramref name="box"/>: its middle, or the middle
    /// moved by pixels (+ is right and up) or by a share of the box (100% = right or top edge).
    /// </summary>
    public static PixelPoint SpotIn(MacroStep check, PixelRect box)
    {
        double left = box.X, top = box.Y;
        double right = box.X + Math.Max(1, box.Width) - 1, bottom = box.Y + Math.Max(1, box.Height) - 1;
        double cx = (left + right) / 2, cy = (top + bottom) / 2;
        double x = cx, y = cy;
        switch (check.Spot)
        {
            case CheckSpot.OffsetPixels:
                x = cx + check.OffsetX;
                y = cy - check.OffsetY;   // + is up, and screen Y grows downwards
                break;
            case CheckSpot.OffsetPercent:
                x = cx + check.OffsetX / 100.0 * (right - cx);
                y = cy - check.OffsetY / 100.0 * (cy - top);
                break;
        }
        return new PixelPoint((int)Math.Round(x, MidpointRounding.AwayFromZero), (int)Math.Round(y, MidpointRounding.AwayFromZero));
    }

    static PixelRect SearchArea(MacroStep step) =>
        step.Where == CheckArea.Screen || step.AreaWidth <= 0 || step.AreaHeight <= 0
            ? ScreenCapture.ScreenBounds
            : step.Area;

    /// <summary>A box from image pixel (left, top) to (right, bottom), both included, in screen coordinates.</summary>
    static PixelRect ScreenBox(ScreenImage image, int left, int top, int right, int bottom)
    {
        var a = image.ToScreen(left, top);
        var b = image.ToScreen(right, bottom);
        return new PixelRect(a.X, a.Y, b.X - a.X + 1, b.Y - a.Y + 1);
    }

    /// <summary>
    /// The first pixel of the color, top to bottom, left to right. With <paramref name="patch"/>
    /// above 1, the first one that starts a solid <paramref name="patch"/>×<paramref name="patch"/>
    /// square of it, found at the square's middle.
    /// </summary>
    static Found? FindColor(ScreenImage image, byte r, byte g, byte b, int tolerance, bool measure, int patch = 1)
    {
        var bgra = image.Bgra;
        int width = image.Width, height = image.Height;
        if (patch > width || patch > height) return null;

        bool Square(int left, int top)
        {
            for (int dy = 0; dy < patch; dy++)
            for (int dx = 0; dx < patch; dx++)
                if (!ColorMatch.Near(bgra, ((top + dy) * width + left + dx) * 4, r, g, b, tolerance)) return false;
            return true;
        }

        for (int i = 0; i < bgra.Length; i += 4)
        {
            if (!ColorMatch.Near(bgra, i, r, g, b, tolerance)) continue;
            int pixel = i / 4;
            int x = pixel % width, y = pixel / width;
            if (patch > 1 && (x + patch > width || y + patch > height || !Square(x, y))) continue;
            int cx = x + (patch - 1) / 2, cy = y + (patch - 1) / 2;
            return new Found(image.ToScreen(cx, cy), measure ? Patch(image, x, y, r, g, b, tolerance) : ScreenBox(image, x, y, x + patch - 1, y + patch - 1));
        }
        return null;
    }

    /// <summary>
    /// The box around the patch of the color touching image pixel (x, y): every pixel within
    /// tolerance of it that can be reached by stepping left, right, up or down.
    /// </summary>
    static PixelRect Patch(ScreenImage image, int x, int y, byte r, byte g, byte b, int tolerance)
    {
        int width = image.Width, height = image.Height;
        var bgra = image.Bgra;
        var seen = new bool[width * height];
        var pending = new Stack<int>();
        pending.Push(y * width + x);
        seen[y * width + x] = true;
        int minX = x, maxX = x, minY = y, maxY = y;

        void Visit(int px, int py)
        {
            if (px < 0 || py < 0 || px >= width || py >= height) return;
            int index = py * width + px;
            if (seen[index]) return;
            seen[index] = true;
            if (ColorMatch.Near(bgra, index * 4, r, g, b, tolerance)) pending.Push(index);
        }

        while (pending.Count > 0)
        {
            int index = pending.Pop();
            int px = index % width, py = index / width;
            if (px < minX) minX = px;
            if (px > maxX) maxX = px;
            if (py < minY) minY = py;
            if (py > maxY) maxY = py;
            Visit(px - 1, py);
            Visit(px + 1, py);
            Visit(px, py - 1);
            Visit(px, py + 1);
        }
        return ScreenBox(image, minX, minY, maxX, maxY);
    }

    /// <summary>Every point must show its own color, where it is. Found at the first point; the box spans them all.</summary>
    static Found? CheckFixedPoints(List<ColorPoint> points, int tolerance)
    {
        // Grab them all in one go when they're close, so they're all read from the same frame.
        int left = int.MaxValue, top = int.MaxValue, right = int.MinValue, bottom = int.MinValue;
        foreach (var p in points)
        {
            left = Math.Min(left, p.X); top = Math.Min(top, p.Y);
            right = Math.Max(right, p.X); bottom = Math.Max(bottom, p.Y);
        }
        long span = (long)(right - left + 1) * (bottom - top + 1);
        var shared = span <= 1_000_000 ? ScreenCapture.Grab(new PixelRect(left, top, right - left + 1, bottom - top + 1)) : null;

        foreach (var p in points)
        {
            if (!ColorMatch.TryParse(p.Color, out byte r, out byte g, out byte b)) return null;
            var image = shared ?? ScreenCapture.Grab(new PixelRect(p.X, p.Y, 1, 1));
            if (image == null) return null;
            int x = (int)((p.X - image.Area.X) * image.Scale), y = (int)((p.Y - image.Area.Y) * image.Scale);
            if (x < 0 || y < 0 || x >= image.Width || y >= image.Height) return null;
            if (!ColorMatch.Near(image.Bgra, (y * image.Width + x) * 4, r, g, b, tolerance)) return null;
        }
        return new Found(new PixelPoint(points[0].X, points[0].Y), new PixelRect(left, top, right - left + 1, bottom - top + 1));
    }

    /// <summary>
    /// The points as a shape: their spacing kept, searched for anywhere in <paramref name="area"/>.
    /// Found where the first point lands; the box spans the whole shape.
    /// </summary>
    static Found? FindPattern(List<ColorPoint> points, PixelRect area, int tolerance)
    {
        var image = ScreenCapture.Grab(area);
        if (image == null) return null;
        double scale = image.Scale;

        int n = points.Count;
        var dx = new int[n]; var dy = new int[n];
        var r = new byte[n]; var g = new byte[n]; var b = new byte[n];
        int minX = 0, minY = 0, maxX = 0, maxY = 0;
        for (int i = 0; i < n; i++)
        {
            if (!ColorMatch.TryParse(points[i].Color, out r[i], out g[i], out b[i])) return null;
            dx[i] = (int)Math.Round((points[i].X - points[0].X) * scale);
            dy[i] = (int)Math.Round((points[i].Y - points[0].Y) * scale);
            minX = Math.Min(minX, dx[i]); maxX = Math.Max(maxX, dx[i]);
            minY = Math.Min(minY, dy[i]); maxY = Math.Max(maxY, dy[i]);
        }

        var bgra = image.Bgra;
        int width = image.Width;
        for (int y = -minY; y < image.Height - maxY; y++)
        for (int x = -minX; x < width - maxX; x++)
        {
            int i = 0;
            while (i < n && ColorMatch.Near(bgra, ((y + dy[i]) * width + x + dx[i]) * 4, r[i], g[i], b[i], tolerance)) i++;
            if (i == n) return new Found(image.ToScreen(x, y), ScreenBox(image, x + minX, y + minY, x + maxX, y + maxY));
        }
        return null;
    }
}
