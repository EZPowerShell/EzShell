<#
.SYNOPSIS
  Installs EzShell on a throwaway Windows machine and checks it end to end: start, Win key, menu, settings,
  registry switches, update, restore, uninstall.

  It installs software, edits HKCU and presses keys, so it only runs in CI unless you pass -IUnderstand.
  Screenshots, the EzShell log and the setup logs go to -Out.
#>
param(
    [Parameter(Mandatory)] [string] $Setup,
    [Parameter(Mandatory)] [string] $Portable,
    # Installer of the version people have now, to test updating from it.
    [string] $Previous,
    [string] $Out = 'test-results',
    # Only the checks whose name matches this. Installing always runs.
    [string] $Only,
    [switch] $IUnderstand
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
if (-not $env:CI -and -not $IUnderstand) { throw 'This changes your Windows settings and installs EzShell. Pass -IUnderstand to run it anyway.' }

$Setup = (Resolve-Path $Setup).Path
$Portable = (Resolve-Path $Portable).Path
if ($Previous) { $Previous = (Resolve-Path $Previous).Path }
New-Item -ItemType Directory -Force $Out | Out-Null
$Out = (Resolve-Path $Out).Path
$App = "$env:LOCALAPPDATA\Programs\EzShell"
$Exe = "$App\EzShell.exe"
$Data = "$env:APPDATA\EzShell"
$RunKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
$ExplorerKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer'
$AdvancedKey = "$ExplorerKey\Advanced"
$SearchKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Search'
# Something only that page shows, in page order (Ctrl+1 to Ctrl+6).
$SettingsPages = 'Classic preset', 'Use the classic Start menu', 'Taskbar style', 'Classic context menus', 'Trim memory when idle', 'Open GitHub'

Add-Type -AssemblyName System.Windows.Forms, System.Drawing, UIAutomationClient, UIAutomationTypes
Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class Input {
    [DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, System.Text.StringBuilder s, int n);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] public static extern short GetAsyncKeyState(int vk);
    [DllImport("user32.dll")] static extern void mouse_event(uint flags, int x, int y, uint data, UIntPtr extra);
    [DllImport("user32.dll")] static extern int GetSystemMetrics(int i);
    public static void Move(int x, int y) { mouse_event(0x8001, (int)((x * 65536L + 32768) / GetSystemMetrics(0)), (int)((y * 65536L + 32768) / GetSystemMetrics(1)), 0, UIntPtr.Zero); }
    public static void MouseDown() { mouse_event(2, 0, 0, 0, UIntPtr.Zero); }
    public static void MouseUp() { mouse_event(4, 0, 0, 0, UIntPtr.Zero); }
    public static void Click() { mouse_event(2, 0, 0, 0, UIntPtr.Zero); System.Threading.Thread.Sleep(60); mouse_event(4, 0, 0, 0, UIntPtr.Zero); }
    static uint Ext(byte vk) { return vk == 0x5B || vk == 0x5C || (vk >= 0x21 && vk <= 0x28) ? 1u : 0u; }
    public static void Down(byte vk) { keybd_event(vk, 0, Ext(vk), UIntPtr.Zero); }
    public static void Up(byte vk) { keybd_event(vk, 0, Ext(vk) | 2u, UIntPtr.Zero); }
    public static void Tap(byte vk) { Down(vk); System.Threading.Thread.Sleep(40); Up(vk); }
    public static string Foreground() {
        var h = GetForegroundWindow(); uint pid; GetWindowThreadProcessId(h, out pid);
        var s = new System.Text.StringBuilder(256); GetWindowText(h, s, 256);
        string p = "?"; try { p = System.Diagnostics.Process.GetProcessById((int)pid).ProcessName; } catch {}
        return p + "|" + s;
    }
}
public static class Taskbar {
    struct RECT { public int L, T, R, B; }
    struct APPBARDATA { public int Size; public IntPtr Hwnd; public uint Msg, Edge; public RECT Rect; public IntPtr Param; }
    [DllImport("shell32.dll")] static extern IntPtr SHAppBarMessage(uint m, ref APPBARDATA d);
    [DllImport("shell32.dll")] static extern int SHQueryUserNotificationState(out int s);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindow(string c, string t);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h, uint c);
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int i);
    [DllImport("user32.dll")] public static extern bool IsZoomed(IntPtr h);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int how);
    public static void Maximize(IntPtr h) { ShowWindow(h, 3); }
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] static extern int GetSystemMetrics(int i);
    public static IntPtr Bar { get { return FindWindow("Shell_TrayWnd", null); } }
    public static void AutoHide(bool on) {
        var d = new APPBARDATA { Hwnd = Bar, Param = (IntPtr)(on ? 1 : 0) }; d.Size = Marshal.SizeOf(d);
        SHAppBarMessage(0xA, ref d);
    }
    // How many pixels of the taskbar are on the screen (it slides off the bottom edge).
    public static int Shown { get { RECT r; GetWindowRect(Bar, out r); return GetSystemMetrics(1) - r.T; } }
    public static bool IsAbove(IntPtr other) {
        for (var h = GetWindow(Bar, 2); h != IntPtr.Zero; h = GetWindow(h, 2)) if (h == other) return true;
        return false;
    }
    public static void Focus(IntPtr h) { Input.Tap(0x07); SetForegroundWindow(h); }
    public static string State(IntPtr w) {
        RECT r; GetWindowRect(w, out r); int q; SHQueryUserNotificationState(out q);
        return string.Format("taskbar shows {0} px and is {1} the window; window {2},{3},{4},{5} style {6:X8} maximized {7}; notification state {8}",
            Shown, IsAbove(w) ? "above" : "below", r.L, r.T, r.R, r.B, GetWindowLong(w, -16), IsZoomed(w), q);
    }
}
'@

