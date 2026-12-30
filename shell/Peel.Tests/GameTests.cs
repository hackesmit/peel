// Peel stays out of games (hq-ano6r): fire, aim and crouch in a shooter are a
// held left button, a moving mouse and a tapped Ctrl or Shift, which is what a
// file drag looks like to the hooks. Only a drag OLE is running gets a wheel.
using Peel.Hooks;
using Peel.Keyboard;
using Xunit;

namespace Peel.Tests;

public class GameTests
{
    private const int Move = 0x0200;
    private const int Down = 0x0201;
    private const int Up = 0x0202;
    private const int KeyDown = 0x0100;
    private const int KeyUp = 0x0101;
    private const int VkShift = 0xA0;
    private const int VkCtrl = 0xA2;
    private const int VkAlt = 0xA4;
    private const int VkEscape = 0x1B;

    private static readonly Native.RECT Monitor = Rect(0, 0, 1920, 1080);
    private static readonly Native.RECT Desktop = Rect(-1920, 0, 1920, 1080);
    private static readonly ThreadSigns Ole = new(true, false, "CLIPBRDWNDCLASS");
    private static readonly ThreadSigns GameThread = new(true, false, "UnrealWindow");

    private static Native.RECT Rect(int left, int top, int right, int bottom) =>
        new() { Left = left, Top = top, Right = right, Bottom = bottom };

    /// <summary>An ordinary window with a free, visible pointer.</summary>
    private static ScreenState Window(string windowClass = "SomeApp") =>
        new(windowClass, Rect(100, 100, 900, 700), Monitor, false, Desktop, Desktop);

    /// <summary>Answers the way WindowsDragProbe does, from canned reads.</summary>
    private sealed class Probe : IDragProbe
    {
        public bool Button { get; set; } = true;

        public ThreadSigns Foreground { get; set; }

        public ThreadSigns Source { get; set; }

        public ScreenState Screen { get; set; } = Window();

        public int Drags { get; private set; }

        public bool PrimaryButtonDown() => Button;

        public void NewDrag(int downX, int downY) => Drags++;

        public DragVerdict Judge() =>
            DragJudge.Judge(Foreground, Source, GameSigns.Find(Screen));
    }

    private static DragStateMachine Hold(Probe probe)
    {
        var machine = new DragStateMachine(4, 4, probe);
        Hold(machine);
        return machine;
    }

    private static void Hold(DragStateMachine machine)
    {
        machine.OnMouse(new MouseHookEvent(Down, 100, 100));
        machine.OnMouse(new MouseHookEvent(Move, 160, 130));
        Assert.True(machine.Dragging);
    }

    private static DragUpdate Tap(DragStateMachine machine, int vk, long now)
    {
        var update = machine.OnKey(new KeyHookEvent(KeyDown, vk), now);
        machine.OnKey(new KeyHookEvent(KeyUp, vk), now);
        return update;
    }

    private static void NeverOpens(Probe probe)
    {
        foreach (var vk in new[] { VkShift, VkCtrl, VkAlt })
        {
            var machine = Hold(probe);
            var signal = Tap(machine, vk, 0).Signal;
            for (var now = 0L; now <= 2 * DragStateMachine.PendingMs; now += 15)
            {
                Assert.NotEqual(DragSignal.WheelRequested, signal);
                signal = machine.Recheck(now).Signal;
            }
            Assert.False(machine.Waiting);
        }
    }

    public static TheoryData<string> Games => new() { "hidden", "clipped", "full screen", "borderless", "windowed" };

    private static ScreenState Screen(string game) => game switch
    {
        "hidden" => Window() with { CursorHidden = true },
        "clipped" => Window() with { Clip = Rect(100, 100, 900, 700) },
        "full screen" => Window() with { Foreground = Monitor },
        // Borderless windows are often a pixel or a frame larger than the monitor.
        "borderless" => Window() with { Foreground = Rect(-8, -8, 1928, 1088) },
        _ => Window(),
    };

    [Theory]
    [MemberData(nameof(Games))]
    public void AGameNeverGetsAWheel(string game) =>
        NeverOpens(new Probe { Foreground = GameThread, Source = GameThread, Screen = Screen(game) });

    [Theory]
    [InlineData("hidden")]
    [InlineData("clipped")]
    [InlineData("full screen")]
    [InlineData("borderless")]
    public void AGameGetsNoWheelWhenWindowsDoesNotAnswer(string game) =>
        NeverOpens(new Probe { Screen = Screen(game) });

    /// <summary>
    /// The fail direction, and why: a failed call must not cost a real drag its
    /// wheel, and ArrivalWatch still removes a wheel no OLE drag reaches.
    /// </summary>
    [Fact]
    public void WithNoAnswerAndNoSignOfAGameTheWheelOpens()
    {
        Assert.Equal(DragSignal.WheelRequested, Tap(Hold(new Probe()), VkShift, 0).Signal);
        var nothingRead = new ScreenState(string.Empty, null, null, null, null, Desktop);
        Assert.Equal(DragSignal.WheelRequested, Tap(Hold(new Probe { Screen = nothingRead }), VkShift, 0).Signal);
        Assert.Equal(DragSignal.WheelRequested, Tap(Hold(new Probe { Foreground = GameThread }), VkShift, 0).Signal);
    }

