# Auto Clicker

A small, portable auto clicker and key presser for **Windows, macOS and Linux**. One app, nothing to install: download the file for your computer and open it.

- **Mouse clicks**: left, right or middle button, single or double click, at the cursor or at a fixed spot (use **Pick** to grab a spot). Each click holds the button down for the time you type, from 0 to 1000 ms (20 by default; 0 lets go at once). The **?** next to the hold explains which apps and games register short clicks. Macro click lines have the same box, and can also click wherever the mouse happens to be.
- **Mouse drags**: hold a button down and glide from one point to another over a set time.
- **Key presses**: any key, optionally with Ctrl, Shift, Alt/Option or Win/Cmd/Super, and a set hold time. Shift, Ctrl, Alt and Win work on their own too: tap one in the key box.
- **Macros**: record what you do and replay it, or build one by hand from clicks, drags, key presses, mouse-wheel scrolls, mouse moves (to a spot, or by an amount to turn a first-person game camera) and waits, with **If / Else if / Else**, **While** and **For** blocks, **Go to line**, **Stop**, **Functions** (one saved macro run inside another, with **parameters**) and background **triggers**. Ifs and Whiles test the screen for a color, a pattern of colors or an image, combined with **and**, **or** and **not**. Saved macros are listed in the app, and any of them can be downloaded as a `.json` file or imported from one.
- **Timing**: an interval from 1 ms up to 24 hours, optional random variation (±ms), and either repeat until stopped or a set number of times.
- **Global hotkey**: F6 by default (F1–F12, or a lone Shift, Ctrl or Alt on Windows) starts and stops it from any window.
- **Key bindings**: save a setup (clicks, drags, key presses or a macro, with its timing) under a name and its own key or combination, like F7 or Ctrl+1; that key starts and stops it from any window. Turn on **Run alongside others** for bindings that may run at the same time; when two runs both need the mouse they take turns, so a click never lands in the middle of another run's click or drag. Bindings are kept in `bindings.json` next to the settings file.
- **Lag protection**: with **Slow down when lagging** on (the default), it watches for your computer or the app you're automating falling behind, including a game or web page that stops redrawing under the cursor because it can't keep up with the clicks, halves the speed (quarters it when the app freezes outright) and keeps slowing while the lag lasts, never below a quarter of the set speed, so a run never stalls; then eases back one step every 3 seconds without lag, waiting 30 seconds before retrying the speed that caused it. It also watches the screen for a moment before the first click to learn what normal looks like. A system notification tells you when it slows down and when it's back to normal; turn off **Notify me when it slows down** to keep it quiet.
- **Human-like input** (under **Timing & options**): makes input look less machine-perfect while doing the same thing. Times vary a little and unevenly, never the same twice in a row; clicks land a pixel or two off the exact spot (still inside what a screen check found); and the cursor glides to each spot in a slight curve instead of jumping. It's meant to keep the changes small. It can't hide that the input comes from a program: anti-cheat that checks how input reaches the system can still tell, and automating a game may break its rules, so it's no guarantee against bans.
- Settings are remembered between runs.
- **What's new** under Options lists every version's changes (also in [CHANGELOG.md](CHANGELOG.md)); it opens by itself once after an in-app update.

## Download

