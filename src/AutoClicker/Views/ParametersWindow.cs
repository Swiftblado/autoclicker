using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AutoClicker.Core;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;

namespace AutoClicker.Views;

/// <summary>
/// Sets up a macro's parameters (values it can be given when another macro runs it as a function)
/// and which settings of its lines and screen checks take them.
/// </summary>
sealed class ParametersWindow : Window
{
    public sealed record Result(List<MacroParameter> Parameters, List<MacroStep> Steps, List<MacroTrigger> Triggers);

    static readonly IBrush Muted = new SolidColorBrush(Color.Parse("#8B95A7"));

    readonly List<MacroParameter> parameters;
    readonly List<MacroStep> steps;
    /// <summary>Their lines can take the parameters too.</summary>
    readonly List<MacroTrigger> triggers;

    readonly StackPanel parameterRows = new() { Spacing = 6 };
    readonly StackPanel tieRows = new() { Spacing = 4 };
    readonly ComboBox targetBox = new() { Width = 520, MaxDropDownHeight = 400, [ToolTip.TipProperty] = "The line, or a screen check inside it, with the setting to tie." };
    readonly ComboBox fieldBox = new() { Width = 220, [ToolTip.TipProperty] = "The setting that takes the parameter's value when the macro runs." };
    readonly ComboBox parameterBox = new() { Width = 200, [ToolTip.TipProperty] = "The parameter whose value it takes. Only parameters of the right kind are listed." };
    readonly Button tieButton = new() { Content = "Tie", Width = 60, [ToolTip.TipProperty] = "Ties the setting to the parameter." };
    readonly TextBlock problem = new() { Foreground = Brushes.IndianRed, TextWrapping = TextWrapping.Wrap, MaxWidth = 620, IsVisible = false };

    /// <summary>Each line, and each screen check inside each line, that has a setting a parameter can take.</summary>
    List<(string Label, MacroStep Part)> targets = [];

    public static Task<Result?> EditAsync(Window owner, Macro macro) => new ParametersWindow(owner, macro).ShowDialog<Result?>(owner);

    ParametersWindow(Window owner, Macro macro)
    {
        parameters = macro.Parameters.Select(p => p.Clone()).ToList();
        steps = macro.Steps.Select(s => s.Clone()).ToList();
        triggers = macro.Triggers.Select(t => t.Clone()).ToList();

        Title = "Parameters";
        Icon = owner.Icon;
        ShowInTaskbar = false;
        CanMinimize = false;
        CanResize = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Topmost = owner.Topmost;

        targetBox.SelectionChanged += (_, _) => FillFields();
        fieldBox.SelectionChanged += (_, _) => FillParameterChoices();
        tieButton.Click += (_, _) => Tie();

        Content = Build();
        RebuildParameters();
        RebuildTies();
        FillTargets();
    }

