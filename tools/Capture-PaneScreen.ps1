# Captures what one Agent Dock pane shows, as text, read through the dock's own screen reader. Read only: it
# types nothing and presses no key. Use it to bring back how an agent draws something (a question with its
# choices, a menu) so the dock can be taught to read it.
#   powershell -NoProfile -ExecutionPolicy Bypass -File Capture-PaneScreen.ps1 -List
#   powershell -NoProfile -ExecutionPolicy Bypass -File Capture-PaneScreen.ps1 -PaneTitle <part of the title> [-DockPid 1234] [-Label "what is on screen"]
# Output: pane-screen.txt beside this script (each run adds a block). The screen can hold whatever the pane
# shows: read it before sending it anywhere.
param([string]$PaneTitle = '', [int]$DockPid = 0, [string]$Label = 'screen', [switch]$List)

if ($DockPid -gt 0) { $dock = Get-Process -Id $DockPid -ErrorAction SilentlyContinue }
else { $dock = Get-Process AgentDockStandalone -ErrorAction SilentlyContinue | Sort-Object StartTime -Descending | Select-Object -First 1 }
if (-not $dock) { Write-Host 'Agent Dock is not running.'; exit 1 }
Add-Type -TypeDefinition @"
using System; using System.Collections.Generic; using System.Runtime.InteropServices; using System.Text;
public static class CapPaneWin {
    delegate bool EP(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumWindows(EP f, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr p, EP f, IntPtr l);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint p);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
    [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(uint a, bool i, int pid);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageName(IntPtr h, int f, StringBuilder s, ref int n);
    // The exe path even of an administrator process (0x1000 = PROCESS_QUERY_LIMITED_INFORMATION).
    public static string ImagePath(int pid) {
        IntPtr h = OpenProcess(0x1000, false, pid);
        if (h == IntPtr.Zero) return null;
        try { StringBuilder s = new StringBuilder(1024); int n = s.Capacity; return QueryFullProcessImageName(h, 0, s, ref n) ? s.ToString() : null; }
        finally { CloseHandle(h); }
    }
    public static List<string> Panes(uint pid) {
        List<string> l = new List<string>();
        EnumWindows(delegate(IntPtr top, IntPtr x) {
            uint p; GetWindowThreadProcessId(top, out p);
            if (p != pid) return true;
            EnumChildWindows(top, delegate(IntPtr c, IntPtr y) {
                StringBuilder s = new StringBuilder(256); GetClassName(c, s, 256);
                if (s.ToString() == "CASCADIA_HOSTING_WINDOW_CLASS") { StringBuilder t = new StringBuilder(256); GetWindowText(c, t, 256); l.Add(c.ToInt64() + "|" + t); }
                return true; }, IntPtr.Zero);
            return true; }, IntPtr.Zero);
        return l;
    }
}
"@

$exe = $dock.Path
if (-not $exe) { $exe = [CapPaneWin]::ImagePath($dock.Id) }
if (-not $exe) { Write-Host 'The dock''s exe cannot be found.'; exit 1 }
$panes = [CapPaneWin]::Panes([uint32]$dock.Id)
Write-Host "Panes in the dock (process $($dock.Id)):"; $panes | ForEach-Object { Write-Host "  $_" }
if ($List) { exit 0 }
if ($PaneTitle -eq '') { Write-Host 'Name the pane with -PaneTitle (nothing was read).'; exit 1 }
$pick = $panes | Where-Object { $_ -like "*$PaneTitle*" } | Select-Object -First 1
if (-not $pick) { Write-Host "No pane matches '$PaneTitle'."; exit 1 }
$hwnd = [IntPtr][long]($pick.Split('|')[0])

$asm = [Reflection.Assembly]::LoadFile($exe)
$ci  = $asm.GetType('AgentDockStandalone.cConsoleInput')
$lines = $ci.GetMethod('ReadScreen').Invoke($null, [object[]]@($hwnd))
$out = Join-Path $PSScriptRoot 'pane-screen.txt'
Add-Content $out "`r`n===== $Label | $(Get-Date -Format s) | pane: $($pick.Split('|')[1]) =====" -Encoding UTF8
if ($lines -eq $null) { Add-Content $out '(the screen could not be read)' -Encoding UTF8; Write-Host 'The screen could not be read.'; exit 1 }
$i = 0; foreach ($l in $lines) { Add-Content $out ('{0:00}|{1}' -f $i, $l) -Encoding UTF8; $i++ }
Write-Host "Saved $i lines to $out"
