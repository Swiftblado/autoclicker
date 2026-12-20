using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using AutoClicker.Core;
using AutoClicker.Hotkeys;
using AutoClicker.Input;
using AutoClicker.Notifications;
using AutoClicker.Recording;
using AutoClicker.Updates;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Controls.Primitives;
using Avalonia.Threading;
using Avalonia.VisualTree;
using KeyBinding = AutoClicker.Core.KeyBinding;

namespace AutoClicker.Views;

public partial class MainWindow : Window
{
    /// <summary>A saved binding with what it needs while the app is open: its hotkey and its run.</summary>
    sealed class BindingSlot(KeyBinding binding, IHotkeyService hotkey, RunSession session)
    {
        public KeyBinding Binding { get; set; } = binding;
        public IHotkeyService Hotkey { get; set; } = hotkey;
        public RunSession Session { get; } = session;
        /// <summary>Why the key couldn't be registered, or null when it works.</summary>
        public string? Error { get; set; }
        public bool WasRunning { get; set; }
    }

    const int DefaultStartDelaySeconds = 3;

    /// <summary>The editor's title while a line is being edited, matching the line's green.</summary>
    static readonly Avalonia.Media.IBrush EditingBrush = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#4ADE80"));

    /// <summary>How many changes to the macro's lines Undo can take back.</summary>
    const int UndoLimit = 100;

    /// <summary>
    /// A binding with modifiers starts this much later, so the Ctrl or Shift still held from pressing
    /// it doesn't turn its first click into a Ctrl-click.
    /// </summary>
    static readonly TimeSpan ModifierReleaseTime = TimeSpan.FromMilliseconds(300);
    const int RecordCountdownSeconds = 2;
    // Positions in the step type box.
    const int TypeClick = 0, TypeDrag = 1, TypeKey = 2, TypeWait = 3, TypeScroll = 4, TypeMove = 5, TypeIf = 6, TypeElseIf = 7,
        TypeElse = 8, TypeWhile = 9, TypeFor = 10, TypeGoTo = 11, TypeStop = 12, TypeFunction = 13;
    const string CurrentMacroFile = "current-macro.json";

    /// <summary>How long the Windows tray icon lingers after the "back to full speed" notification.</summary>
    static readonly TimeSpan TrayLingerTime = TimeSpan.FromSeconds(10);

    static readonly Key[] HotkeyChoices =
    [
        Key.F1, Key.F2, Key.F3, Key.F4, Key.F5, Key.F6,
        Key.F7, Key.F8, Key.F9, Key.F10, Key.F11, Key.F12,
        // Tapped on their own (Windows only); listed last so saved choices above keep their place.
        Key.LeftShift, Key.LeftCtrl, Key.LeftAlt, Key.RightShift, Key.RightCtrl, Key.RightAlt
    ];

    readonly IInputBackend backend = InputBackend.Create();
    readonly IHotkeyService hotkeys = HotkeyService.Create();
    readonly IInputRecorder recorder = InputRecorder.Create();
    readonly Settings settings = Settings.Load();
    /// <summary>The run of the setup shown in the window, started with Start or the start/stop key.</summary>
    readonly RunSession mainRun;
    readonly List<BindingSlot> bindings = [];
    readonly ObservableCollection<string> bindingRows = [];
    readonly ISystemNotifier notifier;

    readonly DispatcherTimer uiTimer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    readonly DispatcherTimer countdownTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    readonly DispatcherTimer recordCountdownTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    readonly DispatcherTimer trayHideTimer = new() { Interval = TrayLingerTime };

    readonly Macro macro = new();
    readonly ObservableCollection<StepRow> stepRows = [];
    readonly ObservableCollection<string> libraryRows = [];
    readonly List<RecordedEvent> recordedEvents = [];
    readonly object recordLock = new();

    /// <summary>The macro's lines as they were before a change, for Undo and Redo.</summary>
    /// <param name="Editing">The trigger whose lines the list showed (from 0), or -1 for the macro's own.</param>
    sealed record MacroSnapshot(List<MacroStep> Steps, List<MacroParameter> Parameters, List<MacroTrigger> Triggers, MacroWindow? Window, string? Name, int Selected, string What, int Editing);
    readonly List<MacroSnapshot> undoStack = [];
    readonly List<MacroSnapshot> redoStack = [];

    // The screen checks set up in the editor for a click, or the two ends of a drag.
    MacroStep? clickCheck;
    MacroStep? dragFromCheck;
    MacroStep? dragToCheck;

    UpdateInfo? availableUpdate;
    /// <summary>The update bar's ✕ was pressed; it stays hidden until the app is opened again.</summary>
    bool updateBarClosed;
    bool checkingForUpdate;
    double? updateProgress;   // null when no install is in progress
    Key chosenKey = Key.None;
    Key stepKey = Key.None;
    Key bindingKey = Key.None;
    Modifiers bindingModifiers = Modifiers.None;
    int countdown;
    int recordCountdown;
    bool picking;
    bool wasRunning;
    bool wasAvailable = true;
    long lastCount;
    string? hotkeyError;
    string? validationMessage;
    string? transientMessage;

