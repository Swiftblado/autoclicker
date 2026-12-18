using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AutoClicker.Input;

namespace AutoClicker.Core;

/// <summary>
/// Finds a picture on the screen by how alike it looks, not by exact colors. The likeness is the
/// correlation of the picture with the screen (red, green and blue together), so a picture that's
/// only brighter, darker or lower in contrast than the one captured still scores near 100%. A
/// picture that's a single flat color is scored by how close the colors are instead.
/// The search runs on shrunken copies first and only looks closely at the most likely places.
/// </summary>
public static class ImageMatch
{
    /// <summary>The best place found: its top-left pixel in the grab, and how alike it is (0–1).</summary>
    public readonly record struct Hit(int X, int Y, double Score);

    /// <summary>Rough work allowed for the first, shrunken search (pixel comparisons).</summary>
    const double CoarseBudget = 4e7;
    /// <summary>The shrunken picture keeps at least this many pixels across its narrow side.</summary>
    const int MinCoarseSide = 6;
    /// <summary>Places followed up from the shrunken search.</summary>
    const int Candidates = 8;
    /// <summary>A shrunken copy blurs detail, so places scoring this much below the bar there are still followed up.</summary>
    const double CoarseSlack = 0.3;

    /// <summary>
    /// The most alike place for <paramref name="template"/> in <paramref name="image"/>, or null
    /// when it doesn't fit. <see cref="Hit.Score"/> may be below what a check asks for; the caller decides.
    /// </summary>
    public static Hit? Best(ScreenImage image, ImageTemplate template, double wanted)
    {
        int tw = template.Width, th = template.Height;
        if (tw > image.Width || th > image.Height || tw <= 0 || th <= 0) return null;

        int f = Factor(image.Width, image.Height, tw, th);
        var factors = new List<int> { f };
        while (factors[^1] > 1) factors.Add(factors[^1] / 2);

        var full = Level.FromScreen(image);
        var fullTemplate = Pattern.From(template, 1);
        if (fullTemplate == null) return null;

        // Shrunken search over every place.
        var screen = f == 1 ? full : full.Shrink(f);
        var pattern = f == 1 ? fullTemplate : Pattern.From(template, f) ?? fullTemplate;
        var starts = CoarseCandidates(screen, pattern, wanted);

        // Follow each candidate down to full size, looking around where it should land.
        Hit? best = null;
        foreach (var start in starts)
        {
            double x = start.X, y = start.Y;
            Hit? at = null;
            for (int level = 1; level < factors.Count; level++)
            {
                double ratio = (double)factors[level - 1] / factors[level];
                var s = factors[level] == 1 ? full : full.Shrink(factors[level]);
                var p = factors[level] == 1 ? fullTemplate : Pattern.From(template, factors[level]) ?? fullTemplate;
                int cx = (int)Math.Round(x * ratio), cy = (int)Math.Round(y * ratio);
                int reach = (int)Math.Ceiling(ratio);
                at = Around(s, p, cx, cy, reach);
                if (at is not { } found) break;
                x = found.X;
                y = found.Y;
            }
            if (factors.Count == 1) at = start;
            if (at is { } hit && (best == null || hit.Score > best.Value.Score)) best = hit;
        }
        return best;
    }

    /// <summary>How much to shrink both for the first search: enough to keep it quick, not so much the picture is lost.</summary>
    static int Factor(int width, int height, int tw, int th)
    {
        int f = 1;
        while (true)
        {
            double cost = (double)(width / f) * (height / f) * Math.Max(1, (tw / f) * (th / f)) * 3;
            if (cost <= CoarseBudget || Math.Min(tw, th) / (f + 1) < MinCoarseSide) return f;
            f++;
        }
    }

