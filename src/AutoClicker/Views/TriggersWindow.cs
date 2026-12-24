using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AutoClicker.Core;
using AutoClicker.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;

namespace AutoClicker.Views;

/// <summary>
/// Sets up a macro's triggers: lines that run by themselves while it runs, when something shows
/// up on screen or every so often.
/// </summary>
sealed class TriggersWindow : Window
{
    /// <summary>The triggers, and the one whose lines to edit next in the main window (-1: none).</summary>
    public sealed record Result(List<MacroTrigger> Triggers, int EditLines);

    static readonly IBrush Muted = new SolidColorBrush(Color.Parse("#8B95A7"));

    readonly IInputBackend backend;
    readonly List<MacroTrigger> triggers;

    readonly ListBox list = new() { Height = 130, Width = 620 };
    readonly StackPanel editor = new() { Spacing = 8 };
    readonly CheckBox enabled = new() { Content = "On", [ToolTip.TipProperty] = "Off keeps the trigger but doesn't watch for it." };
    readonly ComboBox kindBox = new()
    {
        Width = 260, ItemsSource = new[] { "When something shows up on screen", "Every so often" },
        [ToolTip.TipProperty] = "When something shows up: goes off each time its condition turns true (once, until it's false again). Every so often: goes off on a timer."
    };
    readonly Button conditionButton = new() { Content = "What to watch for…", [ToolTip.TipProperty] = "Opens the condition window: the screen checks that set it off." };
    readonly TextBlock conditionText = new() { Width = 420, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Foreground = Muted };
    readonly StackPanel conditionRow = new() { Orientation = Orientation.Horizontal, Spacing = 8 };
    readonly TextBlock intervalLabel = new() { VerticalAlignment = VerticalAlignment.Center, Opacity = 0.85 };
    readonly NumericUpDown interval = new() { Minimum = 1, Maximum = 86_400_000, Width = 110, FormatString = "0", Increment = 50 };
    readonly Button linesButton = new()
    {
        Content = "Edit its lines…",
        [ToolTip.TipProperty] = "Shows the trigger's lines in the main window, to add and change them like the macro's own. Any kind of line works; a Function line runs a saved macro."
    };
    readonly TextBlock linesText = new() { VerticalAlignment = VerticalAlignment.Center, MaxWidth = 460, TextTrimming = TextTrimming.CharacterEllipsis };
    // One of the three is always picked.
    readonly RadioButton thenAfterRun = new()
    {
        GroupName = "then", Content = "Trigger after the run ends",
        [ToolTip.TipProperty] = "The macro carries on. Once the whole run has ended by itself (its passes done, or a Stop line), the trigger's lines run once. Not when you stop the run."
    };
    readonly RadioButton thenResume = new()
    {
        GroupName = "then", Content = "Trigger and resume the run",
        [ToolTip.TipProperty] = "The macro stops at once, whatever it's doing (a Wait, a held key or drag, a function), and the trigger's lines run. Then the macro carries on exactly where it was: a Wait finishes the time it had left. A held key or button is let go and not pressed again."
    };
    readonly RadioButton thenRestart = new()
    {
        GroupName = "then", Content = "Trigger and restart the run",
        [ToolTip.TipProperty] = "The macro stops at once, whatever it's doing (a Wait, a held key or drag, a function), and the trigger's lines run. Then the macro starts this pass over from its first line."
    };
    readonly TextBlock problem = new() { Foreground = Brushes.IndianRed, TextWrapping = TextWrapping.Wrap, MaxWidth = 620, IsVisible = false };

    bool loading;
    /// <summary>Set while a row of the list is redrawn, so the editor below isn't refilled (which would lose the typing spot).</summary>
    bool redrawing;
    readonly System.Collections.ObjectModel.ObservableCollection<string> rows = [];
    bool editingCondition;

    /// <param name="select">The trigger to show first (from 0), or -1 for the first.</param>
    public static Task<Result?> EditAsync(Window owner, IInputBackend backend, Macro macro, int select = -1) =>
        new TriggersWindow(owner, backend, macro, select).ShowDialog<Result?>(owner);