    public MainWindow()
    {
        InitializeComponent();

        mainRun = NewSession();
        notifier = SystemNotifier.Create(() => TryGetPlatformHandle()?.Handle ?? IntPtr.Zero);

        ModAlt.Content = StepModAlt.Content = KeyMap.AltName;
        ModMeta.Content = StepModMeta.Content = KeyMap.MetaName;
        HotkeyBox.ItemsSource = HotkeyChoices.Select(KeyMap.Name).ToList();
        StepList.ItemsSource = stepRows;
        StepList.ItemTemplate = StepRow.Template;
        foreach (var help in new[] { HoldHelp, StepHoldHelp })
        {
            ToolTip.SetTip(help, "How long should a click hold?");
            help.Flyout = new Flyout
            {
                Content = new TextBlock { Text = ClickHold.HelpText, TextWrapping = Avalonia.Media.TextWrapping.Wrap, MaxWidth = 320 }
            };
        }

        ModeBox.SelectionChanged += (_, _) => { UpdateControls(); };
        StepTypeBox.SelectionChanged += (_, _) => UpdateControls();
        StepList.SelectionChanged += (_, _) => OnStepSelectionChanged();
        StepList.AddHandler(PointerPressedEvent, OnStepPointerPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        StepList.AddHandler(PointerMovedEvent, OnStepPointerMoved, RoutingStrategies.Tunnel | RoutingStrategies.Bubble, handledEventsToo: true);
        StepList.AddHandler(PointerReleasedEvent, OnStepPointerReleased, RoutingStrategies.Tunnel, handledEventsToo: true);
        StepList.AddHandler(PointerCaptureLostEvent, (_, _) => CancelLineDrag(), RoutingStrategies.Bubble, handledEventsToo: true);
        WireEditorChanges();
        PositionFixed.IsCheckedChanged += OnSettingChanged;
        PositionCursor.IsCheckedChanged += OnSettingChanged;
        RepeatForever.IsCheckedChanged += OnSettingChanged;
        RepeatLimited.IsCheckedChanged += OnSettingChanged;
        TopMostBox.IsCheckedChanged += (_, _) => Topmost = TopMostBox.IsChecked == true;
        LagCheckBox.IsCheckedChanged += OnSettingChanged;
        PickSecondsBox.ValueChanged += (_, _) => ApplyPickSettings();
        PickOnClickBox.IsCheckedChanged += (_, _) => ApplyPickSettings();
        HotkeyBox.SelectionChanged += (_, _) => { RegisterHotkey(); UpdateControls(); };

        StartButton.Click += (_, _) => BeginCountdown();
        PauseButton.Click += (_, _) => TogglePause();
        StopButton.Click += (_, _) => StopEverything();
        StepClickAimBox.SelectionChanged += (_, _) => UpdateControls();
        StepDragFromAimBox.SelectionChanged += (_, _) => UpdateControls();
        StepDragToAimBox.SelectionChanged += (_, _) => UpdateControls();
        StepClickCheckButton.Click += async (_, _) => { clickCheck = await EditAimAsync(clickCheck) ?? clickCheck; EditorChanged(); UpdateControls(); };
        StepDragFromCheckButton.Click += async (_, _) => { dragFromCheck = await EditAimAsync(dragFromCheck) ?? dragFromCheck; EditorChanged(); UpdateControls(); };
        StepDragToCheckButton.Click += async (_, _) => { dragToCheck = await EditAimAsync(dragToCheck) ?? dragToCheck; EditorChanged(); UpdateControls(); };
        StepUndoButton.Click += (_, _) => UndoMacro();
        StepRedoButton.Click += (_, _) => RedoMacro();
        KeyDown += OnWindowKeyDown;
        BindingActionBox.SelectionChanged += (_, _) => UpdateControls();
        PickButton.Click += (_, _) => StartPick(PositionX, PositionY, PickButton);
        DragFromPick.Click += (_, _) => StartPick(DragFromX, DragFromY, DragFromPick);
        DragToPick.Click += (_, _) => StartPick(DragToX, DragToY, DragToPick);
        StepClickPick.Click += (_, _) => StartPick(StepClickX, StepClickY, StepClickPick);
        StepDragFromPick.Click += (_, _) => StartPick(StepDragFromX, StepDragFromY, StepDragFromPick);
        StepDragToPick.Click += (_, _) => StartPick(StepDragToX, StepDragToY, StepDragToPick);

        RecordButton.Click += (_, _) => ToggleRecording();
        StepAddButton.Click += async (_, _) => await AddStepAsync();
        StepReplaceButton.Click += async (_, _) => await AddStepAsync(replaceSelected: true);
        StepFunctionButton.Click += (_, _) => ShowFunctionMenu();
        StepScrollAimBox.SelectionChanged += (_, _) => { EditorChanged(); UpdateControls(); };
        StepScrollDirection.SelectionChanged += (_, _) => EditorChanged();
        StepScrollNotches.ValueChanged += (_, _) => EditorChanged();
        StepScrollX.ValueChanged += (_, _) => EditorChanged();
        StepScrollY.ValueChanged += (_, _) => EditorChanged();
        StepScrollPick.Click += (_, _) => StartPick(StepScrollX, StepScrollY, StepScrollPick);
        StepMoveModeBox.SelectionChanged += (_, _) => { EditorChanged(); UpdateControls(); };
        foreach (var number in new[] { StepMoveRight, StepMoveDown, StepMoveMs, StepMoveX, StepMoveY })
            number.ValueChanged += (_, _) => EditorChanged();
        StepMovePick.Click += (_, _) => StartPick(StepMoveX, StepMoveY, StepMovePick);
        StepDuplicateButton.Click += (_, _) => DuplicateLines();
        StepCopyButton.Click += async (_, _) => await CopyLinesAsync();
        StepPasteButton.Click += async (_, _) => await PasteLinesAsync();
        MacroParametersButton.Click += async (_, _) => await EditParametersAsync();
        MacroTriggersButton.Click += async (_, _) => await EditTriggersAsync();
        TriggerLinesSettingsButton.Click += async (_, _) => await EditTriggersAsync();
        TriggerLinesBackButton.Click += (_, _) => ShowTriggerLines(-1);
        MacroWindowButton.Click += async (_, _) => await EditWindowAsync();
        LiveChecksBox.IsEnabled = CheckOverlay.Supported;
        LiveChecksBox.IsCheckedChanged += (_, _) => { overlayFailed = false; UpdateOverlay(); };
        StepList.DoubleTapped += async (_, _) => await EditSelectedStepAsync();
        StepUpButton.Click += (_, _) => MoveStep(-1);
        StepDownButton.Click += (_, _) => MoveStep(1);
        StepDeleteButton.Click += (_, _) => DeleteStep();
        StepClearButton.Click += (_, _) => ClearSteps();
        MacroSaveButton.Click += async (_, _) => await SaveMacroAsync();
        LibraryList.ItemsSource = libraryRows;
        LibraryList.SelectionChanged += (_, _) => UpdateControls();
        LibraryList.DoubleTapped += async (_, _) => await LoadFromLibraryAsync();
        LibraryLoadButton.Click += async (_, _) => await LoadFromLibraryAsync();
        LibraryRenameButton.Click += async (_, _) => await RenameInLibraryAsync();
        LibraryDeleteButton.Click += async (_, _) => await DeleteFromLibraryAsync();
        LibraryDownloadButton.Click += async (_, _) => await DownloadFromLibraryAsync();
        LibraryImportButton.Click += async (_, _) => await ImportToLibraryAsync();
        StepForUnit.SelectionChanged += (_, _) => UpdateControls();
        UpdateButton.Click += async (_, _) => await OnUpdateClickedAsync();
        UpdateBarButton.Click += async (_, _) => await OnUpdateClickedAsync();
        UpdateBarClose.Click += (_, _) => { updateBarClosed = true; UpdateControls(); };
        WhatsNewButton.Click += async (_, _) => await ChangelogWindow.ShowAsync(this);
        BindingList.ItemsSource = bindingRows;
        BindingList.SelectionChanged += (_, _) => OnBindingSelected();
        BindingAddButton.Click += (_, _) => AddBinding(replaceSelected: false);
        BindingReplaceButton.Click += (_, _) => AddBinding(replaceSelected: true);
        BindingLoadButton.Click += (_, _) => LoadBindingIntoWindow();
        BindingRemoveButton.Click += (_, _) => RemoveBinding();
        BindingKeyCapture.AddHandler(KeyDownEvent, OnBindingCaptureKeyDown, RoutingStrategies.Tunnel);
        BindingKeyCapture.AddHandler(KeyUpEvent, (_, e) => { if (TryCaptureLoneModifier(e, out var k)) SetBindingKey(k, Modifiers.None); }, RoutingStrategies.Tunnel);
        BindingKeyCapture.PointerPressed += (_, _) => BindingKeyCapture.Focus();
        OpenAccessibilityButton.Click += (_, _) =>
        {
            MacAccessibility.ResetAndAsk();
            Updater.OpenInBrowser("x-apple.systempreferences:com.apple.preference.security?Privacy_Accessibility");
        };
        VersionText.Text = AppVersion.Display;

        KeyCapture.AddHandler(KeyDownEvent, OnCaptureKeyDown, RoutingStrategies.Tunnel);
        KeyCapture.AddHandler(KeyUpEvent, (_, e) => { if (TryCaptureLoneModifier(e, out var k)) SetChosenKey(k, Modifiers.None); }, RoutingStrategies.Tunnel);
        KeyCapture.PointerPressed += (_, _) => KeyCapture.Focus();
        StepKeyCapture.AddHandler(KeyDownEvent, OnStepCaptureKeyDown, RoutingStrategies.Tunnel);
        StepKeyCapture.AddHandler(KeyUpEvent, (_, e) => { if (TryCaptureLoneModifier(e, out var k)) SetStepKey(k, Modifiers.None); }, RoutingStrategies.Tunnel);
        StepKeyCapture.PointerPressed += (_, _) => StepKeyCapture.Focus();

        uiTimer.Tick += (_, _) => { RefreshState(); UpdateOverlay(); };
        countdownTimer.Tick += (_, _) => CountdownTick();
        recordCountdownTimer.Tick += (_, _) => RecordCountdownTick();
        recorder.Recorded += OnRecorded;
        trayHideTimer.Tick += (_, _) => { trayHideTimer.Stop(); notifier.Hide(); };

        // A run's click aimed at a spot under this window moves the windows aside for it.
        OwnWindows.Enabled = true;
        LoadSettings();
        LoadCurrentMacro();
        RefreshLibrary();
        LoadBindings();
        hotkeys.Pressed += () => Dispatcher.UIThread.Post(ToggleFromHotkey);

        uiTimer.Start();
        ShowBackendWarning();
        UpdateControls();
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        RegisterHotkey();
        RegisterBindings();
        UpdateControls();
        if (AppVersion.IsUpdatable) _ = CheckForUpdateAsync(quiet: true);
        // Once after an in-app update, show what it brought.
        if (Program.JustUpdated) Dispatcher.UIThread.Post(async () => await ChangelogWindow.ShowAsync(this));
    }

    /// <summary>Every control in the line editor: a change to any of them applies to the line being edited.</summary>
    void WireEditorChanges()
    {
        foreach (var box in new[] { StepTypeBox, StepClickButtonBox, StepClickTypeBox, StepClickAimBox, StepDragFromAimBox,
                     StepDragToAimBox, StepDragButtonBox, StepForUnit })
            box.SelectionChanged += (_, _) => EditorChanged();
        foreach (var number in new[] { StepClickX, StepClickY, StepClickHold, StepClickVary, StepDragFromX, StepDragFromY,
                     StepDragToX, StepDragToY, StepDragDuration, StepDragVary, StepKeyHold, StepKeyVary, StepWaitMs,
                     StepWaitVary, StepForAmount, StepGoToLine })
            number.ValueChanged += (_, _) => EditorChanged();
        foreach (var check in new[] { StepModCtrl, StepModShift, StepModAlt, StepModMeta })
            check.IsCheckedChanged += (_, _) => EditorChanged();
    }

    RunSession NewSession()
    {
        var session = new RunSession(backend, TargetProbe.Create(), ScreenProbe.Create, backend.GetCursorPosition);
        session.LagChanged += (s, change) => Dispatcher.UIThread.Post(() => OnLagChanged(s, change));
        return session;
    }

    // ---------------------------------------------------------------- state

    AutomationMode Mode => (AutomationMode)Math.Clamp(ModeBox.SelectedIndex, 0, 3);

    /// <summary>The window's own setup is counting down or running (key bindings aside).</summary>
    bool IsBusy => mainRun.IsRunning || countdownTimer.IsEnabled;

    int BindingsRunning => bindings.Count(slot => slot.Session.IsRunning);

    bool IsRecording => recorder.IsRecording || recordCountdownTimer.IsEnabled;

    Key HotkeyKey => HotkeyChoices[Math.Clamp(HotkeyBox.SelectedIndex, 0, HotkeyChoices.Length - 1)];

    string HotkeyName => KeyMap.Name(HotkeyKey);

    void OnSettingChanged(object? sender, RoutedEventArgs e) => UpdateControls();

    void ShowBackendWarning()
    {
        wasAvailable = backend.IsAvailable;
        WarningText.Text = Program.JustUpdated && OperatingSystem.IsMacOS()
            ? "Auto Clicker was just updated, and macOS wants the Accessibility permission given again for the new copy. " +
              "Press Fix permission, then switch Auto Clicker on in the list."
            : backend.UnavailableReason;
        WarningBar.IsVisible = !wasAvailable;
        OpenAccessibilityButton.IsVisible = !wasAvailable && OperatingSystem.IsMacOS();
    }

    void UpdateControls()
    {
        bool busy = IsBusy || IsRecording;
        var mode = Mode;

        MouseSection.IsVisible = mode == AutomationMode.Clicks;
        DragSection.IsVisible = mode == AutomationMode.Drags;
        KeyboardSection.IsVisible = mode == AutomationMode.Keys;
        MacroSection.IsVisible = mode == AutomationMode.Macro;

        ModeBox.IsEnabled = !busy;
        MouseSection.IsEnabled = DragSection.IsEnabled = KeyboardSection.IsEnabled = !busy;
        TimingCard.IsEnabled = !busy;
        OptionsCard.IsEnabled = !busy;

        PositionX.IsEnabled = PositionY.IsEnabled = PickButton.IsEnabled = PositionFixed.IsChecked == true;
        RepeatCount.IsEnabled = RepeatLimited.IsChecked == true;
        RepeatUnit.Text = mode == AutomationMode.Macro ? "passes" : "times";
        TimingTitle.Text = mode == AutomationMode.Macro ? "Repeat the macro" : "Timing";

        // Macro editing stays available while recording only for the Record button itself.
        bool canEditMacro = !busy;
        var selectedLines = SelectedLines();
        if (busy) EndEditing();
        StepTypeBox.IsEnabled = StepAddButton.IsEnabled = canEditMacro;
        // While a line is being edited its changes apply as they're made, so Replace has nothing to do.
        StepReplaceButton.IsVisible = editingLine < 0;
        StepReplaceButton.IsEnabled = canEditMacro && selectedLines.Count == 1;
        StepUpButton.IsEnabled = canEditMacro && selectedLines.Count > 0 && selectedLines[0] > 0;
        StepDownButton.IsEnabled = canEditMacro && selectedLines.Count > 0 && selectedLines[^1] < Lines.Count - 1;
        StepDeleteButton.IsEnabled = canEditMacro && selectedLines.Count > 0;
        StepDuplicateButton.IsEnabled = StepCopyButton.IsEnabled = canEditMacro && selectedLines.Count > 0;
        StepPasteButton.IsEnabled = canEditMacro;
        MacroParametersButton.IsEnabled = MacroTriggersButton.IsEnabled = MacroWindowButton.IsEnabled = TriggerLinesSettingsButton.IsEnabled = canEditMacro;
        MacroParametersButton.Content = macro.Parameters.Count == 0 ? "Parameters…" : "Parameters: " + macro.Parameters.Count;
        MacroTriggersButton.Content = macro.Triggers.Count == 0 ? "Triggers…" : "Triggers: " + macro.Triggers.Count;
        MacroWindowButton.Content = macro.Window == null ? "Window…" : "Window: " + (macro.Window.Title.Length == 0 ? "in front" : macro.Window.Title);
        StepEditorTitle.Text = editingLine >= 0 ? "Editing line " + (editingLine + 1) + ":" : "Add:";
        if (editingLine >= 0) StepEditorTitle.Foreground = EditingBrush;
        else StepEditorTitle.ClearValue(TextBlock.ForegroundProperty);
        StepClearButton.IsEnabled = canEditMacro && Lines.Count > 0;
        StepUndoButton.IsEnabled = canEditMacro && undoStack.Count > 0;
        StepRedoButton.IsEnabled = canEditMacro && redoStack.Count > 0;
        ToolTip.SetTip(StepUndoButton, undoStack.Count > 0 ? "Undo " + undoStack[^1].What + " (Ctrl+Z)." : "Undoes the last change to the lines (Ctrl+Z).");
        ToolTip.SetTip(StepRedoButton, redoStack.Count > 0 ? "Redo " + redoStack[^1].What + " (Ctrl+Y)." : "Does again what Undo took back (Ctrl+Y).");
        MacroSaveButton.IsEnabled = canEditMacro && macro.Steps.Count > 0;
        StepClickPanel.IsEnabled = StepDragPanel.IsEnabled = StepKeyPanel.IsEnabled =
            StepWaitPanel.IsEnabled = StepForPanel.IsEnabled = StepGoToPanel.IsEnabled = StepFunctionPanel.IsEnabled = StepScrollPanel.IsEnabled =
            StepMovePanel.IsEnabled = canEditMacro;
        bool librarySelected = LibraryList.SelectedIndex >= 0 && LibraryList.SelectedIndex < libraryRows.Count;
        LibraryCard.IsEnabled = canEditMacro;
        LibraryEmpty.IsVisible = libraryRows.Count == 0;
        LibraryList.IsVisible = libraryRows.Count > 0;
        LibraryLoadButton.IsEnabled = LibraryRenameButton.IsEnabled = LibraryDeleteButton.IsEnabled =
            LibraryDownloadButton.IsEnabled = librarySelected;
        RecordButton.IsEnabled = !IsBusy;
        RecordButton.Content = recorder.IsRecording || recordCountdownTimer.IsEnabled ? "Stop recording" : "Record";

        int type = StepTypeBox.SelectedIndex;
        StepClickPanel.IsVisible = type == TypeClick;
        StepDragPanel.IsVisible = type == TypeDrag;
        StepKeyPanel.IsVisible = type == TypeKey;
        StepWaitPanel.IsVisible = type == TypeWait;
        StepForPanel.IsVisible = type == TypeFor;
        StepGoToPanel.IsVisible = type == TypeGoTo;
        StepFunctionPanel.IsVisible = type == TypeFunction;
        StepScrollPanel.IsVisible = type == TypeScroll;
        StepScrollSpotRow.IsVisible = StepScrollAimBox.SelectedIndex == 0;
        StepMovePanel.IsVisible = type == TypeMove;
        StepMoveByRow.IsVisible = StepMoveModeBox.SelectedIndex == 0;
        StepMoveSpotRow.IsVisible = StepMoveModeBox.SelectedIndex == 1;
        StepFunctionName.Text = stepFunction ?? "No function chosen yet.";
        bool clickAims = StepClickAimBox.SelectedIndex == 1, clickAtMouse = StepClickAimBox.SelectedIndex == 2;
        bool fromAims = StepDragFromAimBox.SelectedIndex == 1, toAims = StepDragToAimBox.SelectedIndex == 1;
        StepClickSpotRow.IsVisible = !clickAims && !clickAtMouse;
        StepClickCheckRow.IsVisible = clickAims;
        StepDragFromSpotRow.IsVisible = !fromAims;
        StepDragFromCheckRow.IsVisible = fromAims;
        StepDragToSpotRow.IsVisible = !toAims;
        StepDragToCheckRow.IsVisible = toAims;
        ShowAim(StepClickCheckText, clickCheck);
        ShowAim(StepDragFromCheckText, dragFromCheck);
        ShowAim(StepDragToCheckText, dragToCheck);
        StepAimTip.IsVisible = (type == TypeClick && clickAims) || (type == TypeDrag && (fromAims || toAims));
        StepGoToLine.Maximum = Math.Max(1, Lines.Count + 1);
        StepControlHint.Text = ControlHint(type);
        StepControlHint.IsVisible = StepControlHint.Text != null;

        UpdateButton.IsEnabled = AppVersion.IsUpdatable && !checkingForUpdate && updateProgress == null;
        UpdateButton.Content = updateProgress is { } fraction ? "Updating… " + (int)(fraction * 100) + "%"
            : checkingForUpdate ? "Checking…"
            : availableUpdate != null ? "Update to v" + AppVersion.Format(availableUpdate.Version)
            : "Check for updates";
        UpdateBar.IsVisible = availableUpdate != null && !updateBarClosed && AppVersion.IsUpdatable;
        if (availableUpdate != null)
        {
            UpdateBarText.Text = updateProgress is { } progress
                ? "⬆ Updating to v" + AppVersion.Format(availableUpdate.Version) + "… " + (int)(progress * 100) + "%"
                : "⬆ v" + AppVersion.Format(availableUpdate.Version) + " is ready";
            UpdateBarButton.IsEnabled = UpdateButton.IsEnabled;
        }

        LagNotifyBox.IsEnabled = LagCheckBox.IsChecked == true;

        int binding = BindingList.SelectedIndex;
        bool bindingSelected = binding >= 0 && binding < bindings.Count;
        BindingsCard.IsEnabled = !IsRecording;
        BindingsEmpty.IsVisible = bindings.Count == 0;
        BindingList.IsVisible = bindings.Count > 0;
        BindingReplaceButton.IsEnabled = BindingLoadButton.IsEnabled = BindingRemoveButton.IsEnabled = bindingSelected;
        BindingLoadButton.IsEnabled = bindingSelected && !busy && !bindings[binding].Binding.IsControl;
        var action = ChosenBindingAction;
        BindingLine.IsVisible = action == BindingAction.GoToLine;
        BindingLineLabel.IsVisible = BindingLine.IsVisible;
        BindingAlongside.IsVisible = action == BindingAction.StartStop;
        BindingAddButton.Content = action == BindingAction.StartStop ? "Add current setup" : "Add key";

        StartButton.IsEnabled = !busy && backend.IsAvailable;
        StopButton.IsEnabled = IsBusy || BindingsRunning > 0;
        StartButton.Content = hotkeyError == null ? "Start (" + HotkeyName + ")" : "Start";
        StopButton.Content = hotkeyError == null ? "Stop (" + HotkeyName + ")" : "Stop";
        PauseButton.IsEnabled = mainRun.IsRunning;
        string pauseKey = bindings.FirstOrDefault(s => s.Binding.Action == BindingAction.Pause && s.Error == null) is { } pauseSlot
            ? " (" + pauseSlot.Binding.KeyName + ")" : "";
        PauseButton.Content = (mainRun.IsPaused ? "Resume" : "Pause") + pauseKey;

        UpdateMacroSummary();
        RefreshStatus();
    }

    /// <summary>Shows what a click's or drag's screen check looks for, or that it isn't set up yet.</summary>
    static void ShowAim(TextBlock text, MacroStep? check)
    {
        text.Text = check?.DescribeAim() ?? "not set up yet";
        ToolTip.SetTip(text, check?.DescribeAim() ?? "Press Screen check… to choose what to look for.");
    }

    BindingAction ChosenBindingAction => (BindingAction)Math.Clamp(BindingActionBox.SelectedIndex, 0, 3);

    void RefreshState()
    {
        // On macOS the Accessibility permission can be granted while we're running,
        // so re-check rather than deciding once at startup.
        if (backend.IsAvailable != wasAvailable)
        {
            ShowBackendWarning();
            UpdateControls();
        }

        bool bindingsChanged = false;
        foreach (var slot in bindings)
        {
            bool slotRunning = slot.Session.IsRunning;
            if (slotRunning == slot.WasRunning) continue;
            slot.WasRunning = slotRunning;
            if (!slotRunning) EndSession(slot.Session);   // finished its repeat count
            bindingsChanged = true;
        }
        if (bindingsChanged) RebuildBindingRows();

        bool running = mainRun.IsRunning;
        // While anything runs, screen checks look through the app's own windows (bug: a window over the target hid it).
        WindowHider.RunExclusion = running || BindingsRunning > 0;
        long count = mainRun.Count;
        if (running != wasRunning || count != lastCount || bindingsChanged)
        {
            if (running != wasRunning && !running) EndSession(mainRun);
            wasRunning = running;
            lastCount = count;
            UpdateControls();
        }
        else if (running)
        {
            RefreshStatus();   // line counter, pause and resume countdown tick along while the count holds still
        }

        // While paused, the line it's held at is selected, so it's easy to see.
        bool paused = mainRun.IsPaused;
        if (paused && mainRun.Macro is { } held && Mode == AutomationMode.Macro)
        {
            int line = held.CurrentStepIndex;
            if (line >= 0 && line < stepRows.Count && StepList.SelectedIndex != line) StepList.SelectedIndex = line;
        }
        if (paused != wasPaused)
        {
            wasPaused = paused;
            UpdateControls();
        }
    }

    bool wasPaused;

    /// <summary>The Pause button and pause keys: holds the window's run, or lets it carry on after the resume delay.</summary>
    void TogglePause()
    {
        if (!mainRun.IsRunning) return;
        if (mainRun.IsPaused) mainRun.Control.Resume((int)Dec(ResumeDelayBox) * 1000);
        else mainRun.Control.Pause();
        RefreshState();
        UpdateControls();
    }

    void RefreshStatus()
    {
        if (transientMessage != null) { StatusText.Text = transientMessage; return; }
        if (validationMessage != null) { StatusText.Text = validationMessage; return; }

        long count = mainRun.Count;
        string text;

        if (recordCountdownTimer.IsEnabled)
            text = "Recording starts in " + recordCountdown + "… get ready.";
        else if (recorder.IsRecording)
            text = "Recording your clicks and keys. Press " + HotkeyName + " to finish.";
        else if (countdownTimer.IsEnabled)
            text = "Starting in " + countdown + "… switch to your target window.";
        else if (mainRun.IsPaused)
            text = "Paused · " + Counted(mainRun, count) + "." + StepProgress() + " Press Resume" +
                   (KeyFor(BindingAction.Pause) is { } pauseKey ? " or " + pauseKey : "") + " to carry on" +
                   (mainRun.Macro != null && KeyFor(BindingAction.Step) is { } stepKeyName ? ", or " + stepKeyName + " to run one line" : "") + ".";
        else if (mainRun.IsRunning && mainRun.Control.ResumeLeftMs > 0)
            text = "Resuming in " + (mainRun.Control.ResumeLeftMs / 1000).ToString("0.0", CultureInfo.CurrentCulture) + " s… switch to your target window.";
        else if (mainRun.IsRunning)
            text = "Running · " + Counted(mainRun, count) + "." + StepProgress() + LagNote(mainRun) +
                   (hotkeyError == null ? " Press " + HotkeyName + " to stop." : "");
        else if (count > 0)
            text = "Stopped · " + Counted(mainRun, count) + "." + (mainRun.EndNote is { } endNote ? " " + endNote : "");
        else if (hotkeyError != null)
            text = HotkeyName + " isn't available as a start/stop key (" + hotkeyError +
                   "). Use the buttons below or pick another key.";
        else
            text = "Ready. Press " + HotkeyName + " from any window to start or stop.";

        int bindingsRunning = BindingsRunning;
        if (bindingsRunning > 0)
            text += " " + bindingsRunning + (bindingsRunning == 1 ? " key binding is" : " key bindings are") +
                    " running; Stop stops everything.";

        StatusText.Text = text;
    }

    static string Counted(RunSession session, long count) =>
        count.ToString("N0", CultureInfo.CurrentCulture) + " " + (session.Setup?.CountNoun(count) ?? "");

    static string LagNote(RunSession session)
    {
        double multiplier = session.Multiplier;
        if (!session.Slowed || multiplier <= 1) return "";
        return " Slowed " + multiplier.ToString("N0", CultureInfo.CurrentCulture) + "× for lag.";
    }

    /// <summary>The key of the first working binding that does <paramref name="action"/>, or null.</summary>
    string? KeyFor(BindingAction action) =>
        bindings.FirstOrDefault(s => s.Binding.Action == action && s.Error == null)?.Binding.KeyName;

    string StepProgress()
    {
        var running = mainRun.Macro;
        if (running == null) return "";
        int step = running.CurrentStepIndex;
        return step >= 0 ? " Line " + (step + 1) + " of " + (mainRun.Setup?.Steps.Count ?? 0) + "." : "";
    }

    // ---------------------------------------------------------------- start / stop

    void BeginCountdown()
    {
        var setup = BuildSetup();
        if (setup == null) { UpdateControls(); return; }
        // Started from the button, the first clicks or keys would land on this window,
        // so give the user a moment to switch to their target (unless they chose no delay).
        countdown = (int)Dec(StartDelayBox);
        if (countdown <= 0)
        {
            StartNow();
            return;
        }
        // Use the countdown to learn what the target looks like when it's keeping up.
        if (setup.LagCheck) mainRun.WatchAhead();
        countdownTimer.Start();
        UpdateControls();
    }

    void CountdownTick()
    {
        countdown--;
        if (countdown <= 0)
        {
            countdownTimer.Stop();
            StartNow();
        }
        UpdateControls();
    }

    void ToggleFromHotkey()
    {
        if (IsRecording) StopRecording();
        else if (IsBusy) StopMainRun();
        else StartNow();
    }

    /// <param name="startLine">For a macro: the line (from 0) the first pass starts at, for a Go to line key.</param>
    void StartNow(int startLine = 0)
    {
        var setup = BuildSetup();
        if (setup == null) { mainRun.Stop(); UpdateControls(); return; }
        // The list follows the running line, which is one of the macro's own.
        if (EditingTriggerLines) ShowTriggerLines(-1);
        SaveSettings();
        BeforeRunStarts();
        mainRun.Start(setup, startLine: startLine);
        // A short run can be over before the next status refresh, with the same count as the last
        // one; without this the refresh would see nothing change and keep showing it as running.
        wasRunning = true;
        lastCount = -1;
        UpdateControls();
    }

    /// <summary>The window's own run stops; key bindings keep going.</summary>
    void StopMainRun()
    {
        countdownTimer.Stop();
        EndSession(mainRun);
        UpdateControls();
    }

    /// <summary>The Stop button: the window's run and every key binding.</summary>
    void StopEverything()
    {
        countdownTimer.Stop();
        EndSession(mainRun);
        foreach (var slot in bindings) EndSession(slot.Session);
        RebuildBindingRows();
        UpdateControls();
    }

    void BeforeRunStarts()
    {
        // A notification left over from an earlier run is out of date now.
        if (!AllSessions().Any(s => s.IsRunning && s.Slowed))
        {
            trayHideTimer.Stop();
            notifier.Hide();
        }
        // Before the run's first look, not at the next status refresh: a one-pass macro would
        // otherwise look while this window still covers its target, find nothing and finish.
        WindowHider.RunExclusion = true;
    }

    /// <summary>Stops a run (or tidies up after one that finished its repeat count).</summary>
    void EndSession(RunSession session)
    {
        session.Stop();
        if (!session.Slowed) return;
        session.Slowed = false;
        // Nothing to recover from now; take the tray icon away rather than leave it behind.
        if (!AllSessions().Any(s => s.Slowed))
        {
            trayHideTimer.Stop();
            notifier.Hide();
        }
    }

    IEnumerable<RunSession> AllSessions() => bindings.Select(slot => slot.Session).Prepend(mainRun);

    void OnLagChanged(RunSession session, LagChange change)
    {
        if (!session.IsRunning) return;   // posted just before the run ended

        // Name the binding, so it's clear which run slowed down when several are going.
        var slot = bindings.FirstOrDefault(s => s.Session == session);
        string which = slot == null ? "" : " (" + BindingLabel(slot.Binding) + ")";
        bool notify = LagNotifyBox.IsChecked == true;

        switch (change)
        {
            case LagChange.Slowed:
                session.Slowed = true;
                if (!notify) break;
                trayHideTimer.Stop();
                notifier.Show("Auto Clicker slowed down" + which,
                    "Lag detected: " + session.LagReason + ". Running at half speed, and slower if it continues (a quarter at most), until it clears.",
                    NotificationKind.Warning);
                break;

            case LagChange.Recovered:
                session.Slowed = false;
                if (!notify) break;
                notifier.Show("Auto Clicker back to full speed" + which, "The lag has cleared.", NotificationKind.Info);
                trayHideTimer.Start();
                break;
        }
        RefreshStatus();
    }

    /// <summary>The window's setup, checked and ready to run; null (with a message) when it can't run.</summary>
    RunSetup? BuildSetup()
    {
        validationMessage = null;
        transientMessage = null;

        if (!backend.IsAvailable)
        {
            validationMessage = backend.UnavailableReason;
            return null;
        }

        var setup = CaptureSetup();
        validationMessage = setup.Problem() ?? KeyClash(setup, null);
        return validationMessage == null ? setup : null;
    }

    /// <summary>
    /// A key-press setup can't press a key that starts or stops something, or each press would
    /// toggle a run. <paramref name="own"/> is the binding the setup is for, if any.
    /// </summary>
    string? KeyClash(RunSetup setup, KeyBinding? own)
    {
        if (setup.Mode != AutomationMode.Keys) return null;
        if (setup.Modifiers == Modifiers.None && setup.Key == HotkeyKey && hotkeyError == null)
            return "The key to press can't also be the start/stop key (" + HotkeyName + ").";
        if (own != null && own.SameKeyAs(setup.Key, setup.Modifiers))
            return "The key to press can't also be the binding's own key (" + own.KeyName + ").";
        var other = bindings.FirstOrDefault(slot => slot.Binding != own && slot.Binding.SameKeyAs(setup.Key, setup.Modifiers));
        return other == null ? null
            : "The key to press can't be " + other.Binding.KeyName + ", which starts the key binding " + BindingLabel(other.Binding) + ".";
    }

    /// <summary>Everything set up in the window, as one setup.</summary>
    RunSetup CaptureSetup() => new()
    {
        Mode = Mode,
        Button = (ClickButton)Math.Clamp(ButtonBox.SelectedIndex, 0, 2),
        ClickCount = ClickTypeBox.SelectedIndex == 1 ? 2 : 1,
        HoldMs = (int)Math.Clamp(Dec(ClickHoldMs), 0, ClickHold.MaxMs),
        FixedPosition = PositionFixed.IsChecked == true,
        X = (int)Dec(PositionX),
        Y = (int)Dec(PositionY),
        DragButton = (ClickButton)Math.Clamp(DragButtonBox.SelectedIndex, 0, 2),
        DragFromX = (int)Dec(DragFromX),
        DragFromY = (int)Dec(DragFromY),
        DragToX = (int)Dec(DragToX),
        DragToY = (int)Dec(DragToY),
        DragDurationMs = (int)Dec(DragDuration),
        Key = chosenKey,
        Modifiers = ReadModifiers(ModCtrl, ModShift, ModAlt, ModMeta),
        KeyHoldMs = (int)Dec(HoldMs),
        Steps = macro.Clone().Steps,
        Parameters = macro.Parameters.Select(p => p.Clone()).ToList(),
        Triggers = macro.Triggers.Select(t => t.Clone()).ToList(),
        Window = macro.Window?.Clone(),
        IntervalMs = (double)(Dec(Hours) * 3600000m + Dec(Minutes) * 60000m + Dec(Seconds) * 1000m + Dec(Millis)),
        JitterMs = (int)Dec(Jitter),
        Repeat = RepeatLimited.IsChecked == true ? (long)Dec(RepeatCount) : 0,
        LagCheck = LagCheckBox.IsChecked == true,
        HumanLike = HumanLikeBox.IsChecked == true
    };

    /// <summary>Puts a saved setup back into the window's controls, to look at or change it.</summary>
    void ShowSetup(RunSetup setup)
    {
        ModeBox.SelectedIndex = (int)setup.Mode;
        ButtonBox.SelectedIndex = (int)setup.Button;
        ClickTypeBox.SelectedIndex = setup.ClickCount > 1 ? 1 : 0;
        SetValue(ClickHoldMs, Math.Clamp(setup.HoldMs, 0, ClickHold.MaxMs));
        PositionFixed.IsChecked = setup.FixedPosition;
        PositionCursor.IsChecked = !setup.FixedPosition;
        SetValue(PositionX, setup.X);
        SetValue(PositionY, setup.Y);
        DragButtonBox.SelectedIndex = (int)setup.DragButton;
        SetValue(DragFromX, setup.DragFromX);
        SetValue(DragFromY, setup.DragFromY);
        SetValue(DragToX, setup.DragToX);
        SetValue(DragToY, setup.DragToY);
        SetValue(DragDuration, setup.DragDurationMs);
        chosenKey = KeyMap.IsSupported(setup.Key) ? setup.Key : Key.None;
        ModCtrl.IsChecked = setup.Modifiers.HasFlag(Modifiers.Control);
        ModShift.IsChecked = setup.Modifiers.HasFlag(Modifiers.Shift);
        ModAlt.IsChecked = setup.Modifiers.HasFlag(Modifiers.Alt);
        ModMeta.IsChecked = setup.Modifiers.HasFlag(Modifiers.Meta);
        SetValue(HoldMs, setup.KeyHoldMs);
        UpdateKeyCaptureText();

        if (setup.Mode == AutomationMode.Macro)
        {
            if (macro.Steps.Count > 0) Remember("loading a binding's macro");
            SetMacro(setup.Steps.Select(step => step.Clone()), setup.Parameters.Select(p => p.Clone()),
                setup.Triggers.Select(t => t.Clone()), setup.Window?.Clone(), macro.Name);
            RebuildStepRows();
            SaveCurrentMacro();
        }

        long ms = (long)Math.Round(setup.IntervalMs);
        SetValue(Hours, ms / 3600000);
        SetValue(Minutes, ms / 60000 % 60);
        SetValue(Seconds, ms / 1000 % 60);
        SetValue(Millis, ms % 1000);
        SetValue(Jitter, setup.JitterMs);
        RepeatLimited.IsChecked = setup.Repeat > 0;
        RepeatForever.IsChecked = setup.Repeat <= 0;
        if (setup.Repeat > 0) SetValue(RepeatCount, setup.Repeat);
        LagCheckBox.IsChecked = setup.LagCheck;
        HumanLikeBox.IsChecked = setup.HumanLike;
    }

    static Modifiers ReadModifiers(CheckBox ctrl, CheckBox shift, CheckBox alt, CheckBox meta)
    {
        var modifiers = Modifiers.None;
        if (ctrl.IsChecked == true) modifiers |= Modifiers.Control;
        if (shift.IsChecked == true) modifiers |= Modifiers.Shift;
        if (alt.IsChecked == true) modifiers |= Modifiers.Alt;
        if (meta.IsChecked == true) modifiers |= Modifiers.Meta;
        return modifiers;
    }

    // ---------------------------------------------------------------- recording

    void ToggleRecording()
    {
        if (IsRecording) StopRecording();
        else BeginRecordCountdown();
    }

    void BeginRecordCountdown()
    {
        lock (recordLock) recordedEvents.Clear();
        recordCountdown = RecordCountdownSeconds;
        recordCountdownTimer.Start();
        transientMessage = null;
        UpdateControls();
    }

    void RecordCountdownTick()
    {
        recordCountdown--;
        if (recordCountdown <= 0)
        {
            recordCountdownTimer.Stop();
            if (!recorder.TryStart(out var error))
                transientMessage = error ?? "Recording isn't available on this system.";
        }
        UpdateControls();
    }

    void StopRecording()
    {
        recordCountdownTimer.Stop();
        recorder.Stop();

        List<RecordedEvent> captured;
        lock (recordLock)
        {
            captured = new List<RecordedEvent>(recordedEvents);
            recordedEvents.Clear();
        }

        // The hotkey that ends recording shouldn't become part of the macro.
        var steps = RecordingCompressor.ToSteps(captured, HotkeyKey);
        if (steps.Count == 0)
        {
            transientMessage = "Nothing was recorded.";
        }
        else
        {
            Remember("recording");
            Lines.AddRange(steps);
            transientMessage = "Added " + steps.Count + (steps.Count == 1 ? " step" : " steps") + " from the recording.";
            RebuildStepRows();
            SaveCurrentMacro();
        }
        UpdateControls();
    }

    void OnRecorded(RecordedEvent recorded)
    {
        lock (recordLock) recordedEvents.Add(recorded);
    }

    // ---------------------------------------------------------------- macro editing

    static string? ControlHint(int type) => type switch
    {
        TypeIf => "Add opens the condition window, where you add screen checks and choose and/or between them. The If comes " +
                  "with its End if; the lines between them run only when the condition is true. Double-click an If to change it.",
        TypeElseIf => "Goes inside an If, below its lines: tried when the If (and any Else if above) was false. Add opens its condition.",
        TypeElse => "Goes inside an If, below its lines and any Else if: its lines run when nothing above was true.",
        TypeWhile => "Add opens the condition window: its screen checks, how often to check, and how long it may loop. " +
                     "The lines up to End while repeat for as long as the condition is true.",
        TypeFor => null,
        TypeGoTo => null,
        TypeStop => "Ends the whole run, like pressing Stop.",
        TypeMove => "By an amount moves the mouse the way a real one does: first-person game cameras turn with it, and ignore " +
                    "the cursor being put on a spot. Try small amounts first; how far a count turns is the game's sensitivity.",
        TypeFunction => "Runs all the lines of a saved macro here, then carries on with the next line. Change that macro and " +
                        "save it, and every macro using it runs the new version. A Stop inside it ends the whole run.",
        _ => null
    };

    /// <summary>The saved macro chosen in the editor for a Function line.</summary>
    string? stepFunction;

    /// <summary>Lists the saved macros under the Functions button; picking one chooses it for the line.</summary>
    void ShowFunctionMenu()
    {
        var menu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedLeft };
        var names = MacroLibrary.Names();
        foreach (var name in names)
        {
            var item = new MenuItem { Header = name };
            if (name.Equals(stepFunction, StringComparison.OrdinalIgnoreCase)) item.FontWeight = Avalonia.Media.FontWeight.SemiBold;
            item.Click += (_, _) =>
            {
                if (!name.Equals(stepFunction, StringComparison.OrdinalIgnoreCase)) stepFunctionArgs = new(StringComparer.OrdinalIgnoreCase);
                stepFunction = name;
                FillFunctionArguments();
                EditorChanged();
                UpdateControls();
            };
            menu.Items.Add(item);
        }
        if (names.Count == 0)
            menu.Items.Add(new MenuItem { Header = "No saved macros yet. Save one with Save… first.", IsEnabled = false });
        menu.ShowAt(StepFunctionButton);
    }

