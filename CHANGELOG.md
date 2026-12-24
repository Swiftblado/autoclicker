# Changelog

## v3.8.0 (December 24, 2026)

- Changed: triggers set to **Trigger and resume the run** or **Trigger and restart the run** now interrupt the macro at once, instead of waiting for the line it's on to finish. A Wait, a While waiting for its next look, a held key or drag, and a function partway through all stop right there while the trigger's lines run. With resume, the macro then carries on exactly where it was. A Wait finishes only the time it had left, a function carries on from its line, and loop timers don't count the trigger's time. A held key or mouse button is let go when the trigger goes off and isn't pressed again. With restart, the macro leaves any function or loop and starts the pass over from its first line.
- Changed: the three trigger choices are now named **Trigger after the run ends**, **Trigger and resume the run** and **Trigger and restart the run**.

## v3.7.0 (December 20, 2026)

- New: **triggers run their own lines**. A trigger is no longer limited to one saved macro: select it in **Triggers…** and press **Edit its lines…**, and the main list shows its lines to build like a macro's, with any kind of line (clicks, keys, waits, If and While blocks, functions and more). **Back to the macro** shows the macro's own lines again. Trigger lines can use the macro's parameters, and they move with the macro's window.
- New: each trigger has one of three choices for when it goes off. **Do the trigger after the run ends** lets the macro carry on and runs the trigger's lines once when the whole run ends by itself (not when you stop it). **Do the trigger and resume the run** works as triggers did before. **Do the trigger and restart the run** runs the trigger's lines, then starts the pass over from its first line.
- Existing triggers keep working: the saved macro each one ran becomes its one Function line, set to resume the run. Macros saved with this version don't open in older versions.

## v3.6.0 (December 20, 2026)

- New: **Window…** makes a macro for one window. Pick the window and give the text its title has, like "Roblox". When the macro runs, it finds the window nearest the front with that title and brings it to the front. Then it moves every click, area and point to where the window is now. If the window is bigger or smaller than when the macro was made, positions and sizes grow or shrink with its height, from its middle, the way a game's view does. A moved or resized game window no longer needs new positions or parameters: click into the window you want, then start the macro. Picking the window again somewhere else can move the macro's positions along with it. If no such window is open, the run stops and says so. Finding windows works on Windows only.

## v3.5.1 (December 19, 2026)

- Fixed: some buttons in games ignored the app's clicks even when the click landed right on them, such as Roblox's "Go To Portal" button. These games only notice the mouse being somewhere when it moves the way a real mouse does, and ignored the cursor being put in place, so the button never counted as hovered and ignored the click, however long the mouse rested on it. Every cursor move now ends with a one-pixel step aside and back as real mouse movement, so the game sees where the mouse really is (on Windows).

## v3.5.0 (December 19, 2026)

- New: **Move mouse** lines. **By an amount** moves the mouse so many steps right and down (negative is left and up) as real mouse movement, all at once or spread over a time you set. First-person game cameras, such as Roblox's, ignore the cursor being put somewhere and turn only for movement like this, so a macro can now turn a game camera by an exact amount. **To a spot** puts the cursor on a spot, as before.
- Faster screen checks: all the checks in one condition, and an If with its Else ifs, now look at the screen once between them instead of once each, and a color's biggest patch is worked out once per look however many checks measure it. Conditions with several checks in a While loop react noticeably sooner.

## v3.4.0 (December 18, 2026)

- New: **While loops can watch while they run.** Each While has three toggles. **Stop when found** stops the loop the moment its condition stops being true, letting go of a held key or drag and stopping a function running inside. **Finish loop when found** (the default) finishes the round in progress and ends the loop. **Only check after every round** works as loops did before. Existing loops switch to Finish loop when found, and their rounds keep their old pace.
- Changed: **images are found by how alike they look**. Instead of a tolerance per pixel, an image check has **Match at least N%** (90% by default). A small change in brightness or contrast no longer stops a match, and a different picture scores low. **Test now** shows how alike the best match was. Image checks in existing macros get 90%.
- New: **Also require** a size or position. A check that searches an area can also require what it finds to be so many pixels wide or tall, or to have its middle so far left, right, up or down of the area's middle (for a color, its biggest patch is measured). This tells near from far and left from right in one check.
- New: **parameters**. **Parameters…** gives a macro numbers, colors or keys that another macro can set when it runs it as a function, and ties them to settings of its lines and screen checks. Function lines show a box for each parameter, and `{name}` passes on one of the calling macro's own.
- New: **triggers**. **Triggers…** runs saved macros in the background while a macro runs: when something shows up on screen, or every so often. The macro waits between lines while a trigger runs.
- New: **Scroll** lines turn the mouse wheel up, down, left or right.
- New: **Duplicate**, **Copy** and **Paste** for lines (Ctrl+D, Ctrl+C, Ctrl+V), screen checks included, and for single screen checks in the condition and screen check windows. An If, While or For brings its whole block.
- New: **Show screen checks on screen while running** (Timing & options) draws where each check looks and what it found, green or red, with likeness and measurements. Screen checks don't see it, and clicks go through it (Windows only).