$results = [System.Collections.Generic.List[object]]::new()
function Check([string] $Name, [scriptblock] $Body) {
    if ($Only -and $Name -notmatch "$Only|^Desktop is|^Silent install") { return }
    $sw = [Diagnostics.Stopwatch]::StartNew()
    try { & $Body; $ok = $true; $why = '' }
    catch { $ok = $false; $why = "$_" }
    $results.Add([pscustomobject]@{ Result = $(if ($ok) { 'PASS' } else { 'FAIL' }); Check = $Name; Detail = $why })
    Write-Host ("{0}  {1}  ({2:n1}s) {3}" -f $results[-1].Result, $Name, $sw.Elapsed.TotalSeconds, $why)
    if (-not $ok) {
        Shot ("fail-" + ($Name -replace '[^\w]+', '-'))
        Write-Host "      foreground: $([Input]::Foreground()); EzShell processes: $(@(App-Process).Count); last log lines:"
        (Log-Text) -split "`r?`n" | Where-Object { $_ } | Select-Object -Last 12 | ForEach-Object { Write-Host "      | $_" }
    }
}
function Assert($Condition, [string] $Message) { if (-not $Condition) { throw $Message } }
function WaitFor([scriptblock] $Test, [double] $Seconds, [string] $What) {
    $end = [DateTime]::UtcNow.AddSeconds($Seconds)
    while ([DateTime]::UtcNow -lt $end) { $r = & $Test; if ($r) { return $r }; Start-Sleep -Milliseconds 150 }
    throw "timed out after $Seconds s waiting for $What"
}
function Shot([string] $Name) {
    try {
        $b = [System.Windows.Forms.SystemInformation]::VirtualScreen
        $bmp = [System.Drawing.Bitmap]::new($b.Width, $b.Height)
        $g = [System.Drawing.Graphics]::FromImage($bmp)
        $g.CopyFromScreen($b.Location, [System.Drawing.Point]::Empty, $b.Size)
        $bmp.Save("$Out\$Name.png"); $g.Dispose(); $bmp.Dispose()
    } catch { Write-Host "      (no screenshot: $_)" }
}
function RegValue([string] $Key, [string] $Name) {
    if (-not (Test-Path $Key)) { return $null }
    (Get-Item $Key).GetValue($Name, $null, 'DoNotExpandEnvironmentNames')
}
function App-Process { Get-Process EzShell -ErrorAction SilentlyContinue }
function Run-Setup([string] $File, [string] $Log, [string[]] $More = @(), [scriptblock] $Meanwhile = {}) {
    $a = @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/SP-', "/LOG=`"$Out\$Log`"") + $More
    $p = Start-Process $File -ArgumentList $a -PassThru
    & $Meanwhile
    Assert ($p.WaitForExit(180000)) 'setup did not finish in 3 minutes'
    $p.ExitCode
}
function Run-App([string] $Arguments, [int] $Seconds = 45) {
    $p = Start-Process $Exe -ArgumentList $Arguments -PassThru
    if (-not $p.WaitForExit($Seconds * 1000)) { $p.Kill(); throw "EzShell.exe $Arguments did not exit in $Seconds s" }
    $p.ExitCode
}
function Log-Text { if (Test-Path "$Data\ezshell.log") { Get-Content "$Data\ezshell.log" -Raw } else { '' } }
function Window([string] $Title) {
    # Top-level EzShell window with this title that is really on screen.
    $ids = @(App-Process | ForEach-Object Id)
    $all = [System.Windows.Automation.AutomationElement]::RootElement.FindAll('Children', [System.Windows.Automation.Condition]::TrueCondition)
    foreach ($w in $all) {
        try { if ($ids -contains $w.Current.ProcessId -and $w.Current.Name -like $Title -and -not $w.Current.IsOffscreen) { return $w } } catch {}
    }
}
function Tree($Element) {
    foreach ($e in $Element.FindAll('Descendants', [System.Windows.Automation.Automation]::ControlViewCondition)) {
        try {
            [pscustomobject]@{ Type = $e.Current.ControlType.ProgrammaticName -replace 'ControlType.'; Name = $e.Current.Name
                Patterns = ($e.GetSupportedPatterns() | ForEach-Object { $_.ProgrammaticName -replace 'PatternIdentifiers.Pattern' }) -join ',' }
        } catch {}
    }
}
function Flip([string] $Name) {
    # Flips a switch in the settings window like a screen reader would, and returns its new state.
    $is = [System.Windows.Automation.AutomationElement]
    $c = $win.FindFirst('Descendants', [System.Windows.Automation.AndCondition]::new(
        [System.Windows.Automation.PropertyCondition]::new($is::NameProperty, $Name),
        [System.Windows.Automation.PropertyCondition]::new($is::ControlTypeProperty, [System.Windows.Automation.ControlType]::CheckBox)))
    Assert $c "no switch called '$Name'"
    $p = $c.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern)
    $p.Toggle()
    "$($p.Current.ToggleState)"
}
function CloseMenu {
    foreach ($i in 1..3) { if (-not (Window 'Start*')) { return }; [Input]::Tap(0x1B); Start-Sleep -Milliseconds 400 }
    WaitFor { -not (Window 'Start*') } 3 'the menu to close' | Out-Null
}
$VK = @{ Win = 0x5B; Esc = 0x1B; Down = 0x28; Left = 0x25; Right = 0x27; Home = 0x24; End = 0x23; Enter = 0x0D; E = 0x45 }

# ---------- a value some other tool set, which EzShell must never touch unasked ----------
# Not New-Item -Force: that empties a registry key that is already there.
if (-not (Test-Path $AdvancedKey)) { New-Item $AdvancedKey -Force | Out-Null }
Set-ItemProperty $AdvancedKey LastActiveClick 3 -Type DWord

Check 'Desktop is usable for testing' {
    Shot '00-desktop'
    Write-Host "      $((Get-CimInstance Win32_OperatingSystem).Caption) build $([Environment]::OSVersion.Version.Build), foreground: $([Input]::Foreground())"
    Assert (Get-Process explorer -ErrorAction SilentlyContinue) 'explorer.exe is not running'
}

Check 'Silent install starts EzShell' {
    # Accept the simulated key presses below, and skip the first-run settings window.
    New-Item -ItemType Directory -Force $Data | Out-Null
    '{ "General": { "AcceptAutomatedInput": true, "FirstRunCompleted": true, "CheckForUpdates": false } }' | Set-Content "$Data\settings.json"
    Assert ((Run-Setup $Setup 'install.log') -eq 0) 'setup reported an error'
    WaitFor { App-Process } 20 'EzShell to start' | Out-Null
    WaitFor { (Log-Text) -match 'Input hooks installed' } 20 'the input hooks' | Out-Null
}