    /// <summary>Redraws the list from the macro, selecting <paramref name="select"/> (line indexes from 0).</summary>
    void RebuildStepRows(IEnumerable<int>? select = null)
    {
        var blocks = MacroBlocks.Analyze(Lines);
        if (editingLine >= Lines.Count) editingLine = -1;
        bool was = selectingFromCode;
        selectingFromCode = true;
        try
        {
            stepRows.Clear();
            for (int i = 0; i < Lines.Count; i++)
                stepRows.Add(new StepRow(i + 1, blocks.Depth[i], Lines[i].Describe(), Lines[i].IsControl, i == editingLine));
            if (select != null) SelectLines(select);
        }
        finally
        {
            selectingFromCode = was;
        }
        UpdateMacroSummary();
    }

    void RebuildStepRows(int selectIndex) => RebuildStepRows(selectIndex >= 0 ? [selectIndex] : null);

    void UpdateMacroSummary()
    {
        UpdateTriggerLinesBar();
        int count = Lines.Count;
        if (count == 0)
        {
            MacroSummary.Text = EditingTriggerLines ? "This trigger has no lines yet — add some below." : "No steps yet — record one, or add steps below.";
            return;
        }
        string lines = count + (count == 1 ? " line" : " lines");
        var problem = EditingTriggerLines ? Macro.Problem(Lines) : Macro.Problem(macro.Steps, macro.Triggers, macro.Parameters, macro.Window);
        if (problem != null)
        {
            MacroSummary.Text = lines + " · " + problem;
            return;
        }
        if (UnguardedAim() is { } line)
        {
            MacroSummary.Text = lines + " · Tip: line " + (line + 1) + " aims at a screen check outside any If or While; " +
                                "put it inside one that checks the same thing, so it only runs when the target is there.";
            return;
        }
        if (Lines.Exists(step => step.IsControl))
        {
            MacroSummary.Text = lines + (string.IsNullOrEmpty(macro.Name) ? "" : " · " + macro.Name);
            return;
        }
        int ms = new Macro { Steps = Lines }.TotalDurationMs;
        string length = ms >= 1000
            ? (ms / 1000.0).ToString("0.#", CultureInfo.CurrentCulture) + " s"
            : ms + " ms";
        MacroSummary.Text = lines + (EditingTriggerLines ? " · they take about " : " · one pass takes about ") + length;
    }

