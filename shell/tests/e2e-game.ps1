<#
Peel stays out of games (hq-ano6r), end to end. Run it through
run-e2e.ps1 -Test game.

Part 1, a game in front: game-window.ps1 stands in for one, never a real game.
For each of its modes the left button is held, the mouse moves and Shift, Ctrl
and Alt are tapped, then the keyboard shortcut is pressed. Peel must show no
window, take no focus, and the game must receive every key, the chord too.
Part 2, right after: a real drag from Explorer and one from the desktop open
each of the three wheels, and the time from the tap to the wheel is measured.
One more Explorer drag hovers a taskbar button until that window is in front and
over the place the drag began, and must open every wheel too.

-Part game or -Part drag runs one of the two.
#>
param(
    [string]$Dir = 'C:\peel-dev\e2e-game',
    [Parameter(Mandatory)] [string]$App,
    # The fake engine and its registry: this test runs no conversion.
    [Parameter(Mandatory)] [string]$Fake,
    [Parameter(Mandatory)] [string]$Options,
    [ValidateSet('all', 'game', 'drag')] [string]$Part = 'all',
    [int]$IdleSeconds = 300,
    [int]$IdleTimeout = 1800,
    [string]$GuardDir = ''
)

$ErrorActionPreference = 'Stop'
$test = Join-Path $Dir 'testdir'
$driveLog = Join-Path $Dir 'drive.log'
$peelLog = Join-Path $Dir 'peel.log'
$resultPath = Join-Path $Dir 'result.json'
$Source = 'sample.txt'
$deskFile = Join-Path ([Environment]::GetFolderPath('Desktop')) 'peel-e2e-game.txt'
$checks = [System.Collections.ArrayList]::new()
$script:cursor = @(0, 0)
$script:GuiAbort = $null

New-Item -ItemType Directory -Force $Dir | Out-Null
Remove-Item $driveLog, $peelLog, $resultPath, (Join-Path $Dir 'game-*.log*') -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force $test | Out-Null

function L($message) {
    Add-Content $driveLog ("{0:HH:mm:ss.fff} {1}" -f (Get-Date), $message)
}

function Check($name, $ok, $detail) {
    $null = $checks.Add([pscustomobject]@{ name = $name; ok = [bool]$ok; detail = "$detail" })
    L ("{0} {1}: {2}" -f $(if ($ok) { 'PASS' } else { 'FAIL' }), $name, $detail)
}

function PeelLog() {
    if (Test-Path $peelLog) { return (Get-Content $peelLog -Raw -ErrorAction SilentlyContinue) }
    return ''
}

function CountLog($pattern) {
    return [regex]::Matches((PeelLog), $pattern).Count
}

function WaitLog($pattern, $timeoutMs, $atLeast = 1) {
    $deadline = (Get-Date).AddMilliseconds($timeoutMs)
    while ((Get-Date) -lt $deadline) {
        $found = [regex]::Matches((PeelLog), $pattern)
        if ($found.Count -ge $atLeast) { return $found[$found.Count - 1] }
        Assert-NoUserInput
        Start-Sleep -Milliseconds 100
    }
    return $null
}

Add-Type -AssemblyName System.Drawing, System.Windows.Forms, UIAutomationClient, UIAutomationTypes
Add-Type @'
using System; using System.Runtime.InteropServices;
public static class In {
  [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
  [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
  delegate bool EnumProc(IntPtr h, IntPtr l);
  [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc f, IntPtr l);
  [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
  [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint p);
  /// Visible top level windows of one process.
  public static int Windows(uint pid) { int n = 0; EnumWindows((h, l) => { uint p; GetWindowThreadProcessId(h, out p); if (p == pid && IsWindowVisible(h)) n++; return true; }, IntPtr.Zero); return n; }
}
'@
[void][In]::SetProcessDPIAware()
# Idle wait, real input abort, and the teardown that ends any drag.
. (Join-Path $PSScriptRoot 'gui-guard.ps1')

$modifierKeys = @{ 'Shift' = [byte]0xA0; 'Ctrl' = [byte]0xA2; 'Alt' = [byte]0xA4 }
$VkEsc = [byte]0x1B

function MoveTo($x, $y) {
    Assert-NoUserInput
    [PeelGuard]::Move([int]$x, [int]$y)
    $script:cursor = @([int]$x, [int]$y)
}

function GlideTo($x, $y, $steps = 8) {
    $from = $script:cursor
    for ($i = 1; $i -le $steps; $i++) {
        MoveTo ($from[0] + (($x - $from[0]) * $i / $steps)) ($from[1] + (($y - $from[1]) * $i / $steps))
        Start-Sleep -Milliseconds 35
    }
}

function CloseTestExplorer() {
    try {
        (New-Object -ComObject Shell.Application).Windows() |
            Where-Object { $_.LocationURL -like '*peel-dev/e2e-game/testdir*' } |
            ForEach-Object { $_.Quit() }
    } catch { }
}

function FindItem($name) {
    $root = [System.Windows.Automation.AutomationElement]::RootElement
    $stem = [System.IO.Path]::GetFileNameWithoutExtension($name)
    # Explorer hides known extensions, so look for both spellings.
    $withExt = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::NameProperty, $name)
    $withoutExt = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::NameProperty, $stem)
    $isItem = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
        [System.Windows.Automation.ControlType]::ListItem)
    $cond = New-Object System.Windows.Automation.AndCondition(
        $isItem, (New-Object System.Windows.Automation.OrCondition($withExt, $withoutExt)))
    for ($i = 0; $i -lt 25; $i++) {
        $item = $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $cond)
        if ($item) { return $item }
        Start-Sleep -Milliseconds 300
    }
    return $null
}

