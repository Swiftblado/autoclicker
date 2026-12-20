using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AutoClicker.Core;

/// <summary>A saved sequence of <see cref="MacroStep"/>s, persisted as JSON.</summary>
public sealed class Macro
{
    /// <summary>Bumped when the on-disk shape changes; <see cref="Load"/> rejects a file newer than this.</summary>
    // Version 3 (3.1) added checks that aim clicks, and a separate "and"/"or" for each condition item.
    // Version 4 (3.4) added parameters, triggers, scroll lines, While watching, measured checks and
    // image matching by likeness (MatchPercent) instead of per-pixel tolerance.
    // Version 5 (3.7) gave triggers their own lines (Steps) and a Then, instead of one saved macro.
    const int CurrentVersion = 5;

    static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public int Version { get; set; } = CurrentVersion;
    public string? Name { get; set; }
    public List<MacroStep> Steps { get; set; } = new();

    /// <summary>Values the macro can be given when it runs as a function; see <see cref="MacroParameters"/>.</summary>
    public List<MacroParameter> Parameters { get; set; } = new();

    /// <summary>Watched in the background while the macro runs; see <see cref="MacroTrigger"/>.</summary>
    public List<MacroTrigger> Triggers { get; set; } = new();

    /// <summary>The window it was made for, if any: it finds that window when it runs and fits its positions to it.</summary>
    public MacroWindow? Window { get; set; }