    /// <summary>The first click or drag aimed by a screen check that isn't inside an If or While; null if there's none.</summary>
    int? UnguardedAim()
    {
        var blocks = MacroBlocks.Analyze(Lines);
        for (int i = 0; i < Lines.Count; i++)
        {
            if (!Lines[i].AimChecks.Any()) continue;
            bool guarded = false;
            for (int j = 0; j < i && !guarded; j++)
                guarded = Lines[j].Kind is StepKind.If or StepKind.While && blocks.End[j] > i;
            if (!guarded) return i;
        }
        return null;
    }

    MacroStep? BuildStepFromEditor()
    {
        const string NoCheck = "Press Screen check… to set up what the line aims at, or switch it back to A spot.";
        switch (StepTypeBox.SelectedIndex)
        {
            case TypeClick:
            {
                bool aims = StepClickAimBox.SelectedIndex == 1;
                if (aims && clickCheck == null) { validationMessage = NoCheck; return null; }
                var click = MacroStep.MakeClick(
                    (ClickButton)Math.Clamp(StepClickButtonBox.SelectedIndex, 0, 2),
                    StepClickTypeBox.SelectedIndex == 1 ? 2 : 1,
                    new PixelPoint((int)Dec(StepClickX), (int)Dec(StepClickY)),
                    atCursor: StepClickAimBox.SelectedIndex == 2,
                    holdMs: (int)Math.Clamp(Dec(StepClickHold), 0, ClickHold.MaxMs));
                click.FromCheck = aims ? clickCheck!.Clone() : null;
                click.VaryMs = (int)Dec(StepClickVary);
                return click;
            }

            case TypeDrag:
            {
                bool fromAims = StepDragFromAimBox.SelectedIndex == 1, toAims = StepDragToAimBox.SelectedIndex == 1;
                if ((fromAims && dragFromCheck == null) || (toAims && dragToCheck == null)) { validationMessage = NoCheck; return null; }
                var drag = MacroStep.MakeDrag(
                    (ClickButton)Math.Clamp(StepDragButtonBox.SelectedIndex, 0, 2),
                    new PixelPoint((int)Dec(StepDragFromX), (int)Dec(StepDragFromY)),
                    new PixelPoint((int)Dec(StepDragToX), (int)Dec(StepDragToY)),
                    (int)Dec(StepDragDuration));
                drag.FromCheck = fromAims ? dragFromCheck!.Clone() : null;
                drag.ToCheck = toAims ? dragToCheck!.Clone() : null;
                drag.VaryMs = (int)Dec(StepDragVary);
                return drag;
            }

            case TypeKey:
                if (stepKey == Key.None)
                {
                    validationMessage = "Click the key box in the editor and press a key first.";
                    return null;
                }
                var key = MacroStep.MakeKey(stepKey,
                    ReadModifiers(StepModCtrl, StepModShift, StepModAlt, StepModMeta),
                    (int)Dec(StepKeyHold));
                key.VaryMs = (int)Dec(StepKeyVary);
                return key;

            case TypeScroll:
                return MacroStep.MakeScroll((ScrollDirection)Math.Clamp(StepScrollDirection.SelectedIndex, 0, 3), (int)Dec(StepScrollNotches),
                    new PixelPoint((int)Dec(StepScrollX), (int)Dec(StepScrollY)), atCursor: StepScrollAimBox.SelectedIndex == 1);

            case TypeMove:
                return StepMoveModeBox.SelectedIndex == 1
                    ? MacroStep.MakeMove(new PixelPoint((int)Dec(StepMoveX), (int)Dec(StepMoveY)))
                    : MacroStep.MakeMoveBy((int)Dec(StepMoveRight), (int)Dec(StepMoveDown), (int)Dec(StepMoveMs));

            case TypeElse:
                return MacroStep.Make(StepKind.Else);

            case TypeFor:
                return StepForUnit.SelectedIndex == 1
                    ? MacroStep.MakeForSeconds((int)Math.Round(Dec(StepForAmount) * 1000))
                    : MacroStep.MakeForTimes((int)Math.Round(Dec(StepForAmount)));

            case TypeGoTo:
                return MacroStep.MakeGoTo((int)Dec(StepGoToLine));

            case TypeStop:
                return MacroStep.Make(StepKind.Stop);

            case TypeFunction:
                if (string.IsNullOrEmpty(stepFunction))
                {
                    validationMessage = "Press Functions and pick a saved macro first.";
                    return null;
                }
                if (ArgumentRows.Problem(stepFunction, stepFunctionArgs, macro.Parameters) is { } argumentProblem)
                {
                    validationMessage = argumentProblem;
                    return null;
                }
                return MacroStep.MakeFunction(stepFunction, ArgumentRows.Keep(stepFunction, stepFunctionArgs));

            default:
                var wait = MacroStep.MakeWait((int)Dec(StepWaitMs));
                wait.VaryMs = (int)Dec(StepWaitVary);
                return wait;
        }
    }

    /// <summary>
    /// Add: a new line from the editor, below the selected line (or at the end). Replace: the
    /// editor's settings in place of the one selected line. Ends any editing first.
    /// </summary>
    async System.Threading.Tasks.Task AddStepAsync(bool replaceSelected = false)
    {
        validationMessage = null;
        EndEditing();
        var selectedLines = SelectedLines();
        if (replaceSelected && selectedLines.Count != 1) return;
        int selected = replaceSelected ? selectedLines[0] : -1;
        int type = StepTypeBox.SelectedIndex;

        MacroStep? step;
        if (type is TypeIf or TypeElseIf or TypeWhile)
        {
            // Replacing a line that has a condition starts from it; anything else starts fresh.
            var existing = selected >= 0 ? Lines[selected] : null;
            step = await EditConditionAsync(type == TypeWhile ? StepKind.While : type == TypeIf ? StepKind.If : StepKind.ElseIf,
                existing?.Condition != null ? existing : null);
            if (step == null) return;
        }
        else
        {
            step = BuildStepFromEditor();
            if (step == null) { UpdateControls(); return; }
        }
        if (selected >= 0 && selected < Lines.Count) ReplaceStep(selected, step);
        else InsertStep(step);
    }

    /// <summary>
    /// Opens the condition editor for an If, Else if or While line, starting from
    /// <paramref name="from"/>'s condition (and loop settings) when given. Null if cancelled.
    /// </summary>
    async System.Threading.Tasks.Task<MacroStep?> EditConditionAsync(StepKind kind, MacroStep? from)
    {
        bool isWhile = kind == StepKind.While;
        var result = await ConditionWindow.EditAsync(this, backend, MacroBlocks.Name(kind), from?.Condition?.Clone(), isWhile,
            from?.Kind == StepKind.While ? from.IntervalMs : MacroStep.DefaultIntervalMs,
            from?.Kind == StepKind.While ? from.LimitMs : MacroStep.DefaultLimitMs,
            from?.Kind == StepKind.While ? from.Watch : WatchMode.FinishRound);
        if (result == null) return null;
        var step = isWhile
            ? MacroStep.MakeWhile(result.Condition, result.IntervalMs, result.LimitMs, result.Watch)
            : MacroStep.MakeIf(result.Condition, elseIf: kind == StepKind.ElseIf);
        if (from != null) step.Uses = KeptUses(from, step);
        return step;
    }

    /// <summary>The parameter ties of <paramref name="old"/> that still fit <paramref name="now"/>, the line replacing it.</summary>
    static Dictionary<string, string>? KeptUses(MacroStep old, MacroStep now)
    {
        if (old.Uses == null) return null;
        var kept = old.Uses.Where(u => MacroParameters.FieldById(u.Key)?.AppliesTo(now) == true).ToDictionary(u => u.Key, u => u.Value);
        return kept.Count == 0 ? null : kept;
    }

    /// <summary>Opens the screen check editor for a click or drag end; null if cancelled.</summary>
    async System.Threading.Tasks.Task<MacroStep?> EditAimAsync(MacroStep? current) =>
        await CheckStepWindow.EditAsync(this, backend, current?.Clone(), aim: true);

    // ---------------------------------------------------------------- editing a line in place

    /// <summary>The line being edited (green), or -1. Editor changes apply to it as they're made.</summary>
    int editingLine = -1;
    /// <summary>Set while the editor is filled from a line, so filling it doesn't count as a change.</summary>
    bool loadingEditor;
    /// <summary>Whether this edit has been kept for Undo yet: one Undo takes back the whole edit.</summary>
    bool editRemembered;
    /// <summary>Set while the list's selection is changed from code, so it doesn't end the edit.</summary>
    bool selectingFromCode;

    /// <summary>The plain kinds of line a line being edited can be switched between in the type box.</summary>
    static bool IsPlainType(int type) => type is TypeClick or TypeDrag or TypeKey or TypeWait or TypeScroll or TypeMove or TypeGoTo or TypeStop or TypeFunction;

    /// <summary>
    /// Double-clicking an If, Else if or While opens its condition. Any other line turns green and
    /// goes into the editor below, where every change applies to it straight away, until another
    /// line (or empty space in the list) is selected.
    /// </summary>
    async System.Threading.Tasks.Task EditSelectedStepAsync()
    {
        int selected = StepList.SelectedIndex;
        if (IsBusy || IsRecording || selected < 0 || selected >= Lines.Count) return;
        var step = Lines[selected];
        if (step.Kind is StepKind.If or StepKind.ElseIf or StepKind.While)
        {
            EndEditing();
            var changed = await EditConditionAsync(step.Kind, step);
            if (changed != null) ReplaceStep(selected, changed);
            return;
        }
        if (step.Kind is not (StepKind.Click or StepKind.Drag or StepKind.Key or StepKind.Wait or StepKind.Scroll or StepKind.Move or StepKind.For
            or StepKind.GoTo or StepKind.Stop or StepKind.Function)) return;   // Else and End lines have nothing to change

        EndEditing();
        LoadEditor(step);
        editingLine = selected;
        editRemembered = false;
        RebuildStepRows([selected]);
        validationMessage = null;
        transientMessage = "Editing line " + (selected + 1) + ": changes below apply to it straight away. Select another line to finish.";
        UpdateControls();
    }