## v3.3.0 (December 17, 2026)

- New: **Function** lines. Choose Function in the Add box, press **Functions ▾** and pick a saved macro: its lines run at that point, then the macro carries on. Saving a change to that macro updates every macro that uses it. A Stop inside a function ends the whole run, and a function that would end up running itself is caught before the macro starts.
- New: a color searched for in an area or on screen can require a **solid patch** of it, say 4 pixels wide. Stray pixels where colors blend at the edges of things no longer count, so a check for one player's clothes in a game isn't fooled by a few pixels of a similar color on another player.

## v3.2.4 (December 3, 2026)

- Fixed (macOS): the app could say Accessibility was off while it was switched on in System Settings. macOS ties that permission to the app's signature, and every version used to be signed differently, so the switch you'd turned on belonged to an older copy, and switching it off and on didn't help. The banner's new **Fix permission** button clears the old entry, has macOS ask again for this copy, and opens the list so you can switch it on. Releases are now meant to be signed with one fixed certificate of the project's own, so later updates keep the permission.
- Fixed (macOS): updating sent you to the GitHub page when the app had been opened straight from Downloads (macOS runs such apps from a hidden, read-only copy). The update now goes where the app really is, or into Applications if that folder can't be written to, and restarts as usual.

## v3.2.3 (December 1, 2026)

- Fixed: picking a spot, a color (Dropper) or an image (Capture from screen…) let the mouse reach the app underneath, so its hover effects (a button lighting up, a tooltip) could change what was picked. Now an invisible pane covers the screen while you pick: the app underneath sees no hover and no clicks, and keeps the keyboard. The color or image is taken while the pane is still there, so it shows the screen exactly as it was (on Windows).
- Fixed: pressing Test now several times in a row could throw its window to the top-left corner of the screen. Test now no longer moves any windows: they stay put and are only left out of the picture (on Windows), and the button waits until one test is done before taking another.

## v3.2.2 (November 30, 2026)

- Fixed: clicks and drags did nothing in games such as Roblox. The cursor was put in place without real mouse movement, which games that follow the mouse through raw input never see, so they still thought the mouse was where it was before and ignored the click. The cursor now moves as real mouse movement (on Windows). This is why clicks aimed at an image "couldn't find" it: the image was found, but the game ignored the click.
- Fixed: double-clicking empty space in the macro list while editing a line closed the app. It now just finishes the edit.
- When a newer version is out, a slim bar above the tabs says so, with "Update now" and ✕ to hide it until the app is opened again.

## v3.2.1 (November 30, 2026)

- Fixed: a click aimed at an image (or any screen check) under the Auto Clicker window did nothing during a run, while Test now found it. The window hid the target for the run's first look, and the click then landed on the Auto Clicker window. Now screen checks see past the app's windows from the very first look, and when a click or drag would land on an Auto Clicker window, the app's windows step off the screen for that moment and come straight back (on Windows).
- Fixed: starting a short run again and again (Repeat 1, say) could leave the app saying "Running · 0" with Start greyed out, after the run had already finished. Every start is now noticed, however quickly the run ends.
- The Replace button is back in the macro editor: it puts the editor's settings in place of the selected line. It's hidden while a line is being edited (green), since those changes apply straight away.

## v3.2.0 (November 29, 2026)

- Fixed: "Slow down when lagging" could stop a macro outright. During long lag it kept halving the speed every second, until the next pass was half an hour away. It now never goes below a quarter of the set speed, so a run keeps going and speeds back up when the lag clears.
- Fixed: while anything runs, the app's windows are left out of what screen checks see (on Windows), so a check finds its target even when an Auto Clicker window, or a window that's always on top, covers it.
- Full and half clicks are gone. Every click holds the button down for a typed time, 0 to 1000 ms (20 ms by default), like key presses. Old settings carry over: a half click becomes 0 ms.
- Click, drag, key and wait lines in a macro have a "±" box: each time the line runs, its time is up to that much shorter or longer, at random.
- Double-click a macro line to edit it in place: it turns green and takes every change in the editor straight away. Select another line to finish. The Replace button is gone (key bindings keep theirs).
- Drag macro lines to move them. Shift- or Ctrl-click picks several, which move together in order. A blue line shows where they'll land, Go to lines keep pointing at the same lines, and Undo puts them back. Up, Down and Delete work on all the selected lines.
- Click lines can click wherever the mouse is.
- Shift, Ctrl, Alt and Win on their own can be pressed by key presses and macro key lines, and on Windows used as the start/stop key or a binding's key (by tapping them alone).
- New option "Human-like input": times vary slightly and unevenly, clicks land a pixel or two off the exact spot (still inside what a screen check found), and the cursor glides to each spot on a gentle curve. It keeps changes to the run small, but it can't hide that input comes from a program.
- The window is much smaller: one column with Setup, Timing & options and Key bindings tabs, with Start, Pause, Stop and the status always at the bottom.
## v3.1.0 (November 21, 2026)

