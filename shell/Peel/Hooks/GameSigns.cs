// Does the window in front look like a game, or any other program that owns
// the whole screen or the pointer? Pure: WindowsDragProbe does the reads.
//
// It is never the reason a proven file drag gets no wheel (DragJudge). It
// decides two things: a gesture Windows gave no answer about, and whether the
// keyboard shortcut is live. For the shortcut a wrong "yes" costs nothing: it
// only ever works from an Explorer window, and Explorer is never a "yes".
namespace Peel.Hooks;

/// <summary>
/// What was read. Null means Windows did not answer, which is never a sign:
/// a read that fails must not be able to turn Peel off.
/// </summary>
internal readonly record struct ScreenState(
    string ForegroundClass,
    Native.RECT? Foreground,
    Native.RECT? Monitor,
    bool? CursorHidden,
    Native.RECT? Clip,
    Native.RECT Desktop);

internal static class GameSigns
{
    /// <summary>Null when nothing looks like a game, else the sign, for the log.</summary>
    internal static string? Find(ScreenState state)
    {
        if (IsShell(state.ForegroundClass))
        {
            return null;
        }
        if (state.CursorHidden == true)
        {
            return "the pointer is hidden";
        }
        if (state.Clip is { } clip && !Covers(clip, state.Desktop))
        {
            return "the pointer is held inside a window";
        }
        if (state.Foreground is { } window && state.Monitor is { } monitor && Covers(window, monitor))
        {
            return "a full screen window is in front";
        }
        return null;
    }

    /// <summary>Explorer windows (F11 included) and the desktop, which spans the monitor by nature.</summary>
    internal static bool IsShell(string windowClass) =>
        windowClass is "CabinetWClass" or "ExploreWClass" or "Progman" or "WorkerW";

    private static bool Covers(Native.RECT outer, Native.RECT inner) =>
        inner.Width > 0 && inner.Height > 0
        && outer.Left <= inner.Left && outer.Top <= inner.Top
        && outer.Right >= inner.Right && outer.Bottom >= inner.Bottom;
}