    /// <summary>Fills the editor from <paramref name="step"/>.</summary>
    void LoadEditor(MacroStep step)
    {
        loadingEditor = true;
        try
        {
            switch (step.Kind)
            {
                case StepKind.Click:
                    StepTypeBox.SelectedIndex = TypeClick;
                    StepClickButtonBox.SelectedIndex = (int)step.Button;
                    StepClickTypeBox.SelectedIndex = step.ClickCount > 1 ? 1 : 0;
                    SetValue(StepClickX, step.FromX);
                    SetValue(StepClickY, step.FromY);
                    SetValue(StepClickHold, Math.Clamp(step.HoldMs, 0, ClickHold.MaxMs));
                    SetValue(StepClickVary, step.VaryMs);
                    if (step.FromCheck != null) clickCheck = step.FromCheck.Clone();
                    StepClickAimBox.SelectedIndex = step.FromCheck != null ? 1 : step.AtCursor ? 2 : 0;
                    break;
                case StepKind.Drag:
                    StepTypeBox.SelectedIndex = TypeDrag;
                    StepDragButtonBox.SelectedIndex = (int)step.Button;
                    SetValue(StepDragFromX, step.FromX);
                    SetValue(StepDragFromY, step.FromY);
                    SetValue(StepDragToX, step.ToX);
                    SetValue(StepDragToY, step.ToY);
                    SetValue(StepDragDuration, step.DurationMs);
                    SetValue(StepDragVary, step.VaryMs);
                    if (step.FromCheck != null) dragFromCheck = step.FromCheck.Clone();
                    if (step.ToCheck != null) dragToCheck = step.ToCheck.Clone();
                    StepDragFromAimBox.SelectedIndex = step.FromCheck != null ? 1 : 0;
                    StepDragToAimBox.SelectedIndex = step.ToCheck != null ? 1 : 0;
                    break;
                case StepKind.Key:
                    StepTypeBox.SelectedIndex = TypeKey;
                    stepKey = KeyMap.IsSupported(step.Key) ? step.Key : Key.None;
                    StepModCtrl.IsChecked = step.Modifiers.HasFlag(Modifiers.Control);
                    StepModShift.IsChecked = step.Modifiers.HasFlag(Modifiers.Shift);
                    StepModAlt.IsChecked = step.Modifiers.HasFlag(Modifiers.Alt);
                    StepModMeta.IsChecked = step.Modifiers.HasFlag(Modifiers.Meta);
                    SetValue(StepKeyHold, step.DurationMs);
                    SetValue(StepKeyVary, step.VaryMs);
                    UpdateKeyCaptureText();
                    break;
                case StepKind.Wait:
                    StepTypeBox.SelectedIndex = TypeWait;
                    SetValue(StepWaitMs, step.DurationMs);
                    SetValue(StepWaitVary, step.VaryMs);
                    break;
                case StepKind.For:
                    StepTypeBox.SelectedIndex = TypeFor;
                    StepForUnit.SelectedIndex = step.ForSeconds ? 1 : 0;
                    StepForAmount.Value = step.ForSeconds ? step.DurationMs / 1000m : step.Count;
                    break;
                case StepKind.GoTo:
                    StepTypeBox.SelectedIndex = TypeGoTo;
                    StepGoToLine.Value = Math.Clamp(step.Line, 1, (int)StepGoToLine.Maximum);
                    break;
                case StepKind.Stop:
                    StepTypeBox.SelectedIndex = TypeStop;
                    break;
                case StepKind.Function:
                    StepTypeBox.SelectedIndex = TypeFunction;
                    stepFunction = step.MacroName;
                    stepFunctionArgs = step.Arguments == null ? new(StringComparer.OrdinalIgnoreCase) : new(step.Arguments, StringComparer.OrdinalIgnoreCase);
                    FillFunctionArguments();
                    break;
                case StepKind.Scroll:
                    StepTypeBox.SelectedIndex = TypeScroll;
                    StepScrollDirection.SelectedIndex = (int)step.ScrollDirection;
                    SetValue(StepScrollNotches, Math.Max(1, step.Notches));
                    SetValue(StepScrollX, step.FromX);
                    SetValue(StepScrollY, step.FromY);
                    StepScrollAimBox.SelectedIndex = step.AtCursor ? 1 : 0;
                    break;
                case StepKind.Move:
                    StepTypeBox.SelectedIndex = TypeMove;
                    if (step.MoveBy)
                    {
                        SetValue(StepMoveRight, step.ToX);
                        SetValue(StepMoveDown, step.ToY);
                        SetValue(StepMoveMs, step.DurationMs);
                    }
                    else
                    {
                        SetValue(StepMoveX, step.ToX);
                        SetValue(StepMoveY, step.ToY);
                    }
                    StepMoveModeBox.SelectedIndex = step.MoveBy ? 0 : 1;
                    break;
            }
        }
        finally
        {
            loadingEditor = false;
        }
    }

    /// <summary>
    /// Something in the editor changed: while a line is being edited, it takes the change at once.
    /// A plain line can become another plain kind (a Click into a Wait, say); a For stays a For.
    /// Choosing a kind it can't become finishes the edit, and the editor is then for adding.
    /// </summary>
    void EditorChanged()
    {
        if (loadingEditor || editingLine < 0) return;
        if (editingLine >= Lines.Count) { EndEditing(); return; }
        var old = Lines[editingLine];
        int type = StepTypeBox.SelectedIndex;
        bool fits = old.Kind == StepKind.For ? type == TypeFor : IsPlainType(type);
        if (!fits)
        {
            EndEditing();
            UpdateControls();
            return;
        }

        validationMessage = null;
        var step = BuildStepFromEditor();
        if (step == null) { UpdateControls(); return; }   // e.g. a screen check not set up yet; says so below

        step.Uses = KeptUses(old, step);

        if (!editRemembered)
        {
            Remember("editing line " + (editingLine + 1));
            editRemembered = true;
        }
        Lines[editingLine] = step;
        var blocks = MacroBlocks.Analyze(Lines);
        selectingFromCode = true;
        try
        {
            stepRows[editingLine] = new StepRow(editingLine + 1, blocks.Depth[editingLine], step.Describe(), step.IsControl, IsEditing: true);
            StepList.SelectedIndex = editingLine;
        }
        finally
        {
            selectingFromCode = false;
        }
        SaveCurrentMacro();
        UpdateControls();
    }

    /// <summary>Finishes editing a line: it stops being green and the editor is for adding again.</summary>
    void EndEditing()
    {
        if (editingLine < 0) return;
        int line = editingLine;
        editingLine = -1;
        if (transientMessage?.StartsWith("Editing line", StringComparison.Ordinal) == true) transientMessage = null;
        if (line < stepRows.Count && line < Lines.Count)
        {
            var blocks = MacroBlocks.Analyze(Lines);
            var keep = SelectedLines();
            selectingFromCode = true;
            try
            {
                stepRows[line] = new StepRow(line + 1, blocks.Depth[line], Lines[line].Describe(), Lines[line].IsControl);
                SelectLines(keep);
            }
            finally
            {
                selectingFromCode = false;
            }
        }
    }

    void OnStepSelectionChanged()
    {
        // Finishing the edit rewrites the edited row, and the list can't take that while it's still
        // updating its selection (clearing it from a click on empty space crashed the app), so
        // it's done right after, if the selection still says so.
        if (!selectingFromCode && editingLine >= 0)
            Dispatcher.UIThread.Post(() =>
            {
                if (editingLine >= 0 && (StepList.Selection.Count != 1 || StepList.SelectedIndex != editingLine))
                {
                    EndEditing();
                    UpdateControls();
                }
            });
        UpdateControls();
    }

    /// <summary>The selected lines, top to bottom.</summary>
    List<int> SelectedLines() =>
        StepList.Selection.SelectedIndexes.Where(i => i >= 0 && i < Lines.Count).Distinct().Order().ToList();

    void SelectLines(IEnumerable<int> lines)
    {
        bool was = selectingFromCode;
        selectingFromCode = true;
        try
        {
            StepList.Selection.Clear();
            foreach (int line in lines)
                if (line >= 0 && line < stepRows.Count) StepList.Selection.Select(line);
            if (StepList.Selection.Count > 0) StepList.ScrollIntoView(StepList.Selection.SelectedIndex);
        }
        finally
        {
            selectingFromCode = was;
        }
    }

    /// <summary>
    /// Puts <paramref name="step"/> below the selected line, or at the end when nothing is selected.
    /// An If, While or For brings its End line along, and stays selected so the next lines go inside it.
    /// </summary>
    void InsertStep(MacroStep step)
    {
        Remember(step.OpensBlock ? "adding " + MacroBlocks.Name(step.Kind) : "adding a line");
        var selected = SelectedLines();
        int at = selected.Count > 0 ? selected[^1] + 1 : Lines.Count;
        var added = new List<MacroStep> { step };
        if (step.Closer is { } closer) added.Add(MacroStep.Make(closer));

        Lines.InsertRange(at, added);
        int shift = added.Count;
        Macro.Renumber(Lines, n => n > at ? n + shift : n);
        RebuildStepRows([at]);
        SaveCurrentMacro();
        UpdateControls();
    }

    /// <summary>
    /// Puts <paramref name="step"/> in place of line <paramref name="index"/>. Turning one kind of
    /// block into another (an If into a While, say) changes its End line to match; turning a plain
    /// line into a block adds its End line right below.
    /// </summary>
    void ReplaceStep(int index, MacroStep step)
    {
        Remember("changing line " + (index + 1));
        var old = Lines[index];
        int oldEnd = old.OpensBlock ? MacroBlocks.Analyze(Lines).End[index] : -1;
        Lines[index] = step;
        if (step.Closer is { } closer)
        {
            if (oldEnd >= 0) Lines[oldEnd] = MacroStep.Make(closer);
            else if (!old.OpensBlock)
            {
                Lines.Insert(index + 1, MacroStep.Make(closer));
                Macro.Renumber(Lines, n => n > index + 1 ? n + 1 : n);
            }
        }
        RebuildStepRows([index]);
        SaveCurrentMacro();
        UpdateControls();
    }

    /// <summary>Up and Down: the selected lines move one place, together.</summary>
    void MoveStep(int offset)
    {
        var lines = SelectedLines();
        if (lines.Count == 0) return;
        if (offset < 0 && lines[0] > 0) MoveLines(lines, lines[0] - 1);
        else if (offset > 0 && lines[^1] < Lines.Count - 1) MoveLines(lines, lines[^1] + 2);
    }

    /// <summary>
    /// Moves <paramref name="lines"/> (in their order) to just before old line <paramref name="before"/>
    /// (0 to the line count), as dragging or Up and Down do. Go to lines keep pointing at the same lines.
    /// </summary>
    bool MoveLines(List<int> lines, int before)
    {
        int count = Lines.Count;
        var moving = new HashSet<int>(lines.Where(i => i >= 0 && i < count));
        if (moving.Count == 0) return false;

        var order = new List<int>(count);
        int keptAbove = Enumerable.Range(0, Math.Clamp(before, 0, count)).Count(i => !moving.Contains(i));
        var kept = Enumerable.Range(0, count).Where(i => !moving.Contains(i)).ToList();
        order.AddRange(kept.Take(keptAbove));
        order.AddRange(moving.Order());
        order.AddRange(kept.Skip(keptAbove));
        if (order.SequenceEqual(Enumerable.Range(0, count))) return false;   // dropped where they were

        Remember(moving.Count == 1 ? "moving line " + (moving.First() + 1) : "moving " + moving.Count + " lines");
        var newIndex = new int[count];
        for (int i = 0; i < count; i++) newIndex[order[i]] = i;
        var steps = order.Select(i => Lines[i]).ToList();
        Lines.Clear();
        Lines.AddRange(steps);
        // Line numbers are 1-based; one past the end stays one past the end.
        Macro.Renumber(Lines, n => n >= 1 && n <= count ? newIndex[n - 1] + 1 : n);
        RebuildStepRows(moving.Select(i => newIndex[i]).Order());
        SaveCurrentMacro();
        UpdateControls();
        return true;
    }

    /// <summary>
    /// Deletes the selected lines. For an If, While or For (or its End line), the block's frame goes
    /// with it (Else if, Else and End lines too) and the lines inside move out a level.
    /// </summary>
    void DeleteStep()
    {
        var lines = SelectedLines();
        if (lines.Count == 0) return;
        EndEditing();
        Remember(lines.Count == 1 ? "deleting line " + (lines[0] + 1) : "deleting " + lines.Count + " lines");

        var remove = new SortedSet<int>();
        var blocks = MacroBlocks.Analyze(Lines);
        foreach (int index in lines)
        {
            remove.Add(index);
            var step = Lines[index];
            int opener = step.OpensBlock ? index
                : step.Kind is StepKind.EndIf or StepKind.EndWhile or StepKind.EndFor ? blocks.Open[index]
                : -1;
            if (opener >= 0 && blocks.End[opener] >= 0)
            {
                remove.Add(opener);
                for (int part = opener; part >= 0 && part != blocks.End[opener]; part = blocks.Next[part])
                    remove.Add(part);
                remove.Add(blocks.End[opener]);
            }
        }

        // Every old line's new number; a removed line's jumps land on the line that follows it.
        var newLine = new int[Lines.Count + 2];
        int kept = 0;
        for (int i = 0; i < Lines.Count; i++)
        {
            if (!remove.Contains(i)) kept++;
            newLine[i + 1] = remove.Contains(i) ? kept + 1 : kept;
        }
        newLine[Lines.Count + 1] = kept + 1;

        foreach (int i in remove.Reverse()) Lines.RemoveAt(i);
        Macro.Renumber(Lines, n => n >= 1 && n < newLine.Length ? newLine[n] : n);
        // The line above what was deleted stays selected, ready for the next edit there.
        RebuildStepRows([Math.Min(Math.Max(0, remove.Min - 1), Lines.Count - 1)]);
        SaveCurrentMacro();
        UpdateControls();
    }

    // ---------------------------------------------------------------- dragging lines

    const double DragStartDistance = 6;
    Point? pressPoint;
    int pressLine = -1;
    /// <summary>A press on a line that was already one of several selected: it alone gets selected on release, unless dragged.</summary>
    bool selectOnRelease;
    List<int>? draggedLines;
    int dropBefore = -1;

    /// <summary>The list line under <paramref name="source"/>, or -1 for empty space.</summary>
    int LineAt(object? source)
    {
        for (var visual = source as Avalonia.Visual; visual != null && visual != StepList; visual = visual.GetVisualParent())
            if (visual is ListBoxItem item) return StepList.IndexFromContainer(item);
        return -1;
    }

