using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AutoClicker.Core;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;

namespace AutoClicker.Views;

/// <summary>The inputs for a function's parameters, shared by Function lines and triggers.</summary>
static class ArgumentRows
{
    static readonly IBrush Muted = new SolidColorBrush(Color.Parse("#8B95A7"));

    /// <summary>
    /// Fills <paramref name="panel"/> with one input per parameter of saved macro <paramref name="macroName"/>.
    /// Typing updates <paramref name="arguments"/> (empty means "use its default") and calls <paramref name="changed"/>.
    /// </summary>
    public static void Fill(Panel panel, string? macroName, Dictionary<string, string> arguments, Action changed)
    {
        panel.Children.Clear();
        if (string.IsNullOrEmpty(macroName)) return;
        var called = MacroLibrary.Load(macroName);
        if (called == null || called.Parameters.Count == 0) return;

        panel.Children.Add(new TextBlock
        {
            Text = "Give its parameters a value, leave one empty for its default, or type {name} to pass on a parameter of this macro:",
            Foreground = Muted, TextWrapping = TextWrapping.Wrap, MaxWidth = 520, HorizontalAlignment = HorizontalAlignment.Left
        });
        foreach (var parameter in called.Parameters)
        {
            var box = new TextBox
            {
                Width = 150,
                Text = arguments.GetValueOrDefault(parameter.Name, ""),
                Watermark = parameter.Default,
                [ToolTip.TipProperty] = KindHint(parameter.Kind) + " Empty uses its default, " + parameter.Default + "."
            };
            var problem = new TextBlock { Foreground = Brushes.IndianRed, VerticalAlignment = VerticalAlignment.Center };
            void Check()
            {
                var text = box.Text?.Trim() ?? "";
                problem.Text = text.Length == 0 || MacroParameters.ForwardedName(text) != null || MacroParameters.IsValid(parameter.Kind, text)
                    ? "" : "not a " + KindName(parameter.Kind);
            }
            Check();
            box.TextChanged += (_, _) =>
            {
                var text = box.Text?.Trim() ?? "";
                // Also raised when the box is first shown; only a real change counts.
                if (text == arguments.GetValueOrDefault(parameter.Name, "").Trim()) { Check(); return; }
                if (text.Length == 0) arguments.Remove(parameter.Name);
                else arguments[parameter.Name] = text;
                Check();
                changed();
            };
            panel.Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 6,
                Children =
                {
                    new TextBlock { Text = parameter.Name, MinWidth = 90, VerticalAlignment = VerticalAlignment.Center },
                    box,
                    new TextBlock { Text = KindName(parameter.Kind), Foreground = Muted, VerticalAlignment = VerticalAlignment.Center },
                    problem
                }
            });
        }
    }

    public static string KindName(ParameterKind kind) => kind switch
    {
        ParameterKind.Color => "color",
        ParameterKind.Key => "key",
        _ => "number"
    };

    public static string KindHint(ParameterKind kind) => kind switch
    {
        ParameterKind.Color => "A color as a hex code, like #FF8800.",
        ParameterKind.Key => "A key by name, like W, Space or Left.",
        _ => "A whole number, like 250."
    };

    /// <summary>
    /// What's wrong with the values given to saved macro <paramref name="macroName"/>, in words; null
    /// when they're fine. A "{name}" must be one of <paramref name="own"/>, the parameters of the macro giving them.
    /// </summary>
    public static string? Problem(string? macroName, IReadOnlyDictionary<string, string>? arguments, IEnumerable<MacroParameter> own)
    {
        if (arguments == null || arguments.Count == 0 || string.IsNullOrEmpty(macroName)) return null;
        var called = MacroLibrary.Load(macroName);
        if (called == null) return null;
        foreach (var (name, value) in arguments)
        {
            var parameter = called.Parameters.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (parameter == null || string.IsNullOrWhiteSpace(value)) continue;
            if (MacroParameters.ForwardedName(value) is { } forwarded)
            {
                var source = own.FirstOrDefault(p => p.Name.Equals(forwarded, StringComparison.OrdinalIgnoreCase));
                if (source == null) return "“" + value.Trim() + "” for " + name + " isn't a parameter of this macro. Add it under Parameters…, or type a value.";
                if (source.Kind != parameter.Kind) return name + " takes a " + KindName(parameter.Kind) + ", but " + source.Name + " is a " + KindName(source.Kind) + ".";
            }
            else if (!MacroParameters.IsValid(parameter.Kind, value))
                return name + " needs a " + KindName(parameter.Kind) + ": " + KindHint(parameter.Kind);
        }
        return null;
    }

    /// <summary>Only the values for parameters the called macro still has, and that aren't empty.</summary>
    public static Dictionary<string, string>? Keep(string? macroName, Dictionary<string, string> arguments)
    {
        var called = string.IsNullOrEmpty(macroName) ? null : MacroLibrary.Load(macroName);
        var kept = arguments.Where(a => !string.IsNullOrWhiteSpace(a.Value) &&
                                        (called == null || called.Parameters.Any(p => p.Name.Equals(a.Key, StringComparison.OrdinalIgnoreCase))))
            .ToDictionary(a => a.Key, a => a.Value.Trim(), StringComparer.OrdinalIgnoreCase);
        return kept.Count == 0 ? null : kept;
    }
}

/// <summary>
/// Copied lines and screen checks. They go on the system clipboard as text (so they survive
/// between sessions and can be shared), with a copy kept here in case the clipboard can't be used.
/// </summary>
static class AppClipboard
{
    static string? last;

    public static async Task SetAsync(Visual from, string text)
    {
        last = text;
        try
        {
            if (TopLevel.GetTopLevel(from)?.Clipboard is { } clipboard) await clipboard.SetTextAsync(text);
        }
        catch (Exception) { /* the copy kept here still works */ }
    }

    public static async Task<string?> GetAsync(Visual from)
    {
        try
        {
            if (TopLevel.GetTopLevel(from)?.Clipboard is { } clipboard)
            {
                var text = await clipboard.TryGetTextAsync();
                if (!string.IsNullOrEmpty(text)) return text;
            }
        }
        catch (Exception) { /* fall back to the copy kept here */ }
        return last;
    }

    public static async Task<MacroStep?> GetCheckAsync(Visual from) => Macro.CheckFromText(await GetAsync(from));
}