Get the file for your machine from the [latest release](https://github.com/Swiftblado/autoclicker/releases/latest):

| Your computer | Download |
| --- | --- |
| Windows 10/11 | `AutoClicker-windows-x64.exe` |
| Mac with Apple silicon (M1 and newer) | `AutoClicker-macos-arm64.zip` |
| Mac with an Intel processor | `AutoClicker-macos-x64.zip` |
| Linux (X11 session) | `AutoClicker-linux-x64.tar.gz` |

### First run

- **Windows** — SmartScreen warns about unsigned apps. Click **More info → Run anyway**.
- **macOS** — unzip and drag the app to Applications, then open it. It isn't notarized by Apple, so the first time macOS refuses: go to **System Settings → Privacy & Security**, scroll down and click **Open Anyway** next to Auto Clicker (on macOS 14 and older, right-clicking the app and choosing **Open** also works). macOS then needs Accessibility permission: **System Settings → Privacy & Security → Accessibility**, switch Auto Clicker on. No app can send clicks or keys without that permission; Auto Clicker shows a banner until it's granted. If the switch already looks on but the banner stays, press **Fix permission** in the banner: an older copy of the app held that switch, and this clears it so you can switch on this one.
- **Linux** — unpack, then either run `./install.sh` (adds it to your applications menu) or run `./AutoClicker` directly. Needs an **Xorg** session and `libX11`/`libXtst` (installed by default on most desktops).

## Usage

1. Choose what to automate next to **Automate** and set it up on the **Setup** tab.
2. Set the interval on the **Timing & options** tab.
3. Hover over your target (or switch to the target window) and press **F6**. Press **F6** again to stop.

Clicking **Start** instead waits a few seconds first (3 by default; set **Start delay** under **Options**, 0 to start at once), so you can switch to the target window before it begins. **Pause** holds the run between steps, never halfway through a click or key press, and **Resume** carries on after the **Resume delay** (0 seconds by default). Hover over any control for a short explanation of what it does.

### Macros

Pick **Macro** from the dropdown, then either:

- **Record**: press **Record**, wait for the 2-second countdown, do the thing, then press **F6** to finish. What you did is added to the list as steps. The key you use to stop isn't recorded.
- **Build by hand**: choose a line type under **Add**, fill in the details (**Pick** grabs a screen position after a countdown) and press **Add**. The new line goes below the selected one (or at the end). **Double-click** a line to edit it: it turns green, and whatever you change in the editor applies to it straight away; select another line (or empty space in the list) to finish. **Drag** lines to move them: Shift- or Ctrl-click to pick several, and they move together in order, with a blue line showing where they'll land (**Up** and **Down** work too). **Replace** puts the editor's settings in place of the one selected line (it's hidden while a line is being edited). **Delete** removes every selected line. Click, drag, key and wait lines have a **±** box: each time the line runs, its time is up to that much shorter or longer, at random. After a delete, the line above it is selected. **Undo** and **Redo** (Ctrl+Z and Ctrl+Y) take back any change to the lines, up to 100 of them, including Clear, recording and loading a saved macro.

**Picking a spot on the screen** works the same everywhere (**Pick**, **Dropper**, **Pick & add**, **Drag area…**, **Capture from screen…**). The app's windows get out of the way, and a countdown next to the mouse shows the time left. When it runs out, the spot under the mouse is taken (a drag-a-box that hasn't been started is cancelled). **Time to pick a spot** under **Options** sets the time, from 1 to 60 seconds (3 by default). Turn on **A click picks right away** to pick with a left click instead of waiting. That click is held back from whatever is under the mouse. On Windows, an invisible pane covers the screen while you pick, so the app underneath never sees the mouse: no hover effect changes what you pick, and that app keeps the keyboard.

Recording keeps the shape of what you did rather than a literal trace: a press and release in one spot becomes a click, a press and release apart becomes a drag in a straight line between them, a key with modifiers held becomes one step, and the pauses in between become waits. Cursor movements on their own aren't recorded, since every click and drag carries its own coordinates.

**Save…** asks for a name and keeps the macro under **Saved macros**. There, **Load** opens one (it asks first if the macro being edited isn't saved), **Rename…** and **Delete** do what they say, **Download…** saves a copy as a `.json` file anywhere you like, and **Import…** adds macro files to the list. Saved macros live in `Macros` next to the settings file. The macro being edited is remembered between runs, and the **Repeat the macro** section controls how often the whole thing replays.

#### If, While, For and Go to

Lines inside a block are indented, with a guide line per level, and blocks can go inside each other.

- **If** runs the lines up to its **End if** only when its condition is true. **Else if** (tried when everything above it in the If was false) and **Else** (when nothing above was true) go inside an If, below its lines.
- **While** repeats the lines up to **End while** for as long as its condition is true. It checks the condition every so often (100 ms by default; 0 checks nonstop, and anything under 10 ms shows a warning about CPU use) and stops looping after a time limit (60 s by default; 0 means no limit), after which the macro carries on below **End while**. A round never starts sooner than the check time after the last one began. Three toggles choose when the condition is looked at ("found" means it stopped being true):
  - **Stop when found**: looked at while the lines run; the loop stops on the spot, letting go of a held key or drag and stopping a function running inside it.
  - **Finish loop when found** (the default): looked at while the lines run; the round in progress finishes and the loop ends without going round again.
  - **Only check after every round**: looked at only at End while, as loops did before 3.4.
- **For** repeats the lines up to **End for** a number of **times**, or for a number of **seconds**. When the time is up, the round in progress finishes first.
- **Go to line** carries on from another line. Jumping out of a loop ends it, and jumping into a block runs its lines as if its condition were true. Line numbers in Go to lines follow along when lines are moved, added or deleted.
- **Scroll** turns the mouse wheel up, down, left or right by a number of notches, at a spot or wherever the mouse is.
- **Move mouse** either moves the mouse **by an amount** (so many steps right and down; negative is left and up), as real mouse movement, at once or spread over a number of milliseconds, or puts the cursor **on a spot**. First-person game cameras turn only for real movement, so "by an amount" is the one that turns a game's view; games that read the mouse directly get exactly the steps asked for, while the cursor on the desktop moves further or less depending on the pointer speed setting.
- **Stop macro** ends the whole run, like pressing Stop.
- **Function** runs all the lines of a saved macro at that point, then carries on with the next line. Choose **Function** in the Add box, press **Functions ▾** and pick one of your saved macros. The macro is read from the saved list each time a run starts, so saving a change to it updates every macro that uses it. A Stop inside it ends the whole run. A function that ends up running itself, or one that's no longer saved, is reported above the list and the macro won't start. If the saved macro has parameters, its Function line shows a box for each: type a value, leave it empty for the parameter's default, or type `{name}` to pass on a parameter of the macro the line is in.

**Duplicate** (Ctrl+D), **Copy** (Ctrl+C) and **Paste** (Ctrl+V) under the list work on the selected lines, screen checks included; an If, While or For brings its whole block. Copied lines go on the clipboard, so they can be pasted into another macro. In the condition window each check has **Duplicate** and **Copy**, and **Paste check** adds a copied one; every screen check window has **Copy** and **Paste** too.

#### Parameters and triggers

**Parameters…** gives the macro values another macro can set when it runs it as a function: a number (a time, a position, a size), a color or a key, each with a default. Below them, tie any setting of a line or of a screen check inside it (a key line's key, a hold time, a check's color or area, a measure's limits, and so on) to a parameter. Triggers' lines can be tied too. Run on its own, the macro uses the defaults.

**Triggers…** adds triggers that go off by themselves while the macro runs: **when something shows up on screen** (a condition, looked at every so often; it goes off once each time the condition turns true) or **every so often**. Each trigger has its own lines, of any kind: select it and press **Edit its lines…**, and the main list shows its lines to add and change like the macro's own (a Function line runs a saved macro), until you press **Back to the macro**. Its lines can use the macro's parameters. Each trigger also has one of three choices for when it goes off:

- **Trigger after the run ends**: the macro carries on, and once the whole run has ended by itself (its passes done, or a Stop line) the trigger's lines run once. Not when you stop the run yourself.
- **Trigger and resume the run**: the macro stops at once, whatever it's doing (a Wait, a held key or drag, a function), and the trigger's lines run. Then the macro carries on exactly where it was: a Wait finishes the time it had left, a function carries on from its line. A held key or button is let go and not pressed again.
- **Trigger and restart the run**: the macro stops at once in the same way, the trigger's lines run, then the macro starts this pass over from its first line. The pass count carries on.

A Stop line among a trigger's lines ends the whole run. Triggers don't go off while paused, and only the macro you start runs its triggers.

Adding an If, While or For adds its End line too and selects it, so the next lines you add go inside. **Delete** on an If, While or For (or its End line) removes the block's frame (its Else if, Else and End lines too) and keeps the lines inside. Double-click an If, Else if or While to change its condition, or any other line to edit it in place. A macro whose blocks don't match up says what's wrong above the list and won't start.

#### Conditions and screen checks

Adding an If, Else if or While opens its condition window. Press **+ Screen check…** to add each check; every check says found or not found, and ticking **not** turns one around. Between each check and the one above it, choose **and** (both must be true) or **or** (either is enough). As usual, "and" goes first: A or B and C means A or (B and C), and the preview at the top shows the brackets. For anything else, like (A or B) and C, **+ Group** makes brackets of its own. The condition can't be saved until it has at least one check. **Test now** works the whole condition out against the screen right away.

#### Clicking where a check finds something

A **Click** can go **at a screen check** instead of a fixed spot, and so can either end of a **Drag**. Press **Screen check…** to set it up: what to look for and where, as above, plus **Click at**:

- **Its exact center**: the middle of what's found. For one color that's the middle of the patch of that color it finds; for several colors, the middle of the box around them; for an image, the middle of the image.
- **Its center, moved by pixels**: + X goes right, + Y goes up.
- **Its center, moved by a share of its size**: X 100% is its right edge and -100% its left edge; Y 100% is its top edge and -100% its bottom edge.

The check looks right before the line runs. If it finds nothing, the line is skipped. That's why the app suggests putting such a line inside an If or While that checks the same thing, so it only runs when the target is there.

Each screen check has these settings:

- **Look for**:
  - **A color**: type a hex code (`#FF8800`), choose one on the color wheel, or use **Dropper**: hover over any pixel and its color is taken after 3 seconds, along with its position.
  - **Several colors**: a list of points, each with its own color, all of which must match. **Pick & add** takes a point and its color from under the cursor. "Exactly at these points" checks each one where it is. "As a pattern" keeps the spacing between the points and finds that arrangement anywhere in an area or on the screen. The first point counts as where it was found.
  - **An image**: **Capture from screen…** dims the screen so you can drag a box around what to look for, or **Load PNG…** opens a picture (transparent parts don't have to match). The image is saved inside the macro file.
- **Where**: one point (colors only), an area (drag it out with **Drag area…** or type it in), or anywhere on screen. Smaller areas are faster.
- **Solid patch** (a color searched for in an area or on screen): only a solid square of the color at least this many pixels wide counts. Leave it at 1 to match any single pixel; 3 to 5 ignores the stray pixels where other colors blend at the edges of things, which matters when looking for a player or object in a game.
- **Tolerance** (colors): how far each of red, green and blue may be off, 0–255 (default 10; 0 means exact).
- **Match at least N%** (images): how alike the place found must look to the image, 100% being identical. Likeness is judged on the whole picture, so a change in brightness or contrast barely counts, while a different picture scores low. 85 to 95% suits most things (90% by default).
- **Also require** (checks that search an area or the screen): what's found must also be at least, at most, or between so many pixels **wide** or **tall**, or have its middle that far **across** (+ right) or **up/down** (+ up) from the middle of the area. For one color, the biggest patch of it is measured. This tells near from far (things look bigger close up) and left from right.

**Test now** in the check's window runs it right away and tells you where it was found, how long the search took, how alike the best match of an image was, and what was measured.

**Show screen checks on screen while running** (under Timing & options) draws a box where each check of a running macro looks, and what it found there: green when it counts as found, red when not, with the likeness or measurement next to it. Screen checks don't see these boxes, and clicks go straight through them (Windows only). While anything runs, the app's own windows are left out of what screen checks see (on Windows), so a check finds its target even under the Auto Clicker window; and when a click or drag would land on an Auto Clicker window, the app's windows step off the screen for that moment so it reaches what's underneath. macOS needs the Screen Recording permission for checks. On Linux they need X11.

### Key bindings

1. Set something up as usual (any mode, plus its timing).
2. Under **Key bindings**, type a name, click the key box and press the key or combination that should start it (for example **F7** or **Ctrl+1**), and press **Add current setup**.
3. From any window, press that key to start it and again to stop it. **Stop** in the app stops everything that's running.

A binding with **Run alongside others** off stops whatever else is running when you start it, so only it runs. With it on, it starts next to whatever is already going. **Load into window** puts a binding's setup back into the window so you can change it; **Replace** saves the window's setup, name, key and option over the selected binding.

Under **Does**, a key can also control the run started from the window instead of starting a setup of its own:

- **Pause / resume**: the same as the **Pause** button. Resuming waits for the **Resume delay**.
- **Step one line**: while the macro is paused, runs exactly one line, then holds again. It does nothing while the macro is running.
- **Go to** line N: makes the macro carry on from that line, cutting short a Wait or While in progress. While paused, it moves there and stays paused. When nothing is running, it starts the macro from that line straight away.

While paused, the line it's held at is selected in the list. Pausing also holds Waits and the time limits of While and For loops, so they carry on where they left off.

### Updating

The app checks GitHub for a newer release when it opens. If there is one, a slim bar above the tabs says **v… is ready** (✕ hides it until next launch) and the button under **Timing & options** reads **Update to v…**; press **Update now** or that button, confirm, and Auto Clicker downloads the new version for your system, swaps it in and restarts. Settings and macros are kept. On macOS this works even when the app was opened straight from Downloads (the update goes where the app really is), and if that folder can't be written to, the new version goes in Applications. Only if nothing can be written anywhere does it open the download page instead.

On macOS, the Accessibility permission is tied to the app's signature. Releases are signed with the project's own certificate, so updates keep the permission; if a banner still asks for it (for example on the first update from an older version), press **Fix permission** in the banner and switch Auto Clicker on in the list that opens.

Builds you make yourself are marked "development build" and don't update.

## Platform notes

- **Wayland (Linux):** Wayland deliberately stops apps from sending input to other apps, and there's no portal for it yet, so Auto Clicker needs an Xorg session. Pick "Ubuntu on Xorg" (or your desktop's X11 option) at the login screen. The app says so on screen if it detects Wayland.
- **Elevated windows (Windows):** Windows blocks non-admin apps from sending input into programs running as administrator. Right-click the `.exe` and choose **Run as administrator** to automate those.
- **Hotkey conflicts:** if another app already owns the hotkey, the app says so in the status line; pick a different F-key in **Options**. A key binding whose key is taken is listed with a warning; select it, set another key and press **Replace**.
- **Recording permissions:** watching input is a separate privilege from sending it. macOS covers both with the Accessibility permission above. Linux recording needs the X server's RECORD extension, which most distributions ship enabled.
- **Lag protection on macOS:** to see whether the app under the cursor is still redrawing, Auto Clicker looks at a small patch of the screen there, which macOS treats as screen recording. The first time it asks; allow Auto Clicker under **System Settings → Privacy & Security → Screen Recording** and reopen it. Without that it still slows down for the other kinds of lag. Nothing is saved or sent anywhere.

## Build from source

Needs the [.NET 10 SDK](https://dotnet.microsoft.com/download). The UI is [Avalonia](https://avaloniaui.net/), so the same code builds for all three systems.

```powershell
.\build.ps1                      # this machine
.\build.ps1 -Runtime linux-x64   # or osx-arm64, osx-x64, win-arm64...
```

```bash
dotnet publish src/AutoClicker/AutoClicker.csproj -c Release -r linux-x64 \
  --self-contained true -p:PublishSingleFile=true -o dist/linux-x64
```

`tools/make-icons.ps1` regenerates the icon files (Windows `.ico`, macOS `.iconset`, PNGs). Every push builds on real Windows, macOS and Linux runners via [GitHub Actions](.github/workflows/build.yml); pushing a `v*` tag publishes a release with all four downloads attached.

## How it's put together

```
src/AutoClicker/
  Core/      Runner.cs (timing loop), Settings.cs, InputActions.cs,
             Macro.cs + MacroStep.cs + MacroAction.cs (macros),
             MacroBlocks.cs + Condition.cs (If/While/For, and/or/not),
             MacroLibrary.cs (saved macros), MacroUpgrade.cs (pre-3.0 macros),
             ScreenCheck.cs + ImageTemplate.cs (color/image checks)
             LagGovernor.cs + LagMonitor.cs (slowing down for lag),
             RunSetup.cs + RunSession.cs (one run each), KeyBinding.cs,
             RunControl.cs (pause, step and go to line)
  Input/     one backend per OS, behind IInputBackend:
             Windows SendInput · macOS CGEvent · Linux XTest;
             ScreenProbe.cs watches the screen under the cursor for lag;
             ScreenCapture.cs grabs pixels for check steps
  Hotkeys/   global hotkey per OS:
             RegisterHotKey · Carbon RegisterEventHotKey · X11 XGrabKey
  Recording/ input capture per OS, behind IInputRecorder:
             Windows hooks · macOS CGEventTap · Linux XRecord,
             plus RecordingCompressor.cs (raw events -> steps)
  Notifications/ system notifications per OS:
             Windows tray balloon · macOS osascript · Linux notify-send
  Updates/   Updater.cs (download + swap per OS), AppVersion.cs
  Views/     MainWindow.axaml — the whole UI
packaging/   macOS .app bundling, Linux .desktop + installer, icons
```

## Status

On Windows, clicks, drags, key presses and macro playback are tested: the right events arrive, at the right places, at the interval set. The step-building logic that turns a recording into steps is covered by tests too.

Two things are **not** verified, so treat them as first drafts:

- **Recording real input.** The capture path can only be exercised by a person actually using the mouse and keyboard, which a test can't fake — synthetic input is deliberately ignored so playback never records itself.
- **The macOS and Linux builds** compile and start on real runners in CI, but nobody has used their UIs.

Please [open an issue](https://github.com/Swiftblado/autoclicker/issues) if something misbehaves.
