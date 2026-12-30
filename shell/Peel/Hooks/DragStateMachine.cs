// Pure drag state: what the low level hooks mean, with no Windows calls in it
// so the unit tests can drive the whole interaction without a mouse.
using System.Collections.Generic;

namespace Peel.Hooks;

internal enum DragSignal
{
    None,

    /// <summary>The left button is down and the pointer has passed the system drag threshold.</summary>
    DragStarted,

    /// <summary>The button came back up while a drag was in progress.</summary>
    DragEnded,

    /// <summary>A modifier was tapped during a drag: open, switch or close the wheel.</summary>
    WheelRequested,

    /// <summary>Escape was pressed: close the wheel and let the drag end normally.</summary>
    Cancel,

    /// <summary>
    /// A modifier was tapped during a gesture that is not a file drag (a game,
    /// a text selection, a window being moved). No wheel; Note says why.
    /// </summary>
    WheelRefused,

    /// <summary>
    /// A modifier was tapped and OLE has not started a drag yet. Nothing is
    /// shown; call Recheck until it answers with something else than None.
    /// </summary>
    WheelPending,
}

internal readonly record struct DragUpdate(DragSignal Signal, int X, int Y, string Modifier = "", string Note = "")
{
    internal static readonly DragUpdate Nothing = new(DragSignal.None, 0, 0);
}

/// <summary>
/// What the state machine asks Windows when the button goes down and when a
/// modifier is tapped, behind an interface so the tests can answer instead. Called on the hook
/// thread: every answer must be a cheap call that sends no window message.
/// </summary>
internal interface IDragProbe
{
    /// <summary>The physical primary button, not the remembered one.</summary>
    bool PrimaryButtonDown();

    /// <summary>
    /// The button went down here. Remember what is under it now: later another
    /// window can cover the point (a taskbar hover brings one to the front).
    /// </summary>
    void NewDrag(int downX, int downY);

    /// <summary>Whether the drag that began at the last NewDrag may have a wheel.</summary>
    DragVerdict Judge();
}

internal sealed class DragStateMachine
{
    /// <summary>
    /// How long a tap waits for OLE to start the drag. Explorer calls
    /// DoDragDrop a few milliseconds after the threshold on a warm machine and
    /// can take several hundred on its first drag.
    /// </summary>
    internal const long PendingMs = 600;

    private const int VkShift = 0x10;
    private const int VkControl = 0x11;
    private const int VkMenu = 0x12;
    private const int VkEscape = 0x1B;
    private const int VkLShift = 0xA0;
    private const int VkRShift = 0xA1;
    private const int VkLControl = 0xA2;
    private const int VkRControl = 0xA3;
    private const int VkLMenu = 0xA4;
    private const int VkRMenu = 0xA5;

    private readonly int _thresholdX;
    private readonly int _thresholdY;
    private readonly HashSet<int> _keysDown = new();
    private readonly IDragProbe? _probe;
    private bool _buttonDown;
    private int _downX;
    private int _downY;
    private string _pending = string.Empty;
    private long _pendingUntil;

    internal DragStateMachine(int thresholdX, int thresholdY, IDragProbe? probe = null)
    {
        _probe = probe;
        // A zero threshold would call every click a drag.
        _thresholdX = thresholdX > 0 ? thresholdX : 4;
        _thresholdY = thresholdY > 0 ? thresholdY : 4;
    }

    internal bool Dragging { get; private set; }

    /// <summary>A tap is waiting for OLE to start the drag: call Recheck.</summary>
    internal bool Waiting => _pending.Length > 0;