    static List<Hit> CoarseCandidates(Level screen, Pattern pattern, double wanted)
    {
        int columns = screen.Width - pattern.Width + 1, rows = screen.Height - pattern.Height + 1;
        if (columns <= 0 || rows <= 0) return [];
        var offsets = pattern.Offsets(screen.Width);
        var scores = new float[columns * rows];
        Parallel.For(0, rows, y =>
        {
            for (int x = 0; x < columns; x++)
                scores[y * columns + x] = (float)pattern.Score(screen.Data, (y * screen.Width + x) * 3, offsets);
        });

        // The best few places that beat their neighbors.
        var found = new List<Hit>();
        double floor = Math.Max(0.05, wanted - CoarseSlack);
        for (int y = 0; y < rows; y++)
        for (int x = 0; x < columns; x++)
        {
            float score = scores[y * columns + x];
            if (score < floor) continue;
            bool peak = true;
            for (int dy = -1; dy <= 1 && peak; dy++)
            for (int dx = -1; dx <= 1 && peak; dx++)
            {
                int nx = x + dx, ny = y + dy;
                if ((dx != 0 || dy != 0) && nx >= 0 && ny >= 0 && nx < columns && ny < rows && scores[ny * columns + nx] > score) peak = false;
            }
            if (peak) found.Add(new Hit(x, y, score));
        }
        if (found.Count == 0)
        {
            // Nothing near the bar: still report the best place, so a test can say how alike it got.
            int at = 0;
            for (int i = 1; i < scores.Length; i++) if (scores[i] > scores[at]) at = i;
            found.Add(new Hit(at % columns, at / columns, scores[at]));
        }
        return found.OrderByDescending(h => h.Score).Take(Candidates).ToList();
    }

    /// <summary>The best place within <paramref name="reach"/> of (cx, cy).</summary>
    static Hit? Around(Level screen, Pattern pattern, int cx, int cy, int reach)
    {
        int columns = screen.Width - pattern.Width + 1, rows = screen.Height - pattern.Height + 1;
        if (columns <= 0 || rows <= 0) return null;
        var offsets = pattern.Offsets(screen.Width);
        Hit? best = null;
        for (int y = Math.Max(0, cy - reach); y <= Math.Min(rows - 1, cy + reach); y++)
        for (int x = Math.Max(0, cx - reach); x <= Math.Min(columns - 1, cx + reach); x++)
        {
            double score = pattern.Score(screen.Data, (y * screen.Width + x) * 3, offsets);
            if (best == null || score > best.Value.Score) best = new Hit(x, y, score);
        }
        return best;
    }

    /// <summary>A picture of the screen as red, green, blue bytes, possibly shrunken.</summary>
    sealed class Level(int width, int height, byte[] data)
    {
        public int Width { get; } = width;
        public int Height { get; } = height;
        public byte[] Data { get; } = data;
        readonly Dictionary<int, Level> shrunk = [];

        public static Level FromScreen(ScreenImage image)
        {
            var bgra = image.Bgra;
            int n = image.Width * image.Height;
            var rgb = new byte[n * 3];
            for (int i = 0; i < n; i++)
            {
                rgb[i * 3] = bgra[i * 4 + 2];
                rgb[i * 3 + 1] = bgra[i * 4 + 1];
                rgb[i * 3 + 2] = bgra[i * 4];
            }
            return new Level(image.Width, image.Height, rgb);
        }

