using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Serialization;
using AutoClicker.Input;
using Avalonia.Input;

namespace AutoClicker.Core;

/// <summary>
/// How a While watches its condition while its lines run. "Found" means the moment the
/// condition stops being true, which is what ends the loop.
/// </summary>
public enum WatchMode
{
    /// <summary>Looks while the lines run; once found, the round in progress finishes and the loop ends.</summary>
    FinishRound,
    /// <summary>Looks while the lines run; once found, the line in progress is cut off and the loop ends at once.</summary>
    StopAtOnce,
    /// <summary>Looks only at End while, after each round (how every While worked before 3.4).</summary>
    AfterRound
}

/// <summary>What a screen check measures about what it found, to compare with a number.</summary>
public enum CheckMeasure
{
    None,
    /// <summary>Its middle, in pixels right (+) or left (-) of the middle of where the check looks.</summary>
    Across,
    /// <summary>Its middle, in pixels up (+) or down (-) from the middle of where the check looks.</summary>
    UpDown,
    /// <summary>How wide it is, in pixels.</summary>
    Width,
    /// <summary>How tall it is, in pixels.</summary>
    Height
}

public enum CheckCompare
{
    AtLeast,
    AtMost,
    Between
}

/// <summary>Which way a scroll line turns the wheel.</summary>
public enum ScrollDirection { Up, Down, Left, Right }

public enum ParameterKind
{
    /// <summary>A whole number: a time, a position, a size, a tolerance…</summary>
    Number,
    /// <summary>A hex color, like #FF8800.</summary>
    Color,
    /// <summary>A key, by name, like W or Left.</summary>
    Key
}

/// <summary>
/// A value a macro can be given when it runs as a function, like a color to look for or how long
/// to hold a key. Fields of its lines are tied to it with <see cref="MacroStep.Uses"/>.
/// </summary>
public sealed class MacroParameter
{
    public string Name { get; set; } = "";
    public ParameterKind Kind { get; set; }
    /// <summary>Used when the macro runs on its own, or a Function line leaves this parameter out.</summary>
    public string Default { get; set; } = "";

    public MacroParameter Clone() => (MacroParameter)MemberwiseClone();
}

public enum TriggerKind
{
    /// <summary>Runs its lines each time its condition turns true.</summary>
    WhenSeen,
    /// <summary>Runs its lines every so often.</summary>
    Every
}

/// <summary>What the macro does about a trigger that went off.</summary>
public enum TriggerThen
{
    /// <summary>The macro stops at once, wherever it is (a Wait, a held key, a function), while the trigger's lines run, then carries on where it was.</summary>
    Resume,
    /// <summary>The macro stops at once, wherever it is, while the trigger's lines run, then starts this pass over from its first line.</summary>
    Restart,
    /// <summary>The macro carries on; once the whole run has ended by itself, the trigger's lines run once.</summary>
    AfterRun
}

/// <summary>
/// Watches in the background for as long as the macro runs, and when it goes off runs its own
/// lines; <see cref="Then"/> says what the macro does about it.
/// </summary>
public sealed class MacroTrigger
{
    public bool Enabled { get; set; } = true;
    public TriggerKind Kind { get; set; }
    /// <summary>WhenSeen: what to watch for.</summary>
    public Condition? Condition { get; set; }
    /// <summary>WhenSeen: how often to look, in ms. Every: how often to run, in ms.</summary>
    public int IntervalMs { get; set; } = 500;
    public TriggerThen Then { get; set; }

    List<MacroStep> steps = new();
    string? oldName;
    Dictionary<string, string>? oldArguments;

    /// <summary>The lines it runs. They can use the macro's parameters.</summary>
    public List<MacroStep> Steps
    {
        get
        {
            // Before 3.7 a trigger ran one saved macro: that is now its one line.
            if (!string.IsNullOrEmpty(oldName))
            {
                if (steps.Count == 0) steps.Add(MacroStep.MakeFunction(oldName, oldArguments));
                oldName = null;
                oldArguments = null;
            }
            return steps;
        }
        set => steps = value ?? new();
    }

    /// <summary>Read from files before 3.7 only; see <see cref="Steps"/>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? MacroName { get => null; set => oldName = value; }

    /// <summary>Read from files before 3.7 only; see <see cref="Steps"/>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, string>? Arguments { get => null; set => oldArguments = value; }