- Fixed: a macro waiting in a While loop (or a long Wait) no longer sets off lag protection. While a macro only waits, looks at the screen or is paused, it sends nothing, so that time isn't judged as lag, and a slow-down only stretches the time a pass spends clicking and typing.
- In the condition window, each screen check has its own "and" / "or" switch with the check above it. "and" goes first, as usual, and the preview shows the brackets. Groups are still there for the rare condition that needs them. Conditions from 3.0 keep their meaning.
- Adding an If, Else if or While no longer opens a screen check by itself; press "+ Screen check…" when you're ready. A condition can't be saved without at least one check.
- Clicks and drags can aim at a screen check: they click where it finds its target, at its exact center, the center moved by pixels, or the center moved by a share of its size (100% is the right or top edge, -100% the left or bottom edge). If it finds nothing, the line is skipped, and the app suggests putting such lines inside an If or While.
- Undo and Redo in the Macro tab, also as Ctrl+Z and Ctrl+Y, for every change to the lines.
- After deleting a line, the line above it is selected.
- Double-click any line to load it into the editor, not just For and Go to.
- New option "Start delay": how long Start waits before the first click or key, 0 to 60 seconds (3 by default).
- Pause and Resume: a new button, and key bindings can now pause or resume the window's run, step one line of a paused macro, or make the macro go to a line (starting it from there if it isn't running). New option "Resume delay" sets how long Resume waits before carrying on (0 by default). Pausing holds Waits and loop time limits too.
- Every control explains itself when you hover over it.

## v3.0.0 (November 20, 2026)

- Macros get control flow: If / Else if / Else, While and For blocks, plus Go to line and Stop macro. Lines inside a block are indented, and blocks can go inside each other.
- If and While test a condition made of screen checks, combined with and, or and not, in groups that can go inside each other, like (A and not B) or C. Test now works out the whole condition right away.
- Screen checks now only say found or not found; what happens next is up to the If or While around them. Macros from before 3.0 are converted when opened: "wait until it appears" becomes a While, "go to step" becomes Go to line, and "click on it" becomes a click at the same spot. Checks that searched an area or the whole screen can't click where they found something anymore, so those clicks are left out (the app says so when it opens such a macro).
- While loops check their condition every 100 ms by default (0 checks nonstop; under 10 ms shows a warning about CPU use) and stop after 60 seconds by default (0 means no limit), then the macro carries on after the loop.
- For loops run a number of times or a number of seconds; a timed loop always finishes the round in progress.
- New lines go below the selected line instead of at the end. Adding an If, While or For adds its End line too. Deleting a block's first or End line removes the block's frame and keeps the lines inside.
- Saved macros: Save… keeps the macro under a name in a list in the Macro tab, where it can be loaded, renamed, deleted, downloaded as a .json file, or imported from one. Macros saved in the Macros folder by earlier versions show up in the list.
- A new dark look with a blue accent, rounder controls and cards, and a cleaner header.

## v2.7.1 (November 16, 2026)

- Fixed: Dropper and Pick & add could take the color of the Auto Clicker window itself instead of what was under it. The color is now read while the windows are still hidden.
- On Windows, the app's windows are also left out of screen captures while picking, so no dropper can ever see them.

## v2.7.0 (November 15, 2026)

- Every way of picking something on the screen now hides the app's windows while you pick: Pick, Dropper, Pick & add, Drag area and Capture from screen.
- A countdown next to the mouse shows how much time is left to pick.
- New option "Time to pick a spot": 1 to 60 seconds, 3 by default.
- New option "A click picks right away", off by default: a left click picks at once instead of waiting for the countdown, and that click doesn't reach whatever is under the mouse.
- Drag-a-box picking now has the same time limit: if you haven't started a box when time runs out, it cancels. A box you're dragging is never cut off.

