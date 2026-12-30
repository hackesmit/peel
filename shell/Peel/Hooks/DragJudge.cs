// Is the gesture in progress an OLE drag? Pure: WindowsDragProbe does the reads.
//
// The proof: DoDragDrop, which every Explorer, desktop and browser file drag
// runs through, gives the mouse capture of the source's thread to a hidden
// window of OLE's own, class CLIPBRDWNDCLASS, for as long as the drag lasts.
// Fire and aim in a game, a rubber band, selecting text and dragging a slider
// never do. Measured on Windows 11 for Explorer (in front and behind another
// window), the desktop and Chromium; see shell/README.md.
//
// OLE's capture does not say what is carried, so a drag of text or of a web
// image is proven too; the wheel leaves by itself when it sees no file paths.
namespace Peel.Hooks;

/// <summary>What GetGUIThreadInfo said about one thread. Answered is false when it said nothing.</summary>
internal readonly record struct ThreadSigns(bool Answered, bool MovingWindow, string CaptureClass)
{
    internal static readonly ThreadSigns None = new(false, false, string.Empty);

    internal bool OleDrag => Answered && CaptureClass == DragJudge.OleCaptureClass;
}

/// <summary>
/// Reason is null when the wheel may open. MayStillStart is for a drag OLE has
/// not begun yet: the tap can come in the moment between the pointer passing
/// the threshold and the source calling DoDragDrop.
/// </summary>
internal readonly record struct DragVerdict(string? Reason, bool MayStillStart = false)
{
    internal static readonly DragVerdict Open = new(null);
}

internal static class DragJudge
{
    internal const string OleCaptureClass = "CLIPBRDWNDCLASS";

    /// <summary>
    /// <paramref name="source"/> is the thread the button went down on. When
    /// Windows answers for it, its answer is final. When it does not, the
    /// wheel opens unless the screen looks like a game: a real drag must not
    /// be lost to a failed call, and ArrivalWatch still takes the wheel away.
    /// </summary>
    internal static DragVerdict Judge(ThreadSigns foreground, ThreadSigns source, string? gameSign)
    {
        if (foreground.OleDrag || source.OleDrag)
        {
            return DragVerdict.Open;
        }
        if (foreground.MovingWindow || source.MovingWindow)
        {
            return new DragVerdict("a window is being moved or sized");
        }
        if (source.Answered)
        {
            return new DragVerdict("no OLE drag is in progress", MayStillStart: true);
        }
        return gameSign is null
            ? DragVerdict.Open
            : new DragVerdict($"Windows did not say whether a drag is in progress, and {gameSign}");
    }
}