    public MacroTrigger Clone() => new()
    {
        Enabled = Enabled, Kind = Kind, Condition = Condition?.Clone(), IntervalMs = IntervalMs, Then = Then,
        Steps = Steps.Select(step => step.Clone()).ToList()
    };

    /// <summary>The three choices of <see cref="Then"/>, in words, in the order the trigger window lists them.</summary>
    public static string DescribeThen(TriggerThen then) => then switch
    {
        TriggerThen.Restart => "then the macro starts over",
        TriggerThen.AfterRun => "once the run ends",
        _ => "then the macro carries on"
    };

    /// <summary>The trigger's lines in a few words.</summary>
    public string DescribeLines()
    {
        var lines = Steps;
        return lines.Count switch
        {
            0 => "no lines yet",
            1 => lines[0].Describe(),
            _ => lines.Count + " lines (" + lines[0].Describe() + ", …)"
        };
    }

    public string Describe()
    {
        string when = Kind == TriggerKind.Every
            ? "Every " + MacroStep.Time(IntervalMs)
            : "When " + (Condition?.Describe() ?? "(no condition)") + " (looked for every " + MacroStep.Time(IntervalMs) + ")";
        return (Enabled ? "" : "[off] ") + when + ": " + DescribeLines() + ", " + DescribeThen(Then);
    }

    /// <summary>What stops it from working, in words for the user; null when it can.</summary>
    public string? Problem()
    {
        if (Steps.Count == 0) return "has no lines yet. Press Edit its lines in Triggers… to add some.";
        if (Macro.Problem(Steps) is { } lines) return "can't run its lines. " + lines;
        if (Kind == TriggerKind.WhenSeen)
        {
            if (Condition == null || !Condition.Checks().Any()) return "has nothing to watch for.";
            if (Condition.Problem() is { } trouble) return trouble;
        }
        if (IntervalMs < 1) return "needs a time of at least 1 ms.";
        return null;
    }
}

/// <summary>
/// The fields of a line (or of a screen check inside it) that can take a parameter's value, and
/// putting the values in before a macro runs.
/// </summary>
public static class MacroParameters
{
    /// <summary>A field that can be tied to a parameter.</summary>
    public sealed record Field(string Id, string Label, ParameterKind Kind, Func<MacroStep, bool> AppliesTo,
        Func<MacroStep, string> Get, Action<MacroStep, int> SetNumber, Action<MacroStep, string>? SetText = null);

    static bool IsCheck(MacroStep s) => s.Kind == StepKind.Check;
    static bool InArea(MacroStep s) => IsCheck(s) && s.Where == CheckArea.Area;
    static string N(int value) => value.ToString(CultureInfo.InvariantCulture);

