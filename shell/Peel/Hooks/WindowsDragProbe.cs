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
    private readonly Func<int, int, uint> _threadAt;
    private readonly Func<uint, ThreadSigns> _read;
    private readonly Func<string?> _gameSign;

    /// <summary>The thread the button went down on, or 0 when Windows did not say.</summary>
    private uint _source;

    internal WindowsDragProbe()
        : this(Native.ThreadAt, Read, GameSign)
    {
    }

    /// <summary>For the tests: the same logic over a desktop that is not there.</summary>
    internal WindowsDragProbe(Func<int, int, uint> threadAt, Func<uint, ThreadSigns> read, Func<string?> gameSign)
    {
        _threadAt = threadAt;
        _read = read;
        _gameSign = gameSign;
    }

    /// <summary>
    /// A probe whose code is already compiled: the first call of each method
    /// costs milliseconds, and it must not be paid inside a hook callback.
    /// </summary>
    internal static WindowsDragProbe Warmed()
    {
        var probe = new WindowsDragProbe();
        probe.PrimaryButtonDown();
        probe.NewDrag(0, 0);
        probe.Judge();
        DragJudge.Judge(ThreadSigns.None, ThreadSigns.None, GameSign());
        return probe;
    }

    public bool PrimaryButtonDown() => Native.LeftButtonDown();

    public void NewDrag(int downX, int downY) => _source = _threadAt(downX, downY);

    public DragVerdict Judge()
    {
        // Never look at the point again: the wheel, or a window the drag
        // brought to the front, can cover it by now.
        var foreground = _read(0);
        var source = _source == 0 ? ThreadSigns.None : _read(_source);
        return DragJudge.Judge(foreground, source, source.Answered ? null : _gameSign());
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