function StartDragFrom($item, [switch]$OnDesktop) {
    $r = $item.Current.BoundingRectangle
    $x = [int]($r.X + [Math]::Min(24, $r.Width / 2)); $y = [int]($r.Y + [Math]::Min(24, $r.Height / 2))
    L "grab at $x,$y"
    $script:grab = @($x, $y)
    if (-not $OnDesktop -and -not (Confirm-GrabPoint $item $x $y)) { throw "another window stays over the item at $x,$y" }
    [void][PeelGuard]::Place($x, $y); Start-Sleep -Milliseconds 250
    MoveTo $x $y; Start-Sleep -Milliseconds 120
    [PeelGuard]::Down(); Start-Sleep -Milliseconds 120
    for ($i = 1; $i -le 14; $i++) {
        MoveTo ($x + $i * 14) ($y + $i * 7)
        Start-Sleep -Milliseconds 30
    }
}


$modifiers = @('Shift', 'Ctrl', 'Alt')
$times = [System.Collections.ArrayList]::new()

function Hits($path, $pattern) {
    if (-not (Test-Path $path)) { return 0 }
    return @(Select-String -LiteralPath $path -Pattern $pattern).Count
}

function PlayGame($mode) {
    $log = Join-Path $Dir "game-$mode.log"
    $game = Start-Process powershell.exe -WindowStyle Hidden -PassThru -ArgumentList @('-NoProfile', '-ExecutionPolicy', 'Bypass',
        '-File', "`"$(Join-Path $PSScriptRoot 'game-window.ps1')`"", '-Log', "`"$log`"", '-Mode', $mode)
    try {
        $deadline = (Get-Date).AddSeconds(20)
        while ((Hits $log ' ready ') -eq 0 -and (Get-Date) -lt $deadline) { Wait-Gui 100 }
        $handle = [long]((Select-String -LiteralPath $log -Pattern ' ready (\d+)').Matches[0].Groups[1].Value)
        if ([In]::GetForegroundWindow().ToInt64() -ne $handle) { [void][PeelGuard]::Front($handle) }
        Wait-Gui 400
        if ([In]::GetForegroundWindow().ToInt64() -ne $handle) { throw "the $mode test window did not get the focus" }
        $lost = Hits $log 'focus lost'
        $shown = CountLog 'wheel shown at'
        $windows = 0

        $screen = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
        $x = $screen.X + 400; $y = $screen.Y + 300
        MoveTo $x $y
        foreach ($modifier in $modifiers) {
            [PeelGuard]::Down()
            for ($i = 1; $i -le 8; $i++) { MoveTo ($x + $i * 12) ($y + $i * 5); Start-Sleep -Milliseconds 20 }
            [PeelGuard]::Tap($modifierKeys[$modifier])
            # Past the 600 ms a tap waits for a drag to start.
            for ($i = 8; $i -ge -24; $i--) {
                MoveTo ($x + $i * 6) ($y + $i * 3)
                $windows = [Math]::Max($windows, [In]::Windows($peelProcess.Id))
                Start-Sleep -Milliseconds 20
            }
            [PeelGuard]::Up()
            Wait-Gui 100
        }
        $taps = @('ShiftKey', 'ControlKey', 'Menu' | Where-Object { (Hits $log "key $_") -gt 0 })
        [PeelGuard]::Hotkey()
        for ($i = 0; $i -lt 30; $i++) { $windows = [Math]::Max($windows, [In]::Windows($peelProcess.Id)); Wait-Gui 50 }

        Check "$mode game: no wheel" ((CountLog 'wheel shown at') -eq $shown) "wheels shown: $((CountLog 'wheel shown at') - $shown)"
        Check "$mode game: no Peel window at all" ($windows -eq 0) "most Peel windows visible at once: $windows"
        Check "$mode game: keeps the focus" (([In]::GetForegroundWindow().ToInt64() -eq $handle) -and ((Hits $log 'focus lost') -eq $lost)) "focus lost $((Hits $log 'focus lost') - $lost) time(s)"
        Check "$mode game: gets every key and click" (($taps.Count -eq 3) -and ((Hits $log 'mouse down') -ge 3) -and ((Hits $log 'mouse up') -ge 3)) "keys seen: $($taps -join ',')"
        Check "$mode game: gets the Ctrl+Alt+Enter chord" ((Hits $log 'key Return chord') -eq 1) "chords seen: $(Hits $log 'key Return chord')"
    }
    finally {
        Set-Content "$log.stop" ''
        if (-not $game.WaitForExit(5000)) { Stop-Process -Id $game.Id -Force -ErrorAction SilentlyContinue }
    }
}

# Mid drag: hover the taskbar button of the cover window until Windows brings
# it to the front, then move over it, as a person dragging to another app does.
function HoverCoverToFront($handle, $grab) {
    $class = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::ClassNameProperty, 'Shell_TrayWnd')
    $isButton = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
        [System.Windows.Automation.ControlType]::Button)
    $tray = [System.Windows.Automation.AutomationElement]::RootElement.FindFirst([System.Windows.Automation.TreeScope]::Children, $class)
    $buttons = @($tray.FindAll([System.Windows.Automation.TreeScope]::Descendants, $isButton))
    # A grouped button can carry the name of the program instead of the window.
    $button = @($buttons | Where-Object { $_.Current.Name -like '*PeelFakeGame*' }) + @($buttons | Where-Object { $_.Current.Name -like '*PowerShell*' }) | Select-Object -First 1
    if (-not $button) { throw 'the cover window has no taskbar button' }
    $r = $button.Current.BoundingRectangle
    $x = [int]($r.X + $r.Width / 2); $y = [int]($r.Y + $r.Height / 2)
    GlideTo $x $y 12
    for ($i = 0; $i -lt 40 -and [In]::GetForegroundWindow().ToInt64() -ne $handle; $i++) { MoveTo ($x + ($i % 2)) $y; Start-Sleep -Milliseconds 80 }
    $screen = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
    GlideTo ($screen.X + 700) ($screen.Y + 400) 10
    Wait-Gui 300
    $front = [In]::GetForegroundWindow().ToInt64(); $over = [PeelGuard]::RootAt($grab[0], $grab[1])
    Check 'covered drag: another window is in front and over the grab point' (($front -eq $handle) -and ($over -eq $handle)) "cover $handle, in front $front, at the grab point $over"
}