    public static readonly IReadOnlyList<Field> Fields =
    [
        // Lines
        new("FromX", "X", ParameterKind.Number, s => s.Kind is StepKind.Click or StepKind.Drag or StepKind.Scroll || (IsCheck(s) && s.Target == CheckTarget.Color && s.Where == CheckArea.Point),
            s => N(s.FromX), (s, v) => s.FromX = v),
        new("FromY", "Y", ParameterKind.Number, s => s.Kind is StepKind.Click or StepKind.Drag or StepKind.Scroll || (IsCheck(s) && s.Target == CheckTarget.Color && s.Where == CheckArea.Point),
            s => N(s.FromY), (s, v) => s.FromY = v),
        new("ToX", "to X", ParameterKind.Number, s => s.Kind is StepKind.Drag or StepKind.Move, s => N(s.ToX), (s, v) => s.ToX = v),
        new("ToY", "to Y", ParameterKind.Number, s => s.Kind is StepKind.Drag or StepKind.Move, s => N(s.ToY), (s, v) => s.ToY = v),
        new("HoldMs", "hold (ms)", ParameterKind.Number, s => s.Kind == StepKind.Click, s => N(s.HoldMs), (s, v) => s.HoldMs = Math.Max(0, v)),
        new("DurationMs", "time (ms)", ParameterKind.Number, s => s.Kind is StepKind.Key or StepKind.Wait or StepKind.Drag || (s.Kind == StepKind.For && s.ForSeconds) || (s.Kind == StepKind.Move && s.MoveBy),
            s => N(s.DurationMs), (s, v) => s.DurationMs = Math.Max(0, v)),
        new("VaryMs", "± (ms)", ParameterKind.Number, s => s.Kind is StepKind.Click or StepKind.Key or StepKind.Wait or StepKind.Drag,
            s => N(s.VaryMs), (s, v) => s.VaryMs = Math.Max(0, v)),
        new("Key", "key", ParameterKind.Key, s => s.Kind == StepKind.Key, s => KeyMap.Name(s.Key), (_, _) => { },
            (s, text) => { if (KeyMap.TryParseName(text, out var key)) s.Key = key; }),
        new("Count", "times", ParameterKind.Number, s => s.Kind == StepKind.For && !s.ForSeconds, s => N(s.Count), (s, v) => s.Count = Math.Max(0, v)),
        new("Notches", "notches", ParameterKind.Number, s => s.Kind == StepKind.Scroll, s => N(s.Notches), (s, v) => s.Notches = Math.Max(0, v)),
        new("IntervalMs", "check every (ms)", ParameterKind.Number, s => s.Kind == StepKind.While, s => N(s.IntervalMs), (s, v) => s.IntervalMs = Math.Max(0, v)),
        new("LimitMs", "time limit (ms)", ParameterKind.Number, s => s.Kind == StepKind.While, s => N(s.LimitMs), (s, v) => s.LimitMs = Math.Max(0, v)),

        // Screen checks
        new("Color", "color", ParameterKind.Color, s => IsCheck(s) && s.Target == CheckTarget.Color, s => s.Color, (_, _) => { },
            (s, text) => { if (ColorMatch.Normalize(text) is { } hex) s.Color = hex; }),
        new("AreaX", "area X", ParameterKind.Number, InArea, s => N(s.AreaX), (s, v) => s.AreaX = v),
        new("AreaY", "area Y", ParameterKind.Number, InArea, s => N(s.AreaY), (s, v) => s.AreaY = v),
        new("AreaWidth", "area width", ParameterKind.Number, InArea, s => N(s.AreaWidth), (s, v) => s.AreaWidth = Math.Max(1, v)),
        new("AreaHeight", "area height", ParameterKind.Number, InArea, s => N(s.AreaHeight), (s, v) => s.AreaHeight = Math.Max(1, v)),
        new("Tolerance", "tolerance", ParameterKind.Number, s => IsCheck(s) && s.Target != CheckTarget.Image, s => N(s.Tolerance), (s, v) => s.Tolerance = Math.Clamp(v, 0, 255)),
        new("MatchPercent", "match %", ParameterKind.Number, s => IsCheck(s) && s.Target == CheckTarget.Image, s => N(s.MatchPercent), (s, v) => s.MatchPercent = Math.Clamp(v, 1, 100)),
        new("PatchSize", "solid patch", ParameterKind.Number, s => IsCheck(s) && s.Target == CheckTarget.Color && s.Where != CheckArea.Point,
            s => N(s.PatchSize), (s, v) => s.PatchSize = Math.Clamp(v, 1, MacroStep.MaxPatchSize)),
        new("MeasureMin", "measure: at least", ParameterKind.Number, s => IsCheck(s) && s.Measure != CheckMeasure.None && s.Compare != CheckCompare.AtMost,
            s => N(s.MeasureMin), (s, v) => s.MeasureMin = v),
        new("MeasureMax", "measure: at most", ParameterKind.Number, s => IsCheck(s) && s.Measure != CheckMeasure.None && s.Compare != CheckCompare.AtLeast,
            s => N(s.MeasureMax), (s, v) => s.MeasureMax = v),
        new("OffsetX", "aim offset X", ParameterKind.Number, s => IsCheck(s) && s.Spot != CheckSpot.Center, s => N(s.OffsetX), (s, v) => s.OffsetX = v),
        new("OffsetY", "aim offset Y", ParameterKind.Number, s => IsCheck(s) && s.Spot != CheckSpot.Center, s => N(s.OffsetY), (s, v) => s.OffsetY = v),
    ];

    public static Field? FieldById(string id) => Fields.FirstOrDefault(f => f.Id == id);

    /// <summary>A line and every screen check inside it (its condition's and its aim's).</summary>
    public static IEnumerable<MacroStep> WithChecks(MacroStep step)
    {
        yield return step;
        if (step.Condition != null)
            foreach (var check in step.Condition.Checks()) yield return check;
        foreach (var aim in step.AimChecks) yield return aim;
    }

    /// <summary>Whether <paramref name="text"/> is a usable value for a parameter of <paramref name="kind"/>.</summary>
    public static bool IsValid(ParameterKind kind, string? text) => kind switch
    {
        ParameterKind.Number => int.TryParse(text?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out _),
        ParameterKind.Color => ColorMatch.Normalize(text) != null,
        _ => KeyMap.TryParseName(text, out _)
    };

