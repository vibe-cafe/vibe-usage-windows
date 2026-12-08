# Prints the names UI Automation reads in one window, by its handle (a hover line's popup
# window, which ui-elements.ps1 does not walk), one per line, line breaks written as \n.
# Prints nothing when the window offers no names. Runs under Windows PowerShell 5.1, which
# always has the UI Automation client. Runner only.
param([Parameter(Mandatory = $true)][long]$Handle)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
$A = [System.Windows.Automation.AutomationElement]
try {
    $window = $A::FromHandle([IntPtr]$Handle)
    $all = @($window) + @($window.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition))
} catch {
    [Console]::Error.WriteLine("no automation element for window ${Handle}: $($_.Exception.Message)")
    exit 0
}
foreach ($e in $all) {
    try {
        $name = $e.Current.Name
        if ($name) { $name.Replace("`r", '').Replace("`n", '\n') }
    } catch {
        # Gone between the walk and the read: the rest is still a read.
    }
}
exit 0