    /// <summary>A drag OLE runs is proof: no sign of a game can take its wheel.</summary>
    [Theory]
    [MemberData(nameof(Games))]
    public void AnOleDragOpensEachWheelAtOnce(string game)
    {
        foreach (var vk in new[] { VkShift, VkCtrl, VkAlt })
        {
            var background = new Probe { Foreground = GameThread, Source = Ole, Screen = Screen(game) };
            Assert.Equal(DragSignal.WheelRequested, Tap(Hold(background), vk, 0).Signal);
            var front = new Probe { Foreground = Ole, Screen = Screen(game) };
            Assert.Equal(DragSignal.WheelRequested, Tap(Hold(front), vk, 0).Signal);
        }
    }

    [Fact]
    public void ARealDragRightAfterARefusalOpens()
    {
        var probe = new Probe { Foreground = GameThread, Source = GameThread };
        var machine = Hold(probe);
        Assert.Equal(DragSignal.WheelPending, Tap(machine, VkCtrl, 0).Signal);
        Assert.Equal(DragSignal.WheelRefused, machine.Recheck(DragStateMachine.PendingMs).Signal);
        machine.OnMouse(new MouseHookEvent(Up, 160, 130));

        probe.Source = Ole;
        Hold(machine);
        Assert.Equal(2, probe.Drags);
        var update = Tap(machine, VkCtrl, 1000);
        Assert.Equal(DragSignal.WheelRequested, update.Signal);
        Assert.Equal("Ctrl", update.Modifier);
    }

    [Fact]
    public void ATapJustBeforeOleStartsStillOpensTheWheelItAskedFor()
    {
        var probe = new Probe { Foreground = GameThread, Source = GameThread };
        var machine = Hold(probe);
        Assert.Equal(DragSignal.WheelPending, Tap(machine, VkAlt, 5000).Signal);
        Assert.Equal(DragSignal.None, machine.Recheck(5015).Signal);
        probe.Source = Ole;
        var update = machine.Recheck(5030);
        Assert.Equal(DragSignal.WheelRequested, update.Signal);
        Assert.Equal("Alt", update.Modifier);
        Assert.Equal(DragSignal.None, machine.Recheck(5045).Signal);
    }

    [Theory]
    [InlineData("release")]
    [InlineData("escape")]
    [InlineData("press")]
    public void AWaitingTapDiesWithItsDrag(string end)
    {
        var probe = new Probe { Foreground = GameThread, Source = GameThread };
        var machine = Hold(probe);
        Assert.Equal(DragSignal.WheelPending, Tap(machine, VkShift, 0).Signal);
        switch (end)
        {
            case "release": machine.OnMouse(new MouseHookEvent(Up, 0, 0)); break;
            case "escape": machine.OnKey(new KeyHookEvent(KeyDown, VkEscape), 10); break;
            default: machine.OnMouse(new MouseHookEvent(Down, 0, 0)); break;
        }
        probe.Source = Ole;
        Assert.False(machine.Waiting);
        Assert.Equal(DragSignal.None, machine.Recheck(20).Signal);
    }

    [Fact]
    public void AStaleButtonEndsTheDragAlsoWhileATapWaits()
    {
        var probe = new Probe { Foreground = Ole, Source = Ole, Button = false };
        Assert.Equal(DragSignal.DragEnded, Tap(Hold(probe), VkShift, 0).Signal);

        probe = new Probe { Foreground = GameThread, Source = GameThread };
        var machine = Hold(probe);
        Assert.Equal(DragSignal.WheelPending, Tap(machine, VkShift, 0).Signal);
        probe.Button = false;
        probe.Source = Ole;
        Assert.Equal(DragSignal.DragEnded, machine.Recheck(15).Signal);
        Assert.False(machine.Dragging);
        Assert.False(machine.Waiting);
    }

    [Fact]
    public void AMovedWindowIsRefusedWithoutWaiting()
    {
        var moving = new ThreadSigns(true, true, "SomeApp");
        Assert.Equal(DragSignal.WheelRefused, Tap(Hold(new Probe { Foreground = moving, Source = moving }), VkShift, 0).Signal);
    }

    [Theory]
    [InlineData("CabinetWClass")]
    [InlineData("Progman")]
    [InlineData("WorkerW")]
    public void ExplorerAndTheDesktopAreNeverAGame(string shell) =>
        Assert.Null(GameSigns.Find(new ScreenState(shell, Monitor, Monitor, true, Rect(0, 0, 10, 10), Desktop)));

    [Theory]
    [MemberData(nameof(Games))]
    public void TheShortcutSeesEveryFullScreenOrPointerGrabbingGame(string game) =>
        Assert.Equal(game != "windowed", GameSigns.Find(Screen(game)) is not null);

    [Fact]
    public void AMaximizedWindowBesideATaskbarIsNotAGame() =>
        Assert.Null(GameSigns.Find(Window() with { Foreground = Rect(-8, -8, 1928, 1040) }));

    [Fact]
    public void EveryKeyThatCanStartAChordChecksForAGame()
    {
        foreach (var vk in new[] { 0x10, 0x11, 0x12, 0xA0, 0xA1, 0xA2, 0xA3, 0xA4, 0xA5, 0x5B, 0x5C })
        {
            Assert.True(HotkeyYield.StartsAChord(vk));
        }
        Assert.False(HotkeyYield.StartsAChord(0x0D));
        Assert.False(HotkeyYield.StartsAChord(0x57));
    }
}