    TriggersWindow(Window owner, IInputBackend backend, Macro macro, int select)
    {
        this.backend = backend;
        triggers = macro.Triggers.Select(t => t.Clone()).ToList();

        Title = "Triggers";
        Icon = owner.Icon;
        ShowInTaskbar = false;
        CanMinimize = false;
        CanResize = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Topmost = owner.Topmost;

        Content = Build();
        list.ItemsSource = rows;
        list.SelectionChanged += (_, _) => { if (!redrawing) LoadSelected(); };
        enabled.IsCheckedChanged += (_, _) => Change(t => t.Enabled = enabled.IsChecked == true);
        kindBox.SelectionChanged += (_, _) => { Change(t => t.Kind = (TriggerKind)Math.Max(0, kindBox.SelectedIndex)); UpdateKind(); };
        interval.ValueChanged += (_, _) => Change(t => t.IntervalMs = (int)(interval.Value ?? 500));
        conditionButton.Click += async (_, _) => await EditConditionAsync();
        linesButton.Click += (_, _) => { if (Selected is { } t) Close(new Result(triggers, triggers.IndexOf(t))); };
        thenAfterRun.IsCheckedChanged += (_, _) => { if (thenAfterRun.IsChecked == true) Change(t => t.Then = TriggerThen.AfterRun); };
        thenResume.IsCheckedChanged += (_, _) => { if (thenResume.IsChecked == true) Change(t => t.Then = TriggerThen.Resume); };
        thenRestart.IsCheckedChanged += (_, _) => { if (thenRestart.IsChecked == true) Change(t => t.Then = TriggerThen.Restart); };
        RefreshList(triggers.Count == 0 ? -1 : select >= 0 && select < triggers.Count ? select : 0);
    }

    MacroTrigger? Selected => list.SelectedIndex >= 0 && list.SelectedIndex < triggers.Count ? triggers[list.SelectedIndex] : null;

