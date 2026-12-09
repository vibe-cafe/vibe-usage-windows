# TEMPORARY experiment, do not merge. On the Actions runner (no GPU, so WinUI draws through
# WARP), walk the 0.9.0 package the way the report did: new panel open, 设置 from the panel,
# every settings page there and back, then hover the panel with the settings window open and
# with it minimized. Full-screen captures only (what a user sees); a person reads them.
# Fake backend, demo data: no network, no account. Runner only (injects input, changes theme).
param(
    [Parameter(Mandatory = $true)][string]$AppDir,
    [Parameter(Mandatory = $true)][string]$OutDir,
    [string]$Tag = '100'
)

$ci = Join-Path $PSScriptRoot '../../native/ci'
. (Join-Path $ci 'common.ps1')
Add-Type -Namespace Probe -Name Win -MemberDefinition @'
[DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern IntPtr FindWindowW(string c, string t);
[DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
'@
$script:Exe = Join-Path $AppDir 'vibe-usage-app.exe'
$shots = Join-Path $OutDir "glyph-$Tag"
New-Item -ItemType Directory -Force -Path $shots | Out-Null
$rect = Join-Path $OutDir "panel-rect-$Tag.txt"
$icon = Join-Path $OutDir "icon-rect-$Tag.txt"
$gpu = (Get-CimInstance Win32_VideoController | ForEach-Object { "$($_.Name) $($_.DriverVersion) $($_.Status) $($_.CurrentHorizontalResolution)x$($_.CurrentVerticalResolution)" }) -join '; '
Write-Host "renderer: $gpu"
"renderer: $gpu`nscale: $Tag %`nos: $([Environment]::OSVersion.VersionString)" | Set-Content (Join-Path $shots '000-renderer.txt') -Encoding utf8

function Elements([int]$ProcessId, [string]$Window) {
    $file = Join-Path $OutDir 'uia.txt'
    Remove-Item $file -ErrorAction SilentlyContinue
    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $ci 'ui-elements.ps1') -ProcessId $ProcessId -OutFile $file -WindowName $Window | Out-Null
    if (-not (Test-Path $file)) { return @() }
    return @(Get-Content $file -Encoding utf8 | ForEach-Object {
        $f = $_.Split("`t")
        [pscustomobject]@{ Type = $f[0]; Name = $f[1]; X = [int]$f[2]; Y = [int]$f[3]; W = [int]$f[4]; H = [int]$f[5] }
    })
}
function FindIn($List, [string]$Type, [string]$Pattern) { return $List | Where-Object { $_.Type -eq $Type -and $_.Name -match $Pattern } | Select-Object -First 1 }
function Center($E) { return @([int]($E.X + $E.W / 2), [int]($E.Y + $E.H / 2)) }
function Tap($E, [string]$What) {
    if (-not $E) { Write-Host "::warning::$What not found"; return }
    $c = Center $E; Click $c[0] $c[1]; Pump 900
}
$script:N = 0
function Shot([string]$Name) {
    $script:N++
    $f = Join-Path $shots ('{0:d3}-{1}.png' -f $script:N, $Name)
    Save-Screen $f
    Write-Host "shot $f"
}
function Wait-Log([string]$Pattern, [int]$Ms = 8000) {
    $end = [DateTime]::UtcNow.AddMilliseconds($Ms); $seen = @()
    do { Pump 150; $seen += @(New-LogLines); if (Any $seen $Pattern) { return $true } } while ([DateTime]::UtcNow -lt $end)
    Write-Host "::warning::no log line '$Pattern' in $Ms ms"
    return $false
}
function Icon-Center {
    $r = Read-Numbers $icon
    if (-not $r) { return $null }
    return @([int]($r[0] + $r[2] / 2), [int]($r[1] + $r[3] / 2))
}
function Open-PanelFromTray {
    $ic = Icon-Center
    if (-not $ic) { Write-Host '::warning::no tray icon rect'; return $false }
    New-LogLines | Out-Null
    Click $ic[0] $ic[1]
    $ok = Wait-Log 'show source=TrayMouse' 8000
    Pump 1200
    return $ok
}
function Hover-Round([int]$ProcessId, [string]$Label) {
    $ui = Elements $ProcessId 'Vibe Usage'
    $codex = FindIn $ui 'Button' '^Codex，'
    $hero = FindIn $ui 'Button' '^预估费用 '
    $p = Read-Numbers $rect
    if ($codex) { $c = Center $codex; Move-Cursor $c[0] $c[1]; Pump 1300; Shot "$Label-hover-codex-row" } else { Write-Host '::warning::Codex row not found' }
    if ($hero -and $p) {
        $s = $p[3] / 520.0
        $y = [int]($hero.Y + 120 * $s)
        foreach ($k in @(0.25, 0.55, 0.8)) {
            Move-Cursor ([int]($p[1] + $p[3] * $k)) $y; Pump 1300; Shot ("$Label-hover-curve-{0:d2}" -f [int]($k * 100))
        }
        $c = Center $hero; Move-Cursor $c[0] $c[1]; Pump 1300; Shot "$Label-hover-big-number"
    } else { Write-Host '::warning::cost figure or panel rect not found' }
    Move-Cursor 5 5; Pump 600
}

# The icon has to be on the taskbar for clicks: Explorer reads the promotion when the icon is added.
$warmLog = Join-Path $OutDir "logs-$Tag-warmup"
Remove-Item $icon -ErrorAction SilentlyContinue
$w = Start-App @('--fake-backend', '--test-demo=01', "--test-icon-file=$icon", "--test-log-dir=$warmLog")
Pump 8000
Stop-App
Get-ChildItem 'HKCU:\Control Panel\NotifyIconSettings' -ErrorAction SilentlyContinue | ForEach-Object {
    $pp = Get-ItemProperty $_.PSPath
    if ($pp.ExecutablePath -like '*vibe-usage-app.exe') { Set-ItemProperty -Path $_.PSPath -Name IsPromoted -Value 1 -Type DWord }
}

foreach ($appearance in @('light', 'dark')) {
    Stop-App
    Set-RunnerTheme -Light:($appearance -eq 'light')
    $logDir = Join-Path $OutDir "logs-$Tag-$appearance"
    Use-Log (Join-Path $logDir 'shell.log')
    Remove-Item $rect, $icon -ErrorAction SilentlyContinue
    $proc = Start-App @('--fake-backend', '--test-demo=01', "--test-appearance=$appearance", "--test-rect-file=$rect", "--test-icon-file=$icon", "--test-log-dir=$logDir")
    $end = [DateTime]::UtcNow.AddSeconds(20)
    while (-not (Test-Path $rect) -and [DateTime]::UtcNow -lt $end) { Pump 200 }
    Pump 2500
    Shot "$appearance-panel-at-start"

    # 设置 from the panel's header, as in the report.
    $set = FindIn (Elements $proc.Id 'Vibe Usage') 'Button' '^设置$'
    New-LogLines | Out-Null
    Tap $set '设置 in the panel'
    Wait-Log 'settings content loaded' 8000 | Out-Null
    Pump 1200
    Shot "$appearance-settings-opened"

    # Every page, there and back.
    $pages = @('通用', '外观', '订阅配额', '数据同步', '数据目录', '关于')
    foreach ($round in 1, 2) {
        $order = if ($round -eq 1) { $pages } else { $pages[($pages.Count - 1)..0] }
        foreach ($page in $order) {
            Tap (FindIn (Elements $proc.Id 'Vibe Usage 设置') 'RadioButton' "^$page$") "settings page $page"
            Pump 600
            Shot "$appearance-settings-r$round-$page"
        }
    }

    # Settings window open: back to the panel from the tray, hover twice over.
    foreach ($round in 1, 2) {
        Open-PanelFromTray | Out-Null
        Shot "$appearance-open-r$round-panel"
        Hover-Round $proc.Id "$appearance-open-r$round"
        Click 5 5; Pump 900
    }

    # Settings window minimized: hover once more.
    $sw = [Probe.Win]::FindWindowW([NullString]::Value, 'Vibe Usage 设置')
    [Probe.Win]::ShowWindow($sw, 6) | Out-Null
    Pump 1000
    Open-PanelFromTray | Out-Null
    Shot "$appearance-minimized-panel"
    Hover-Round $proc.Id "$appearance-minimized"
    Click 5 5; Pump 900

    $bad = @(Get-Content (Join-Path $logDir 'shell.log') -Encoding utf8 | Where-Object { $_ -match 'unhandled|launch failed' })
    if ($bad) { $bad | ForEach-Object { Write-Host "::warning::$_" } }
}
Stop-App
Write-Host "$script:N screenshots in $shots"
