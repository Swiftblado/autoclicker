using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AutoClicker.Core;
using AutoClicker.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace AutoClicker.Views;

/// <summary>
/// Sets which window a macro is made for (see <see cref="MacroWindow"/>): the text its title has,
/// and where its inside was when the macro's positions were set, picked off the screen.
/// </summary>
sealed class WindowSetupWindow : Window
{
    /// <summary>The window setting (null: none), and the lines and triggers, moved if the window was picked again somewhere else.</summary>
    public sealed record Result(MacroWindow? Window, List<MacroStep> Steps, List<MacroTrigger> Triggers);

    readonly IInputBackend backend;
    readonly MacroWindow? original;
    readonly List<MacroStep> steps;
    readonly List<MacroTrigger> triggers;
    MacroWindow? picked;

    readonly CheckBox useBox = new() { Content = "Made for a window", [ToolTip.TipProperty] = "Off: positions are spots on the screen, as they are." };
    readonly TextBox titleBox = new() { Width = 260, Watermark = "text in its title, like Roblox", [ToolTip.TipProperty] = "The window in front whose title has this in it (any case) is the one used. Empty: the window in front." };
    readonly TextBlock whereText = new() { VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, MaxWidth = 420 };
    readonly Button pickButton = new() { Content = "Pick window…", [ToolTip.TipProperty] = "After the countdown, takes the window under the mouse: its title and where it is now." };
    readonly CheckBox moveBox = new() { Content = "Move the lines along to where it is now", IsChecked = true, IsVisible = false,
        [ToolTip.TipProperty] = "The window was picked somewhere else than before: move every position of the lines and triggers along with it, so they keep pointing at the same things." };
    readonly TextBlock problem = new() { Foreground = Brushes.IndianRed, TextWrapping = TextWrapping.Wrap, MaxWidth = 560, IsVisible = false };

    public static Task<Result?> EditAsync(Window owner, IInputBackend backend, Macro macro) =>
        new WindowSetupWindow(owner, backend, macro).ShowDialog<Result?>(owner);

    WindowSetupWindow(Window owner, IInputBackend backend, Macro macro)
    {
        this.backend = backend;
        original = macro.Window?.Clone();
        picked = macro.Window?.Clone();
        steps = macro.Steps.Select(s => s.Clone()).ToList();
        triggers = macro.Triggers.Select(t => t.Clone()).ToList();

        Title = "Window";
        Icon = owner.Icon;
        ShowInTaskbar = false;
        CanMinimize = false;
        CanResize = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Topmost = owner.Topmost;

        useBox.IsChecked = original != null;
        titleBox.Text = original?.Title ?? "";
        useBox.IsCheckedChanged += (_, _) => Refresh();
        pickButton.Click += async (_, _) => await PickAsync();

        Content = Build();
        Refresh();
    }

    Control Build()
    {
        var ok = new Button { Content = "OK", MinWidth = 90, IsDefault = true, HorizontalContentAlignment = HorizontalAlignment.Center, Classes = { "accent" } };
        var cancel = new Button { Content = "Cancel", MinWidth = 90, IsCancel = true, HorizontalContentAlignment = HorizontalAlignment.Center };
        ok.Click += (_, _) => Accept();
        cancel.Click += (_, _) => Close(null);

        var body = new StackPanel
        {
            Margin = new Thickness(18, 14, 18, 10),
            Spacing = 10,
            Width = 600,
            Children =
            {
                Hint("A macro made for a window finds that window when it runs: the one nearest the front whose title has the text " +
                     "below. It brings it to the front and moves every position to fit where the window is now. If the window is " +
                     "bigger or smaller, positions and sizes grow or shrink with its height, from its middle, the way a game's view " +
                     "does. Pictures keep their size. Click into the window you want before you start the macro."
                     + (WindowFinder.Supported ? "" : " (Finding windows works on Windows only; elsewhere positions stay as they are.)")),
                useBox,
                Row(Label("Title has"), titleBox),
                Row(pickButton, whereText),
                moveBox,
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
        return new DockPanel { Children = { footer, body } };
    }

    void Refresh()
    {
        bool on = useBox.IsChecked == true;
        titleBox.IsEnabled = pickButton.IsEnabled = on;
        whereText.Text = picked == null
            ? "Not picked yet."
            : "Its positions were set with the window's inside at (" + picked.X + ", " + picked.Y + "), " + picked.Width + " × " + picked.Height + ".";
        moveBox.IsVisible = on && original != null && picked != null && picked.Inside != original.Inside;
        problem.IsVisible = false;
    }

    async Task PickAsync()
    {
        var result = await ScreenPicker.PickAsync(backend);
        if (WindowFinder.At(result.Point) is not { } found)
        {
            ShowProblem("There's no window there. Pick again, with the mouse over the window.");
            return;
        }
        picked = new MacroWindow { Title = picked?.Title ?? "", X = found.Inside.X, Y = found.Inside.Y, Width = found.Inside.Width, Height = found.Inside.Height };
        if (string.IsNullOrWhiteSpace(titleBox.Text)) titleBox.Text = found.Title;
        Refresh();
    }

    void ShowProblem(string text)
    {
        problem.Text = text;
        problem.IsVisible = true;
    }

    void Accept()
    {
        if (useBox.IsChecked != true)
        {
            Close(new Result(null, steps, triggers));
            return;
        }
        if (picked == null)
        {
            ShowProblem("Pick the window first: press Pick window… and hold the mouse over it.");
            return;
        }
        var window = picked.Clone();
        window.Title = (titleBox.Text ?? "").Trim();
        if (moveBox.IsVisible && moveBox.IsChecked == true && original != null)
        {
            var fit = new WindowFit(original.Inside, window.Inside);
            fit.Apply(steps);
            foreach (var trigger in triggers)
            {
                fit.Apply(trigger.Condition);
                fit.Apply(trigger.Steps);
            }
        }
        Close(new Result(window, steps, triggers));
    }

    static TextBlock Label(string text) => new() { Text = text, VerticalAlignment = VerticalAlignment.Center, Opacity = 0.85 };
    static TextBlock Hint(string text) => new() { Text = text, HorizontalAlignment = HorizontalAlignment.Left, Opacity = 0.7, TextWrapping = TextWrapping.Wrap };
    static StackPanel Row(params Control[] children)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        row.Children.AddRange(children);
        return row;
    }
}