Check 'Starts at sign-in' { Assert ((RegValue $RunKey 'EzShell') -eq "`"$Exe`"") "Run entry is '$(RegValue $RunKey 'EzShell')'" }

Check 'Win key opens and closes the menu' {
    Start-Sleep 4 # first app index
    [Input]::Tap($VK.Win)
    $script:menu = WaitFor { Window 'Start*' } 8 'the menu'
    Start-Sleep 1
    Shot '01-menu'
    Assert ([Input]::Foreground() -like 'EzShell|*') "the menu does not have the focus: $([Input]::Foreground())"
    [Input]::Tap($VK.Win)
    WaitFor { -not (Window 'Start*') } 5 'the menu to close' | Out-Null
    Assert ([Input]::GetAsyncKeyState(0x5B) -ge 0) 'the Win key is stuck down'
}

Check 'Win key opens the menu again right after closing it' {
    [Input]::Tap($VK.Win); WaitFor { Window 'Start*' } 8 'the menu' | Out-Null
    [Input]::Tap($VK.Win); WaitFor { -not (Window 'Start*') } 5 'the menu to close' | Out-Null
    [Input]::Tap($VK.Win); WaitFor { Window 'Start*' } 5 'the menu the second time' | Out-Null
    CloseMenu
}

Check 'Typing right after Win searches' {
    Start-Sleep 2
    # No pause after Win: the first letters must not end up in the window that had the focus before.
    [Input]::Tap($VK.Win)
    foreach ($c in 'NOTEPAD'.ToCharArray()) { [Input]::Tap([byte]$c) }
    $m = WaitFor { Window 'Start*' } 8 'the menu'
    Start-Sleep 1
    Shot '02-search'
    $tree = @(Tree $m)
    $box = $m.FindFirst('Descendants', [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::Edit))
    $typed = $box.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).Current.Value
    CloseMenu
    Assert ($typed -eq 'notepad') "the search box holds '$typed', not 'notepad'"
    Assert (@($tree | Where-Object Name -match 'Notepad').Count) "no Notepad among: $(@($tree | ForEach-Object Name) -join '; ')"
}

function Rows($Menu) {
    # The menu's rows, top to bottom: the left column's first.
    foreach ($e in $Menu.FindAll('Descendants', [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::MenuItem))) {
        $r = $e.Current.BoundingRectangle
        if ($r.IsEmpty) { continue }
        [pscustomobject]@{ Name = $e.Current.Name; X = [int]($r.X + $r.Width / 2); Y = [int]($r.Y + $r.Height / 2)
            Selected = $e.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Current.IsSelected
            Folder = [System.Windows.Automation.ExpandCollapsePattern]::Pattern -in $e.GetSupportedPatterns() }
    }
}
function Open-Menu {
    [Input]::Tap($VK.Win)
    WaitFor { Window 'Start*' } 8 'the menu'
    Start-Sleep 1
}

Check 'A resting mouse pointer does not choose what the keyboard opens' {
    try {
        $m = Open-Menu
        $item = Rows $m | Where-Object Name -eq 'Control Panel'
        [Input]::Move($item.X, $item.Y); Start-Sleep -Milliseconds 100; [Input]::Move($item.X + 3, $item.Y); Start-Sleep -Milliseconds 500
        $lit = (Rows $m | Where-Object Selected).Name
        Assert ($lit -eq 'Control Panel') "the pointer is on Control Panel, but '$lit' is highlighted"
        [Input]::Tap(0x20); Start-Sleep 2
        Assert (Window 'Start*') 'Space opened the item under the pointer'
        [Input]::Tap(0x08); [Input]::Tap([byte][char]'C'); Start-Sleep 1
        $found = @(Rows $m)
        Assert ($found.Count -ge 3) "only $($found.Count) results"
        CloseMenu
        [Input]::Move($found[2].X, $found[2].Y); Start-Sleep -Milliseconds 500
        $m = Open-Menu
        [Input]::Tap([byte][char]'C'); Start-Sleep 1
        Shot '02-search-pointer'
        $lit = (Rows $m | Where-Object Selected).Name
        Write-Host "      results: $(($found | Select-Object -First 3).Name -join ', '); pointer on the third; highlighted: $lit"
        Assert ($lit -eq $found[0].Name) "'$lit' is highlighted instead of the first result"
    } finally { [Input]::Move(5, 5); CloseMenu }
}

function Search-Menu([string] $Text) {
    # Opens the menu and puts the text in the search box, as if it had been pasted.
    $m = Open-Menu
    $box = $m.FindFirst('Descendants', [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::Edit))
    $box.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue($Text)
    Start-Sleep 1
    $m
}

Check 'A command typed in the search box runs' {
    $file = "$env:TEMP\ezshell command.txt"
    $m = Search-Menu 'cmd /c echo hello>"%temp%\ezshell command.txt"'
    Shot '02-search-command'
    Write-Host "      $((Rows $m | Select-Object -First 3 | ForEach-Object { "$($_.Name)$(if ($_.Selected) { ' (selected)' })" }) -join '; ')"
    [Input]::Tap($VK.Enter)
    WaitFor { Test-Path $file } 10 'the command to write its file' | Out-Null
}

Check 'A file is found by its name' {
    # The index is off on servers. Without it, search must still work and say nothing about files.
    $doc = "$([Environment]::GetFolderPath('MyDocuments'))\Quarterly zebra report.txt"
    'stripes' | Set-Content $doc
    $indexed = try {
        Set-Service WSearch -StartupType Manual; Start-Service WSearch
        WaitFor {
            try {
                $c = New-Object -ComObject ADODB.Connection
                $c.Open("Provider=Search.CollatorDSO;Extended Properties='Application=Windows';")
                -not $c.Execute("SELECT System.ItemUrl FROM SystemIndex WHERE scope='file:' AND CONTAINS(System.FileName, '""zebra*""')").EOF
            } catch { Start-Sleep 2; $false }
        } 60 'the index'
    } catch { Write-Host "      no Windows index here ($_): only checking that search goes on without it"; $false }
    # Search for something strange first: that must not end file search. And a new copy, because one that found no index
    # waits a minute before it tries again.
    Assert ((Run-App '--exit') -eq 0) 'EzShell did not exit'
    Start-Process $Exe; WaitFor { App-Process } 20 'EzShell to start' | Out-Null
    Start-Sleep 4
    Search-Menu "it's 100% [a_b] `"c" | Out-Null; Start-Sleep 1; CloseMenu
    $m = Search-Menu 'zebra report'
    Start-Sleep 3
    Shot '02-search-file'
    $rows = @(Rows $m)
    Write-Host "      $(($rows | Select-Object -First 4 | ForEach-Object { "$($_.Name)$(if ($_.Selected) { ' (selected)' })" }) -join '; ')"
    Assert $rows.Count 'no rows'
    if ($indexed) { Assert ($rows[0].Name -like 'Quarterly zebra report*' -and $rows[0].Selected) 'the file is not the first result' }
    CloseMenu
}

Check 'A file of an unknown type asks which program to use' {
    'x' | Set-Content "$env:TEMP\ezshell test.zzqq"
    Search-Menu '%temp%\ezshell test.zzqq' | Out-Null
    [Input]::Tap($VK.Enter)
    try {
        WaitFor { Get-Process OpenWith -ErrorAction SilentlyContinue } 10 "Windows' question" | Out-Null
        Start-Sleep 2
        Shot '02-open-with'
        Write-Host "      foreground: $([Input]::Foreground())"
    } finally { Get-Process OpenWith -ErrorAction SilentlyContinue | Stop-Process }
}

function Saved-Pins {
    # Nothing is saved before the first change.
    $s = Get-Content "$Data\settings.json" -Raw | ConvertFrom-Json -AsHashtable
    if ($s.ContainsKey('StartMenu')) { $s.StartMenu.PinnedItems }
}

Check 'Dragging a program from All Programs pins it' {
    $pins = @(Saved-Pins)
    $m = Open-Menu
    $all = Rows $m | Where-Object Name -like 'All Programs*'
    Assert $all 'no All Programs row'
    [Input]::Move($all.X, $all.Y); Start-Sleep -Milliseconds 300; [Input]::Click(); Start-Sleep 1
    $top = $m.Current.BoundingRectangle.Y
    # The right column is further right, and a scroll bar makes the rows a little narrower.
    $rows = @(Rows $m)
    $row = $rows | Where-Object { [Math]::Abs($_.X - $all.X) -lt 40 -and $_.Y -lt $all.Y - 30 -and -not $_.Folder } | Select-Object -First 1
    Assert $row "no program in All Programs at $($all.X), but $(($rows | ForEach-Object { "$($_.Name) at $($_.X),$($_.Y)" }) -join '; ')"
    Write-Host "      dragging '$($row.Name)' from $($row.X),$($row.Y); $($pins.Count) pinned before"
    [Input]::Move($row.X, $row.Y); Start-Sleep -Milliseconds 300
    [Input]::MouseDown()
    try {
        foreach ($i in 1..12) { [Input]::Move($row.X + 4 * $i, $row.Y + 4 * $i); Start-Sleep -Milliseconds 40 }
        [Input]::Move($row.X, $top + 30); Start-Sleep -Milliseconds 300
        [Input]::Move($row.X + 3, $top + 31); Start-Sleep -Milliseconds 300
        Shot '02-drag'
    } finally { [Input]::MouseUp() }
    Start-Sleep 2
    Shot '02-dragged'
    $now = @(Saved-Pins)
    Write-Host "      pinned now: $(($now | ForEach-Object { Split-Path $_ -Leaf }) -join ', ')"
    [Input]::Move(5, 5)
    CloseMenu
    Assert ($now.Count -eq $pins.Count + 1) 'it was not pinned'
    Assert ($now[0] -notin $pins) 'it is not the first one'
}

Check 'A program lists the files opened with it, and still starts when clicked' {
    $doc = "$([Environment]::GetFolderPath('MyDocuments'))\Recent giraffe.txt"
    $other = $doc -replace 'giraffe', 'zebra'
    'spots' | Set-Content $doc
    'stripes' | Set-Content $other
    $notepad = { Get-Process notepad -ErrorAction SilentlyContinue }
    Start-Process notepad $other; Start-Sleep 3
    Start-Process notepad $doc; Start-Sleep 3
    # From the menu, so that it becomes a recent program.
    $m = Search-Menu 'notepad'; [Input]::Tap($VK.Enter)
    WaitFor { @(& $notepad).Count -ge 2 } 10 'Notepad' | Out-Null
    & $notepad | Stop-Process; Start-Sleep 1
    try {
        $m = Open-Menu; Start-Sleep 1
        $row = Rows $m | Where-Object Name -match '^Notepad' | Select-Object -First 1
        Assert $row 'Notepad is not among the recent programs'
        [Input]::Move($row.X, $row.Y); Start-Sleep 2
        Shot '02-recent-files'
        $ids = @(App-Process | ForEach-Object Id)
        $file = [System.Windows.Automation.AutomationElement]::RootElement.FindFirst('Descendants', [System.Windows.Automation.PropertyCondition]::new(
            [System.Windows.Automation.AutomationElement]::NameProperty, 'Recent giraffe.txt'))
        Write-Host "      row: $($row.Name); list shown: $([bool]$file)"
        [Input]::Click(); Start-Sleep 3
        $started = @(& $notepad).Count
        Assert ($started -eq 1) "clicking Notepad with its list open started it $started times"
        Assert $file 'pointing at Notepad did not list the file'

        # The same list with the keyboard only.
        & $notepad | Stop-Process; [Input]::Move(5, 5); Start-Sleep 1
        $m = Open-Menu; Start-Sleep 1
        $lit = { "$(Rows $m | Where-Object Selected | ForEach-Object Name)" }
        foreach ($i in 1..15) { if ((& $lit) -match '^Notepad') { break }; [Input]::Tap($VK.Down); Start-Sleep -Milliseconds 150 }
        Assert ((& $lit) -match '^Notepad') "Down did not reach Notepad, but '$(& $lit)'"
        # Asked of the entries themselves: for a list that pops up, FocusedElement only says "Start".
        $is = [System.Windows.Automation.AutomationElement]
        $inList = [System.Windows.Automation.AndCondition]::new(
            [System.Windows.Automation.PropertyCondition]::new($is::HasKeyboardFocusProperty, $true),
            [System.Windows.Automation.PropertyCondition]::new($is::ProcessIdProperty, (App-Process).Id),
            [System.Windows.Automation.PropertyCondition]::new($is::ControlTypeProperty, [System.Windows.Automation.ControlType]::MenuItem))
        $focus = { $e = $is::RootElement.FindFirst('Descendants', $inList); if ($e) { $e.Current.Name } else { '' } }
        $at = [ordered]@{}
        foreach ($key in 'Right', 'End', 'Home', 'Left') { [Input]::Tap($VK[$key]); Start-Sleep -Milliseconds 700; $at[$key] = & $focus; Shot "02-recent-files-$key" }
        Write-Host "      focus after each key: $(($at.GetEnumerator() | ForEach-Object { "$($_.Key) = '$($_.Value)'" }) -join ', ')"
        Assert ($at.Right -like 'Recent *') "Right did not go into the list"
        Assert ($at.End -ne $at.Right -and $at.End) 'End did not go to the last file'
        Assert ($at.Home -eq $at.Right) 'Home did not go back to the first file'
        Assert ($at.Left -notlike 'Recent *') 'Left did not leave the list'
        Assert (Window 'Start*') 'Left closed the whole menu'
        Assert ((& $lit) -match '^Notepad') "after Left '$(& $lit)' is highlighted"
    } finally { & $notepad | Stop-Process; [Input]::Move(5, 5); CloseMenu }
}

Check 'Menu rows are readable by a screen reader' {
    [Input]::Tap($VK.Win)
    $m = WaitFor { Window 'Start*' } 8 'the menu'
    Start-Sleep 1
    $tree = @(Tree $m)
    $text = $tree | Format-Table -AutoSize | Out-String -Width 200
    $text | Set-Content "$Out\menu-tree.txt"
    Write-Host $text
    CloseMenu
    $rows = @($tree | Where-Object { $_.Type -in 'ListItem', 'TreeItem', 'MenuItem', 'Button' -and $_.Name })
    Assert ($rows.Count -ge 5) "only $($rows.Count) named rows"
    Assert (-not ($tree | Where-Object { $_.Type -eq 'Edit' -and -not $_.Name })) 'the search box has no name'
}

Check 'Win+E still opens File Explorer' {
    $before = @((New-Object -ComObject Shell.Application).Windows()).Count
    [Input]::Down($VK.Win); [Input]::Tap($VK.E); [Input]::Up($VK.Win)
    WaitFor { @((New-Object -ComObject Shell.Application).Windows()).Count -gt $before } 15 'an Explorer window' | Out-Null
    Assert (-not (Window 'Start*')) 'the menu opened too'
    foreach ($w in @((New-Object -ComObject Shell.Application).Windows())) { try { $w.Quit() } catch {} }
}

# Windows that cover the screen when the taskbar hides itself. "ordinary" is a normal maximized window and "own-title"
# one that draws its own title bar: the taskbar slides in over both. (Without NonRudeHWND, which such apps set, Windows
# takes the second one for full screen.) "fullscreen" is like a game or a video: the taskbar stays under it.
$TestWindow = @'
param([string] $Kind)
Add-Type -AssemblyName System.Windows.Forms
Add-Type -ReferencedAssemblies System.Windows.Forms, System.Windows.Forms.Primitives, System.ComponentModel.Primitives "
public class TestWindow : System.Windows.Forms.Form {
    public static bool OwnTitle;
    [System.Runtime.InteropServices.DllImport(`"user32.dll`", EntryPoint = `"SetPropW`", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern bool SetProp(System.IntPtr h, string name, System.IntPtr value);
    protected override System.Windows.Forms.CreateParams CreateParams { get { var p = base.CreateParams; if (OwnTitle) p.Style |= 0x40000; return p; } }
    protected override void OnHandleCreated(System.EventArgs e) { if (OwnTitle) SetProp(Handle, `"NonRudeHWND`", (System.IntPtr)1); base.OnHandleCreated(e); }
}"
[TestWindow]::OwnTitle = $Kind -eq 'own-title'
$f = [TestWindow]::new()
$f.Text = "EzShell test: $Kind"; $f.BackColor = 'DarkGreen'
if ($Kind -ne 'ordinary') { $f.FormBorderStyle = 'None' }
if ($Kind -ne 'fullscreen') { $f.WindowState = 'Maximized' }
else { $f.StartPosition = 'Manual'; $f.Bounds = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds }
[System.Windows.Forms.Application]::Run($f)
'@
$KnownStart = $null
function StartButton {
    # Its centre right now: on a centred taskbar it slides aside when a window gets a taskbar button. For a while after
    # Windows' Search or Start was open, Windows shows an empty taskbar to other programs: then where it was last.
    $is = [System.Windows.Automation.AutomationElement]
    $find = { $is::FromHandle([Taskbar]::Bar).FindFirst('Descendants', [System.Windows.Automation.PropertyCondition]::new($is::AutomationIdProperty, 'StartButton')) }
    $b = try { WaitFor $find $(if ($KnownStart) { 3 } else { 15 }) 'the Start button' } catch { if (-not $KnownStart) { throw } }
    if (-not $b) { Write-Host "      the taskbar looks empty: using the last place of Start, $($KnownStart.X),$($KnownStart.Y)"; return $KnownStart }
    $r = $b.Current.BoundingRectangle
    $script:KnownStart = [System.Drawing.Point]::new($r.X + $r.Width / 2, $r.Y + $r.Height / 2)
    $KnownStart
}
function Start-TestWindow([string] $Kind) {
    $TestWindow | Set-Content "$env:TEMP\test-window.ps1"
    Start-Process pwsh -ArgumentList '-NoProfile', '-WindowStyle', 'Hidden', '-File', "$env:TEMP\test-window.ps1", $Kind -PassThru
}
function Wait-TestWindow([string] $Kind) {
    WaitFor { $h = [Taskbar]::FindWindow([NullString]::Value, "EzShell test: $Kind"); if ($h -ne [IntPtr]::Zero) { $h } } 20 'the test window'
}
function Click-StartOver([string] $Kind) {
    # Clicks where the Start button is, with such a window in front. Returns whether EzShell's menu opened.
    $p = Start-TestWindow $Kind
    try {
        $w = Wait-TestWindow $Kind
        Start-Sleep 1
        [Taskbar]::Focus($w)
        Start-Sleep 2
        Write-Host "      $Kind, pointer away: $([Taskbar]::State($w)); foreground: $([Input]::Foreground())"
        # To the bottom edge first, so an auto-hide taskbar slides in. Windows hides the button from us before that.
        $x = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds.Width - 300; $y = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds.Height - 1
        foreach ($i in 40, 20, 8, 3, 1, 0) { [Input]::Move($x, $y - $i); Start-Sleep -Milliseconds 30 }
        Start-Sleep -Milliseconds 1200
        $at = if ([Taskbar]::Shown -gt 20) { StartButton } else { $LastStart } # it stayed hidden: a full-screen window
        $script:LastStart = $at
        [Input]::Move($at.X, $at.Y)
        Start-Sleep -Milliseconds 300
        Write-Host "      $Kind, pointer on Start at $($at.X),$($at.Y): $([Taskbar]::State($w)); foreground: $([Input]::Foreground())"
        Shot "05-start-over-$Kind"
        [Input]::Click()
        $opened = try { [bool](WaitFor { Window 'Start*' } 3 'x') } catch { $false }
        Write-Host "      $Kind, clicked: menu $opened, foreground: $([Input]::Foreground())"
        Shot "05-start-over-$Kind-clicked"
        $opened
    } finally {
        [Input]::Tap($VK.Esc); Start-Sleep -Milliseconds 500
        $p.Kill(); $p.WaitForExit()
        [Input]::Move(300, 200)
        CloseMenu
    }
}

# Windows' Search or its own Start menu has the focus. Start's search box belongs to Search, so they look the same.
function Windows-Flyout { [Input]::Foreground() -match '^(SearchHost|StartMenuExperienceHost)\|' }
function Open-MenuAfter([string] $Flyout, $At, [switch] $StillOpen, [string] $Key, [double] $After = 1) {
    # Opens Windows' Search or its own Start menu, closes it again or not, then clicks the Start button (at $At) or
    # presses Win or Ctrl+Esc. Returns whether EzShell's menu opened and can be typed in.
    if ($Flyout -eq 'Search') { [Input]::Down($VK.Win); [Input]::Tap(0x53); [Input]::Up($VK.Win) } # Win+S
    else { [Input]::Down(0x10); [Input]::Tap($VK.Win); [Input]::Up(0x10) } # Shift+Win
    try { WaitFor { Windows-Flyout } 8 'x' | Out-Null } catch { Write-Host "      $Flyout did not open: $([Input]::Foreground())"; return $false }
    Start-Sleep 1
    if (-not $StillOpen) {
        foreach ($i in 1..3) { if (Windows-Flyout) { [Input]::Tap($VK.Esc); Start-Sleep -Milliseconds 300 } }
        Start-Sleep -Milliseconds ($After * 1000)
    }
    $name = "$Flyout $(if ($StillOpen) { 'still open' } else { "closed for $After s" }), $(if ($Key) { $Key } else { 'click' })"
    Shot "05-$name-before"
    [Input]::Move($At.X, $At.Y); Start-Sleep -Milliseconds 500
    $before = [Input]::Foreground()
    switch ($Key) {
        'Win' { [Input]::Tap($VK.Win) }
        'Ctrl+Esc' { [Input]::Down(0x11); [Input]::Tap($VK.Esc); Start-Sleep -Milliseconds 100; [Input]::Up(0x11) }
        default { [Input]::Click() }
    }
    $opened = try { [bool](WaitFor { (Window 'Start*') -and [Input]::Foreground() -like 'EzShell|*' } 5 'x') } catch { $false }
    Start-Sleep 1
    $stays = [Input]::Foreground() -like 'EzShell|*'
    Shot "05-$name"
    Write-Host "      ${name}: menu opened $opened, stays $stays, visible $([bool](Window 'Start*')); foreground before: $before, after: $([Input]::Foreground())"
    [Input]::Tap($VK.Esc); Start-Sleep -Milliseconds 500
    [Input]::Move(300, 200)
    try { CloseMenu } catch { [Input]::Click(); Start-Sleep 1 }
    $opened -and $stays
}

Check 'Shift opens the Start menu of Windows' {
    $at = StartButton
    $missing = foreach ($how in 'Shift+Win', 'Shift+click') {
        [Input]::Move($at.X, $at.Y); Start-Sleep -Milliseconds 300
        [Input]::Down(0x10)
        if ($how -eq 'Shift+Win') { [Input]::Tap($VK.Win) } else { [Input]::Click() }
        [Input]::Up(0x10)
        $opened = try { [bool](WaitFor { Windows-Flyout } 6 'x') } catch { $false }
        Start-Sleep 1
        Shot "05-$how"
        Write-Host "      ${how}: opened $opened; foreground: $([Input]::Foreground()); EzShell's menu: $([bool](Window 'Start*'))"
        if (-not $opened -or (Window 'Start*')) { $how }
        foreach ($i in 1..3) { if (Windows-Flyout) { [Input]::Tap($VK.Esc); Start-Sleep -Milliseconds 500 } }
        CloseMenu
    }
    [Input]::Move(300, 200)
    Assert ([Input]::GetAsyncKeyState(0x10) -ge 0 -and [Input]::GetAsyncKeyState(0x5B) -ge 0) 'Shift or Win is stuck down'
    Assert (-not $missing) "did not open it: $($missing -join ', ')"
}

Check 'The menu opens after and over Windows Search and Start' {
    $at = StartButton # once: Windows hides it from us while Search is open and for a while after
    $wrong = @(foreach ($round in 1..$(if ($Only) { 5 } else { 1 })) { # what happens depends on timing
        foreach ($s in 0, 1, 3) { if (-not (Open-MenuAfter 'Search' $at -After $s)) { "a click $s s after Search was closed" } }
        if (-not (Open-MenuAfter 'Search' $at -StillOpen)) { 'a click while Search is open' }
        if (-not (Open-MenuAfter 'Search' $at -StillOpen -Key 'Win')) { 'the Win key while Search is open' }
        if (-not (Open-MenuAfter 'Search' $at -StillOpen -Key 'Ctrl+Esc')) { 'Ctrl+Esc while Search is open' }
        if (-not (Open-MenuAfter 'Start' $at -StillOpen)) { "a click while Windows' Start is open" }
        if (-not (Open-MenuAfter 'Start' $at -StillOpen -Key 'Win')) { "the Win key while Windows' Start is open" }
    })
    (Log-Text) -split "`r?`n" | Where-Object { $_ -match 'focus|foreground|took too long' } | ForEach-Object { Write-Host "      | $_" }
    Assert (-not $wrong) "no menu that can be typed in after: $($wrong -join '; ')"
}

Check 'The Start button works with an auto-hide taskbar over a maximized window' {
    $full = Click-StartOver 'fullscreen'
    [Taskbar]::AutoHide($true); Start-Sleep 3
    try {
        $ordinary = Click-StartOver 'ordinary'
        $ownTitle = Click-StartOver 'own-title'
        $fullHidden = Click-StartOver 'fullscreen'
    } finally { [Taskbar]::AutoHide($false); Start-Sleep 2 }
    Assert $ordinary 'clicking Start did not open the menu over an ordinary maximized window'
    Assert $ownTitle 'clicking Start did not open the menu over a window that draws its own title bar'
    Assert (-not $full -and -not $fullHidden) 'a click in a full-screen window opened the menu'
}

Check 'The menu leaves room for a taskbar that hides itself' {
    # Opened with the Win key the taskbar is still hidden; it slides in once the pointer reaches the edge.
    $bounds = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
    $height = [Taskbar]::Shown
    [Taskbar]::AutoHide($true); Start-Sleep 3
    $p = Start-TestWindow 'ordinary'
    try {
        $w = Wait-TestWindow 'ordinary'
        [Input]::Move(300, 200); Start-Sleep 1
        [Taskbar]::Focus($w); Start-Sleep 2
        $hidden = [Taskbar]::Shown
        $r = (Open-Menu).Current.BoundingRectangle
        foreach ($i in 40, 20, 8, 3, 1, 0) { [Input]::Move($bounds.Width - 300, $bounds.Height - 1 - $i); Start-Sleep -Milliseconds 30 }
        Start-Sleep 2
        $shown = [Taskbar]::Shown
        Shot '05-menu-over-auto-hide'
        Write-Host "      taskbar: $height px, hidden $hidden px, with the pointer at the edge $shown px; the menu ends $($bounds.Height - $r.Bottom) px above the edge"
        Assert ($hidden -lt $height) 'the taskbar did not hide'
        Assert ($bounds.Height - $r.Bottom -ge $height) 'the taskbar covers the bottom of the menu'
    } finally {
        CloseMenu
        $p.Kill(); $p.WaitForExit()
        [Input]::Move(300, 200)
        [Taskbar]::AutoHide($false); Start-Sleep 2
    }
}

Check 'Every settings page opens' {
    CloseMenu
    Assert ((Run-App '--settings') -eq 0) 'second copy reported an error'
    $script:win = WaitFor { Window '*EzShell*' } 15 'the settings window'
    Start-Sleep 1
    foreach ($n in 1..6) {
        [Input]::Down(0x11); [Input]::Tap(0x30 + $n); [Input]::Up(0x11)
        Start-Sleep -Milliseconds 700
        Shot "03-settings-$n"
        $names = @(Tree $win | ForEach-Object Name)
        Assert ($names -contains $SettingsPages[$n - 1]) "page $n does not show '$($SettingsPages[$n - 1])'"
    }
    Assert ((RegValue $AdvancedKey 'LastActiveClick') -eq 3) 'opening settings changed LastActiveClick'
}

Check 'A switch changes only its own Windows setting' {
    [Input]::Down(0x11); [Input]::Tap(0x34); [Input]::Up(0x11) # Ctrl+4: Explorer
    Start-Sleep 1
    Assert ((Flip 'Taskbar button opens the last used window') -eq 'On') 'the last used window switch did not turn on'
    WaitFor { (RegValue $AdvancedKey 'LastActiveClick') -eq 1 } 10 'LastActiveClick to become 1' | Out-Null
    Assert ($null -eq (RegValue $SearchKey 'BingSearchEnabled')) 'the web search setting changed too'
    Assert ((Flip 'No web results in Start search') -eq 'On') 'the web results switch did not turn on'
    WaitFor { (RegValue $SearchKey 'BingSearchEnabled') -eq 0 } 10 'BingSearchEnabled to become 0' | Out-Null
    Shot '04-switches'
}

Check 'The taskbar hides only while a window is maximized' {
    $title = 'Hide the taskbar while a window is maximized'
    $shown = { [Taskbar]::Shown -gt 20 }; $hidden = { [Taskbar]::Shown -le 20 }
    [Input]::Move(300, 200)
    $p = Start-TestWindow 'ordinary'
    try {
        [Taskbar]::Focus((Wait-TestWindow 'ordinary')); Start-Sleep 2
        Assert (& $shown) 'it hid without being asked to'
        [Taskbar]::Focus([IntPtr]$win.Current.NativeWindowHandle); Start-Sleep 1
        [Input]::Down(0x11); [Input]::Tap(0x33); [Input]::Up(0x11) # Ctrl+3: Taskbar
        Start-Sleep 1
        Assert ((Flip $title) -eq 'On') 'the switch did not turn on'
        Start-Sleep 2
        Assert (& $shown) 'it hid with the settings window in front'
        [Taskbar]::Focus((Wait-TestWindow 'ordinary'))
        WaitFor $hidden 6 'the taskbar to hide' | Out-Null
        Shot '05-taskbar-hidden'
        [Input]::Tap($VK.Win); WaitFor { Window 'Start*' } 8 'the menu' | Out-Null; Start-Sleep 1
        CloseMenu
        # Windows' own switch for this must show what the user chose, not what EzShell did.
        Start-Process 'ms-settings:about'
        WaitFor { [Input]::Foreground() -like 'ApplicationFrameHost|*' } 20 "Windows' Settings" | Out-Null
        $w = [Input]::GetForegroundWindow()
        [Taskbar]::Maximize($w); Start-Sleep 3
        Assert ([Taskbar]::IsZoomed($w) -and [Input]::GetForegroundWindow() -eq $w) "Windows' Settings is not maximized and in front"
        Shot '05-taskbar-windows-settings'
        Write-Host "      foreground: $([Input]::Foreground()); taskbar shows $([Taskbar]::Shown) px"
        Assert (& $shown) "it stayed hidden with Windows' Settings maximized"
        Get-Process SystemSettings -ErrorAction SilentlyContinue | Stop-Process
        [Taskbar]::Focus((Wait-TestWindow 'ordinary'))
        WaitFor $hidden 6 'the taskbar to hide once more' | Out-Null
    } finally { $p.Kill(); $p.WaitForExit() }
    WaitFor $shown 6 'the taskbar to come back' | Out-Null
    # A crash while it is hidden: the next start puts Windows' option back.
    $p = Start-TestWindow 'ordinary'
    try {
        [Taskbar]::Focus((Wait-TestWindow 'ordinary'))
        WaitFor $hidden 6 'the taskbar to hide again' | Out-Null
        App-Process | Stop-Process -Force
    } finally { $p.Kill(); $p.WaitForExit() }
    Start-Sleep 2
    Assert (& $hidden) 'something else than EzShell brought the taskbar back'
    (Get-Content "$Data\settings.json" -Raw) -replace '"AutoHideWhenMaximized": true', '"AutoHideWhenMaximized": false' | Set-Content "$Data\settings.json"
    Start-Process $Exe; WaitFor { App-Process } 20 'EzShell to start' | Out-Null
    WaitFor $shown 15 'the taskbar to come back after a crash' | Out-Null
    # Removed once Windows confirms the change, so a moment after the taskbar shows.
    WaitFor { -not (Test-Path "$Data\taskbar-autohide.restore") } 5 'the marker file to be removed' | Out-Null
}

function Set-Language([string] $From, [string] $To) {
    Assert ((Run-App '--exit') -eq 0) 'EzShell did not exit'
    $json = Get-Content "$Data\settings.json" -Raw
    Assert ($json.Contains("`"Language`": `"$From`"")) "the language in settings.json is not '$From'"
    $json.Replace("`"Language`": `"$From`"", "`"Language`": `"$To`"") | Set-Content "$Data\settings.json"
    $indexed = [regex]::Matches((Log-Text), 'App index:').Count
    Start-Process $Exe -ArgumentList '--settings'
    $script:win = WaitFor { Window '*EzShell*' } 30 'the settings window'
    WaitFor { [regex]::Matches((Log-Text), 'App index:').Count -gt $indexed } 20 'the app index' | Out-Null
    Start-Sleep 1
}
Check 'Every settings page and the menu are shown in German' {
    # The words, not how good they are: no English text that has a translation may be left.
    $german = Get-Content "$PSScriptRoot\..\src\EzShell\Languages\de.json" -Raw | ConvertFrom-Json -AsHashtable
    Set-Language '' 'de'
    try {
        # Windows names the buttons in the title bar, in its own language.
        $bar = $win.FindFirst('Children', [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::TitleBar))
        $windows = @(if ($bar) { Tree $bar | ForEach-Object Name })
        $left = foreach ($n in 1..6) {
            [Input]::Down(0x11); [Input]::Tap(0x30 + $n); [Input]::Up(0x11)
            Start-Sleep -Milliseconds 700
            Shot "06-german-$n"
            Tree $win | ForEach-Object Name | Where-Object { $_ -and $_ -notin $windows -and $german.ContainsKey($_) -and $german[$_] -cne $_ } | ForEach-Object { "page ${n}: $_" }
        }
        Assert (-not $left) "still in English: $(($left | Select-Object -Unique) -join '; ')"
        $names = @(Tree (Open-Menu) | ForEach-Object Name)
        Shot '06-german-menu'
        CloseMenu
        Assert ($names -contains $german['All Programs']) 'the menu does not show All Programs in German'
        Assert ($names -contains $german['Control Panel']) 'the menu does not show Control Panel in German'
        $found = @(Rows (Search-Menu 'helligkeit') | ForEach-Object Name)
        CloseMenu
        Assert ($found -contains $german['Display settings']) "searching for brightness in German found: $($found -join ', ')"
    } finally { Set-Language 'de' '' }
}

Check 'Choosing a language offers a restart, which shows it' {
    $is = [System.Windows.Automation.AutomationElement]
    $find = { param($Root, $Name) $Root.FindFirst('Descendants', [System.Windows.Automation.PropertyCondition]::new($is::NameProperty, $Name)) }
    [Input]::Down(0x11); [Input]::Tap(0x35); [Input]::Up(0x11); Start-Sleep 1 # Ctrl+5: Advanced
    $old = (App-Process).Id
    try {
        Assert (-not (& $find $win 'Restart EzShell')) 'the restart button is there before anything changed'
        $box = $win.FindFirst('Descendants', [System.Windows.Automation.AndCondition]::new(
            [System.Windows.Automation.PropertyCondition]::new($is::NameProperty, 'Language'),
            [System.Windows.Automation.PropertyCondition]::new($is::ControlTypeProperty, [System.Windows.Automation.ControlType]::ComboBox)))
        Assert $box 'no language list'
        $box.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern).Expand(); Start-Sleep 1
        $items = $box.FindAll('Descendants', [System.Windows.Automation.PropertyCondition]::new($is::ControlTypeProperty, [System.Windows.Automation.ControlType]::ListItem))
        Write-Host "      languages: $(($items | ForEach-Object { $_.Current.Name }) -join ', ')"
        $items | Where-Object { $_.Current.Name -eq 'Deutsch' } | Select-Object -First 1 | ForEach-Object {
            $_.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select() }
        $box.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern).Collapse()
        $button = WaitFor { & $find $win 'Restart EzShell' } 5 'the restart button'
        Shot '06-restart-button'
        $button.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        WaitFor { $now = @(App-Process); $now.Count -eq 1 -and $now[0].Id -ne $old } 30 'one new copy instead of the old one' | Out-Null
        $script:win = WaitFor { Window '*EzShell*' } 30 'the settings window of the new copy'
        Start-Sleep 2
        Shot '06-restarted'
        Assert (& $find $win 'Sprache') 'the new copy does not show Settings in German'
        Open-Menu | Out-Null
        CloseMenu
    } finally {
        if ((Get-Content "$Data\settings.json" -Raw) -match '"Language": "de"') { Set-Language 'de' '' }
    }
}

Check 'Settings in dark mode, French and Spanish' {
    $theme = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize'
    $was = RegValue $theme 'AppsUseLightTheme'
    $pages = {
        param([string] $Name, [string] $Title)
        foreach ($n in 1..6) { [Input]::Down(0x11); [Input]::Tap(0x30 + $n); [Input]::Up(0x11); Start-Sleep -Milliseconds 700; Shot "07-$Name-$n" }
        # Its window is called Start in the language of the menu.
        [Input]::Tap($VK.Win); WaitFor { Window $Title } 8 "the menu called $Title" | Out-Null; Start-Sleep 1
        Shot "07-$Name-menu"
        [Input]::Tap($VK.Esc); WaitFor { -not (Window $Title) } 3 'the menu to close' | Out-Null
    }
    Set-ItemProperty $theme AppsUseLightTheme 0 -Type DWord
    try {
        Set-Language '' 'fr'
        [Input]::Down(0x11); [Input]::Tap(0x32); [Input]::Up(0x11); Start-Sleep 1 # Ctrl+2: the longest page
        $bar = $win.FindAll('Descendants', [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::ScrollBar)) |
            Where-Object { -not $_.Current.IsOffscreen -and $_.Current.BoundingRectangle.Height -gt 200 } | Select-Object -First 1
        Assert $bar 'no scroll bar on the Start menu page'
        $r = $bar.Current.BoundingRectangle
        $image = [System.Drawing.Bitmap]::new([int]$r.Width, [int]$r.Height)
        $g = [System.Drawing.Graphics]::FromImage($image); $g.CopyFromScreen([int]$r.X, [int]$r.Y, 0, 0, $image.Size); $g.Dispose()
        $light = foreach ($y in 0..([int]$r.Height - 1)) { $image.GetPixel([int]($r.Width / 2), $y).GetBrightness() }
        $image.Dispose()
        $range = $light | Measure-Object -Minimum -Maximum
        Write-Host "      dark scroll bar: brightness $($range.Minimum) (track) to $($range.Maximum) (thumb)"
        & $pages 'dark-french' 'Démarrer'
        Set-Language 'fr' 'es'
        & $pages 'dark-spanish' 'Inicio'
        Assert ($range.Minimum -lt 0.3) 'the scroll bar has a light track in dark mode'
        Assert ($range.Maximum - $range.Minimum -gt 0.15) 'the thumb of the scroll bar can hardly be seen in dark mode'
    } finally {
        if ($null -eq $was) { Remove-ItemProperty $theme AppsUseLightTheme } else { Set-ItemProperty $theme AppsUseLightTheme $was -Type DWord }
        $now = if ((Get-Content "$Data\settings.json" -Raw) -match '"Language": "(\w*)"') { $Matches[1] }
        if ($now) { Set-Language $now '' }
    }
}

Check 'Update over a running copy keeps settings and restarts' {
    $old = (App-Process).Id
    Assert ((Run-Setup $Setup 'update.log') -eq 0) 'setup reported an error'
    WaitFor { $p = App-Process; $p -and $p.Id -ne $old } 20 'the new copy' | Out-Null
    Assert ((Get-Content "$Data\settings.json" -Raw) -match '"AcceptAutomatedInput": true') 'settings were lost'
    Assert (@(App-Process).Count -eq 1) 'two copies are running'
}

# Dates the program's files, to see later which ones Setup replaced.
$Mark = [DateTime]::new(2001, 2, 3, 4, 5, 6, [DateTimeKind]::Utc)
function App-Files { Get-ChildItem $App -File | Where-Object Name -notlike 'unins*' }
function Mark-Files {
    Assert ((Run-App '--exit') -eq 0) 'EzShell did not exit'
    foreach ($f in App-Files) { $f.LastWriteTimeUtc = $Mark }
    Start-Process $Exe; WaitFor { App-Process } 20 'EzShell to start' | Out-Null
    Start-Sleep 2
}
function Assert-OldVersionWorks([int] $OldId, [int] $Files) {
    $replaced = @(App-Files | Where-Object LastWriteTimeUtc -ne $Mark | ForEach-Object Name)
    Assert ($replaced.Count -eq 0) "setup replaced: $($replaced -join ', ')"
    Assert (@(App-Files).Count -eq $Files) "$(@(App-Files).Count) files instead of $Files"
    Assert (-not (Get-ChildItem $App -Directory)) 'the folder for the old version was left behind'
    WaitFor { $p = App-Process; $p -and $p.Id -ne $OldId } 20 'the old version to start again' | Out-Null
}

function Wait-Copying {
    # Until Setup has moved the old version aside and started on the new files.
    $end = [DateTime]::UtcNow.AddSeconds(60)
    while (-not ([IO.File]::Exists("$App\EzShell previous version\wpfgfx_cor3.dll") -and [IO.File]::Exists("$App\Accessibility.dll"))) {
        Assert ([DateTime]::UtcNow -lt $end) 'setup did not start copying'
        Start-Sleep -Milliseconds 5
    }
}

Check 'An update that finds a file in use leaves the old version working' {
    Mark-Files
    $old = (App-Process).Id; $count = @(App-Files).Count
    $file = [IO.File]::Open("$App\createdump.exe", 'Open', 'Read', 'None')
    try { $code = Run-Setup $Setup 'update-locked.log' } finally { $file.Dispose() }
    Assert ($code -ne 0) 'setup reported success'
    Assert-OldVersionWorks $old $count
}

Check 'An update that is blocked halfway puts the old version back' {
    $old = (App-Process).Id; $count = @(App-Files).Count
    $code = Run-Setup $Setup 'update-halfway.log' -Meanwhile {
        Wait-Copying
        # The last file Setup has to write.
        $file = [IO.File]::Open("$App\wpfgfx_cor3.dll", 'CreateNew', 'ReadWrite', 'None')
        $script:second = Run-Setup $Setup 'update-second.log'
        # Hold it until Setup gives up. How long copying takes before that differs a lot.
        try { WaitFor { (Get-Content "$Out\update-halfway.log" -Raw) -match 'Rolling back changes' } 90 'setup to give up' | Out-Null }
        finally { $file.Dispose() }
    }
    Assert ($code -ne 0) 'setup reported success'
    Assert ($second -ne 0) 'a second setup ran at the same time'
    Assert ((Get-Content "$Out\update-halfway.log" -Raw) -match 'Rolling back changes') 'setup was not blocked while copying'
    Assert-OldVersionWorks $old $count
    # Nothing is in the way now: the same update works and replaces everything.
    Assert ((Run-Setup $Setup 'update-after-blocked.log') -eq 0) 'the next update reported an error'
    Assert (-not (App-Files | Where-Object LastWriteTimeUtc -eq $Mark)) 'the next update did not replace every file'
    Assert (-not (Get-ChildItem $App -Directory)) 'the old version was left behind'
    WaitFor { App-Process } 20 'EzShell to start' | Out-Null
}

Check 'The next update repairs one that was cut off' {
    $count = @(App-Files).Count
    Run-Setup $Setup 'update-cut-off.log' -Meanwhile {
        Wait-Copying
        # Setup runs as two processes, the second from a temporary folder.
        Get-Process | Where-Object { $_.Path -eq $Setup -or $_.Path -like "$env:TEMP\is-*" } | Stop-Process -Force
    } | Out-Null
    Assert (Test-Path "$App\EzShell previous version") 'setup was not cut off'
    Remove-Item "$App\is-*.tmp" # what a killed Setup leaves behind
    Assert ((Run-Setup $Setup 'update-after-cut-off.log') -eq 0) 'the next update reported an error'
    Assert ((Get-Content "$Out\update-after-cut-off.log" -Raw) -match 'The last update was cut off') 'setup did not notice'
    Assert (@(App-Files).Count -eq $count) "$(@(App-Files).Count) files instead of $count"
    Assert (-not (Get-ChildItem $App -Directory)) 'the old version was left behind'
    WaitFor { App-Process } 20 'EzShell to start' | Out-Null
}

Check 'Setup refuses the folder of another .NET program' {
    $dir = "$env:TEMP\Other Program"
    New-Item -ItemType Directory -Force $dir | Out-Null
    'not ours' | Set-Content "$dir\coreclr.dll"
    Assert ((Run-Setup $Setup 'other-program.log' @("/DIR=`"$dir`"")) -ne 0) 'setup reported success'
    Assert (@(Get-ChildItem $dir).Count -eq 1 -and (Get-Content "$dir\coreclr.dll") -eq 'not ours') 'the other program was changed'
}

Check 'Exits on request' {
    Start-Sleep 5
    Assert ((Run-App '--exit') -eq 0) 'the request reported a failure'
    Assert (-not (App-Process)) 'still running'
    # The Win key is Windows' own again.
    [Input]::Tap($VK.Win)
    WaitFor { Windows-Flyout } 6 "Windows' own Start menu" | Out-Null
    foreach ($i in 1..3) { if (Windows-Flyout) { [Input]::Tap($VK.Esc); Start-Sleep -Milliseconds 500 } }
}

Check 'Exits on request while it is still starting' {
    foreach ($ms in 100, 400, 800, 1500) {
        Start-Process $Exe; Start-Sleep -Milliseconds $ms
        Run-App '--exit' | Out-Null
        $left = @(App-Process).Count
        App-Process | Stop-Process -Force
        Assert ($left -eq 0) "still running when asked $ms ms after the start"
    }
}

Check 'Uninstall removes everything and puts the Windows settings back' {
    Start-Process $Exe; WaitFor { App-Process } 10 'EzShell to start' | Out-Null
    $p = Start-Process "$App\unins000.exe" -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', "/LOG=`"$Out\uninstall.log`"" -PassThru
    WaitFor { -not (Test-Path $Exe) } 60 'the program to be removed' | Out-Null
    WaitFor { -not (Test-Path $App) } 20 'the program folder to be removed' | Out-Null
    Assert (-not (App-Process)) 'EzShell is still running'
    Assert ($null -eq (RegValue $RunKey 'EzShell')) 'the Run entry is still there'
    # The first was 3 before EzShell changed it, the second was not there at all.
    Assert ((RegValue $AdvancedKey 'LastActiveClick') -eq 3) "LastActiveClick is '$(RegValue $AdvancedKey 'LastActiveClick')', not 3 as before"
    Assert ($null -eq (RegValue $SearchKey 'BingSearchEnabled')) 'BingSearchEnabled was not there before and is now'
    Assert ((Get-Content "$Out\uninstall.log" -Raw) -notmatch 'restore failed') 'the uninstaller reports that restoring failed'
}

Check 'A folder with other files survives uninstalling' {
    $dir = "$env:TEMP\My Tools"
    New-Item -ItemType Directory -Force "$dir\Photos" | Out-Null
    'keep me' | Set-Content "$dir\notes.txt"; 'keep me' | Set-Content "$dir\Photos\holiday.txt"
    Assert ((Run-Setup $Setup 'custom-install.log' @("/DIR=`"$dir`"")) -eq 0) 'setup reported an error'
    WaitFor { App-Process } 20 'EzShell to start' | Out-Null
    Start-Process "$dir\unins000.exe" -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART'
    # Uninstalling seconds after the start is on purpose: the copy that is still starting has to notice.
    $gone = try { WaitFor { -not (Test-Path "$dir\EzShell.exe") -and -not (Test-Path "$dir\unins000.exe") } 60 'x' } catch { $false }
    Assert ((Test-Path "$dir\notes.txt") -and (Test-Path "$dir\Photos\holiday.txt")) "the user's own files were deleted"
    Assert $gone "left behind: $((Get-ChildItem $dir).Name -join ', ')"
}

Check 'Installing replaces a portable copy that is running' {
    $dir = "$env:TEMP\Portable EzShell"
    Expand-Archive $Portable $dir -Force
    Start-Process "$dir\EzShell.exe"
    WaitFor { App-Process } 20 'the portable copy to start' | Out-Null
    Start-Sleep 4
    Assert ((RegValue $RunKey 'EzShell') -eq "`"$dir\EzShell.exe`"") "before installing, the Run entry is '$(RegValue $RunKey 'EzShell')'"
    Assert ((Run-Setup $Setup 'portable-install.log') -eq 0) 'setup reported an error'
    WaitFor { App-Process | Where-Object Path -eq $Exe } 20 'the installed copy' | Out-Null
    Assert (@(App-Process).Count -eq 1) 'the portable copy still runs too'
    WaitFor { (RegValue $RunKey 'EzShell') -eq "`"$Exe`"" } 10 'the Run entry to name the installed copy' | Out-Null
    # The portable copy leaves the entry of an installed one alone.
    Assert ((Run-App '--exit') -eq 0) 'EzShell did not exit'
    $p = Start-Process "$dir\EzShell.exe" -PassThru; Start-Sleep 5
    Assert (-not $p.HasExited) 'the portable copy does not stay open'
    $entry = RegValue $RunKey 'EzShell'
    Assert ((Run-App '--exit') -eq 0) 'the portable copy did not exit'
    Start-Process "$App\unins000.exe" -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART'
    WaitFor { -not (Test-Path $App) } 60 'the program folder to be removed' | Out-Null
    Assert ($entry -eq "`"$Exe`"") "the portable copy changed the Run entry to '$entry'"
}

if ($Previous) {
    Check 'Updates the published version in its own folder, next to other files' {
        $dir = "$env:TEMP\Old Tools"
        New-Item -ItemType Directory -Force $dir | Out-Null
        'keep me' | Set-Content "$dir\notes.txt"
        Assert ((Run-Setup $Previous 'previous-install.log' @("/DIR=`"$dir`"")) -eq 0) 'the published setup reported an error'
        $old = WaitFor { App-Process } 20 'the published version to start'
        $oldVersion = (Get-Item "$dir\EzShell.exe").VersionInfo.ProductVersion
        Start-Sleep 6 # published versions up to 0.1.20 miss --exit while they start
        # As the updater runs it: no folder given.
        Assert ((Run-Setup $Setup 'previous-update.log') -eq 0) 'setup reported an error'
        $new = WaitFor { App-Process | Where-Object Id -ne $old.Id } 20 'the new version to start'
        $newVersion = (Get-Item "$dir\EzShell.exe").VersionInfo.ProductVersion
        Write-Host "      $oldVersion -> $newVersion in $($new.Path)"
        Assert ($newVersion -ne $oldVersion) "still $oldVersion"
        Assert ($new.Path -eq "$dir\EzShell.exe") "started from $($new.Path)"
        Assert (-not (Test-Path $Exe)) 'a second copy was installed in the default folder'
        Start-Process "$dir\unins000.exe" -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART'
        $gone = try { WaitFor { -not (Test-Path "$dir\EzShell.exe") -and -not (Test-Path "$dir\unins000.exe") } 60 'x' } catch { $false }
        Assert (Test-Path "$dir\notes.txt") "the user's own file was deleted"
        Assert $gone "left behind: $((Get-ChildItem $dir).Name -join ', ')"
        Assert (@(Get-ChildItem $dir).Count -eq 1) "left behind: $((Get-ChildItem $dir).Name -join ', ')"
    }
}

Check 'No errors in the EzShell log' {
    $bad = @((Log-Text) -split "`r?`n" | Where-Object { $_ -match '\[ERROR\]' })
    Assert ($bad.Count -eq 0) ($bad -join "`n")
}

if (Test-Path "$Data\ezshell.log") { Copy-Item "$Data\ezshell.log" $Out }
$results | Format-Table -AutoSize -Wrap | Out-String -Width 220 | Write-Host
$failed = @($results | Where-Object Result -eq 'FAIL').Count
Write-Host "$($results.Count - $failed) passed, $failed failed"
exit $(if ($failed) { 1 } else { 0 })
