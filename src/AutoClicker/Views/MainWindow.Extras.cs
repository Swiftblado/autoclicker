using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AutoClicker.Core;
using Avalonia;

namespace AutoClicker.Views;

// The editor's parameters, triggers, copy and paste, function arguments and the live check view.
public partial class MainWindow
{
    /// <summary>The values typed for the chosen function's parameters, in the editor.</summary>
    Dictionary<string, string> stepFunctionArgs = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Redraws the inputs for the chosen function's parameters.</summary>
    void FillFunctionArguments() =>
        ArgumentRows.Fill(StepFunctionArgs, stepFunction, stepFunctionArgs, () => { EditorChanged(); UpdateControls(); });

    /// <summary>Puts <paramref name="from"/>'s lines, parameters, triggers and name in the window's macro, and shows its own lines.</summary>
    void SetMacro(IEnumerable<MacroStep> steps, IEnumerable<MacroParameter> parameters, IEnumerable<MacroTrigger> triggers, MacroWindow? window, string? name)
    {
        var stepList = steps.ToList();
        var parameterList = parameters.ToList();
        var triggerList = triggers.ToList();
        macro.Steps.Clear();
        macro.Steps.AddRange(stepList);
        macro.Parameters.Clear();
        macro.Parameters.AddRange(parameterList);
        macro.Triggers.Clear();
        macro.Triggers.AddRange(triggerList);
        macro.Window = window;
        macro.Name = name;
        editingTrigger = -1;
    }

    // ---------------------------------------------------------------- a trigger's lines

    /// <summary>The trigger whose lines the list shows and edits (from 0), or -1 for the macro's own.</summary>
    int editingTrigger = -1;

    bool EditingTriggerLines => editingTrigger >= 0 && editingTrigger < macro.Triggers.Count;

    /// <summary>The lines the list shows and edits: the macro's own, or a trigger's.</summary>
    List<MacroStep> Lines => EditingTriggerLines ? macro.Triggers[editingTrigger].Steps : macro.Steps;

    /// <summary>Shows trigger <paramref name="index"/>'s lines in the list to edit, or the macro's own for -1.</summary>
    void ShowTriggerLines(int index)
    {
        EndEditing();
        editingTrigger = index >= 0 && index < macro.Triggers.Count ? index : -1;
        RebuildStepRows(Lines.Count > 0 ? 0 : -1);
        UpdateControls();
    }

    void UpdateTriggerLinesBar()
    {
        TriggerLinesBar.IsVisible = EditingTriggerLines;
        if (!EditingTriggerLines) return;
        var trigger = macro.Triggers[editingTrigger];
        string when = trigger.Kind == TriggerKind.Every
            ? "every " + MacroStep.Time(trigger.IntervalMs)
            : trigger.Condition?.Checks().Any() == true ? "when " + trigger.Condition.Describe() : "when (nothing to watch for yet)";
        TriggerLinesText.Text = "Editing the lines of trigger " + (editingTrigger + 1) + ": they run " + when + ", " +
                                MacroTrigger.DescribeThen(trigger.Then) + ".";
    }

    // ---------------------------------------------------------------- parameters and triggers

    bool editingExtras;

    async Task EditParametersAsync()
    {
        if (editingExtras || IsBusy || IsRecording) return;
        editingExtras = true;
        try
        {
            EndEditing();
            var result = await ParametersWindow.EditAsync(this, macro);
            if (result == null) return;
            Remember("changing parameters");
            int shown = editingTrigger;
            SetMacro(result.Steps, result.Parameters, result.Triggers, macro.Window, macro.Name);
            editingTrigger = shown;
            RebuildStepRows(SelectedLines());
            SaveCurrentMacro();
            transientMessage = result.Parameters.Count == 0 ? "This macro has no parameters."
                : "Parameters: " + string.Join(", ", result.Parameters.Select(p => p.Name + " = " + p.Default)) + ".";
        }
        finally
        {
            editingExtras = false;
            UpdateControls();
        }
    }

    async Task EditWindowAsync()
    {
        if (editingExtras || IsBusy || IsRecording) return;
        editingExtras = true;
        try
        {
            EndEditing();
            var result = await WindowSetupWindow.EditAsync(this, backend, macro);
            if (result == null) return;
            Remember("changing the window");
            int shown = editingTrigger;
            SetMacro(result.Steps, macro.Parameters.ToList(), result.Triggers, result.Window, macro.Name);
            editingTrigger = shown;
            RebuildStepRows(SelectedLines());
            SaveCurrentMacro();
            transientMessage = result.Window == null ? "This macro isn't made for a window: its positions are spots on the screen."
                : "Made for " + result.Window.Describe() + ": it fits its positions to that window when it runs.";
        }
        finally
        {
            editingExtras = false;
            UpdateControls();
        }
    }

