// The global hotkey that opens the wheel without a drag.
//
// RegisterHotKey needs a window with a message loop; the UI thread has one, so
// a message-only HwndSource owned here receives WM_HOTKEY and raises Pressed on
// the UI thread. The chord comes from the settings (default Ctrl+Alt+Enter),
// always with MOD_NOREPEAT, so holding it fires once, not a stream. A saved
// chord is applied with Rebind; PEEL_HOTKEY=off lets a test machine or a user
// turn it off entirely.
using System;
using System.Windows.Interop;
using Peel.Hooks;
using Peel.Settings;

namespace Peel.Keyboard;

internal sealed class HotkeyListener : IDisposable
{
    // HWND_MESSAGE: a message-only window, never shown, never a taskbar entry.
    private static readonly IntPtr HwndMessage = new(-3);
    private const int HotkeyId = 0x7E51; // "PEEL" is taken; any app-unique id does.

    private readonly Func<IntPtr, HotkeyChord, bool> _take;
    private readonly Action<IntPtr> _release;
    private HwndSource? _source;
    private bool _registered;
    private bool _paused;
    private volatile bool _yielded;

    /// <summary>Taking the chord back failed and was logged; key repeats must not log it again.</summary>
    private bool _retrying;
    private HotkeyChord _chord = HotkeyChord.Default;

    internal HotkeyListener()
        : this(
            (window, chord) => KeyboardNative.RegisterHotKey(window, HotkeyId, chord.ModifierFlags, chord.Vk),
            window => KeyboardNative.UnregisterHotKey(window, HotkeyId))
    {
    }

    /// <summary>For the tests: the Windows registration can be made to fail.</summary>
    internal HotkeyListener(Func<IntPtr, HotkeyChord, bool> take, Action<IntPtr> release)
    {
        _take = take;
        _release = release;
    }

    /// <summary>Raised on the UI thread when the chord is pressed.</summary>
    internal event Action? Pressed;

    internal bool Active => _registered;

    /// <summary>
    /// The chord is let through to the program in front, or could not be taken
    /// back yet. Read from the hook thread.
    /// </summary>
    internal bool Yielded => _yielded;

    /// <summary>PEEL_HOTKEY=off turned the hotkey off on purpose; nothing to tell the user.</summary>
    internal bool DisabledByEnvironment { get; private set; }

    /// <summary>The chord registered, or asked for last.</summary>
    internal HotkeyChord Chord => _chord;

    /// <summary>The message the tray shows when the chord could not be registered.</summary>
    internal string ConflictMessage => ConflictFor(_chord);

    internal static string ConflictFor(HotkeyChord chord) =>
        $"Peel could not use {chord} because another app uses it. Drag files to open the wheel, or pick another shortcut in Settings.";

    /// <summary>
    /// Register a chord. Returns false (and logs) when it cannot, most often
    /// because another app already owns it; Peel then runs without the
    /// hotkey rather than failing to start.
    /// </summary>
    internal bool Register(HotkeyChord chord)
    {
        _chord = chord;
        _paused = false;
        _yielded = false;
        _retrying = false;
        if (string.Equals(Environment.GetEnvironmentVariable("PEEL_HOTKEY"), "off", StringComparison.OrdinalIgnoreCase))
        {
            Log.Write("PEEL_HOTKEY=off, the keyboard hotkey is disabled");
            DisabledByEnvironment = true;
            return false;
        }
        try
        {
            var parameters = new HwndSourceParameters("PeelHotkey")
            {
                ParentWindow = HwndMessage,
                WindowStyle = 0,
            };
            _source = new HwndSource(parameters);
            _source.AddHook(WndProc);

            _registered = _take(_source.Handle, chord);
            if (!_registered)
            {
                Log.Write($"could not register the {chord} hotkey (another app may own it); Peel runs without it");
                _source.RemoveHook(WndProc);
                _source.Dispose();
                _source = null;
                return false;
            }
            Log.Write($"keyboard hotkey registered: {chord}");
            return true;
        }
        catch (Exception error)
        {
            Log.Write("registering the keyboard hotkey failed", error);
            return false;
        }
    }

    private IntPtr WndProc(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message == KeyboardNative.WM_HOTKEY && wParam.ToInt32() == HotkeyId)
        {
            handled = true;
            try
            {
                Pressed?.Invoke();
            }
            catch (Exception error)
            {
                Log.Write("the hotkey handler threw", error);
            }
        }
        return IntPtr.Zero;
    }

    /// <summary>
    /// Swap to a new chord. The old one is released first (the new chord may
    /// share its keys); if the new one cannot be registered, the old one is
    /// taken back so a failed change never leaves Peel with no hotkey.
    /// </summary>
    internal bool Rebind(HotkeyChord chord)
    {
        if (DisabledByEnvironment)
        {
            return false;
        }
        var previous = _chord;
        var had = _registered;
        Dispose();
        if (Register(chord))
        {
            return true;
        }
        if (had && Register(previous))
        {
            Log.Write($"kept the {previous} hotkey after {chord} failed");
        }
        return false;
    }

    /// <summary>
    /// Let the chord through while the settings window records a new one,
    /// then take it back. Without this, pressing the current chord there
    /// would open the wheel instead of being recorded.
    /// </summary>
    internal void Pause(bool paused)
    {
        _paused = paused;
        Apply();
    }

    /// <summary>
    /// Let the chord through while a game is in front (HotkeyYield), and take
    /// it back after. A registered hotkey is swallowed by Windows whatever
    /// Peel then does with it, so not acting on it is not enough. When Windows
    /// refuses to give it back, Yielded stays true, so the next modifier press
    /// asks again.
    /// </summary>
    internal void Yield(string? gameSign)
    {
        if (_yielded == (gameSign is not null) || _source is null)
        {
            return;
        }
        _yielded = gameSign is not null;
        Apply();
        if (_yielded)
        {
            _retrying = false;
            Log.Write($"keyboard hotkey let through: {gameSign}");
            return;
        }
        if (!_registered && !_paused)
        {
            _yielded = true;
            _retrying = true;
            return;
        }
        _retrying = false;
        Log.Write($"keyboard hotkey taken back: {_registered}");
    }

    private void Apply()
    {
        if (DisabledByEnvironment || _source is null)
        {
            return;
        }
        var wanted = !_paused && !_yielded;
        if (!wanted && _registered)
        {
            _release(_source.Handle);
            _registered = false;
        }
        else if (wanted && !_registered)
        {
            _registered = _take(_source.Handle, _chord);
            if (!_registered && !_retrying)
            {
                Log.Write($"could not take the {_chord} hotkey back, another app may own it now");
            }
        }
    }

    public void Dispose()
    {
        if (_source is not null)
        {
            if (_registered)
            {
                _release(_source.Handle);
                _registered = false;
            }
            _source.RemoveHook(WndProc);
            _source.Dispose();
            _source = null;
        }
    }
}