    Control Build()
    {
        var add = new Button { Content = "+ Parameter", [ToolTip.TipProperty] = "Adds a parameter. Give it a name, a kind and the value it has when nothing else gives it one." };
        add.Click += (_, _) =>
        {
            int n = 1;
            while (parameters.Any(p => p.Name.Equals("value" + n, StringComparison.OrdinalIgnoreCase))) n++;
            parameters.Add(new MacroParameter { Name = "value" + n, Kind = ParameterKind.Number, Default = "0" });
            RebuildParameters();
            FillParameterChoices();
        };

        var ok = new Button { Content = "OK", MinWidth = 90, IsDefault = true, HorizontalContentAlignment = HorizontalAlignment.Center, Classes = { "accent" } };
        var cancel = new Button { Content = "Cancel", MinWidth = 90, IsCancel = true, HorizontalContentAlignment = HorizontalAlignment.Center };
        ok.Click += (_, _) => Accept();
        cancel.Click += (_, _) => Close(null);

        var body = new StackPanel
        {
            Margin = new Thickness(18, 14, 18, 10),
            Spacing = 10,
            MinWidth = 640,
            Children =
            {
                Hint("When another macro runs this one as a function, its Function line can give each parameter a value, like which " +
                     "key to hold or which color to look for. Run on its own, or with a parameter left out, a parameter has its default."),
                Section("Parameters"),
                parameterRows,
                add,
                Section("Settings that take a parameter"),
                tieRows,
                Section("Tie a setting"),
                targetBox,
                Row(fieldBox, Label("takes"), parameterBox, tieButton),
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
        return new DockPanel
        {
            Children = { footer, new ScrollViewer { Content = body, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, MaxHeight = 700 } }
        };
    }

    void RebuildParameters()
    {
        parameterRows.Children.Clear();
        if (parameters.Count == 0) parameterRows.Children.Add(Hint("No parameters yet. Press + Parameter to add one."));
        foreach (var parameter in parameters)
        {
            var name = new TextBox { Width = 140, Text = parameter.Name, [ToolTip.TipProperty] = "Its name. Function lines and ties use it; renaming it here keeps the ties." };
            var kind = new ComboBox
            {
                Width = 100, ItemsSource = new[] { "Number", "Color", "Key" }, SelectedIndex = (int)parameter.Kind,
                [ToolTip.TipProperty] = "Number: a whole number, like a time in ms or a position. Color: a hex code. Key: a key by name."
            };
            var value = new TextBox { Width = 120, Text = parameter.Default, [ToolTip.TipProperty] = "Its value when nothing gives it one." };
            var note = new TextBlock { Foreground = Brushes.IndianRed, VerticalAlignment = VerticalAlignment.Center };
            var remove = new Button { Content = "Remove", [ToolTip.TipProperty] = "Deletes the parameter. Settings tied to it keep the value they had." };

            void Check()
            {
                var nameTrouble = NameProblem(name.Text, parameter);
                note.Text = nameTrouble != "" ? nameTrouble
                    : MacroParameters.IsValid(parameter.Kind, parameter.Default) ? ""
                    : "default: " + ArgumentRows.KindHint(parameter.Kind);
            }
            name.TextChanged += (_, _) =>
            {
                var text = name.Text?.Trim() ?? "";
                if (NameProblem(text, parameter) == "" && text != parameter.Name)
                {
                    RetieAll(parameter.Name, text);
                    parameter.Name = text;
                    RebuildTies();
                    FillParameterChoices();
                }
                Check();
            };
            kind.SelectionChanged += (_, _) =>
            {
                var chosen = (ParameterKind)Math.Max(0, kind.SelectedIndex);
                if (chosen == parameter.Kind) return;
                // Its ties were for the old kind of value.
                RetieAll(parameter.Name, null);
                parameter.Kind = chosen;
                parameter.Default = chosen switch { ParameterKind.Color => "#FF0000", ParameterKind.Key => "W", _ => "0" };
                value.Text = parameter.Default;
                RebuildTies();
                FillParameterChoices();
                Check();
            };
            value.TextChanged += (_, _) => { parameter.Default = value.Text?.Trim() ?? ""; Check(); };
            remove.Click += (_, _) =>
            {
                RetieAll(parameter.Name, null);
                parameters.Remove(parameter);
                RebuildParameters();
                RebuildTies();
                FillParameterChoices();
            };
            Check();
            parameterRows.Children.Add(Row(Label("Name"), name, kind, Label("default"), value, remove, note));
        }
    }

    /// <summary>"" when <paramref name="text"/> can name <paramref name="parameter"/>, else what's wrong.</summary>
    string NameProblem(string? text, MacroParameter parameter)
    {
        text = text?.Trim() ?? "";
        if (text.Length == 0) return "needs a name";
        if (text.Length > 30) return "name too long";
        if (text.Any(c => !(char.IsLetterOrDigit(c) || c is ' ' or '_' or '-'))) return "letters, digits, spaces, _ and - only";
        if (parameters.Any(p => p != parameter && p.Name.Equals(text, StringComparison.OrdinalIgnoreCase))) return "name already used";
        return "";
    }

    /// <summary>Every line that can take a parameter: the macro's, then each trigger's, with how to name it.</summary>
    IEnumerable<(string Where, int Index, MacroStep Line)> AllLines()
    {
        for (int i = 0; i < steps.Count; i++) yield return ("Line ", i, steps[i]);
        for (int t = 0; t < triggers.Count; t++)
            for (int i = 0; i < triggers[t].Steps.Count; i++)
                yield return ("Trigger " + (t + 1) + ", line ", i, triggers[t].Steps[i]);
    }

    /// <summary>Points every tie to <paramref name="from"/>, in the macro's lines and the triggers', at <paramref name="to"/> (null unties them).</summary>
    void RetieAll(string from, string? to)
    {
        MacroParameters.Retie(steps, from, to);
        foreach (var trigger in triggers) MacroParameters.Retie(trigger.Steps, from, to);
    }

    void RebuildTies()
    {
        tieRows.Children.Clear();
        int count = 0;
        foreach (var (where, i, line) in AllLines())
            foreach (var part in MacroParameters.WithChecks(line))
            {
                if (part.Uses == null) continue;
                foreach (var (fieldId, name) in part.Uses.ToList())
                {
                    var field = MacroParameters.FieldById(fieldId);
                    var untie = new Button { Content = "Untie", [ToolTip.TipProperty] = "The setting goes back to the value it has in the line." };
                    var owner = part;
                    untie.Click += (_, _) =>
                    {
                        owner.Uses?.Remove(fieldId);
                        if (owner.Uses is { Count: 0 }) owner.Uses = null;
                        RebuildTies();
                        FillTargets();
                    };
                    bool known = parameters.Any(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
                    tieRows.Children.Add(Row(
                        new TextBlock
                        {
                            Text = PartLabel(where, i, line, part) + "  ·  " + (field?.Label ?? fieldId) + " takes " + name + (known ? "" : "  (no such parameter: it keeps its own value)"),
                            Width = 560, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center
                        },
                        untie));
                    count++;
                }
            }
        if (count == 0) tieRows.Children.Add(Hint("None yet. Tie one below."));
    }

    static string PartLabel(string where, int index, MacroStep line, MacroStep part) =>
        where + (index + 1) + (part == line ? ": " + line.Describe() : ", check: " + part.DescribeLook());

    void FillTargets()
    {
        targets = [];
        foreach (var (where, i, line) in AllLines())
            foreach (var part in MacroParameters.WithChecks(line))
                if (MacroParameters.Fields.Any(f => f.AppliesTo(part)))
                    targets.Add((PartLabel(where, i, line, part), part));
        int keep = targetBox.SelectedIndex;
        targetBox.ItemsSource = targets.Select(t => t.Label).ToList();
        targetBox.SelectedIndex = targets.Count == 0 ? -1 : Math.Clamp(keep, 0, targets.Count - 1);
        targetBox.PlaceholderText = targets.Count == 0 ? "No line has a setting a parameter can take." : null;
        FillFields();
    }

    List<MacroParameters.Field> fields = [];

    void FillFields()
    {
        var part = targetBox.SelectedIndex >= 0 && targetBox.SelectedIndex < targets.Count ? targets[targetBox.SelectedIndex].Part : null;
        fields = part == null ? [] : MacroParameters.Fields.Where(f => f.AppliesTo(part)).ToList();
        fieldBox.ItemsSource = fields.Select(f => f.Label + " (now " + f.Get(part!) + ")").ToList();
        fieldBox.SelectedIndex = fields.Count == 0 ? -1 : 0;
        FillParameterChoices();
    }

    List<MacroParameter> choices = [];

    void FillParameterChoices()
    {
        var field = fieldBox.SelectedIndex >= 0 && fieldBox.SelectedIndex < fields.Count ? fields[fieldBox.SelectedIndex] : null;
        choices = field == null ? [] : parameters.Where(p => p.Kind == field.Kind).ToList();
        parameterBox.ItemsSource = choices.Select(p => p.Name).ToList();
        parameterBox.SelectedIndex = choices.Count == 0 ? -1 : 0;
        parameterBox.PlaceholderText = field == null ? null : "no " + ArgumentRows.KindName(field.Kind) + " parameters";
        tieButton.IsEnabled = field != null && choices.Count > 0;
    }

    void Tie()
    {
        if (targetBox.SelectedIndex < 0 || fieldBox.SelectedIndex < 0 || parameterBox.SelectedIndex < 0) return;
        var part = targets[targetBox.SelectedIndex].Part;
        var field = fields[fieldBox.SelectedIndex];
        part.Uses ??= new Dictionary<string, string>();
        part.Uses[field.Id] = choices[parameterBox.SelectedIndex].Name;
        RebuildTies();
        FillTargets();
    }

    void Accept()
    {
        foreach (var parameter in parameters)
        {
            var trouble = NameProblem(parameter.Name, parameter);
            if (trouble != "") { ShowProblem("Parameter “" + parameter.Name + "”: " + trouble + "."); return; }
            if (!MacroParameters.IsValid(parameter.Kind, parameter.Default))
            {
                ShowProblem("Parameter “" + parameter.Name + "” needs a default: " + ArgumentRows.KindHint(parameter.Kind));
                return;
            }
            if (parameter.Kind == ParameterKind.Color) parameter.Default = ColorMatch.Normalize(parameter.Default)!;
        }
        Close(new Result(parameters, steps, triggers));
    }

    void ShowProblem(string? text)
    {
        problem.Text = text;
        problem.IsVisible = text != null;
    }

    static TextBlock Section(string text) => new() { Text = text, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 4, 0, -4) };
    static TextBlock Label(string text) => new() { Text = text, VerticalAlignment = VerticalAlignment.Center, Opacity = 0.85 };
    static TextBlock Hint(string text) => new() { Text = text, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left, Foreground = Muted, TextWrapping = TextWrapping.Wrap, MaxWidth = 620 };

    static StackPanel Row(params Control[] children)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        row.Children.AddRange(children);
        return row;
    }
}