    async Task EditTriggersAsync()
    {
        if (editingExtras || IsBusy || IsRecording) return;
        editingExtras = true;
        try
        {
            EndEditing();
            var result = await TriggersWindow.EditAsync(this, backend, macro, editingTrigger);
            if (result == null) return;
            Remember("changing triggers");
            // Still showing a trigger's lines: stay on it, unless triggers came or went (it may be another one now).
            int shown = result.EditLines >= 0 ? result.EditLines
                : result.Triggers.Count == macro.Triggers.Count ? editingTrigger : -1;
            macro.Triggers.Clear();
            macro.Triggers.AddRange(result.Triggers);
            SaveCurrentMacro();
            int count = result.Triggers.Count;
            transientMessage = result.EditLines >= 0
                ? "Trigger " + (result.EditLines + 1) + "'s lines are in the list now. Add and change them like the macro's; press Back to the macro when done."
                : count == 0 ? "This macro has no triggers." : count + (count == 1 ? " trigger." : " triggers.");
            ShowTriggerLines(shown);
        }
        finally
        {
            editingExtras = false;
            UpdateControls();
        }
    }

    // ---------------------------------------------------------------- duplicate, copy and paste

    /// <summary>The selected lines, plus every line of any block one of them opens, closes or splits.</summary>
    List<int> LinesWithBlocks()
    {
        var lines = SelectedLines();
        var blocks = MacroBlocks.Analyze(Lines);
        if (blocks.Problem != null) return lines;
        var all = new SortedSet<int>(lines);
        foreach (int index in lines)
        {
            var step = Lines[index];
            int opener = step.OpensBlock ? index
                : step.Kind is StepKind.ElseIf or StepKind.Else or StepKind.EndIf or StepKind.EndWhile or StepKind.EndFor ? blocks.Open[index]
                : -1;
            if (opener < 0 || blocks.End[opener] < 0) continue;
            for (int k = opener; k <= blocks.End[opener]; k++) all.Add(k);
        }
        return all.ToList();
    }

    async Task CopyLinesAsync()
    {
        var lines = LinesWithBlocks();
        if (lines.Count == 0) return;
        await AppClipboard.SetAsync(this, Macro.LinesToText(lines.Select(i => Lines[i]), lines[0] + 1));
        transientMessage = "Copied " + lines.Count + (lines.Count == 1 ? " line." : " lines.") + " Paste them here or in another macro.";
        UpdateControls();
    }

    void DuplicateLines()
    {
        if (IsBusy || IsRecording) return;
        EndEditing();
        var lines = LinesWithBlocks();
        if (lines.Count == 0) return;
        PasteLines(lines.Select(i => Lines[i].Clone()).ToList(), lines[0] + 1, lines[^1] + 1, "duplicating");
    }

    async Task PasteLinesAsync()
    {
        if (IsBusy || IsRecording) return;
        EndEditing();
        var steps = Macro.LinesFromText(await AppClipboard.GetAsync(this), out int first);
        if (steps == null)
        {
            transientMessage = "Nothing to paste: copy some lines first.";
            UpdateControls();
            return;
        }
        var selected = SelectedLines();
        PasteLines(steps, first, selected.Count > 0 ? selected[^1] + 1 : Lines.Count, "pasting");
    }

    /// <summary>
    /// Puts <paramref name="steps"/> (which were lines <paramref name="first"/> on, counting from 1)
    /// in before line index <paramref name="at"/>. Go to lines among them that pointed within them
    /// point within the new copy; the macro's other Go to lines keep their targets.
    /// </summary>
    void PasteLines(List<MacroStep> steps, int first, int at, string what)
    {
        at = Math.Clamp(at, 0, Lines.Count);
        int count = steps.Count;
        Remember(what + " " + count + (count == 1 ? " line" : " lines"));

        Macro.Renumber(Lines, n => n > at ? n + count : n);
        int last = first + count - 1;
        foreach (var step in steps)
            if (step.Kind == StepKind.GoTo)
                step.Line = step.Line >= first && step.Line <= last ? step.Line - first + at + 1
                    : step.Line > at ? step.Line + count : step.Line;
        Lines.InsertRange(at, steps);

        // Ties to parameters this macro doesn't have just keep the lines' own values; say so.
        var missing = steps.SelectMany(MacroParameters.WithChecks).Where(p => p.Uses != null).SelectMany(p => p.Uses!.Values)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(name => !macro.Parameters.Any(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase))).ToList();
        RebuildStepRows(Enumerable.Range(at, count));
        SaveCurrentMacro();
        transientMessage = (what == "duplicating" ? "Duplicated " : "Pasted ") + count + (count == 1 ? " line." : " lines.") +
                           (missing.Count == 0 ? "" : " They use parameters this macro doesn't have (" + string.Join(", ", missing) +
                                                      "); add them under Parameters… or those settings keep their own values.");
        UpdateControls();
    }

    // ---------------------------------------------------------------- live check view

    CheckOverlay? overlay;
    /// <summary>Set when the view couldn't be shown, so it isn't tried again every tick.</summary>
    bool overlayFailed;

    /// <summary>Shows the live check view while something runs, if it's switched on.</summary>
    void UpdateOverlay()
    {
        bool want = LiveChecksBox.IsChecked == true && !overlayFailed && (mainRun.IsRunning || BindingsRunning > 0);
        if (want && overlay == null)
        {
            overlay = CheckOverlay.Open();
            overlayFailed = overlay == null;
        }
        else if (!want && overlay != null)
        {
            overlay.Close();
            overlay = null;
        }
        // Runs only report their looks while there's somewhere to show them.
        LiveChecks.Enabled = overlay != null;
    }
}