        /// <summary>Each f×f square averaged into one pixel.</summary>
        public Level Shrink(int f)
        {
            if (shrunk.TryGetValue(f, out var done)) return done;
            int w = Width / f, h = Height / f;
            var data = new byte[w * h * 3];
            int area = f * f;
            for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int r = 0, g = 0, b = 0;
                for (int dy = 0; dy < f; dy++)
                {
                    int row = ((y * f + dy) * Width + x * f) * 3;
                    for (int dx = 0; dx < f; dx++)
                    {
                        r += Data[row + dx * 3];
                        g += Data[row + dx * 3 + 1];
                        b += Data[row + dx * 3 + 2];
                    }
                }
                int o = (y * w + x) * 3;
                data[o] = (byte)(r / area);
                data[o + 1] = (byte)(g / area);
                data[o + 2] = (byte)(b / area);
            }
            return shrunk[f] = new Level(w, h, data);
        }
    }

    /// <summary>The picture, possibly shrunken: its opaque pixels and their colors, ready for scoring.</summary>
    sealed class Pattern
    {
        public int Width { get; private init; }
        public int Height { get; private init; }
        /// <summary>Opaque pixels as (x, y).</summary>
        int[] xs = [], ys = [];
        /// <summary>Colors of the opaque pixels, three per pixel; and with the mean taken off.</summary>
        double[] colors = [], centered = [];
        double spread;   // sum of centered²
        bool flat;

        /// <summary>Below this spread per value the picture counts as one flat color.</summary>
        const double FlatSpread = 9;   // a standard deviation of 3 levels

        public static Pattern? From(ImageTemplate template, int f)
        {
            int w = template.Width / f, h = template.Height / f;
            if (w <= 0 || h <= 0) return null;
            var xs = new List<int>();
            var ys = new List<int>();
            var colors = new List<double>();
            var bgra = template.Bgra;
            for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int r = 0, g = 0, b = 0, a = 0, opaque = 0;
                for (int dy = 0; dy < f; dy++)
                for (int dx = 0; dx < f; dx++)
                {
                    int t = ((y * f + dy) * template.Width + x * f + dx) * 4;
                    a += bgra[t + 3];
                    if (bgra[t + 3] < 128) continue;
                    opaque++;
                    r += bgra[t + 2];
                    g += bgra[t + 1];
                    b += bgra[t];
                }
                if (a < 128 * f * f || opaque == 0) continue;   // mostly see-through: doesn't have to match
                xs.Add(x);
                ys.Add(y);
                colors.Add((double)r / opaque);
                colors.Add((double)g / opaque);
                colors.Add((double)b / opaque);
            }
            if (xs.Count == 0) return null;
            double mean = colors.Average();
            var centered = colors.Select(c => c - mean).ToArray();
            double spread = centered.Sum(c => c * c);
            return new Pattern
            {
                Width = w, Height = h, xs = xs.ToArray(), ys = ys.ToArray(), colors = colors.ToArray(), centered = centered,
                spread = spread, flat = spread / colors.Count < FlatSpread
            };
        }

        /// <summary>Where each opaque pixel lands in a screen level <paramref name="width"/> wide, relative to the place's top-left, in bytes.</summary>
        public int[] Offsets(int width)
        {
            var offsets = new int[xs.Length];
            for (int k = 0; k < xs.Length; k++) offsets[k] = (ys[k] * width + xs[k]) * 3;
            return offsets;
        }

        /// <summary>How alike the picture is to the screen at <paramref name="at"/> (a byte index), 0–1.</summary>
        public double Score(byte[] screen, int at, int[] offsets)
        {
            int n = offsets.Length;
            if (flat)
            {
                // One flat color: how close the colors are, 1 = the same, 0 = half the range or more off.
                double off = 0;
                for (int k = 0; k < n; k++)
                {
                    int o = at + offsets[k];
                    off += Math.Abs(screen[o] - colors[k * 3]) + Math.Abs(screen[o + 1] - colors[k * 3 + 1]) + Math.Abs(screen[o + 2] - colors[k * 3 + 2]);
                }
                return Math.Max(0, 1 - off / (n * 3) / 128);
            }

            long sum = 0, squares = 0;
            double cross = 0;
            for (int k = 0; k < n; k++)
            {
                int o = at + offsets[k];
                int r = screen[o], g = screen[o + 1], b = screen[o + 2];
                sum += r + g + b;
                squares += r * r + g * g + b * b;
                int c = k * 3;
                cross += centered[c] * r + centered[c + 1] * g + centered[c + 2] * b;
            }
            double count = n * 3.0;
            double screenSpread = squares - (double)sum * sum / count;
            // A flat patch of screen against a picture with detail in it: nothing alike.
            if (screenSpread < FlatSpread * count) return 0;
            return Math.Max(0, cross / Math.Sqrt(spread * screenSpread));
        }
    }
}