    /// <summary>"Macros" folder next to the settings file; used as the file dialog's starting folder.</summary>
    public static string DefaultFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "AutoClicker", "Macros");

    public static Macro? Load(string path)
    {
        try
        {
            var json = File.ReadAllText(path);
            var macro = JsonSerializer.Deserialize<Macro>(json, JsonOptions);
            if (macro is null || macro.Version > CurrentVersion) return null;
            macro.Upgrade();
            return macro;
        }
        catch (Exception)
        {
            // Bad JSON, missing file, wrong shape, unreadable — caller just sees "no macro".
            return null;
        }
    }

    public void Save(string path)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        Version = CurrentVersion;
        File.WriteAllText(path, JsonSerializer.Serialize(this, JsonOptions));
    }

    /// <summary>
    /// Set when loading turned old (pre-3.0) check steps into If/While blocks: what the user should
    /// know about it. Not saved.
    /// </summary>
    [JsonIgnore] public string? UpgradeNote { get; private set; }

    /// <summary>Brings steps from an older version up to date; see <see cref="MacroUpgrade"/>.</summary>
    public void Upgrade()
    {
        int dropped = MacroUpgrade.Upgrade(Steps);
        if (dropped < 0) return;
        UpgradeNote = "Its screen checks were turned into If and While blocks." + (dropped > 0
            ? " " + dropped + (dropped == 1 ? " check" : " checks") + " searching an area clicked where they found something; checks can't do that anymore, so " + (dropped == 1 ? "that click was" : "those clicks were") + " left out."
            : "");
    }

    /// <summary>Lines (or one screen check) on the clipboard, as text.</summary>
    sealed class ClipboardShape
    {
        public string Kind { get; set; } = "";
        /// <summary>For lines: the line number (from 1) the first of them had, so Go to lines among them can follow.</summary>
        public int First { get; set; }
        public List<MacroStep> Steps { get; set; } = new();
    }

    const string LinesKind = "AutoClicker lines", CheckKind = "AutoClicker check";

    public static string LinesToText(IEnumerable<MacroStep> steps, int firstLine) =>
        JsonSerializer.Serialize(new ClipboardShape { Kind = LinesKind, First = firstLine, Steps = steps.Select(s => s.Clone()).ToList() }, JsonOptions);

    public static string CheckToText(MacroStep check) =>
        JsonSerializer.Serialize(new ClipboardShape { Kind = CheckKind, Steps = [check.Clone()] }, JsonOptions);

    /// <summary>Lines copied with <see cref="LinesToText"/>; null when <paramref name="text"/> isn't that.</summary>
    public static List<MacroStep>? LinesFromText(string? text, out int firstLine)
    {
        firstLine = 0;
        var shape = ReadClipboard(text, LinesKind);
        if (shape == null) return null;
        MacroUpgrade.Upgrade(shape.Steps);
        firstLine = shape.First;
        return shape.Steps;
    }

    /// <summary>A check copied with <see cref="CheckToText"/>; null when <paramref name="text"/> isn't that.</summary>
    public static MacroStep? CheckFromText(string? text) =>
        ReadClipboard(text, CheckKind)?.Steps is [{ Kind: StepKind.Check } check] ? check : null;

    static ClipboardShape? ReadClipboard(string? text, string kind)
    {
        if (string.IsNullOrWhiteSpace(text) || !text.Contains(kind, StringComparison.Ordinal)) return null;
        try
        {
            var shape = JsonSerializer.Deserialize<ClipboardShape>(text, JsonOptions);
            return shape?.Kind == kind && shape.Steps.Count > 0 && !shape.Steps.Contains(null!) ? shape : null;
        }
        catch (Exception) { return null; }
    }

    /// <summary>The macro as it would be written to a file.</summary>
    public string ToJson()
    {
        Version = CurrentVersion;
        return JsonSerializer.Serialize(this, JsonOptions);
    }

    public Macro Clone()
    {
        var clone = new Macro { Version = Version, Name = Name };
        foreach (var step in Steps) clone.Steps.Add(step.Clone());
        clone.Parameters = Parameters.Select(p => p.Clone()).ToList();
        clone.Triggers = Triggers.Select(t => t.Clone()).ToList();
        clone.Window = Window?.Clone();
        return clone;
    }

    /// <summary>
    /// After lines move, appear or go, keeps every "Go to line" pointing at the same line.
    /// <paramref name="map"/> takes an old line number (from 1) to its new one.
    /// </summary>
    public static void Renumber(List<MacroStep> steps, Func<int, int> map)
    {
        foreach (var step in steps)
            if (step.Kind == StepKind.GoTo)
                step.Line = Math.Clamp(map(step.Line), 1, Math.Max(1, steps.Count));
    }

    /// <summary>What stops the macro, triggers included, from running, in words for the user; null when it can run.</summary>
    public static string? Problem(List<MacroStep> steps, IReadOnlyList<MacroTrigger>? triggers, IReadOnlyList<MacroParameter>? parameters = null,
        MacroWindow? window = null)
    {
        if (Problem(steps) is { } trouble) return trouble;
        if (window?.Problem() is { } windowTrouble) return windowTrouble;
        if (parameters != null)
            foreach (var p in parameters)
                if (!MacroParameters.IsValid(p.Kind, p.Default))
                    return "Parameter “" + p.Name + "” has no usable value. Open Parameters… and give it one.";
        if (triggers != null)
            for (int t = 0; t < triggers.Count; t++)
                if (triggers[t].Enabled && triggers[t].Problem() is { } bad)
                    return "Trigger " + (t + 1) + " " + bad;
        return null;
    }

    /// <summary>What stops the lines from running, in words for the user; null when they can.</summary>
    public static string? Problem(List<MacroStep> steps)
    {
        var blocks = MacroBlocks.Analyze(steps);
        if (blocks.Problem != null) return blocks.Problem;
        for (int i = 0; i < steps.Count; i++)
        {
            var step = steps[i];
            string which = "Line " + (i + 1) + " ";
            switch (step.Kind)
            {
                case StepKind.If or StepKind.ElseIf or StepKind.While:
                    if (step.Condition == null) return which + "has no condition. Double-click it to set one.";
                    if (step.Condition.Problem() is { } trouble) return "Line " + (i + 1) + ": " + trouble;
                    break;
                case StepKind.Click or StepKind.Drag:
                    foreach (var aim in step.AimChecks)
                        if (aim.CheckProblem() is { } missing)
                            return which + "aims at a screen check (" + aim.DescribeLook() + ") that " + missing;
                    break;
                case StepKind.GoTo when step.Line < 1 || step.Line > steps.Count:
                    return which + "goes to a line that doesn't exist.";
                case StepKind.Check:
                    return which + "is a screen check on its own; checks belong in the condition of an If or While.";
                case StepKind.Function when FunctionProblem(step.MacroName, []) is { } functionTrouble:
                    return which + functionTrouble;
            }
        }
        return null;
    }

    /// <summary>
    /// What stops the saved macro <paramref name="name"/> from running as a function, inside the
    /// functions in <paramref name="callers"/> (outermost first); null when it can run.
    /// </summary>
    static string? FunctionProblem(string? name, List<string> callers)
    {
        if (string.IsNullOrEmpty(name)) return "has no function chosen. Press Functions and pick a saved macro.";
        if (callers.Contains(name, StringComparer.OrdinalIgnoreCase))
            return "runs the function “" + callers[0] + "”, which ends up running itself and would never finish.";
        if (callers.Count >= MacroAction.MaxFunctionDepth)
            return "runs functions inside functions more than " + MacroAction.MaxFunctionDepth + " deep.";
        var called = MacroLibrary.Load(name);
        if (called == null)
            return callers.Count == 0
                ? "runs the function “" + name + "”, which isn't a saved macro anymore."
                : "runs the function “" + callers[0] + "”, which needs “" + name + "”, and that isn't a saved macro anymore.";
        var inner = callers.Append(name).ToList();
        if (MacroBlocks.Analyze(called.Steps).Problem is { } blocks)
            return "runs the function “" + inner[0] + "”, which can't run: " + (callers.Count == 0 ? "" : "in “" + name + "”, ") + blocks;
        foreach (var step in called.Steps)
            if (step.Kind == StepKind.Function && FunctionProblem(step.MacroName, inner) is { } trouble)
                return trouble;
        return null;
    }

    /// <summary>How long one pass through the macro takes: every step's own time cost, summed.</summary>
    public int TotalDurationMs
    {
        get
        {
            int total = 0;
            foreach (var step in Steps)
            {
                if (step.Kind is StepKind.Wait or StepKind.Drag or StepKind.Key)
                    total += step.DurationMs;
                else if (step.Kind == StepKind.Click)
                    total += Math.Max(0, step.HoldMs) * Math.Max(1, step.ClickCount);
            }
            return total;
        }
    }
}