    /// <summary>"{name}" passes on a parameter of the macro running the function; null for a plain value.</summary>
    public static string? ForwardedName(string? text)
    {
        var t = text?.Trim();
        return t is { Length: > 2 } && t[0] == '{' && t[^1] == '}' ? t[1..^1].Trim() : null;
    }

    /// <summary>
    /// The value each parameter of <paramref name="parameters"/> gets: from <paramref name="arguments"/>
    /// when given there (a "{name}" there takes <paramref name="callerValues"/>' value), otherwise its default.
    /// </summary>
    public static Dictionary<string, string> Resolve(IEnumerable<MacroParameter> parameters, IReadOnlyDictionary<string, string>? arguments,
        IReadOnlyDictionary<string, string>? callerValues)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in parameters)
        {
            string value = p.Default;
            if (arguments != null && arguments.TryGetValue(p.Name, out var given) && !string.IsNullOrWhiteSpace(given))
            {
                if (ForwardedName(given) is { } name)
                {
                    if (callerValues != null && callerValues.TryGetValue(name, out var passed)) value = passed;
                }
                else value = given.Trim();
            }
            values[p.Name] = value;
        }
        return values;
    }

    /// <summary>Copies of <paramref name="steps"/> with every field tied to a parameter set to its value.</summary>
    public static List<MacroStep> Apply(IEnumerable<MacroStep> steps, IReadOnlyDictionary<string, string> values)
    {
        var result = steps.Select(step => step.Clone()).ToList();
        if (values.Count == 0) return result;
        foreach (var step in result)
            foreach (var part in WithChecks(step))
                ApplyTo(part, values);
        return result;
    }

    /// <summary>A copy of <paramref name="condition"/> with its checks' parameter fields filled in.</summary>
    public static Condition? Apply(Condition? condition, IReadOnlyDictionary<string, string> values)
    {
        if (condition == null) return null;
        var copy = condition.Clone();
        foreach (var check in copy.Checks()) ApplyTo(check, values);
        return copy;
    }

    static void ApplyTo(MacroStep step, IReadOnlyDictionary<string, string> values)
    {
        if (step.Uses == null) return;
        foreach (var (fieldId, parameter) in step.Uses)
        {
            if (FieldById(fieldId) is not { } field || !values.TryGetValue(parameter, out var value)) continue;
            if (field.Kind == ParameterKind.Number)
            {
                if (int.TryParse(value.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int number))
                    field.SetNumber(step, number);
            }
            else field.SetText?.Invoke(step, value);
        }
    }

    /// <summary>"  (target = #FF0000, hold = 60)", or nothing.</summary>
    public static string DescribeArguments(IReadOnlyDictionary<string, string>? arguments)
    {
        if (arguments == null) return "";
        var given = arguments.Where(a => !string.IsNullOrWhiteSpace(a.Value)).Select(a => a.Key + " = " + a.Value.Trim()).ToList();
        return given.Count == 0 ? "" : "  (" + string.Join(", ", given) + ")";
    }

    /// <summary>"  ⟨hold = walk⟩" for a line with fields tied to parameters (its checks' included), or nothing.</summary>
    public static string DescribeUses(MacroStep step)
    {
        var parts = new List<string>();
        foreach (var part in WithChecks(step))
            if (part.Uses != null)
                foreach (var (fieldId, parameter) in part.Uses)
                    parts.Add((FieldById(fieldId)?.Label ?? fieldId) + " = " + parameter);
        return parts.Count == 0 ? "" : "   ⟨" + string.Join(", ", parts.Distinct()) + "⟩";
    }

    /// <summary>Takes every tie to <paramref name="name"/> out of the lines, or renames it to <paramref name="renameTo"/>.</summary>
    public static void Retie(IEnumerable<MacroStep> steps, string name, string? renameTo)
    {
        foreach (var step in steps)
            foreach (var part in WithChecks(step))
            {
                if (part.Uses == null) continue;
                foreach (var key in part.Uses.Where(u => u.Value.Equals(name, StringComparison.OrdinalIgnoreCase)).Select(u => u.Key).ToList())
                {
                    if (renameTo == null) part.Uses.Remove(key);
                    else part.Uses[key] = renameTo;
                }
                if (part.Uses.Count == 0) part.Uses = null;
            }
    }

    [JsonIgnore] public static StringComparer NameComparer => StringComparer.OrdinalIgnoreCase;
}