    Control Build()
    {
        var add = new Button { Content = "+ Trigger", [ToolTip.TipProperty] = "Adds a trigger; set it up below, then give it lines with Edit its lines." };
        add.Click += (_, _) =>
        {
            triggers.Add(new MacroTrigger { Kind = TriggerKind.WhenSeen, IntervalMs = 250 });
            RefreshList(triggers.Count - 1);
        };
        var remove = new Button { Content = "Remove", [ToolTip.TipProperty] = "Deletes the selected trigger." };
        remove.Click += (_, _) =>
        {
            if (Selected is not { } t) return;
            int at = triggers.IndexOf(t);
            triggers.Remove(t);
            RefreshList(Math.Min(at, triggers.Count - 1));
        };
        var duplicate = new Button { Content = "Duplicate", [ToolTip.TipProperty] = "Adds a copy of the selected trigger, screen checks and lines included." };
        duplicate.Click += (_, _) =>
        {
            if (Selected is not { } t) return;
            triggers.Insert(triggers.IndexOf(t) + 1, t.Clone());
            RefreshList(triggers.IndexOf(t) + 1);
        };

        conditionRow.Children.AddRange([conditionButton, conditionText]);
        editor.Children.AddRange([
            Row(enabled, kindBox),
            conditionRow,
            Row(intervalLabel, interval, Label("ms")),
            Row(Label("Runs"), linesButton, linesText),
            new StackPanel { Spacing = 2, Children = { thenAfterRun, thenResume, thenRestart } }
        ]);

        var ok = new Button { Content = "OK", MinWidth = 90, IsDefault = true, HorizontalContentAlignment = HorizontalAlignment.Center, Classes = { "accent" } };
        var cancel = new Button { Content = "Cancel", MinWidth = 90, IsCancel = true, HorizontalContentAlignment = HorizontalAlignment.Center };
        ok.Click += (_, _) => Accept();
        cancel.Click += (_, _) => Close(null);

        var body = new StackPanel
        {
            Margin = new Thickness(18, 14, 18, 10),
            Spacing = 10,
            Children =
            {
                Hint("While this macro runs, each trigger watches in the background. When one goes off, its own lines run, " +
                     "and its choice below says what the macro does: wait for the run to end first, carry on afterwards, or start over. " +
                     "A Stop line among its lines ends the whole run. Triggers don't go off while paused, and only the macro you start " +
                     "runs its triggers (not one run as a function)."),
                list,
                Row(add, duplicate, remove),
                editor,
                problem
            }
        };
        var footer = new Border
        {
            [DockPanel.DockProperty] = Dock.Bottom,
            BorderBrush = new SolidColorBrush(Color.Parse("#3B4252")),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(18, 10, 18, 14),
            Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { ok, cancel } }
        };
        return new DockPanel { Children = { footer, new ScrollViewer { Content = body, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, MaxHeight = 700 } } };
    }

    void RefreshList(int select)
    {
        redrawing = true;
        try
        {
            rows.Clear();
            foreach (var row in triggers.Select((t, k) => (k + 1) + ". " + t.Describe())) rows.Add(row);
            list.SelectedIndex = select;
        }
        finally { redrawing = false; }
        LoadSelected();
    }

    void LoadSelected()
    {
        var t = Selected;
        editor.IsVisible = t != null;
        if (t == null) return;
        loading = true;
        try
        {
            enabled.IsChecked = t.Enabled;
            kindBox.SelectedIndex = (int)t.Kind;
            interval.Value = Math.Max(1, t.IntervalMs);
            thenAfterRun.IsChecked = t.Then == TriggerThen.AfterRun;
            thenResume.IsChecked = t.Then == TriggerThen.Resume;
            thenRestart.IsChecked = t.Then == TriggerThen.Restart;
        }
        finally { loading = false; }
        UpdateKind();
    }

    void UpdateKind()
    {
        var t = Selected;
        if (t == null) return;
        conditionRow.IsVisible = t.Kind == TriggerKind.WhenSeen;
        intervalLabel.Text = t.Kind == TriggerKind.WhenSeen ? "Look every" : "Go off every";
        ToolTip.SetTip(interval, t.Kind == TriggerKind.WhenSeen
            ? "How often to look at the screen for it. Shorter notices sooner but uses more of your computer."
            : "How long from one run of its lines to the next.");
        conditionText.Text = t.Condition?.Checks().Any() == true ? "When " + t.Condition.Describe() : "Nothing to watch for yet.";
        linesText.Text = t.Steps.Count == 0 ? "No lines yet." : t.DescribeLines();
    }

    /// <summary>Applies an editor change to the selected trigger and redraws its line in the list.</summary>
    void Change(Action<MacroTrigger> change)
    {
        if (loading || Selected is not { } t) return;
        change(t);
        int at = list.SelectedIndex;
        redrawing = true;
        try
        {
            rows[at] = (at + 1) + ". " + t.Describe();
            list.SelectedIndex = at;
        }
        finally { redrawing = false; }
        ShowProblem(null);
    }

    async Task EditConditionAsync()
    {
        if (editingCondition || Selected is not { } t) return;
        editingCondition = true;
        try
        {
            var result = await ConditionWindow.EditAsync(this, backend, "When", t.Condition?.Clone(), isWhile: false);
            if (result != null) Change(x => x.Condition = result.Condition);
            UpdateKind();
        }
        finally { editingCondition = false; }
    }

    void Accept()
    {
        for (int k = 0; k < triggers.Count; k++)
        {
            var t = triggers[k];
            if (!t.Enabled) continue;
            if (t.Problem() is { } trouble)
            {
                list.SelectedIndex = k;
                ShowProblem("Trigger " + (k + 1) + " " + trouble + " Fix it, switch it off, or remove it.");
                return;
            }
        }
        Close(new Result(triggers, -1));
    }

    void ShowProblem(string? text)
    {
        problem.Text = text;
        problem.IsVisible = text != null;
    }

    static TextBlock Label(string text) => new() { Text = text, VerticalAlignment = VerticalAlignment.Center, Opacity = 0.85 };
    static TextBlock Hint(string text) => new() { Text = text, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left, Foreground = Muted, TextWrapping = TextWrapping.Wrap, MaxWidth = 620 };

    static StackPanel Row(params Control[] children)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        row.Children.AddRange(children);
        return row;
    }
}