    internal DragUpdate OnMouse(MouseHookEvent message)
    {
        switch (message.Message)
        {
            case Native.WM_LBUTTONDOWN:
                _buttonDown = true;
                Dragging = false;
                _downX = message.X;
                _downY = message.Y;
                _pending = string.Empty;
                _probe?.NewDrag(message.X, message.Y);
                return DragUpdate.Nothing;

            case Native.WM_LBUTTONUP:
                var wasDragging = Dragging;
                _buttonDown = false;
                Dragging = false;
                _pending = string.Empty;
                return wasDragging
                    ? new DragUpdate(DragSignal.DragEnded, message.X, message.Y)
                    : DragUpdate.Nothing;

            case Native.WM_MOUSEMOVE:
                if (!_buttonDown || Dragging)
                {
                    return DragUpdate.Nothing;
                }
                var movedX = message.X - _downX;
                var movedY = message.Y - _downY;
                if (System.Math.Abs(movedX) <= _thresholdX && System.Math.Abs(movedY) <= _thresholdY)
                {
                    return DragUpdate.Nothing;
                }
                Dragging = true;
                return new DragUpdate(DragSignal.DragStarted, message.X, message.Y);

            default:
                return DragUpdate.Nothing;
        }
    }

    /// <summary><paramref name="nowMs"/> is any steady millisecond clock, the one Recheck is given.</summary>
    internal DragUpdate OnKey(KeyHookEvent message, long nowMs = 0)
    {
        var down = message.Message is Native.WM_KEYDOWN or Native.WM_SYSKEYDOWN;
        if (!down)
        {
            _keysDown.Remove(message.VkCode);
            return DragUpdate.Nothing;
        }
        if (!_keysDown.Add(message.VkCode))
        {
            // Key repeat, not a new tap.
            return DragUpdate.Nothing;
        }
        if (message.VkCode == VkEscape)
        {
            _pending = string.Empty;
            return new DragUpdate(DragSignal.Cancel, 0, 0);
        }
        var modifier = ModifierName(message.VkCode);
        if (modifier.Length == 0 || !Dragging)
        {
            return DragUpdate.Nothing;
        }
        _pendingUntil = nowMs + PendingMs;
        return Ask(modifier, nowMs);
    }

    /// <summary>
    /// Ask again about a tap that answered WheelPending. None while it is
    /// still open or when there is no such tap.
    /// </summary>
    internal DragUpdate Recheck(long nowMs)
    {
        if (_pending.Length == 0)
        {
            return DragUpdate.Nothing;
        }
        var update = Ask(_pending, nowMs);
        return update.Signal == DragSignal.WheelPending ? DragUpdate.Nothing : update;
    }

    private DragUpdate Ask(string modifier, long nowMs)
    {
        _pending = string.Empty;
        if (_probe is null)
        {
            return new DragUpdate(DragSignal.WheelRequested, 0, 0, modifier);
        }
        // A button up the hook never saw (released over an elevated window,
        // Win+L, a UAC prompt) leaves Dragging true. Ask Windows for the
        // physical button before opening anything, and end the stale drag if
        // it is up.
        if (!_probe.PrimaryButtonDown())
        {
            _buttonDown = false;
            Dragging = false;
            return new DragUpdate(DragSignal.DragEnded, 0, 0, modifier, "the button is up, a button up was missed");
        }
        var verdict = _probe.Judge();
        if (verdict.Reason is null)
        {
            return new DragUpdate(DragSignal.WheelRequested, 0, 0, modifier);
        }
        if (verdict.MayStillStart && nowMs < _pendingUntil)
        {
            _pending = modifier;
            return new DragUpdate(DragSignal.WheelPending, 0, 0, modifier, verdict.Reason);
        }
        return new DragUpdate(DragSignal.WheelRefused, 0, 0, modifier, verdict.Reason);
    }

    /// <summary>
    /// The modifier names match the engine's own <c>default_modifier</c> strings,
    /// so which wheel a key opens is decided by registry data, never here.
    /// </summary>
    internal static string ModifierName(int vkCode) => vkCode switch
    {
        VkShift or VkLShift or VkRShift => "Shift",
        VkControl or VkLControl or VkRControl => "Ctrl",
        VkMenu or VkLMenu or VkRMenu => "Alt",
        _ => string.Empty,
    };
}
