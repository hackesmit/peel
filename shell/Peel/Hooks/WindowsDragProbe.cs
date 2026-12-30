// The real answers for IDragProbe and GameSigns, from Windows.
//
// Every call here is a read of window state that sends no message to the other
// program and opens no handle to its process, so a hung window cannot stall
// the hook thread and a game's anti-cheat sees nothing it would not see from
// the taskbar. The rules themselves are in DragJudge and GameSigns.
using System;

namespace Peel.Hooks;

internal sealed class WindowsDragProbe : IDragProbe
{
    private uint _source;

    /// <summary>
    /// A probe whose code is already compiled: the first call of each method
    /// costs milliseconds, and it must not be paid inside a hook callback.
    /// </summary>
    internal static WindowsDragProbe Warmed()
    {
        var probe = new WindowsDragProbe();
        probe.PrimaryButtonDown();
        probe.Judge(0, 0);
        DragJudge.Judge(ThreadSigns.None, ThreadSigns.None, GameSign());
        probe.NewDrag();
        return probe;
    }

    public bool PrimaryButtonDown() => Native.LeftButtonDown();

    public void NewDrag() => _source = 0;

    public DragVerdict Judge(int downX, int downY)
    {
        // The thread that proved a drag stays the one asked until the next
        // drag: once the wheel is open it can cover the point the drag began at.
        var thread = _source != 0 ? _source : Native.ThreadAt(downX, downY);
        var foreground = Read(0);
        var source = thread == 0 ? ThreadSigns.None : Read(thread);
        if (source.OleDrag)
        {
            _source = thread;
        }
        return DragJudge.Judge(foreground, source, source.Answered ? null : GameSign());
    }

    /// <summary>Null when the screen does not look like a game, else why it does.</summary>
    internal static string? GameSign() => GameSigns.Find(ReadScreen());

    private static ThreadSigns Read(uint thread) =>
        Native.ThreadInfo(thread, out var info)
            ? new ThreadSigns(true, (info.Flags & Native.GUI_INMOVESIZE) != 0, Native.ClassOf(info.Capture))
            : ThreadSigns.None;

    private static ScreenState ReadScreen()
    {
        var window = Native.GetForegroundWindow();
        Native.RECT? rect = window != IntPtr.Zero && Native.GetWindowRect(window, out var bounds) ? bounds : null;
        return new ScreenState(
            Native.ClassOf(window),
            rect,
            rect is null ? null : Native.MonitorRect(window),
            Native.CursorHidden(),
            Native.GetClipCursor(out var clip) ? clip : null,
            Native.VirtualScreen());
    }
}