# Every wheel in one drag, twice round, timed from the key press to the wheel.
function OpenWheels($where, $item, [switch]$OnDesktop, [long]$Cover = 0) {
    StartDragFrom $item -OnDesktop:$OnDesktop
    if ($Cover) { HoverCoverToFront $Cover $script:grab }
    foreach ($modifier in ($modifiers + $modifiers)) {
        $seen = CountLog 'wheel shown at'
        $pressed = Get-Date
        [PeelGuard]::Tap($modifierKeys[$modifier])
        $line = WaitLog '(?m)^(\S+) wheel shown at (-?\d+),(-?\d+)' 3000 ($seen + 1)
        Check "$where drag: $modifier opens a wheel" ($line -ne $null) "$($line.Value)"
        if ($line) {
            $null = $times.Add([Math]::Round(([datetime]::ParseExact($line.Groups[1].Value, 'HH:mm:ss.fff', $null).TimeOfDay - $pressed.TimeOfDay).TotalMilliseconds, 1))
            $hidden = CountLog 'wheel hidden'
            [PeelGuard]::Tap($modifierKeys[$modifier])
            [void](WaitLog 'wheel hidden' 2000 ($hidden + 1))
            Wait-Gui 250
        }
    }
    [PeelGuard]::Tap($VkEsc)
    Wait-Gui 200
    [PeelGuard]::Up()
    Wait-Gui 500
}

