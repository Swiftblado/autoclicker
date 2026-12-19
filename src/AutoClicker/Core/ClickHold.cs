namespace AutoClicker.Core;

/// <summary>
/// How long a click holds the mouse button down. Typed in as a number of ms, like a key's hold.
/// </summary>
public static class ClickHold
{
    /// <summary>Just over a frame at 60 fps, so games see the press.</summary>
    public const int DefaultMs = 20;

    public const int MaxMs = 1000;

    /// <summary>The "?" explanation next to the hold time.</summary>
    public const string HelpText =
        "Most apps and websites count any click, even one held 0 ms. Games usually check the mouse once " +
        "per frame, so a press shorter than one frame (about 17 ms at 60 fps, 33 ms at 30 fps) can be " +
        "missed. If a game misses clicks, try 35 or 50 ms. A click on a set spot (not at the cursor) " +
        "always holds at least 100 ms and nudges the mouse a pixel while it's down, because some games " +
        "(Roblox buttons among them) ignore a click with no motion at all.";
}