    void OnStepPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        var point = e.GetCurrentPoint(StepList);
        if (!point.Properties.IsLeftButtonPressed) return;
        pressLine = LineAt(e.Source);
        pressPoint = point.Position;
        selectOnRelease = false;
        if (pressLine < 0)
        {
            // Clicking empty space under the lines finishes editing and clears the selection.
            if (e.Source is Avalonia.Visual v && v.FindAncestorOfType<ScrollBar>() == null)
            {
                StepList.Selection.Clear();
                EndEditing();
                UpdateControls();
            }
            return;
        }
        // Pressing one of several selected lines keeps them all selected, so they can be dragged together.
        bool plain = (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Shift | KeyModifiers.Meta)) == 0;
        if (plain && e.ClickCount == 1 && StepList.Selection.Count > 1 && StepList.Selection.IsSelected(pressLine))
        {
            selectOnRelease = true;
            e.Handled = true;
        }
    }

    void OnStepPointerMoved(object? sender, PointerEventArgs e)
    {
        if (pressPoint is not { } start || pressLine < 0 || IsBusy || IsRecording) return;
        var point = e.GetCurrentPoint(StepList);
        if (!point.Properties.IsLeftButtonPressed) { CancelLineDrag(); return; }
        if (draggedLines == null)
        {
            var delta = point.Position - start;
            if (Math.Abs(delta.X) < DragStartDistance && Math.Abs(delta.Y) < DragStartDistance) return;
            var selected = SelectedLines();
            draggedLines = selected.Contains(pressLine) ? selected : [pressLine];
            e.Pointer.Capture(StepList);
        }
        ShowDropLine(point.Position);
        e.Handled = true;
    }

    void OnStepPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        var lines = draggedLines;
        int before = dropBefore;
        bool single = selectOnRelease;
        int pressed = pressLine;
        CancelLineDrag();
        if (lines != null)
        {
            e.Pointer.Capture(null);
            e.Handled = true;
            if (before >= 0 && !MoveLines(lines, before)) SelectLines(lines);
        }
        else if (single && pressed >= 0)
        {
            SelectLines([pressed]);
            UpdateControls();
        }
    }

    void CancelLineDrag()
    {
        pressPoint = null;
        pressLine = -1;
        selectOnRelease = false;
        draggedLines = null;
        dropBefore = -1;
        StepDropLine.IsVisible = false;
    }

    /// <summary>Works out where dragged lines would land and draws the blue line there; scrolls near the edges.</summary>
    void ShowDropLine(Point at)
    {
        double rowHeight = 28;
        var rows = new List<(int Index, double Top, double Bottom)>();
        foreach (var container in StepList.GetRealizedContainers())
        {
            int index = StepList.IndexFromContainer(container);
            if (index < 0 || !container.IsVisible) continue;
            if (container.TranslatePoint(new Point(0, 0), StepList) is not { } top) continue;
            rows.Add((index, top.Y, top.Y + container.Bounds.Height));
            rowHeight = container.Bounds.Height;
        }
        if (rows.Count == 0) { dropBefore = -1; StepDropLine.IsVisible = false; return; }
        rows.Sort((a, b) => a.Index.CompareTo(b.Index));

        // Near the top or bottom edge, bring the next line into view so a drag can go further.
        if (at.Y < rowHeight / 2 && rows[0].Index > 0) StepList.ScrollIntoView(rows[0].Index - 1);
        else if (at.Y > StepList.Bounds.Height - rowHeight / 2 && rows[^1].Index < stepRows.Count - 1) StepList.ScrollIntoView(rows[^1].Index + 1);

        var below = rows.FirstOrDefault(r => at.Y < (r.Top + r.Bottom) / 2);
        double y;
        if (below != default) { dropBefore = below.Index; y = below.Top; }
        else { dropBefore = rows[^1].Index + 1; y = rows[^1].Bottom; }

        double inset = 6;
        if (StepList.TranslatePoint(new Point(inset, Math.Clamp(y, 1, StepList.Bounds.Height - 2)), StepDropLayer) is { } spot)
        {
            Canvas.SetLeft(StepDropLine, spot.X);
            Canvas.SetTop(StepDropLine, spot.Y - 1.5);
            StepDropLine.Width = Math.Max(20, StepList.Bounds.Width - inset * 2 - 12);
            StepDropLine.IsVisible = true;
        }
    }

    void ClearSteps()
    {
        if (Lines.Count == 0) return;
        EndEditing();
        if (EditingTriggerLines)
        {
            Remember("clearing the trigger's lines");
            Lines.Clear();
        }
        else
        {
            Remember("clearing the macro");
            SetMacro([], [], [], null, null);
        }
        RebuildStepRows();
        SaveCurrentMacro();
        UpdateControls();
    }

    // ---------------------------------------------------------------- undo

    MacroSnapshot Snapshot(string what) =>
        new(macro.Steps.Select(step => step.Clone()).ToList(), macro.Parameters.Select(p => p.Clone()).ToList(),
            macro.Triggers.Select(t => t.Clone()).ToList(), macro.Window?.Clone(), macro.Name, StepList.SelectedIndex, what, editingTrigger);

    /// <summary>Keeps the lines as they are now, before a change described by <paramref name="what"/>, for Undo.</summary>
    void Remember(string what)
    {
        undoStack.Add(Snapshot(what));
        if (undoStack.Count > UndoLimit) undoStack.RemoveAt(0);
        redoStack.Clear();
    }

    void UndoMacro() => Swap(undoStack, redoStack, "Undid ");

    void RedoMacro() => Swap(redoStack, undoStack, "Redid ");

    /// <summary>Puts back the newest snapshot of <paramref name="from"/>, keeping the lines it replaces in <paramref name="to"/>.</summary>
    void Swap(List<MacroSnapshot> from, List<MacroSnapshot> to, string verb)
    {
        if (from.Count == 0 || IsBusy || IsRecording) return;
        EndEditing();
        var snapshot = from[^1];
        from.RemoveAt(from.Count - 1);
        to.Add(Snapshot(snapshot.What));

        SetMacro(snapshot.Steps.Select(step => step.Clone()), snapshot.Parameters.Select(p => p.Clone()),
            snapshot.Triggers.Select(t => t.Clone()), snapshot.Window?.Clone(), snapshot.Name);
        editingTrigger = snapshot.Editing < macro.Triggers.Count ? snapshot.Editing : -1;
        RebuildStepRows(Math.Min(snapshot.Selected, Lines.Count - 1));
        SaveCurrentMacro();
        validationMessage = null;
        transientMessage = verb + snapshot.What + ".";
        UpdateControls();
    }

    /// <summary>Ctrl+Z and Ctrl+Y (or Ctrl+Shift+Z; Cmd on a Mac) undo and redo macro changes, unless a text box takes them.</summary>
    void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled || Mode != AutomationMode.Macro) return;
        bool command = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta);
        if (!command || FocusManager?.GetFocusedElement() is TextBox) return;
        bool shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        if (e.Key == Key.Z && !shift) { UndoMacro(); e.Handled = true; }
        else if (e.Key == Key.D && !shift) { DuplicateLines(); e.Handled = true; }
        else if (e.Key == Key.C && !shift && SelectedLines().Count > 0) { _ = CopyLinesAsync(); e.Handled = true; }
        else if (e.Key == Key.V && !shift) { _ = PasteLinesAsync(); e.Handled = true; }
        else if (e.Key == Key.Y || (e.Key == Key.Z && shift)) { RedoMacro(); e.Handled = true; }
    }

    // ---------------------------------------------------------------- saved macros

    static FilePickerFileType MacroFileType => new("Auto Clicker macro") { Patterns = ["*.json"] };

    string? SelectedLibraryName =>
        LibraryList.SelectedIndex >= 0 && LibraryList.SelectedIndex < libraryRows.Count ? libraryRows[LibraryList.SelectedIndex] : null;

    void RefreshLibrary(string? select = null)
    {
        string? keep = select ?? SelectedLibraryName;
        libraryRows.Clear();
        foreach (var name in MacroLibrary.Names()) libraryRows.Add(name);
        if (keep != null)
        {
            int at = libraryRows.IndexOf(keep);
            if (at >= 0) LibraryList.SelectedIndex = at;
        }
        UpdateControls();
    }

    /// <summary>Save…: asks for a name and keeps the macro in Saved macros under it.</summary>
    async System.Threading.Tasks.Task SaveMacroAsync()
    {
        var name = await PromptAsync("Save macro", "Save this macro as", macro.Name ?? SelectedLibraryName ?? "",
            "Save", text => MacroLibrary.CleanName(text, out var problem) == null ? problem : null);
        if (name == null) return;
        name = MacroLibrary.CleanName(name, out _)!;

        if (MacroLibrary.Exists(name) &&
            !await ConfirmAsync("Save macro", "Replace \"" + name + "\"?",
                "A saved macro already has that name. Saving replaces it with this one.", "Replace", "Cancel"))
            return;

        try
        {
            MacroLibrary.Save(name, macro);
            macro.Name = name;
            SaveCurrentMacro();
            transientMessage = "Saved \"" + name + "\".";
            RefreshLibrary(name);
        }
        catch (Exception ex)
        {
            transientMessage = "Couldn't save the macro: " + ex.Message;
        }
        UpdateControls();
    }

    /// <summary>Whether the macro being edited is empty or exactly as saved, so replacing it loses nothing.</summary>
    bool EditedMacroIsSafe()
    {
        if (macro.Steps.Count == 0 && macro.Parameters.Count == 0 && macro.Triggers.Count == 0 && macro.Window == null) return true;
        if (string.IsNullOrEmpty(macro.Name) || !MacroLibrary.Exists(macro.Name)) return false;
        var saved = MacroLibrary.Load(macro.Name);
        return saved != null && saved.ToJson() == new Macro { Name = macro.Name, Steps = macro.Steps, Parameters = macro.Parameters, Triggers = macro.Triggers, Window = macro.Window }.ToJson();
    }

    async System.Threading.Tasks.Task LoadFromLibraryAsync()
    {
        if (SelectedLibraryName is not { } name || IsBusy || IsRecording) return;
        if (!EditedMacroIsSafe() &&
            !await ConfirmAsync("Load macro", "Replace the macro being edited?",
                "The steps above haven't been saved. Loading \"" + name + "\" replaces them.", "Load", "Cancel"))
            return;

        var loaded = MacroLibrary.Load(name);
        if (loaded == null)
        {
            transientMessage = "Couldn't read \"" + name + "\". It may be from a newer version.";
            UpdateControls();
            return;
        }
        // Keep the file in the current format once it's been brought up to date.
        if (loaded.UpgradeNote != null)
        {
            try { MacroLibrary.Save(name, loaded); }
            catch (Exception) { /* it still loads; it'll just be upgraded again next time */ }
        }

        Remember("loading \"" + name + "\"");
        SetMacro(loaded.Steps, loaded.Parameters, loaded.Triggers, loaded.Window, name);
        transientMessage = "Loaded \"" + name + "\"." + (loaded.UpgradeNote is { } note ? " " + note : "");
        RebuildStepRows();
        SaveCurrentMacro();
        UpdateControls();
    }

    async System.Threading.Tasks.Task RenameInLibraryAsync()
    {
        if (SelectedLibraryName is not { } from) return;
        var to = await PromptAsync("Rename macro", "New name for \"" + from + "\"", from, "Rename", text =>
        {
            var clean = MacroLibrary.CleanName(text, out var problem);
            if (clean == null) return problem;
            return !clean.Equals(from, StringComparison.OrdinalIgnoreCase) && MacroLibrary.Exists(clean)
                ? "Another saved macro already has that name."
                : null;
        });
        if (to == null) return;
        to = MacroLibrary.CleanName(to, out _)!;
        if (to == from) return;

        try
        {
            MacroLibrary.Rename(from, to);
            if (macro.Name == from)
            {
                macro.Name = to;
                SaveCurrentMacro();
            }
            transientMessage = "Renamed \"" + from + "\" to \"" + to + "\".";
            RefreshLibrary(to);
        }
        catch (Exception ex)
        {
            transientMessage = "Couldn't rename it: " + ex.Message;
        }
        UpdateControls();
    }

    async System.Threading.Tasks.Task DeleteFromLibraryAsync()
    {
        if (SelectedLibraryName is not { } name) return;
        if (!await ConfirmAsync("Delete macro", "Delete \"" + name + "\"?",
                "It's removed from Saved macros for good. The macro being edited above isn't affected.", "Delete", "Cancel"))
            return;
        try
        {
            MacroLibrary.Delete(name);
            transientMessage = "Deleted \"" + name + "\".";
        }
        catch (Exception ex)
        {
            transientMessage = "Couldn't delete it: " + ex.Message;
        }
        RefreshLibrary();
    }

    async System.Threading.Tasks.Task DownloadFromLibraryAsync()
    {
        if (SelectedLibraryName is not { } name) return;
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Download macro",
            SuggestedFileName = name + ".json",
            DefaultExtension = "json",
            FileTypeChoices = [MacroFileType]
        });
        if (file?.TryGetLocalPath() is not { } path) return;

        try
        {
            File.Copy(MacroLibrary.PathOf(name), path, overwrite: true);
            transientMessage = "Downloaded \"" + name + "\" to " + path + ".";
        }
        catch (Exception ex)
        {
            transientMessage = "Couldn't download it: " + ex.Message;
        }
        UpdateControls();
    }

    async System.Threading.Tasks.Task ImportToLibraryAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Import macros",
            AllowMultiple = true,
            FileTypeFilter = [MacroFileType]
        });
        if (files.Count == 0) return;

        var imported = new List<string>();
        var failed = new List<string>();
        string? notes = null;
        foreach (var file in files)
        {
            var path = file.TryGetLocalPath();
            var loaded = path == null ? null : Macro.Load(path);
            if (loaded == null)
            {
                failed.Add(file.Name);
                continue;
            }
            string baseName = MacroLibrary.CleanName(Path.GetFileNameWithoutExtension(file.Name), out _)
                              ?? MacroLibrary.CleanName(loaded.Name, out _)
                              ?? "Imported macro";
            string name = MacroLibrary.FreeName(baseName);
            try
            {
                MacroLibrary.Save(name, loaded);
                imported.Add(name);
                if (loaded.UpgradeNote != null) notes = loaded.UpgradeNote;
            }
            catch (Exception)
            {
                failed.Add(file.Name);
            }
        }

        var parts = new List<string>();
        if (imported.Count > 0) parts.Add("Imported " + string.Join(", ", imported.Select(n => "\"" + n + "\"")) + ".");
        if (failed.Count > 0) parts.Add(string.Join(", ", failed) + (failed.Count == 1 ? " isn't" : " aren't") + " a macro this version can read.");
        if (notes != null) parts.Add(notes);
        transientMessage = string.Join(" ", parts);
        RefreshLibrary(imported.LastOrDefault());
    }

    /// <summary>The macro being edited, kept between sessions.</summary>
    static string CurrentMacroPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AutoClicker", CurrentMacroFile);

    /// <summary>Where the macro being edited was kept before 3.0, inside what's now the saved macros folder.</summary>
    static string OldCurrentMacroPath => Path.Combine(Macro.DefaultFolder, MacroLibrary.OldWorkingCopyName + ".json");

    void LoadCurrentMacro()
    {
        var loaded = Macro.Load(CurrentMacroPath);
        if (loaded == null && File.Exists(OldCurrentMacroPath))
        {
            loaded = Macro.Load(OldCurrentMacroPath);
            if (loaded != null)
            {
                // Move it out of the saved macros folder, so it doesn't show up as a saved macro.
                try
                {
                    loaded.Save(CurrentMacroPath);
                    File.Delete(OldCurrentMacroPath);
                }
                catch (Exception) { /* try again next start */ }
            }
        }
        if (loaded != null)
        {
            SetMacro(loaded.Steps, loaded.Parameters, loaded.Triggers, loaded.Window, loaded.Name);
            if (loaded.UpgradeNote != null)
            {
                transientMessage = "The macro was updated for this version. " + loaded.UpgradeNote;
                SaveCurrentMacro();
            }
        }
        RebuildStepRows();
    }

    void SaveCurrentMacro()
    {
        try { macro.Save(CurrentMacroPath); }
        catch (Exception) { /* the working copy is a convenience; Save… reports real failures */ }
    }

    // ---------------------------------------------------------------- updates

    /// <summary>Asks GitHub for a newer release. Quiet mode (the startup check) reports nothing on failure.</summary>
    async System.Threading.Tasks.Task CheckForUpdateAsync(bool quiet)
    {
        if (checkingForUpdate) return;
        checkingForUpdate = true;
        UpdateControls();
        try
        {
            availableUpdate = await Updater.CheckAsync();
            if (!quiet)
                transientMessage = availableUpdate == null
                    ? "You're on the latest version (" + AppVersion.Display + ")."
                    : null;
        }
        catch (Exception ex)
        {
            if (!quiet) transientMessage = "Couldn't check for updates: " + ex.Message;
        }
        finally
        {
            checkingForUpdate = false;
            UpdateControls();
        }
    }

    async System.Threading.Tasks.Task OnUpdateClickedAsync()
    {
        if (availableUpdate == null)
        {
            await CheckForUpdateAsync(quiet: false);
            if (availableUpdate == null) return;
        }

        var update = availableUpdate;
        string from = AppVersion.Display;
        string to = "v" + AppVersion.Format(update.Version);
        if (!await ConfirmAsync("Update Auto Clicker", "Update from " + from + " to " + to + "?",
                "Auto Clicker will download the update, then restart. Your settings and macros are kept.",
                "Update", "Not now"))
            return;

        updateProgress = 0;
        transientMessage = "Downloading " + to + "…";
        UpdateControls();
        try
        {
            var progress = new Progress<double>(fraction =>
            {
                updateProgress = fraction;
                UpdateControls();
            });
            await Updater.InstallAsync(update, progress);
            transientMessage = "Restarting into " + to + "…";
            UpdateControls();
            Close();   // the new copy is waiting for this one to exit
        }
        catch (UpdateBlockedException ex)
        {
            transientMessage = ex.Message + " Opening the download page instead.";
            Updater.OpenInBrowser(ex.PageUrl);
        }
        catch (Exception ex)
        {
            transientMessage = "The update failed: " + ex.Message;
        }
        finally
        {
            updateProgress = null;
            UpdateControls();
        }
    }

    /// <summary>A small modal yes/no box; Avalonia has no built-in message box.</summary>
    async System.Threading.Tasks.Task<bool> ConfirmAsync(string title, string heading, string detail, string yes, string no)
    {
        var yesButton = new Button { Content = yes, MinWidth = 90, HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Center, IsDefault = true };
        ToolTip.SetTip(yesButton, "Goes ahead (Enter).");
        yesButton.Classes.Add("accent");
        var noButton = new Button { Content = no, MinWidth = 90, HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Center, IsCancel = true };
        ToolTip.SetTip(noButton, "Leaves everything as it is (Esc).");

        var dialog = new Window
        {
            Title = title,
            Icon = Icon,
            SizeToContent = SizeToContent.WidthAndHeight,
            CanResize = false,
            ShowInTaskbar = false,
            CanMinimize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel
            {
                Margin = new Thickness(20),
                Spacing = 12,
                Width = 360,
                Children =
                {
                    new TextBlock { Text = heading, FontWeight = Avalonia.Media.FontWeight.SemiBold, FontSize = 15, TextWrapping = Avalonia.Media.TextWrapping.Wrap },
                    new TextBlock { Text = detail, TextWrapping = Avalonia.Media.TextWrapping.Wrap, Opacity = 0.8 },
                    new StackPanel
                    {
                        Orientation = Avalonia.Layout.Orientation.Horizontal,
                        HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right,
                        Spacing = 8,
                        Margin = new Thickness(0, 6, 0, 0),
                        Children = { yesButton, noButton }
                    }
                }
            }
        };
        yesButton.Click += (_, _) => dialog.Close(true);
        noButton.Click += (_, _) => dialog.Close(false);
        return await dialog.ShowDialog<bool>(this);
    }

    /// <summary>
    /// Asks for a line of text. <paramref name="problem"/> says what's wrong with an answer (null
    /// when it's fine), shown under the box. Returns the text, or null if cancelled.
    /// </summary>
    async System.Threading.Tasks.Task<string?> PromptAsync(string title, string heading, string initial, string yes,
        Func<string, string?> problem)
    {
        var box = new TextBox { Text = initial, MaxLength = MacroLibrary.MaxNameLength };
        ToolTip.SetTip(box, "Up to " + MacroLibrary.MaxNameLength + " characters. Letters, numbers, spaces and most punctuation work; / \\ : * ? \" < > | don't.");
        var error = new TextBlock
        {
            Foreground = Avalonia.Media.Brushes.IndianRed, TextWrapping = Avalonia.Media.TextWrapping.Wrap, IsVisible = false
        };
        var yesButton = new Button { Content = yes, MinWidth = 90, HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Center, IsDefault = true };
        ToolTip.SetTip(yesButton, "Uses this name (Enter).");
        yesButton.Classes.Add("accent");
        var noButton = new Button { Content = "Cancel", MinWidth = 90, HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Center, IsCancel = true };
        ToolTip.SetTip(noButton, "Closes without changing anything (Esc).");

        var dialog = new Window
        {
            Title = title,
            Icon = Icon,
            SizeToContent = SizeToContent.WidthAndHeight,
            CanResize = false,
            ShowInTaskbar = false,
            CanMinimize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel
            {
                Margin = new Thickness(20),
                Spacing = 12,
                Width = 360,
                Children =
                {
                    new TextBlock { Text = heading, FontWeight = Avalonia.Media.FontWeight.SemiBold, FontSize = 15, TextWrapping = Avalonia.Media.TextWrapping.Wrap },
                    box,
                    error,
                    new StackPanel
                    {
                        Orientation = Avalonia.Layout.Orientation.Horizontal,
                        HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right,
                        Spacing = 8,
                        Margin = new Thickness(0, 6, 0, 0),
                        Children = { yesButton, noButton }
                    }
                }
            }
        };
        yesButton.Click += (_, _) =>
        {
            string text = box.Text ?? "";
            if (problem(text) is { } trouble)
            {
                error.Text = trouble;
                error.IsVisible = true;
                return;
            }
            dialog.Close(text);
        };
        noButton.Click += (_, _) => dialog.Close(null);
        dialog.Opened += (_, _) =>
        {
            box.Focus();
            box.SelectAll();
        };
        return await dialog.ShowDialog<string?>(this);
    }

    // ---------------------------------------------------------------- pick a point

    /// <summary>The Options card's pick settings, handed to every picker.</summary>
    void ApplyPickSettings()
    {
        ScreenPicker.Seconds = (int)Math.Clamp(Dec(PickSecondsBox), ScreenPicker.MinSeconds, ScreenPicker.MaxSeconds);
        ScreenPicker.PickOnClick = PickOnClickBox.IsChecked == true;
    }

    /// <summary>
    /// Fills an X/Y pair with a spot picked on screen. All picking goes through
    /// <see cref="ScreenPicker"/>, so every Pick hides the windows and shows its countdown alike.
    /// </summary>
    async void StartPick(NumericUpDown x, NumericUpDown y, Button button)
    {
        if (picking) return;
        picking = true;
        try
        {
            void Show(PixelPoint at)
            {
                x.Value = Math.Clamp(at.X, (int)x.Minimum, (int)x.Maximum);
                y.Value = Math.Clamp(at.Y, (int)y.Minimum, (int)y.Maximum);
            }
            Show((await ScreenPicker.PickAsync(backend, Show)).Point);
        }
        finally
        {
            picking = false;
        }
    }

    // ---------------------------------------------------------------- key capture

    void OnCaptureKeyDown(object? sender, KeyEventArgs e)
    {
        if (!TryCapture(e, out var key)) return;
        SetChosenKey(key, ModifiersOf(e.KeyModifiers));
    }

    void SetChosenKey(Key key, Modifiers modifiers)
    {
        chosenKey = key;
        ModCtrl.IsChecked = modifiers.HasFlag(Modifiers.Control);
        ModShift.IsChecked = modifiers.HasFlag(Modifiers.Shift);
        ModAlt.IsChecked = modifiers.HasFlag(Modifiers.Alt);
        ModMeta.IsChecked = modifiers.HasFlag(Modifiers.Meta);
        UpdateKeyCaptureText();
        UpdateControls();
    }

    void OnStepCaptureKeyDown(object? sender, KeyEventArgs e)
    {
        if (!TryCapture(e, out var key)) return;
        SetStepKey(key, ModifiersOf(e.KeyModifiers));
    }

    void SetStepKey(Key key, Modifiers modifiers)
    {
        stepKey = key;
        StepModCtrl.IsChecked = modifiers.HasFlag(Modifiers.Control);
        StepModShift.IsChecked = modifiers.HasFlag(Modifiers.Shift);
        StepModAlt.IsChecked = modifiers.HasFlag(Modifiers.Alt);
        StepModMeta.IsChecked = modifiers.HasFlag(Modifiers.Meta);
        UpdateKeyCaptureText();
        EditorChanged();
        UpdateControls();
    }

    static Modifiers ModifiersOf(KeyModifiers keys)
    {
        var modifiers = Modifiers.None;
        if (keys.HasFlag(KeyModifiers.Control)) modifiers |= Modifiers.Control;
        if (keys.HasFlag(KeyModifiers.Shift)) modifiers |= Modifiers.Shift;
        if (keys.HasFlag(KeyModifiers.Alt)) modifiers |= Modifiers.Alt;
        if (keys.HasFlag(KeyModifiers.Meta)) modifiers |= Modifiers.Meta;
        return modifiers;
    }

    /// <summary>
    /// A Shift, Ctrl, Alt or Win pressed in a key box: if it's let go with no other key pressed
    /// meanwhile, the modifier on its own is the key. Otherwise it's read off the key that follows.
    /// </summary>
    Key pendingModifier = Key.None;

    bool TryCapture(KeyEventArgs e, out Key key)
    {
        e.Handled = true;
        key = e.Key;

        if (KeyMap.ModifierOf(e.Key) != Modifiers.None)
        {
            pendingModifier = e.Key;
            return false;   // a key may follow; if not, letting go of this one takes it alone
        }
        pendingModifier = Key.None;

        if (!KeyMap.IsSupported(e.Key))
        {
            validationMessage = "That key isn't supported yet. Try a letter, number, arrow, function or modifier key.";
            UpdateControls();
            return false;
        }

        validationMessage = null;
        return true;
    }

    /// <summary>The key-up half of <see cref="TryCapture"/>: true when a modifier was tapped on its own.</summary>
    bool TryCaptureLoneModifier(KeyEventArgs e, out Key key)
    {
        e.Handled = true;
        key = pendingModifier;
        bool lone = pendingModifier != Key.None && KeyMap.ModifierOf(e.Key) == KeyMap.ModifierOf(pendingModifier) &&
                    KeyMap.IsSupported(pendingModifier);
        pendingModifier = Key.None;
        if (lone) validationMessage = null;
        return lone;
    }

    void UpdateKeyCaptureText()
    {
        KeyCaptureText.Text = chosenKey == Key.None ? "Click here, then press a key" : KeyMap.Name(chosenKey);
        KeyCaptureText.Opacity = chosenKey == Key.None ? 0.6 : 1;
        StepKeyCaptureText.Text = stepKey == Key.None ? "Click here, then press a key" : KeyMap.Name(stepKey);
        StepKeyCaptureText.Opacity = stepKey == Key.None ? 0.6 : 1;
    }

    // ---------------------------------------------------------------- hotkey

    void RegisterHotkey()
    {
        hotkeys.Unregister();
        var clash = bindings.FirstOrDefault(slot => slot.Binding.SameKeyAs(HotkeyKey, Modifiers.None));
        hotkeyError = clash != null ? "the key binding " + BindingLabel(clash.Binding) + " uses it"
            : hotkeys.TryRegister(HotkeyKey, Modifiers.None, out var error) ? null : error ?? "not available";
    }

    // ---------------------------------------------------------------- key bindings

    static string BindingLabel(KeyBinding binding) =>
        string.IsNullOrWhiteSpace(binding.Name) ? binding.KeyName : "“" + binding.Name + "” (" + binding.KeyName + ")";

    void LoadBindings()
    {
        foreach (var binding in KeyBindingStore.Load())
            bindings.Add(new BindingSlot(binding, HotkeyService.Create(), NewSession()));
        RebuildBindingRows();
    }

    void SaveBindings() => KeyBindingStore.Save(bindings.Select(slot => slot.Binding).ToList());

    /// <summary>Registers every binding's key; ones that are taken stay listed with the reason.</summary>
    void RegisterBindings()
    {
        foreach (var slot in bindings) slot.Error = Register(slot);
        RebuildBindingRows();
    }

    /// <summary>Registers the slot's key; returns why it couldn't be, or null.</summary>
    string? Register(BindingSlot slot)
    {
        slot.Hotkey.Unregister();
        var binding = slot.Binding;
        if (!slot.Hotkey.TryRegister(binding.Key, binding.Modifiers, out var error)) return error ?? "not available";
        // One handler per service; registering again only changes the key it listens for.
        if (!slotsWithHandler.Contains(slot.Hotkey))
        {
            var hotkey = slot.Hotkey;
            hotkey.Pressed += () => Dispatcher.UIThread.Post(() =>
            {
                var pressed = bindings.FirstOrDefault(s => s.Hotkey == hotkey);
                if (pressed != null) ToggleBinding(pressed);
            });
            slotsWithHandler.Add(hotkey);
        }
        return null;
    }

    readonly HashSet<IHotkeyService> slotsWithHandler = [];

    void ToggleBinding(BindingSlot slot)
    {
        if (IsRecording) return;   // the key is probably being pressed to be recorded
        if (slot.Binding.IsControl)
        {
            ControlMainRun(slot.Binding);
            return;
        }
        if (slot.Session.IsRunning)
        {
            EndSession(slot.Session);
            RebuildBindingRows();
            UpdateControls();
            return;
        }

        var binding = slot.Binding;
        transientMessage = !backend.IsAvailable ? backend.UnavailableReason
            : (binding.Setup.Problem() ?? KeyClash(binding.Setup, binding)) is { } problem ? BindingLabel(binding) + ": " + problem
            : null;
        if (transientMessage != null) { UpdateControls(); return; }

        if (!binding.RunAlongside)
        {
            countdownTimer.Stop();
            EndSession(mainRun);
            foreach (var other in bindings)
                if (other != slot) EndSession(other.Session);
        }

        BeforeRunStarts();
        slot.Session.Start(binding.Setup.Clone(), binding.Modifiers == Modifiers.None ? TimeSpan.Zero : ModifierReleaseTime);
        slot.WasRunning = true;
        RebuildBindingRows();
        UpdateControls();
    }

    /// <summary>A pause, step or go-to-line key: acts on the run started from the window.</summary>
    void ControlMainRun(KeyBinding binding)
    {
        switch (binding.Action)
        {
            case BindingAction.Pause:
                if (mainRun.IsRunning) TogglePause();
                break;

            case BindingAction.Step:
                // Only while paused; a running macro carries on as it is.
                if (mainRun.IsPaused && mainRun.Macro != null) mainRun.Control.Step();
                break;

            case BindingAction.GoToLine:
            {
                if (mainRun.IsRunning)
                {
                    if (mainRun.Macro == null) break;   // clicks, drags and keys have no lines
                    int count = mainRun.Setup?.Steps.Count ?? 0;
                    if (binding.Line > count)
                    {
                        transientMessage = BindingLabel(binding) + ": the running macro has only " + count + (count == 1 ? " line." : " lines.");
                        break;
                    }
                    mainRun.Control.JumpTo(binding.Line - 1);
                    break;
                }
                if (Mode != AutomationMode.Macro)
                {
                    transientMessage = BindingLabel(binding) + " goes to a line of the macro. Switch Automate to Macro first.";
                    break;
                }
                if (binding.Line > macro.Steps.Count)
                {
                    transientMessage = BindingLabel(binding) + ": the macro has only " + macro.Steps.Count + (macro.Steps.Count == 1 ? " line." : " lines.");
                    break;
                }
                // Not running: start it from that line, straight away like the start/stop key.
                countdownTimer.Stop();
                StartNow(binding.Line - 1);
                break;
            }
        }
        UpdateControls();
    }

    void RebuildBindingRows()
    {
        int selected = BindingList.SelectedIndex;
        bindingRows.Clear();
        foreach (var slot in bindings)
        {
            var binding = slot.Binding;
            string row = binding.KeyName + "  ·  " +
                         (string.IsNullOrWhiteSpace(binding.Name) ? "" : binding.Name + ": ") +
                         (binding.IsControl ? binding.ControlText : binding.Setup.Describe() +
                                                                    (binding.RunAlongside ? " · alongside" : ""));
            if (slot.Error != null) row = "⚠ " + row + " · key unavailable: " + slot.Error;
            else if (slot.Session.IsRunning) row = "▶ " + row + " · running";
            bindingRows.Add(row);
        }
        if (selected >= 0 && selected < bindingRows.Count) BindingList.SelectedIndex = selected;
    }

    void OnBindingSelected()
    {
        int index = BindingList.SelectedIndex;
        if (index >= 0 && index < bindings.Count)
        {
            var binding = bindings[index].Binding;
            BindingName.Text = binding.Name;
            bindingKey = binding.Key;
            bindingModifiers = binding.Modifiers;
            BindingAlongside.IsChecked = binding.RunAlongside;
            BindingActionBox.SelectedIndex = (int)binding.Action;
            SetValue(BindingLine, binding.Line);
            UpdateBindingKeyText();
        }
        UpdateControls();
    }

    void OnBindingCaptureKeyDown(object? sender, KeyEventArgs e)
    {
        if (!TryCapture(e, out var key)) return;
        SetBindingKey(key, ModifiersOf(e.KeyModifiers));
    }

    void SetBindingKey(Key key, Modifiers modifiers)
    {
        bindingKey = key;
        bindingModifiers = modifiers;
        UpdateBindingKeyText();
        UpdateControls();
    }

    void UpdateBindingKeyText()
    {
        BindingKeyText.Text = bindingKey == Key.None ? "Click to set key" : KeyMap.ComboName(bindingKey, bindingModifiers);
        BindingKeyText.Opacity = bindingKey == Key.None ? 0.6 : 1;
    }

    /// <summary>Saves the window's setup under the name and key in the editor, as a new binding or over the selected one.</summary>
    void AddBinding(bool replaceSelected)
    {
        validationMessage = transientMessage = null;
        int index = replaceSelected ? BindingList.SelectedIndex : -1;
        if (replaceSelected && (index < 0 || index >= bindings.Count)) return;
        var existing = index >= 0 ? bindings[index] : null;

        var action = ChosenBindingAction;
        var binding = new KeyBinding
        {
            Name = (BindingName.Text ?? "").Trim(),
            Key = bindingKey,
            Modifiers = bindingModifiers,
            Action = action,
            Line = (int)Dec(BindingLine),
            RunAlongside = action == BindingAction.StartStop && BindingAlongside.IsChecked == true,
            // Control keys act on the window's run and keep no setup of their own.
            Setup = action == BindingAction.StartStop ? CaptureSetup() : new RunSetup()
        };

        string? problem = bindingKey == Key.None ? "Click the key box next to the name and press the key that should start it."
            : binding.SameKeyAs(HotkeyKey, Modifiers.None) ? HotkeyName + " is already the start/stop key. Pick another key."
            : bindings.FirstOrDefault(s => s != existing && s.Binding.SameKeyAs(bindingKey, bindingModifiers)) is { } taken
                ? binding.KeyName + " is already used by " + BindingLabel(taken.Binding) + ". Pick another key, or select that one and Replace it."
            : binding.IsControl ? null
            : binding.Setup.Problem() ?? KeyClash(binding.Setup, binding);
        if (problem != null) { transientMessage = problem; UpdateControls(); return; }

        var slot = existing ?? new BindingSlot(binding, HotkeyService.Create(), NewSession());
        var previous = slot.Binding;
        if (existing != null) EndSession(existing.Session);
        slot.Binding = binding;
        if (Register(slot) is { } error)
        {
            // Keep things as they were rather than end up with a binding whose key doesn't work.
            slot.Binding = previous;
            if (existing != null) slot.Error = Register(slot);
            else slot.Hotkey.Dispose();
            transientMessage = binding.KeyName + " can't be used (" + error + "). Pick another key.";
            UpdateControls();
            return;
        }
        slot.Error = null;

        if (existing == null)
        {
            bindings.Add(slot);
            RebuildBindingRows();
            BindingList.SelectedIndex = bindings.Count - 1;
        }
        else RebuildBindingRows();

        SaveBindings();
        transientMessage = (existing == null ? "Added " : "Updated ") + BindingLabel(binding) + (binding.IsControl
            ? ". Press it in any window to " + char.ToLowerInvariant(binding.ControlText[0]) + binding.ControlText[1..] + "."
            : ". Its key starts and stops it anywhere.");
        UpdateControls();
    }

    void LoadBindingIntoWindow()
    {
        int index = BindingList.SelectedIndex;
        if (index < 0 || index >= bindings.Count || IsBusy) return;
        var binding = bindings[index].Binding;
        ShowSetup(binding.Setup);
        transientMessage = "Loaded " + BindingLabel(binding) + ". Change it, then press Replace to save it to the binding.";
        UpdateControls();
    }

    void RemoveBinding()
    {
        int index = BindingList.SelectedIndex;
        if (index < 0 || index >= bindings.Count) return;
        var slot = bindings[index];
        EndSession(slot.Session);
        slot.Hotkey.Dispose();
        slotsWithHandler.Remove(slot.Hotkey);
        bindings.RemoveAt(index);
        RebuildBindingRows();
        BindingList.SelectedIndex = Math.Min(index, bindings.Count - 1);
        SaveBindings();
        transientMessage = "Removed " + BindingLabel(slot.Binding) + ".";
        // The start/stop key may have been waiting on this binding's key.
        RegisterHotkey();
        UpdateControls();
    }

    // ---------------------------------------------------------------- settings

    static decimal Dec(NumericUpDown control) => control.Value ?? 0;

    static void SetValue(NumericUpDown control, decimal value) =>
        control.Value = Math.Clamp(value, control.Minimum, control.Maximum);

    static void SetIndex(ComboBox combo, int index, int count)
    {
        if (index >= 0 && index < count) combo.SelectedIndex = index;
    }

    /// <summary>
    /// The click hold, in ms. Before 3.2 it was a Full/Half choice plus a 20/35/50 ms or custom
    /// preset; a half click (Press 1) becomes 0 ms.
    /// </summary>
    decimal LoadClickHoldMs()
    {
        decimal saved = settings.GetDecimal("ClickHoldMs", -1);
        if (saved >= 0) return Math.Min(saved, ClickHold.MaxMs);
        if (settings.GetInt("Press", 0) == 1) return 0;
        return settings.GetInt("Hold", 0) switch
        {
            1 => 35,
            2 => 50,
            3 => Math.Clamp(settings.GetDecimal("HoldCustomMs", ClickHold.DefaultMs), 0, ClickHold.MaxMs),
            _ => ClickHold.DefaultMs
        };
    }

    void LoadSettings()
    {
        SetIndex(ModeBox, settings.GetInt("Mode", 0), 4);
        SetIndex(ButtonBox, settings.GetInt("MouseButton", 0), 3);
        SetIndex(ClickTypeBox, settings.GetInt("ClickType", 0), 2);
        SetValue(ClickHoldMs, LoadClickHoldMs());
        PositionFixed.IsChecked = settings.GetBool("FixedPosition", false);
        PositionCursor.IsChecked = PositionFixed.IsChecked != true;
        SetValue(PositionX, settings.GetDecimal("X", 0));
        SetValue(PositionY, settings.GetDecimal("Y", 0));

        SetIndex(DragButtonBox, settings.GetInt("DragButton", 0), 3);
        SetValue(DragFromX, settings.GetDecimal("DragFromX", 0));
        SetValue(DragFromY, settings.GetDecimal("DragFromY", 0));
        SetValue(DragToX, settings.GetDecimal("DragToX", 0));
        SetValue(DragToY, settings.GetDecimal("DragToY", 0));
        SetValue(DragDuration, settings.GetDecimal("DragDurationMs", 400));

        chosenKey = Enum.TryParse<Key>(settings.GetString("Key", "None"), out var key) ? key : Key.None;
        if (!KeyMap.IsSupported(chosenKey)) chosenKey = Key.None;
        UpdateKeyCaptureText();
        ModCtrl.IsChecked = settings.GetBool("Ctrl", false);
        ModShift.IsChecked = settings.GetBool("Shift", false);
        ModAlt.IsChecked = settings.GetBool("Alt", false);
        ModMeta.IsChecked = settings.GetBool("Meta", false);
        SetValue(HoldMs, settings.GetDecimal("HoldMs", 30));

        SetValue(Hours, settings.GetDecimal("Hours", 0));
        SetValue(Minutes, settings.GetDecimal("Minutes", 0));
        SetValue(Seconds, settings.GetDecimal("Seconds", 0));
        SetValue(Millis, settings.GetDecimal("Milliseconds", 100));
        SetValue(Jitter, settings.GetDecimal("JitterMs", 0));
        RepeatLimited.IsChecked = settings.GetBool("RepeatLimited", false);
        RepeatForever.IsChecked = RepeatLimited.IsChecked != true;
        SetValue(RepeatCount, settings.GetDecimal("RepeatCount", 10));

        SetIndex(HotkeyBox, settings.GetInt("Hotkey", 5), HotkeyChoices.Length);
        TopMostBox.IsChecked = settings.GetBool("TopMost", false);
        LagCheckBox.IsChecked = settings.GetBool("LagCheck", true);
        HumanLikeBox.IsChecked = settings.GetBool("HumanLike", false);
        LiveChecksBox.IsChecked = settings.GetBool("LiveChecks", false) && CheckOverlay.Supported;
        LagNotifyBox.IsChecked = settings.GetBool("LagNotify", true);
        SetValue(PickSecondsBox, Math.Clamp(settings.GetInt("PickSeconds", ScreenPicker.DefaultSeconds), ScreenPicker.MinSeconds, ScreenPicker.MaxSeconds));
        PickOnClickBox.IsChecked = settings.GetBool("PickOnClick", false);
        SetValue(StartDelayBox, settings.GetDecimal("StartDelaySeconds", DefaultStartDelaySeconds));
        SetValue(ResumeDelayBox, settings.GetDecimal("ResumeDelaySeconds", 0));
        ApplyPickSettings();
        Topmost = TopMostBox.IsChecked == true;
    }

    void SaveSettings()
    {
        settings.Set("Mode", ModeBox.SelectedIndex);
        settings.Set("MouseButton", ButtonBox.SelectedIndex);
        settings.Set("ClickType", ClickTypeBox.SelectedIndex);
        settings.Set("ClickHoldMs", Dec(ClickHoldMs));
        settings.Set("FixedPosition", PositionFixed.IsChecked == true);
        settings.Set("X", Dec(PositionX));
        settings.Set("Y", Dec(PositionY));
        settings.Set("DragButton", DragButtonBox.SelectedIndex);
        settings.Set("DragFromX", Dec(DragFromX));
        settings.Set("DragFromY", Dec(DragFromY));
        settings.Set("DragToX", Dec(DragToX));
        settings.Set("DragToY", Dec(DragToY));
        settings.Set("DragDurationMs", Dec(DragDuration));
        settings.Set("Key", chosenKey);
        settings.Set("Ctrl", ModCtrl.IsChecked == true);
        settings.Set("Shift", ModShift.IsChecked == true);
        settings.Set("Alt", ModAlt.IsChecked == true);
        settings.Set("Meta", ModMeta.IsChecked == true);
        settings.Set("HoldMs", Dec(HoldMs));
        settings.Set("Hours", Dec(Hours));
        settings.Set("Minutes", Dec(Minutes));
        settings.Set("Seconds", Dec(Seconds));
        settings.Set("Milliseconds", Dec(Millis));
        settings.Set("JitterMs", Dec(Jitter));
        settings.Set("RepeatLimited", RepeatLimited.IsChecked == true);
        settings.Set("RepeatCount", Dec(RepeatCount));
        settings.Set("Hotkey", HotkeyBox.SelectedIndex);
        settings.Set("TopMost", TopMostBox.IsChecked == true);
        settings.Set("LagCheck", LagCheckBox.IsChecked == true);
        settings.Set("HumanLike", HumanLikeBox.IsChecked == true);
        settings.Set("LiveChecks", LiveChecksBox.IsChecked == true);
        settings.Set("LagNotify", LagNotifyBox.IsChecked == true);
        settings.Set("PickSeconds", ScreenPicker.Seconds);
        settings.Set("PickOnClick", ScreenPicker.PickOnClick);
        settings.Set("StartDelaySeconds", Dec(StartDelayBox));
        settings.Set("ResumeDelaySeconds", Dec(ResumeDelayBox));
        settings.Save();
    }

    protected override void OnClosed(EventArgs e)
    {
        countdownTimer.Stop();
        recordCountdownTimer.Stop();
        trayHideTimer.Stop();
        uiTimer.Stop();
        foreach (var slot in bindings) { slot.Session.Stop(); slot.Hotkey.Dispose(); }
        mainRun.Stop();
        overlay?.Close();
        notifier.Dispose();
        recorder.Dispose();
        SaveSettings();
        SaveCurrentMacro();
        hotkeys.Dispose();
        backend.Dispose();
        base.OnClosed(e);
    }
}