$peelProcess = $null
$originalCursor = [System.Windows.Forms.Cursor]::Position
try {
    . (Join-Path $PSScriptRoot 'e2e-hygiene.ps1')
    Set-Content -Path (Join-Path $test $Source) -Value 'Peel game test' -Encoding UTF8
    Start-GuiGuard -Dir $Dir -RunDir $GuardDir -PauseInstalledFor $App -IdleSeconds $IdleSeconds -IdleTimeout $IdleTimeout -Log { param($m) L $m }
    $originalCursor = [System.Windows.Forms.Cursor]::Position
    $env:PEEL_CLI = $Fake
    $env:PEEL_FAKE_OPTIONS = $Options
    $env:PEEL_LOG = $peelLog
    $env:PEEL_EXIT_AFTER = '300'
    $peelProcess = Start-Process $App -PassThru
    Check 'app starts' ((WaitLog 'hooks installed mouse=True keyboard=True' 15000) -ne $null) $App
    Check 'registry preloads' ((WaitLog 'registry preloaded' 20000) -ne $null) 'registry preloaded in the log'
    Wait-Gui 500

    if ($Part -ne 'drag') { foreach ($mode in 'hidden', 'borderless', 'windowed') { PlayGame $mode } }

    if ($Part -ne 'game') {
        CloseTestExplorer
        Start-Process explorer.exe $test | Out-Null
        Wait-Gui 3000
        $item = FindItem $Source
        if (-not $item) { throw "$Source is not visible in Explorer" }
        OpenWheels 'Explorer' $item
        CloseTestExplorer

        $coverLog = Join-Path $Dir 'game-cover.log'
        $coverProcess = Start-Process powershell.exe -WindowStyle Hidden -PassThru -ArgumentList @('-NoProfile', '-ExecutionPolicy', 'Bypass',
            '-File', "`"$(Join-Path $PSScriptRoot 'game-window.ps1')`"", '-Log', "`"$coverLog`"", '-Mode', 'cover')
        try {
            $deadline = (Get-Date).AddSeconds(20)
            while ((Hits $coverLog ' ready ') -eq 0 -and (Get-Date) -lt $deadline) { Wait-Gui 100 }
            $cover = [long]((Select-String -LiteralPath $coverLog -Pattern ' ready (\d+)').Matches[0].Groups[1].Value)
            # Explorer opens after the cover, so it starts in front of it.
            Start-Process explorer.exe $test | Out-Null
            Wait-Gui 3000
            $item = FindItem $Source
            if (-not $item) { throw "$Source is not visible in Explorer" }
            OpenWheels 'covered' $item -Cover $cover
        }
        finally {
            Set-Content "$coverLog.stop" ''
            if (-not $coverProcess.WaitForExit(5000)) { Stop-Process -Id $coverProcess.Id -Force -ErrorAction SilentlyContinue }
        }
        CloseTestExplorer

        Set-Content -Path $deskFile -Value 'Peel game test' -Encoding UTF8
        $shell = New-Object -ComObject Shell.Application
        $shell.MinimizeAll()
        Wait-Gui 1500
        try {
            $item = FindItem (Split-Path -Leaf $deskFile)
            if (-not $item) { throw 'the test file is not visible on the desktop' }
            OpenWheels 'desktop' $item -OnDesktop
        }
        finally { $shell.UndoMinimizeALL() }
        $sorted = @($times | Sort-Object)
        if ($sorted.Count) { L ("tap to wheel over $($sorted.Count) openings: median $($sorted[[int][Math]::Floor($sorted.Count / 2)]) ms, worst $($sorted[-1]) ms") }
        Check 'the wheel opens without a felt delay' ($sorted.Count -gt 0 -and $sorted[[int][Math]::Floor($sorted.Count / 2)] -lt 100) "tap to wheel, ms: $($sorted -join ', ')"
    }

    # The app reports its worst callback every 5 s, when it grew.
    Wait-Gui 5500
    $worst = [regex]::Matches((PeelLog), 'worst hook call ([0-9.]+)ms') | ForEach-Object { [double]$_.Groups[1].Value } | Measure-Object -Maximum
    Check 'hook callbacks stay under 10 ms' (($worst.Count -gt 0) -and ($worst.Maximum -lt 10)) "worst hook call $($worst.Maximum)ms"
    Check 'no unhandled exceptions' (-not ((PeelLog) -match 'unhandled')) 'log has no unhandled exception'
}
catch {
    $script:GuiAbort = Get-GuiAbort $_
    if ($script:GuiAbort) { L "ABORTED: $_" } else { Check 'driver completed' $false "$_" }
}
finally {
    # First: end any drag and let go of every button and key (gui-guard.ps1).
    try { L (Stop-GuiGuard).Text } catch { L "teardown failed: $_" }
    Restore-GuiCursor $originalCursor
    if ($peelProcess) { Stop-Process -Id $peelProcess.Id -ErrorAction SilentlyContinue }
    CloseTestExplorer
    Remove-Item $deskFile -ErrorAction SilentlyContinue
    $failed = @($checks | Where-Object { -not $_.ok })
    [pscustomobject]@{
        ok      = ($failed.Count -eq 0 -and -not $script:GuiAbort)
        aborted = $script:GuiAbort
        checks  = $checks
        log     = $peelLog
        when    = (Get-Date).ToString('o')
    } | ConvertTo-Json -Depth 4 | Set-Content $resultPath -Encoding UTF8
    L ("done, {0} of {1} checks passed" -f ($checks.Count - $failed.Count), $checks.Count)
    if ($failed.Count -gt 0) { exit 1 }
    exit 0
}