## v2.6.1 (November 15, 2026)

- In a screen check, Dropper, Pick and Pick & add now hide the app's windows during the countdown, so they're never in the way of what you're picking.
- Only the main window can be minimized. The screen check, What's new and update windows can't, so they can't get lost behind it.

## v2.6.0 (November 15, 2026)

- New macro step: Check screen. It looks for something on screen and decides what the macro does next.
- Look for a color: type a hex code, choose it on a color wheel, or use the Dropper to take the color (and position) of any pixel on screen.
- Look for several colors at once: each point has its own color and all must match, either exactly where they are or as a pattern found anywhere in an area.
- Look for an image: drag a box over the screen to capture it, or load a PNG. Transparent parts of a PNG are ignored, and small differences like a blinking cursor still match.
- Look at one point, inside an area, or anywhere on screen, with an adjustable color tolerance.
- Check once, or wait until it appears, with an optional time limit.
- When found, optionally click on it, then continue, go to another step, or stop the macro. Choose separately what happens when it isn't found. Going back to an earlier step makes a loop.
- Test now shows straight away whether a check finds its target, where, and how long the search took.
- macOS needs the Screen Recording permission for screen checks.

## v2.5.0 (October 30, 2026)

- Key bindings: save the current setup (clicks, drags, key presses or a macro, with its timing) under a name and give it its own key or key combination, like F7 or Ctrl+1. Pressing that key from any window starts or stops it.
- Each binding can be allowed to run alongside others, so two patterns can run at the same time. When they both need the mouse, they take turns, so one click is never cut in half by another.
- New option: "Notify me when it slows down". Turn it off to stop the slow-down and back-to-full-speed notifications; lag protection keeps working either way.
- A "What's new" button shows this list, and it opens by itself once after an in-app update.

## v2.4.0 (October 28, 2026)

- Custom click hold: besides 20, 35 and 50 ms, "Custom…" takes any hold from 0 to 1000 ms. A hold under 17 ms (one frame at 60 fps) counts as a half click.
- A "?" button next to the hold explains which apps and games register short clicks.
- Lag protection now watches the screen under the cursor too, so it catches a game or web page that stops keeping up even while the browser itself still responds instantly.
- When the app freezes outright, it slows to a quarter speed instead of half.
- After lag, it waits 30 seconds before retrying the speed that caused it, so it doesn't bounce in and out of lag.
- A short warm-up before the first click learns what the screen normally looks like.
- macOS asks for Screen Recording permission for the new screen check; without it, the other lag checks still work.

## v2.3.0 (October 22, 2026)

- In-app updates: the Options card shows your version and an "Update" button when a newer release is out. It downloads the update, swaps it in and restarts, keeping your settings and macros.
- If the app can't replace itself (for example, it's in a folder you can't write to), it opens the download page instead.
- macOS: after an update, a banner explains how to turn the Accessibility permission back on, with a button that opens the right settings page.

## v2.2.0 (October 22, 2026)

- Full and half clicks: a full click (the default) holds the button for 20, 35 or 50 ms like a real press; a half click lets go instantly. Macro click steps get the same choice, and older macros load as full clicks.
- Lag protection, on by default: when your computer or the app you're automating falls behind, it halves the speed, keeps slowing while the lag lasts, and eases back once it clears.
- System notifications when it slows down and when it's back to full speed.
- Timing stays accurate while the window is in the background (no Windows 11 throttling or macOS App Nap during a run).
- New two-column layout, so every mode fits on a 1080p screen.

## v2.1.1 (September 24, 2026)

- Fixed macOS downloads being reported as "damaged" on Apple silicon Macs.
- Fixed the Intel Mac build; it's now built and tested on an Intel Mac.
- Linux: the app menu entry launches correctly right after installing.
- Clearer first-run steps for macOS ("Open Anyway").

## v2.1.0 (September 23, 2026)

- Cursor dragging: press a button at one point, glide to another over a set time, and release.
- Macros: record your real clicks, drags and key presses, or build a list of steps by hand, then replay them. Macros save to files and open again later.
- Stopping a long macro or drag is instant, and never leaves a button or key held down.

## v2.0.0 (September 22, 2026)

- Auto Clicker now runs on Windows, macOS (Apple silicon and Intel) and Linux.
- Global start/stop key that works while other apps have focus.
- macOS app bundle and a Linux installer with an app menu entry.
- Settings from version 1 are reset, because keys are now stored in a way that works on every system.

## v1.0 (September 22, 2026)

- First version, for Windows: repeats mouse clicks (left, right or middle; single or double; at the cursor or a fixed spot) or key presses at a set interval, with a start/stop key.
