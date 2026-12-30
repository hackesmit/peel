// Gives the keyboard shortcut back to a game before the game needs it.
//
// Every chord starts with a modifier, and the low level hook sees that
// modifier before the last key of the chord exists. So each modifier press
// checks what is in front: over a game the hotkey is unregistered and the
// chord reaches the game like any other keys; anywhere else it is registered
// again, well before a hand can finish the chord. No timer and no polling.
using System;
using System.Windows.Threading;
using Peel.Hooks;

namespace Peel.Keyboard;

internal sealed class HotkeyYield : IDisposable
{
    private readonly InputHooks _hooks;
    private readonly HotkeyListener _hotkey;
    private readonly Dispatcher _ui;

    internal HotkeyYield(InputHooks hooks, HotkeyListener hotkey, Dispatcher ui)
    {
        _hooks = hooks;
        _hotkey = hotkey;
        _ui = ui;
        _hooks.Key += OnKey;
    }

    /// <summary>On the hook thread. Key repeats check again too, which costs tens of microseconds.</summary>
    private void OnKey(KeyHookEvent message)
    {
        if (message.Message is not (Native.WM_KEYDOWN or Native.WM_SYSKEYDOWN) || !StartsAChord(message.VkCode))
        {
            return;
        }
        var sign = WindowsDragProbe.GameSign();
        if ((sign is not null) != _hotkey.Yielded)
        {
            // The hotkey belongs to the UI thread's window.
            _ui.BeginInvoke(DispatcherPriority.Send, () => _hotkey.Yield(sign));
        }
    }

    internal static bool StartsAChord(int vkCode) =>
        DragStateMachine.ModifierName(vkCode).Length > 0 || vkCode is 0x5B or 0x5C;

    public void Dispose() => _hooks.Key -= OnKey;
}
