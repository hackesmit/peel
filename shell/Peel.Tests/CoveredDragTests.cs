// A drag keeps the source it began on (hq-gmx77): hovering a taskbar button
// mid drag brings another window over the point where the button went down, and
// that window must not be the one asked whether OLE runs a drag.
using System;
using Peel.Hooks;
using Peel.Keyboard;
using Peel.Settings;
using Xunit;

namespace Peel.Tests;

public class CoveredDragTests
{
    private const uint Explorer = 11;
    private const uint Cover = 22;
    private const int VkShift = 0xA0;
    private static readonly ThreadSigns Ole = new(true, false, DragJudge.OleCaptureClass);
    private static readonly ThreadSigns Plain = new(true, false, "SomeApp");

    /// <summary>The real probe over a desktop of our own: one window at the grab point, one in front.</summary>
    private sealed class Desk
    {
        public uint AtGrabPoint { get; set; } = Explorer;

        public uint Front { get; set; } = Explorer;

        public uint Dragging { get; set; }

        public string? Game { get; set; }

        public DragStateMachine Machine() => new(4, 4, new HeldButton(new WindowsDragProbe(
            (x, y) => (x, y) == (100, 100) ? AtGrabPoint : Cover,
            thread => (thread == 0 ? Front : thread) == Dragging ? Ole : Plain,
            () => Game)));
    }

    /// <summary>The build machine's own mouse button is up, so only that answer is replaced.</summary>
    private sealed class HeldButton(WindowsDragProbe probe) : IDragProbe
    {
        public bool PrimaryButtonDown() => true;

        public void NewDrag(int downX, int downY) => probe.NewDrag(downX, downY);

        public DragVerdict Judge() => probe.Judge();
    }

    private static void Hold(DragStateMachine machine)
    {
        machine.OnMouse(new MouseHookEvent(0x0201, 100, 100));
        machine.OnMouse(new MouseHookEvent(0x0200, 160, 130));
    }

    private static DragSignal Tap(DragStateMachine machine)
    {
        var signal = machine.OnKey(new KeyHookEvent(0x0100, VkShift)).Signal;
        machine.OnKey(new KeyHookEvent(0x0101, VkShift));
        return signal;
    }

    [Fact]
    public void AWindowThatCoversTheGrabPointDoesNotHideTheDrag()
    {
        var desk = new Desk();
        var machine = desk.Machine();
        Hold(machine);
        desk.Dragging = Explorer;
        desk.AtGrabPoint = Cover;
        desk.Front = Cover;
        Assert.Equal(DragSignal.WheelRequested, Tap(machine));
        Assert.Equal(DragSignal.WheelRequested, Tap(machine));
    }

    [Fact]
    public void EachPressAsksItsOwnSource()
    {
        var desk = new Desk { Dragging = Explorer, Front = Cover };
        var machine = desk.Machine();
        Hold(machine);
        Assert.Equal(DragSignal.WheelRequested, Tap(machine));
        machine.OnMouse(new MouseHookEvent(0x0202, 160, 130));

        desk.AtGrabPoint = Cover;
        Hold(machine);
        Assert.Equal(DragSignal.WheelPending, Tap(machine));
        Assert.Equal(DragSignal.WheelRefused, machine.Recheck(DragStateMachine.PendingMs).Signal);
    }

    /// <summary>No window found at the press is "no answer": open, unless the screen looks like a game.</summary>
    [Theory]
    [InlineData(null, "WheelRequested")]
    [InlineData("the pointer is hidden", "WheelRefused")]
    public void AnUnknownSourceKeepsTheFailDirection(string? game, string expected)
    {
        var desk = new Desk { AtGrabPoint = 0, Front = Cover, Game = game };
        var machine = desk.Machine();
        Hold(machine);
        desk.AtGrabPoint = Cover;
        Assert.Equal(expected, Tap(machine).ToString());
    }

    [Fact]
    public void AShortcutWindowsRefusesToGiveBackIsAskedForAgain() => WheelLookTests.OnSta(() =>
    {
        var free = true;
        var tries = 0;
        using var hotkey = new HotkeyListener((_, _) => { tries++; return free; }, _ => { });
        Assert.True(hotkey.Register(HotkeyChord.Default));
        hotkey.Yield("a full screen window is in front");
        Assert.False(hotkey.Active);

        free = false;
        hotkey.Yield(null);
        Assert.False(hotkey.Active);
        // HotkeyYield calls again on the next modifier press only while this is true.
        Assert.True(hotkey.Yielded);
        Assert.Equal(2, tries);

        free = true;
        hotkey.Yield(null);
        Assert.True(hotkey.Active);
        Assert.False(hotkey.Yielded);
        Assert.Equal(3, tries);
    });

    [Fact]
    public void AGameLeavingWhileSettingsRecordsAChordWaitsForSettings() => WheelLookTests.OnSta(() =>
    {
        using var hotkey = new HotkeyListener((_, _) => true, _ => { });
        Assert.True(hotkey.Register(HotkeyChord.Default));
        hotkey.Yield("a full screen window is in front");
        hotkey.Pause(true);
        hotkey.Yield(null);
        Assert.False(hotkey.Active);
        Assert.False(hotkey.Yielded);
        hotkey.Pause(false);
        Assert.True(hotkey.Active);
    });
}
