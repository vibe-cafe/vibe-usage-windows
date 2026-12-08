# Writes a window's UI Automation elements (what Narrator reads) to a UTF-8
# file, one per line: control type, name, screen rectangle (physical px),
# enabled, keyboard-focusable, item status, runtime id (the element's identity,
# which stays while only its words change) and whether it has the keyboard. The panel is 「Vibe Usage」, the settings window
# 「Vibe Usage 设置」. Runs under Windows PowerShell 5.1, which always has the UI
# Automation client. Runner only.
param(
    [Parameter(Mandatory = $true)][int]$ProcessId,
    [Parameter(Mandatory = $true)][string]$OutFile,
    [string]$WindowName = 'Vibe Usage'
)
$ErrorActionPreference = 'Stop'
Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public static class VuDpiAware2 {
    [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr value);
}
"@
[VuDpiAware2]::SetProcessDpiAwarenessContext([IntPtr](-4)) | Out-Null
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
$A = [System.Windows.Automation.AutomationElement]
$scope = [System.Windows.Automation.TreeScope]
$cond = New-Object System.Windows.Automation.AndCondition(
    (New-Object System.Windows.Automation.PropertyCondition($A::ProcessIdProperty, $ProcessId)),
    (New-Object System.Windows.Automation.PropertyCondition($A::NameProperty, $WindowName)))
$lines = New-Object System.Collections.Generic.List[string]
$gone = 0
foreach ($w in $A::RootElement.FindAll($scope::Children, $cond)) {
    foreach ($e in $w.FindAll($scope::Descendants, [System.Windows.Automation.Condition]::TrueCondition)) {
        # A redraw can replace an element between the walk and reading it: its properties
        # come back empty or it is no longer available. Each property of Current is asked
        # of UI Automation when read, so a check and a later use can disagree: read each
        # once, and skip an element that fails partway. The rest is still a read.
        try {
            $c = $e.Current
            $name = $c.Name
            if (-not $name) { continue }
            $type = $c.ControlType
            $kind = if ($type) { $type.ProgrammaticName }
            if (-not $kind) { $gone++; continue }
            $r = $c.BoundingRectangle
            if ($r.IsEmpty) { continue }
            # One element per line: a name's own line breaks are written as \n.
            $id = ($e.GetRuntimeId() | ForEach-Object { $_ }) -join '.'
            $lines.Add(("{0}`t{1}`t{2}`t{3}`t{4}`t{5}`t{6}`t{7}`t{8}`t{9}`t{10}" -f $kind.Replace('ControlType.', ''), $name.Replace("`r", '').Replace("`n", '\n'),
                [int]$r.X, [int]$r.Y, [int]$r.Width, [int]$r.Height, $c.IsEnabled, $c.IsKeyboardFocusable, $c.ItemStatus, $id, $c.HasKeyboardFocus))
        } catch {
            $gone++
        }
    }
}
if ($gone) { [Console]::Error.WriteLine("skipped $gone element(s) replaced during the read") }
[System.IO.File]::WriteAllLines($OutFile, $lines, (New-Object System.Text.UTF8Encoding($false)))
