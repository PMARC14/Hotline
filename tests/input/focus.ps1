<#
Real-input checks of the panel's focus behaviour on this PC: the Copilot key (sent as LWin+LShift+F23, what the key sends)
and real mouse clicks. They take over the keyboard and mouse for about a minute per check: run them only when the PC's
owner agrees, and don't touch the PC meanwhile. The installed Hotline is tested (scripts/install.sh first for a local build).

  powershell -File tests\input\focus.ps1                     click-away and quick close (default)
  powershell -File tests\input\focus.ps1 -Checks click,child  child: kills Hotline during an agy or CLI turn (spends one turn)
  powershell -File tests\input\focus.ps1 -Runs 3

The script relaunches itself hidden: Windows gives focus back to the console that sent the input, so a run from a
terminal sees that terminal take focus instead of the app the user was in. It opens a File Explorer window of its own as
"the app you were in", closes it at the end and leaves the panel closed. Exit code: the number of failed checks.
#>
param(
    [string] $Checks = 'click,quick', # comma-separated: click, quick, child
    [int] $Runs = 5,
    [switch] $Detached
)

$list = @($Checks -split '[,\s]+' | Where-Object { $_ })
$unknown = @($list | Where-Object { $_ -notin 'click', 'quick', 'child' })
if ($unknown) { Write-Error "unknown check: $($unknown -join ', ') (use click, quick, child)"; exit 98 }

