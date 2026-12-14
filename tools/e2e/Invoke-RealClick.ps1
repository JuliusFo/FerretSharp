<#
.SYNOPSIS
    Real Windows mouse input (SendInput) at a CSS position in a test instance: click, double click, right or middle
    click, drag or only hover. The input goes through the WPF host like the user's mouse (docs/e2e-testing.md, level 3).

.DESCRIPTION
    Take the position from getBoundingClientRect via CDP (cdp.mjs); screen = ClientToScreen(window) + CSS * DPR.
    Before any input the script brings the window to the front and stops if Windows refuses (the input would land in
    the window on top) or if another window lies under the point (a new instance on another screen). Run
    Test-InjectedInput.ps1 first: with an anti-cheat filter active only moves arrive. -Shift/-Ctrl/-Alt hold Shift/Ctrl/Alt during the click,
    -Key presses a key after it (Esc closing a dialog), both as real keyboard input.

    Holding the window in front gives the focus back to the last focused field; blur it via CDP first if a menu
    could open and cover the target.

    Only clicks into a process whose executable lies below <Root>\app, like Stop-TestInstance.ps1: the id of the user's own
    instance would click for real into it - connections, commit, Prod (review 3.70.0, A25).

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File tools/e2e/Invoke-RealClick.ps1 -Root <scratch>\e2e -ProcessId 12345 -X 188 -Y 22.5

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File tools/e2e/Invoke-RealClick.ps1 -Root <scratch>\e2e -ProcessId 12345 -X 40 -Y 300 -ToX 40 -ToY 420
#>
param(
    # The folder Start-TestInstance.ps1 was given: the test instance runs from <Root>\app.
    [Parameter(Mandatory)][string]$Root,
    # Process id of the test instance (Start-TestInstance.ps1).
    [Parameter(Mandatory)][int]$ProcessId,
    # With several windows (WP-112): the handle of the window to click in; it must belong to the process. Default: the
    # process's main window as Windows reports it.
    [long]$Window = 0,
    # Position in CSS pixels of the page.
    [Parameter(Mandatory)][double]$X,
    [Parameter(Mandatory)][double]$Y,
    # window.devicePixelRatio of the page.
    [double]$Dpr = 1,
    [ValidateSet('Left', 'Right', 'Middle')][string]$Button = 'Left',
    # 2 = double click, 3 = triple click. With -ToX/-ToY: clicks before the drag, whose press then counts on (detail 2…).
    [ValidateRange(1, 3)][int]$Clicks = 1,
    # With -Clicks 2 or 3 (no drag): milliseconds between releasing and the next press. 60 is faster than a person; about
    # 200 lets the page redraw in between, as with a real double click (RepoBoard code review WP-27, M1). Below the double-click time.
    [ValidateRange(10, 450)][int]$GapMs = 60,
    # Drags with the button held from X,Y to ToX,ToY (CSS pixels) in small steps.
    [double]$ToX = [double]::NaN,
    [double]$ToY = [double]::NaN,
    # With -ToX/-ToY: passes this point on the way (CSS pixels, may lie outside the window: a drag that leaves the window
    # and comes back; RepoBoard WP-26, here WP-95). Only the start and the end must lie in the test instance.
    [double]$ViaX = [double]::NaN,
    [double]$ViaY = [double]::NaN,
    # With -ToX/-ToY: keeps the button down this long at the end before releasing (auto-scroll near an edge).
    [int]$HoldMs = 0,
    # With -ToX/-ToY: the end may lie over another window of the test instance (a tab dragged out of its window onto
    # its tab window, WP-115) - never over a window of another process.
    [switch]$EndInInstance,
    # Only moves the mouse there (hover).
    [switch]$MoveOnly,
    # Holds Shift during the click (Shift+click: a range).
    [switch]$Shift,
    # Holds Ctrl during the click (Ctrl+click: an FK jump into a tab that stays, WP-90).
    [switch]$Ctrl,
    # Holds Alt during the click (Alt+click on a header: sort descending).
    [switch]$Alt,
    # A key pressed after the click (or after the move with -MoveOnly): Escape, Enter, Tab, Down.
    [ValidateSet('', 'Escape', 'Enter', 'Tab', 'Down')][string]$Key = ''
)
$ErrorActionPreference = 'Stop'
$src = @'
using System;
using System.Runtime.InteropServices;
public static class RealInput {
  [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
  [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
  [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
  [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
  // The process of the window in front: the test instance's own dialogs count as in front too.
  public static uint ForegroundProcess() { uint pid; GetWindowThreadProcessId(GetForegroundWindow(), out pid); return pid; }
  [DllImport("user32.dll")] public static extern bool ClientToScreen(IntPtr h, ref POINT p);
  [DllImport("user32.dll")] public static extern IntPtr WindowFromPoint(POINT p);
  [DllImport("user32.dll")] public static extern IntPtr GetAncestor(IntPtr h, uint f);
  [DllImport("user32.dll")] public static extern int GetSystemMetrics(int i);
  [DllImport("user32.dll", SetLastError=true)] static extern uint SendInput(uint n, INPUT[] i, int size);
  [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; }
  [StructLayout(LayoutKind.Sequential)] struct MOUSEINPUT { public int dx, dy; public uint data, flags, time; public IntPtr extra; }
  // x64: type + MOUSEINPUT = 40 bytes; another size makes SendInput fail with error 87 and no click arrives.
  [StructLayout(LayoutKind.Sequential)] struct KEYBDINPUT { public ushort vk, scan; public uint flags, time; public IntPtr extra; }
  [StructLayout(LayoutKind.Explicit, Size=40)] struct INPUT { [FieldOffset(0)] public uint type; [FieldOffset(8)] public MOUSEINPUT mi; [FieldOffset(8)] public KEYBDINPUT ki; }
  public static void Key(ushort vk, bool up) {
    var i = new INPUT[1]; i[0].type = 1; i[0].ki.vk = vk; i[0].ki.flags = up ? 0x0002u : 0u;
    if (SendInput(1, i, 40) != 1) throw new InvalidOperationException("SendInput failed, error " + Marshal.GetLastWin32Error());
  }
  public static void Mouse(uint flags, int dx, int dy) {
    var i = new INPUT[1]; i[0].type = 0; i[0].mi.flags = flags; i[0].mi.dx = dx; i[0].mi.dy = dy;
    if (SendInput(1, i, 40) != 1) throw new InvalidOperationException("SendInput failed, error " + Marshal.GetLastWin32Error());
  }
  // Absolute move over the whole virtual desktop (screens left of or above the primary one have negative coordinates).
  public static void MoveTo(POINT p) {
    int vx = GetSystemMetrics(76), vy = GetSystemMetrics(77), vw = GetSystemMetrics(78), vh = GetSystemMetrics(79);
    Mouse(0x8000 | 0x4000 | 0x0001, (int)((p.X - vx) * 65535L / (vw - 1)), (int)((p.Y - vy) * 65535L / (vh - 1)));
  }
}
'@
Add-Type $src
[RealInput]::SetProcessDPIAware() | Out-Null

$app = (Join-Path ([IO.Path]::GetFullPath($Root)) 'app').TrimEnd('\') + '\'
$process = Get-Process -Id $ProcessId
if (-not $process.Path -or -not $process.Path.StartsWith($app, [StringComparison]::OrdinalIgnoreCase)) {
    throw "Process $ProcessId ($($process.Path)) is not a test instance below $app - no input sent."
}

$window = if ($Window -ne 0) { [IntPtr]$Window } else { $process.MainWindowHandle }
if ($window -eq [IntPtr]::Zero) { throw "Process $ProcessId has no window." }
[uint32]$owner = 0
[RealInput]::GetWindowThreadProcessId($window, [ref]$owner) | Out-Null
if ($owner -ne $ProcessId) { throw "Window $window does not belong to process $ProcessId - no input sent." }

function ScreenPoint([double]$cssX, [double]$cssY, [switch]$AnyOfInstance) {
    $p = New-Object RealInput+POINT
    $p.X = [int][Math]::Round($cssX * $Dpr); $p.Y = [int][Math]::Round($cssY * $Dpr)
    [RealInput]::ClientToScreen($window, [ref]$p) | Out-Null
    $under = [RealInput]::GetAncestor([RealInput]::WindowFromPoint($p), 2)
    [uint32]$underProcess = 0
    [RealInput]::GetWindowThreadProcessId($under, [ref]$underProcess) | Out-Null
    if ($under -ne $window -and -not ($AnyOfInstance -and $underProcess -eq $ProcessId)) {
        throw "Another window lies under ($($p.X), $($p.Y)) - stopped before any input."
    }
    $p
}

[RealInput]::SetForegroundWindow($window) | Out-Null
Start-Sleep -Milliseconds 300
if ([RealInput]::GetForegroundWindow() -ne $window) { throw 'Windows refused to bring the test instance to the front - stopped before any input.' }

$start = ScreenPoint $X $Y
$drag = -not [double]::IsNaN($ToX)
$end = if ($drag) { ScreenPoint $ToX $ToY -AnyOfInstance:$EndInInstance }
$via = $null
if ($drag -and -not [double]::IsNaN($ViaX)) {
    $via = New-Object RealInput+POINT
    $via.X = [int][Math]::Round($ViaX * $Dpr); $via.Y = [int][Math]::Round($ViaY * $Dpr)
    [RealInput]::ClientToScreen($window, [ref]$via) | Out-Null
}
$flags = @{ Left = 0x0002, 0x0004; Right = 0x0008, 0x0010; Middle = 0x0020, 0x0040 }[$Button]

[RealInput]::MoveTo($start)
Start-Sleep -Milliseconds 80
if ($Shift) { [RealInput]::Key(0x10, $false); Start-Sleep -Milliseconds 40 }
if ($Ctrl) { [RealInput]::Key(0x11, $false); Start-Sleep -Milliseconds 40 }
if ($Alt) { [RealInput]::Key(0x12, $false); Start-Sleep -Milliseconds 40 }
try {
if (-not $MoveOnly) {
    if ($drag) {
        for ($i = 1; $i -lt $Clicks; $i++) {
            [RealInput]::Mouse($flags[0], 0, 0); Start-Sleep -Milliseconds 40
            [RealInput]::Mouse($flags[1], 0, 0); Start-Sleep -Milliseconds 60
        }
        [RealInput]::Mouse($flags[0], 0, 0)
        $legs = @(if ($via) { @($start, $via), @($via, $end) } else { , @($start, $end) })
        foreach ($leg in $legs) {
            for ($i = 1; $i -le 10; $i++) {
                $p = New-Object RealInput+POINT
                $p.X = $leg[0].X + [int](($leg[1].X - $leg[0].X) * $i / 10); $p.Y = $leg[0].Y + [int](($leg[1].Y - $leg[0].Y) * $i / 10)
                [RealInput]::MoveTo($p)
                Start-Sleep -Milliseconds 30
            }
        }
        if ($HoldMs -gt 0) { Start-Sleep -Milliseconds $HoldMs }
        [RealInput]::Mouse($flags[1], 0, 0)
    } else {
        for ($i = 0; $i -lt $Clicks; $i++) {
            [RealInput]::Mouse($flags[0], 0, 0); Start-Sleep -Milliseconds 40
            [RealInput]::Mouse($flags[1], 0, 0); Start-Sleep -Milliseconds $GapMs
        }
    }
}
} finally {
    # Never leave Shift, Ctrl or Alt down on the user's desktop, whatever failed (RepoBoard, second review pass R1).
    if ($Alt) { Start-Sleep -Milliseconds 40; [RealInput]::Key(0x12, $true) }
    if ($Ctrl) { Start-Sleep -Milliseconds 40; [RealInput]::Key(0x11, $true) }
    if ($Shift) { Start-Sleep -Milliseconds 40; [RealInput]::Key(0x10, $true) }
}
if ($Key) {
    $vk = @{ Escape = 0x1B; Enter = 0x0D; Tab = 0x09; Down = 0x28 }[$Key]
    Start-Sleep -Milliseconds 80
    # The click may have brought another program to the front; an Enter there would confirm its dialog (code review of WP-95).
    if ([RealInput]::ForegroundProcess() -ne $ProcessId) { throw "After the click another program is in front - $Key not sent." }
    [RealInput]::Key($vk, $false); Start-Sleep -Milliseconds 40; [RealInput]::Key($vk, $true)
}
Start-Sleep -Milliseconds 150
$what = if ($MoveOnly) { 'Moved' } elseif ($drag) { "Dragged ($Button, $($Clicks - 1) click(s) before) to ($($end.X), $($end.Y))$(if ($via) { " via ($($via.X), $($via.Y))" }) from" } else { "$Button x$Clicks at" }
$extra = @(if ($Shift) { "with Shift" }) + @(if ($Ctrl) { "with Ctrl" }) + @(if ($Alt) { "with Alt" }) + @(if ($Key) { "then $Key" })
"$what ($($start.X), $($start.Y)) $($extra -join ' '); test instance still in front: $([RealInput]::GetForegroundWindow() -eq $window)"