if (-not $Detached) {
    $out = Join-Path ([IO.Path]::GetTempPath()) "hotline-focus-$PID.txt"
    $argList = "-NoProfile -ExecutionPolicy Bypass -File `"$PSCommandPath`" -Detached -Runs $Runs -Checks $($list -join ',')"
    Write-Host "Running hidden (about $([Math]::Ceiling($list.Count * $Runs * 6 / 60 + 0.5)) min): don't use the keyboard or mouse."
    $p = Start-Process powershell -ArgumentList $argList -WindowStyle Hidden -PassThru -RedirectStandardOutput $out
    $p.WaitForExit()
    Get-Content $out; Remove-Item $out -ErrorAction SilentlyContinue
    exit $p.ExitCode
}

if (-not ('HotlineInput' -as [type])) {
    Add-Type @'
using System; using System.Runtime.InteropServices; using System.Text; using System.Threading;
public static class HotlineInput {
  [StructLayout(LayoutKind.Sequential)] public struct INPUT { public uint type; public U u; }
  [StructLayout(LayoutKind.Explicit)] public struct U { [FieldOffset(0)] public MI mi; [FieldOffset(0)] public KI ki; }
  [StructLayout(LayoutKind.Sequential)] public struct MI { public int dx, dy; public uint data, flags, time; public IntPtr extra; }
  [StructLayout(LayoutKind.Sequential)] public struct KI { public ushort vk, scan; public uint flags, time; public IntPtr extra; }
  [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L, T, R, B; }
  [DllImport("user32.dll")] static extern uint SendInput(uint n, INPUT[] i, int size);
  [DllImport("user32.dll")] static extern bool SetCursorPos(int x, int y);
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
  [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
  [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
  [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
  [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
  [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint f);
  delegate bool P(IntPtr h, IntPtr l);
  [DllImport("user32.dll")] static extern bool EnumWindows(P p, IntPtr l);
  [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
  [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int n);
  [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
  static void Send(INPUT[] i) { SendInput((uint)i.Length, i, Marshal.SizeOf(typeof(INPUT))); }
  static void Key(ushort vk, bool up) { var i = new INPUT { type = 1 }; i.u.ki.vk = vk; i.u.ki.flags = up ? 2u : 0u; Send(new[] { i }); }
  /// <summary>The Copilot key: LWin+LShift+F23 down, held briefly, released.</summary>
  public static void CopilotKey() { Key(0x5B, false); Key(0xA0, false); Key(0x86, false); Thread.Sleep(120); Key(0x86, true); Key(0xA0, true); Key(0x5B, true); }
  public static void Type(string text) { foreach (var ch in text) { var d = new INPUT { type = 1 }; d.u.ki.scan = ch; d.u.ki.flags = 4; var u = d; u.u.ki.flags = 6; Send(new[] { d, u }); Thread.Sleep(15); } }
  public static void Enter() { Key(0x0D, false); Key(0x0D, true); }
  public static void Click(int x, int y) {
    SetCursorPos(x, y); Thread.Sleep(80);
    var d = new INPUT { type = 0 }; d.u.mi.flags = 2; var u = new INPUT { type = 0 }; u.u.mi.flags = 4; Send(new[] { d, u });
  }
  /// <summary>Brings a window above the others without needing the foreground (topmost, then not).</summary>
  public static void Raise(IntPtr h) { SetWindowPos(h, new IntPtr(-1), 0, 0, 0, 0, 3); SetWindowPos(h, new IntPtr(-2), 0, 0, 0, 0, 3); }
  /// <summary>On screen for the user: visible and not minimized (Windows counts a minimized window as visible).</summary>
  public static bool OnScreen(IntPtr h) { return IsWindowVisible(h) && !IsIconic(h); }
  public static IntPtr Find(uint pid, string cls, string title) {
    IntPtr found = IntPtr.Zero;
    EnumWindows((h, l) => { uint p; GetWindowThreadProcessId(h, out p); var c = new StringBuilder(256); GetClassName(h, c, 256); var t = new StringBuilder(512); GetWindowText(h, t, 512);
      if ((pid == 0 || p == pid) && c.ToString() == cls && (string.IsNullOrEmpty(title) || t.ToString() == title)) { found = h; return false; } return true; }, IntPtr.Zero);
    return found;
  }
}
'@
}
[HotlineInput]::SetProcessDPIAware() | Out-Null

function Find-Panel {
    $hot = Get-Process Hotline -ErrorAction SilentlyContinue
    if (-not $hot) { Start-Process 'hotline://tray'; Start-Sleep -Seconds 6; $hot = Get-Process Hotline -ErrorAction SilentlyContinue }
    if (-not $hot) { return [IntPtr]::Zero }
    [HotlineInput]::Find([uint32]$hot.Id, 'WinUIDesktopWin32WindowClass', 'Hotline')
}

$script:fails = 0
function Check([string] $name, [bool] $ok, [string] $detail = '') {
    if (-not $ok) { $script:fails++ }
    '{0,-60} {1} {2}' -f $name, $(if ($ok) { 'ok  ' } else { 'FAIL' }), $detail
}

# "The app you were in": a File Explorer window of a folder of our own, so the clicks never land in anything of the user's.
$folder = Join-Path ([IO.Path]::GetTempPath()) 'hotline-focus-test'
New-Item -ItemType Directory -Force $folder | Out-Null
$shell = New-Object -ComObject Shell.Application
function Close-Explorer { $shell.Windows() | Where-Object { $_.LocationURL -like '*hotline-focus-test' } | ForEach-Object { $_.Quit() } }
Close-Explorer
Start-Process explorer.exe $folder; Start-Sleep -Milliseconds 2500
$explorer = [HotlineInput]::Find(0, 'CabinetWClass', "$folder - File Explorer")
$panel = Find-Panel
if ($panel -eq [IntPtr]::Zero -or $explorer -eq [IntPtr]::Zero) { "setup failed: panel=$panel explorer=$explorer"; Close-Explorer; exit 99 }
$r = New-Object HotlineInput+RECT; [HotlineInput]::GetWindowRect($explorer, [ref]$r) | Out-Null
$x = $r.L + 60; $y = $r.T + 60 # top left of the Explorer window, away from the panel (bottom centre)
function Be-InExplorer { [HotlineInput]::Raise($explorer); [HotlineInput]::Click($x, $y); Start-Sleep -Milliseconds 800 }
function Foreground { $h = [HotlineInput]::GetForegroundWindow(); if ($h -eq $panel) { 'panel' } elseif ($h -eq $explorer) { 'Explorer' } else { "other($h)" } }

try {
    if ($list -contains 'click') {
        for ($i = 1; $i -le $Runs; $i++) {
            Be-InExplorer
            [HotlineInput]::CopilotKey(); Start-Sleep -Milliseconds 3000
            Check "click $i : stays open 3 s after the key" ([HotlineInput]::OnScreen($panel))
            [HotlineInput]::Click($x, $y); Start-Sleep -Milliseconds 1200
            Check "click $i : closes after a click into Explorer" (-not [HotlineInput]::OnScreen($panel))
        }
    }
    if ($list -contains 'quick') {
        for ($i = 1; $i -le $Runs; $i++) {
            Be-InExplorer
            [HotlineInput]::CopilotKey(); Start-Sleep -Milliseconds 500
            [HotlineInput]::CopilotKey(); Start-Sleep -Milliseconds 900
            $f = Foreground
            Check "quick $i : the second press closes it, focus back in Explorer" ((-not [HotlineInput]::OnScreen($panel)) -and $f -eq 'Explorer') "foreground=$f"
            [HotlineInput]::CopilotKey(); Start-Sleep -Milliseconds 1500
            Check "quick $i : the next press opens it" ([HotlineInput]::OnScreen($panel))
            [HotlineInput]::Click($x, $y); Start-Sleep -Milliseconds 1000
        }
    }
    if ($list -contains 'child') {
        # One turn on the default connection; Hotline is then ended the hard way: its CLI and everything under it must go too.
        $hotPid = (Get-Process Hotline).Id
        Be-InExplorer
        [HotlineInput]::CopilotKey(); Start-Sleep -Milliseconds 2000
        [HotlineInput]::Type('hi'); [HotlineInput]::Enter()
        $kids = @()
        for ($w = 0; $w -lt 40 -and $kids.Count -eq 0; $w++) {
            Start-Sleep -Milliseconds 250
            $kids = @(Get-CimInstance Win32_Process -Filter "ParentProcessId=$hotPid" | Where-Object { $_.Name -match 'agy|node|claude|codex' })
        }
        Check 'child: a CLI started under Hotline' ($kids.Count -gt 0) (($kids | ForEach-Object { $_.Name }) -join ', ')
        $tree = @($kids | ForEach-Object { $_.ProcessId })
        foreach ($k in $kids) { $tree += @(Get-CimInstance Win32_Process -Filter "ParentProcessId=$($k.ProcessId)" | ForEach-Object { $_.ProcessId }) }
        Stop-Process -Id $hotPid -Force
        $left = $tree
        for ($w = 0; $w -lt 20 -and $left.Count -gt 0; $w++) { Start-Sleep -Milliseconds 250; $left = @($tree | Where-Object { Get-Process -Id $_ -ErrorAction SilentlyContinue }) }
        Check 'child: the whole CLI tree ends with Hotline' ($left.Count -eq 0) "left: $($left -join ',')"
        Start-Process 'hotline://tray'; Start-Sleep -Seconds 6
        Check 'child: Hotline starts again in the tray' ([bool](Get-Process Hotline -ErrorAction SilentlyContinue))
        $panel = Find-Panel
    }
}
finally {
    if ($panel -ne [IntPtr]::Zero -and [HotlineInput]::OnScreen($panel)) { [HotlineInput]::Click($x, $y); Start-Sleep -Milliseconds 1200 }
    Close-Explorer
}
"failures: $script:fails"
exit $script:fails
