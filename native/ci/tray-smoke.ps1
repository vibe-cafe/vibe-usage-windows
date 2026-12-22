# Clicks the real tray icon on the Actions runner and judges each step from
# the app's own log: open and close, the click race, the 「^」 overflow,
# clicks on the taskbar, Esc (decision 4: no global hotkey), hover, tooltip
# and wheel on the non-activated panel, 展开详情 growing away from the
# taskbar, the right-click menu and its actions, second starts, quitting,
# end of session and an Explorer restart. A Windows Server VM is not a real
# desktop: this is a smoke test, the real-machine checklist still decides.
# Runner only (see common.ps1).
param(
    [Parameter(Mandatory = $true)][string]$AppDir,
    [Parameter(Mandatory = $true)][string]$OutDir,
    [string]$Tag = '100'
)

. "$PSScriptRoot/common.ps1"
$script:Exe = Join-Path $AppDir 'vibe-usage-app.exe'
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$logDir = Join-Path $OutDir "logs-tray-$Tag"
New-Item -ItemType Directory -Force -Path $logDir | Out-Null
$log = Join-Path $logDir 'shell.log'
$iconFile = Join-Path $OutDir "icon-rect-$Tag.txt"
$rectFile = Join-Path $OutDir "panel-rect-$Tag.txt"
Use-Log $log

# 1080 lines: the expanded panel is taller than the work area, so the middle scrolls.
Set-Resolution @('1920x1080')
Set-DarkTheme
Stop-App
$bounds = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
$work = [System.Windows.Forms.Screen]::PrimaryScreen.WorkingArea
Write-Host "work area: $($work.Left),$($work.Top) - $($work.Right),$($work.Bottom)"
# The fake backend: these steps are about the shell; the real backend has its own job (chain.ps1).
$base = @('--fake-backend', "--test-log-dir=$logDir", "--test-icon-file=$iconFile", "--test-rect-file=$rectFile")

function Get-PanelRect {
    $n = Read-Numbers $rectFile
    if (-not $n) { return $null }
    return @([int]$n[1], [int]$n[2], [int]$n[3], [int]$n[4])
}
function Get-IconCenter {
    $r = Read-Numbers $iconFile
    if (-not $r) { return $null }
    return @([int]($r[0] + $r[2] / 2), [int]($r[1] + $r[3] / 2))
}
function Wait-IconCenter([int]$TimeoutMs = 10000) {
    $end = [DateTime]::UtcNow.AddMilliseconds($TimeoutMs)
    while ([DateTime]::UtcNow -lt $end) {
        $c = Get-IconCenter
        if ($c) { return $c }
        Pump 250
    }
    return $null
}
function Get-Dpi([string[]]$Lines) {
    $m = $Lines | Select-String -Pattern 'show source=.* dpi=(\d+)' | Select-Object -Last 1
    if ($m) { return [int]$m.Matches[0].Groups[1].Value }
    return 96
}
# Check the rendered top edge at the UIA button bounds. A focus request in
# shell.log cannot tell whether WinUI subsequently painted a ring on another button.
function Check-OpenFocus([string]$Shot, [string]$Focused = '') {
    $path = Join-Path $OutDir "$Tag-$Shot.png"
    $elements = Join-Path $OutDir "$Tag-$Shot-elements.txt"
    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File "$PSScriptRoot/ui-elements.ps1" -ProcessId $proc.Id -OutFile $elements
    Save-Screen $path
    $bmp = [System.Drawing.Bitmap]::new($path)
    $screen = [System.Windows.Forms.SystemInformation]::VirtualScreen
    try {
        # The first 订阅配额 row reads 「Claude，Max，…」: match it by that start.
        foreach ($name in '网页版', '收起面板', 'Claude，Max') {
            $row = Get-Content $elements -Encoding utf8 | Where-Object { $_.StartsWith("Button`t$name`t") -or $_.StartsWith("Button`t$name，") } | Select-Object -First 1
            if (-not $row) { Add-Result "$Shot 找不到「$name」按钮" $false; continue }
            $f = $row.Split("`t")
            $x = [int]$f[2] - $screen.Left
            $y = [int]$f[3] - $screen.Top
            $width = [int]$f[4]
            $ring = $false
            # BareButtonStyle uses a -3 DIP margin. Look for a continuous
            # bright line across the middle half, away from the rounded corners.
            for ($dy = -[int][Math]::Ceiling(5 * $s); $dy -le [int](2 * $s); $dy++) {
                $bright = $true
                for ($dx = [int]($width / 4); $dx -le [int](3 * $width / 4); $dx++) {
                    if ($bmp.GetPixel(($x + $dx), ($y + $dy)).R -lt 175) { $bright = $false; break }
                }
                if ($bright) { $ring = $true; break }
            }
            $expected = $name -eq $Focused
            # Save-Screen reports a failed desktop capture as a black bitmap.
            $captured = $width -gt 0 -and $bmp.GetPixel($x, $y).R -gt 0
            Add-Result "$Shot「$name」焦点框实像，应为 $expected" ($captured -and $ring -eq $expected)
        }
    } finally { $bmp.Dispose() }
}
function Set-Promoted([int]$Value) {
    $done = $false
    Get-ChildItem 'HKCU:\Control Panel\NotifyIconSettings' -ErrorAction SilentlyContinue | ForEach-Object {
        $p = Get-ItemProperty $_.PSPath
        if ($p.ExecutablePath -and $p.ExecutablePath -like '*vibe-usage-app.exe') {
            Set-ItemProperty -Path $_.PSPath -Name IsPromoted -Value $Value -Type DWord
            $done = $true
        }
    }
    return $done
}
# "Another program's window": a topmost test window at the bottom left, away from the panel.
$form = New-Object System.Windows.Forms.Form
$form.Text = 'previous window'
$form.StartPosition = 'Manual'
$form.Location = New-Object System.Drawing.Point(60, 520)
$form.Size = New-Object System.Drawing.Size(360, 240)
$form.TopMost = $true
$form.Show()
Pump 800
$fr = $form.Bounds
$fx = [int]($fr.Left + $fr.Width / 2); $fy = [int]($fr.Top + $fr.Height / 2)
Write-Host "test window at $($fr.Left),$($fr.Top) $($fr.Width)x$($fr.Height), click point ($fx,$fy)"
function Focus-Form {
    $form.WindowState = 'Normal'
    Click $fx $fy
    Pump 300
    $form.Activate()
    Pump 400
}
function Close-Panel { Click $fx $fy; Pump 1000; New-LogLines | Out-Null }
# Waits for this tray open's reveal and returns the lines read meanwhile, so the next step does not act on a
# slow open before it shows (the reveal's own check would then close it on that step, for another reason).
function Wait-Shown([int]$TimeoutMs = 5000) {
    $seen = @()
    $end = [DateTime]::UtcNow.AddMilliseconds($TimeoutMs)
    do {
        Pump 100
        $seen += @(New-LogLines)
        if (Any $seen 'show source=TrayMouse') { break }
    } while ([DateTime]::UtcNow -lt $end)
    return $seen
}

function Select-TraySettings([string]$Step) {
    Write-Host "${Step}: right-click tray at ($ix,$iy), foreground=$([VuNative]::GetForegroundWindow())"
    Click $ix $iy -Right
    $end = [DateTime]::UtcNow.AddSeconds(5)
    $item = $null
    $hit = ''
    do {
        $popup = Find-Window '#32768'
        if ($popup -ne [IntPtr]::Zero -and ([VuNative]::VisibleWindows($proc.Id) -contains $popup.ToInt64())) {
            # GetMenuBarInfo counts from 1 and includes separators; 设置 found by its command id (3), not its place.
            $place = [VuNative]::MenuCommandPlace($popup, 3)
            $item = if ($place) { [VuNative]::PopupMenuItemRect($popup, $place[0]) }
            if ($item) {
                $x = [int](($item[0] + $item[2]) / 2)
                $y = [int](($item[1] + $item[3]) / 2)
                if ([VuNative]::RootAt($x, $y) -eq $popup) {
                    Write-Host "${Step}: click Settings at ($x,$y), popup=$popup, item rect=$($item -join ',')"
                    Click $x $y
                    Wait-SettingsLog 'settings shown foreground=|menu: .*command=[0124]$'
                    return
                }
                $hit = [VuNative]::HitAt($x, $y)
            }
        }
        Pump 100
    } while ([DateTime]::UtcNow -lt $end)
    Write-Host "${Step}: Settings menu item did not become clickable, popup=$popup, item rect=$($item -join ','), last hit=$hit, foreground=$([VuNative]::GetForegroundWindow())"
    New-LogLines
}

function Wait-SettingsLog([string]$Pattern) {
    $end = [DateTime]::UtcNow.AddSeconds(5)
    do {
        $lines = New-LogLines
        $lines
        if (Any $lines $Pattern) { return }
        Pump 100
    } while ([DateTime]::UtcNow -lt $end)
}

# --- Tray icon add, with two simulated failures -------------------------------------------
# New icons go to the 「^」 overflow; Explorer reads the promotion state when it starts.
Get-ChildItem 'HKCU:\Control Panel\NotifyIconSettings' -ErrorAction SilentlyContinue | ForEach-Object {
    $p = Get-ItemProperty $_.PSPath
    if ($p.ExecutablePath -like '*vibe-usage-app.exe') { Write-Host "NotifyIconSettings $($_.PSChildName): IsPromoted=$($p.IsPromoted)" }
}
if (Set-Promoted 0) {
    Stop-Process -Name explorer -Force -ErrorAction SilentlyContinue
    Pump 6000
    if (-not (Get-Process explorer -ErrorAction SilentlyContinue)) { Start-Process explorer.exe; Pump 6000 }
}
$proc = Start-App ($base + @('--autostart', '--test-tray-add-failures=2'))
$ok = Wait-LogLine 'tray: added after 2 failed attempt' 10000
Add-Result 'T1 托盘图标添加失败两次后自动重试成功' $ok (New-LogLines)

# --- 「^」 overflow (Windows 11 puts new icons there) ----------------------------------------
Pump 1500
$uia = @(& powershell.exe -NoProfile -ExecutionPolicy Bypass -File "$PSScriptRoot/find-chevron.ps1" 2>&1 | ForEach-Object { "$_" })
$chev = $uia | Where-Object { $_ -match '^(\d+ \d+|none)$' } | Select-Object -Last 1
$closedRect = Get-IconCenter
Write-Host "chevron: $chev; icon rect while the overflow is closed: $(if ($closedRect) { $closedRect -join ',' } else { 'none' })"
# A hidden icon reports the 「^」 button's rectangle (or none) while the overflow is closed.
$inOverflow = $false
if ($chev -match '^(\d+) (\d+)$') {
    $cx = [int]$Matches[1]; $cy = [int]$Matches[2]
    $inOverflow = (-not $closedRect) -or ([Math]::Abs($closedRect[0] - $cx) -le 4 -and [Math]::Abs($closedRect[1] - $cy) -le 4)
}
if ($inOverflow) {
    Click $cx $cy
    Pump 1500
    $ic = Get-IconCenter
    Write-Host "icon in the open overflow: $(if ($ic) { $ic -join ',' } else { 'none' })"
    if ($ic -and -not ([Math]::Abs($ic[0] - $cx) -le 4 -and [Math]::Abs($ic[1] - $cy) -le 4)) {
        New-LogLines | Out-Null
        Click $ic[0] $ic[1]
        Pump 2000
        $l = New-LogLines
        $pr = Get-PanelRect
        $m = [Math]::Round(6 * (Get-Dpi $l) / 96)
        $gap = if ($pr) { $work.Bottom - ($pr[1] + $pr[3]) } else { -1 }
        $pass = (Any $l 'show source=TrayMouse.*overflow=True') -and -not (Any $l 'hide reason=') -and [Math]::Abs($gap - $m) -le 1
        Add-Result "O1 「^」里点图标：面板贴任务栏弹出（离任务栏 $gap / 应为 $m 像素），不一闪就没" $pass $l
        Save-Screen (Join-Path $OutDir "$Tag-overflow-open.png")
        Click $cx $cy
        Pump 1500
        Check 'O2 面板开着时再点「^」：面板收起' (New-LogLines) 'hide reason='
        Key 0x1B
        Pump 800
    } else {
        Add-Result 'O1 「^」里点图标（打开「^」后没拿到图标位置）' $false $uia
        Add-Result 'O2 面板开着时再点「^」：面板收起（未测）' $false
    }
} else {
    Add-Result "O1 「^」里点图标（「^」按钮：$chev，图标不在「^」里）" $false $uia
    Add-Result 'O2 面板开着时再点「^」：面板收起（未测）' $false
}

# --- Icon on the taskbar for the rest (the user can drag it out; Explorer reads this at add) --
Stop-App
if (Test-Path $iconFile) { Remove-Item $iconFile }
Set-Promoted 1 | Out-Null
# Reproduce the dark panel against the light Windows theme from the device report.
Set-RunnerTheme -Light
$proc = Start-App ($base + @('--autostart'))
# Both launches share shell.log. Wait for this process's startup data before hovering.
$startupUsage = Wait-LogLine "\[$($proc.Id)\] usage: \d+ buckets \(Days\)" 10000
$ic = Wait-IconCenter 15000
if (-not $ic) {
    Add-Result '托盘图标位置拿不到，后续步骤跳过' $false (New-LogLines)
    Save-Screen (Join-Path $OutDir "$Tag-no-tray-icon.png")
    Write-Summary (Join-Path $OutDir "tray-results-$Tag.json")
    exit 1
}
$ix = $ic[0]; $iy = $ic[1]
Write-Host "tray icon at ($ix,$iy)"
Move-Cursor $ix $iy
Pump 1200
$tipFile = Join-Path $OutDir "$Tag-tray-tip.txt"
if (Test-Path $tipFile) { Remove-Item $tipFile }
& powershell.exe -NoProfile -ExecutionPolicy Bypass -File "$PSScriptRoot/find-chevron.ps1" -UsageTipFile $tipFile
$trayText = if (Test-Path $tipFile) { Get-Content $tipFile -Raw -Encoding utf8 } else { '' }
# The figure follows the panel's period, 24H from the start (the fake backend's 24 hours: $44.50).
Add-Result 'T2 首次打开前：Explorer 托盘提示带 24H 费用和上次同步时间，Token 开关关着' (
    $startupUsage -and $trayText -match 'Vibe Usage · \$44\.50 · 上次同步' -and $trayText -notmatch ' tokens'
) @("pid=$($proc.Id) startup usage=$startupUsage", $trayText)
Save-Screen (Join-Path $OutDir "$Tag-startup-tray-tip.png")
Pump 1000
New-LogLines | Out-Null

# A, A', H: a click opens it next to the icon without taking the foreground.
Click $ix $iy
Pump 1500
$l = New-LogLines
Check 'A 点托盘图标：面板弹出' $l 'show source=TrayMouse'
$dpi = Get-Dpi $l
$s = $dpi / 96
$taskbarGap = [Math]::Round(6 * $s)
$edgeInset = [Math]::Round(8 * $s)
$pr = Get-PanelRect
if ($pr) {
    $bottomGap = $work.Bottom - ($pr[1] + $pr[3]); $rightGap = $work.Right - ($pr[0] + $pr[2])
    Add-Result "A' 面板离任务栏 $bottomGap、离屏幕右边 $rightGap 像素（应为 6 / 8 DIP = $taskbarGap / $edgeInset 物理像素）" ([Math]::Abs($bottomGap - $taskbarGap) -le 1 -and [Math]::Abs($rightGap - $edgeInset) -le 1)
} else { Add-Result "A' 未取得面板可见边框" $false }
Add-Result 'H 鼠标打开不抢前台（输入法中/英不受影响）' (Any $l 'show source=TrayMouse.*isForeground=False')
Check-OpenFocus '5-click-open'

# E: decision 4, no global Esc hotkey.
Key 0x1B
Pump 1000
Add-Result 'E 鼠标打开时按 Esc 不收起（决定 4：不注册全局热键）' (-not (Any (New-LogLines) 'hide reason='))

# V: hover and tooltip on the non-activated panel (the power button, bottom right).
# Come from the footer's sync line, which is no button: only the first hover of an open is
# logged, and from higher up the pointer could cross 「› 详情」 first (#154, 150 %).
$px = $pr[0] + $pr[2] - [int](28 * $s) - [int](6 * $s)
$py = $pr[1] + $pr[3] - [int](19 * $s)
Move-Cursor ($pr[0] + [int](60 * $s)) $py
Pump 300
Move-Cursor $px $py
Pump 3000
$l = New-LogLines
Add-Result 'V 不激活时悬停有反应并出提示' ((Any $l 'panel hover quit') -and (Any $l 'panel tooltip quit')) $l
Save-Screen (Join-Path $OutDir "$Tag-6-hover-tooltip.png")

# B: a click on another program's window closes it; so does Win+D.
Click $fx $fy
Pump 1200
Check 'B 点别的程序窗口：面板收起' (New-LogLines) 'hide reason=(deactivated|foreground-changed)'
Click $ix $iy
Wait-Shown | Out-Null
Pump 300
New-LogLines | Out-Null
Key 0x44 @(0x5B)
Pump 1500
Check 'B2 Win+D 显示桌面：面板收起' (New-LogLines) 'hide reason=(deactivated|foreground-changed)'
Key 0x44 @(0x5B)
Pump 1000
Focus-Form
New-LogLines | Out-Null

# B0: the control for B3-B5's closing before the panel shows: another program's window in front, the icon
# alone opens the panel and it stays (the open's own check finds the taskbar, the window clicked, in front).
function Panel-Up {
    $h = (Read-Numbers $rectFile) | Select-Object -First 1
    return [bool]($h -and ([VuNative]::VisibleWindows($proc.Id) -contains $h))
}
function Open-Kept([string]$Step) {
    $kept = @()
    for ($try = 1; $try -le 3; $try++) {
        Focus-Form
        # The control holds only with the form in front before the click.
        $formInFront = [VuNative]::GetForegroundWindow() -eq $form.Handle
        New-LogLines | Out-Null
        Click $ix $iy
        Pump 1500
        $up = Panel-Up
        Pump 1500
        $l = New-LogLines
        $kept += [pscustomobject]@{ Try = $try; Form = $formInFront; Pass = ($formInFront -and (Any $l 'show source=TrayMouse') -and -not (Any $l 'hide reason=') -and $up -and (Panel-Up)); Lines = $l }
        if (Panel-Up) { Click $ix $iy; Pump 1000 }
    }
    Focus-Form
    New-LogLines | Out-Null
    Add-Result $Step (@($kept | Where-Object { -not $_.Pass }).Count -eq 0) (
        @($kept | ForEach-Object { "try $($_.Try): form in front before the click=$($_.Form), $(if ($_.Pass) { 'shown and kept' } else { 'not kept' })" }) + @($kept | ForEach-Object { $_.Lines }))
}
Open-Kept 'B0 别的程序窗口在前台时只点托盘图标：三次都弹出并留住'

# B3: the click away lands before the panel shows (found in the VM at 40-70 ms: the panel came up over
# the other window, in front by then, and nothing closed it). A press on the icon, then on the form a few
# ms later, with no waits between. The hooks are up 45-60 ms into the open, so a press after them is the
# old foreground hook's; one landing before the open even begins (the UI thread busy when the tray's
# click comes, 35 ms once on CI) is the window the open finds in front from the start; Explorer's taskbar
# was under the click, so it closes through the open's own check too. The gaps run from 15 to
# 50 ms, within the open and after the hooks; a click surely before the open is B4's (a gap of a few ms
# could reach the form before Explorer took the icon's press). Each try ends closed, its window not shown, and at least one closes
# through the open's own check ("... before the panel showed"); each prints which.
# A move and a press in one real input event, then the release: no wait between (Move-Cursor waits 30 ms).
function Press-Now([int]$X, [int]$Y) {
    $v = [System.Windows.Forms.SystemInformation]::VirtualScreen
    $nx = [int][Math]::Round(($X - $v.Left) * 65535.0 / ($v.Width - 1))
    $ny = [int][Math]::Round(($Y - $v.Top) * 65535.0 / ($v.Height - 1))
    # MOUSEEVENTF_MOVE | MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_VIRTUALDESK | MOUSEEVENTF_LEFTDOWN, then LEFTUP
    [VuNative]::mouse_event(0xC003, $nx, $ny, 0, [UIntPtr]::Zero)
    [VuNative]::mouse_event(0x0004, 0, 0, 0, [UIntPtr]::Zero)
}
$clickAway = @()
foreach ($gap in 15, 25, 35, 50) {
    Press-Now $ix $iy
    $gapTimer = [System.Diagnostics.Stopwatch]::StartNew()
    while ($gapTimer.ElapsedMilliseconds -lt $gap) { }
    Press-Now $fx $fy
    [System.Windows.Forms.Application]::DoEvents()
    Pump 2500
    $l = New-LogLines
    $lastPanelEvent = @($l | Where-Object { $_ -match 'show source=|hide reason=' }) | Select-Object -Last 1
    $panelHwnd = (Read-Numbers $rectFile) | Select-Object -First 1
    $panelUp = [bool]($panelHwnd -and ([VuNative]::VisibleWindows($proc.Id) -contains $panelHwnd))
    $closedBy = if (Any $l 'before the panel showed') { 'the open''s own check' }
        elseif (Any $l 'hide reason=foreground-changed') { 'the foreground hook' }
        elseif (Any $l 'hide reason=foreground-app-pressed') { 'the press in the program in front' }
        else { 'nothing' }
    $clickAway += [pscustomobject]@{ Gap = $gap; Opened = (Any $l 'tray select .*-> Open'); Closed = [bool]($lastPanelEvent -and $lastPanelEvent -match 'hide reason=' -and -not $panelUp); Early = ($closedBy -eq 'the open''s own check'); Path = $closedBy; Lines = $l }
    if ($panelUp) { Click $ix $iy; Pump 1000 }
    Focus-Form
    New-LogLines | Out-Null
}
Add-Result 'B3 点托盘后几毫秒到几十毫秒内点别的窗口：每次面板最终都收起，至少一次在显示前就收起' (
    @($clickAway | Where-Object { -not ($_.Opened -and $_.Closed) }).Count -eq 0 -and @($clickAway | Where-Object { $_.Early }).Count -ge 1) (
    @($clickAway | ForEach-Object { "gap $($_.Gap) ms: opened=$($_.Opened) closed=$($_.Closed) by $($_.Path)" }) + @($clickAway | ForEach-Object { $_.Lines }))

# TB: the taskbar is already the foreground after a tray open; a click on its empty part closes.
$tbx = [int]($bounds.Left + $bounds.Width * 0.70)
$tby = [int](($work.Bottom + $bounds.Bottom) / 2)
Click $ix $iy
Pump 1200
New-LogLines | Out-Null
Move-Cursor $tbx $tby
Pump 1200
Add-Result "TB' 鼠标划过任务栏：面板不收起" (-not (Any (New-LogLines) 'hide reason='))
Click $tbx $tby
Pump 1500
Check 'TB 点任务栏空白处：面板收起' (New-LogLines) 'hide reason='

# C: a second click on the icon closes it and it does not pop back.
Click $ix $iy
Pump 1200
Click $ix $iy
Pump 1500
$l = New-LogLines
Check 'C 再点图标：收起' $l 'hide reason='
$shows = Count $l 'show source=TrayMouse'; $hides = Count $l 'hide reason='
Add-Result "C' 开 $shows 次 / 关 $hides 次（应各 1 次）" ($shows -eq 1 -and $hides -eq 1)

# D: slow press-and-hold on the icon while open.
Click $ix $iy
Pump 1200
New-LogLines | Out-Null
Click $ix $iy -HoldMs 900
Pump 1500
$l = New-LogLines
Add-Result 'D 按住图标 0.9 秒再松开：收起不重开' ((-not (Any $l 'show source=')) -and (Any $l 'hide reason=')) $l

# DC: a double-click on the icon leaves the panel open, from closed and from open (as in the Tauri app;
# 0.9.0 toggled on each release and closed it again). Two clicks on one spot, the second press about
# 150 ms after the first, within the system's double-click time. Judged on the panel's window and the
# opens and closes logged; the tray lines show the order in which Explorer reported each press
# (tray press / tray double-click, logged since the fix) and click (tray select). DC3 clicks within
# the 1.5 s the panel is held after a double-click: its own close is held (staying open), its
# NIN_SELECT closes the panel.
function Double-Click([int]$X, [int]$Y) {
    Move-Cursor $X $Y
    Pump 120
    foreach ($click in 1, 2) {
        [VuNative]::mouse_event(0x02, 0, 0, 0, [UIntPtr]::Zero)
        Pump 50
        [VuNative]::mouse_event(0x04, 0, 0, 0, [UIntPtr]::Zero)
        if ($click -eq 1) { Pump 80 }
    }
}
function Tray-Lines([string[]]$Lines) { $Lines | Where-Object { $_ -match 'tray (press|select|double-click)|show source=|hide reason=|staying open' } }
$doubleClickMs = [System.Windows.Forms.SystemInformation]::DoubleClickTime
Pump 1000
New-LogLines | Out-Null
Double-Click $ix $iy
Pump 1500
$up = Panel-Up
$l = New-LogLines
$shows = Count $l 'show source=TrayMouse'; $hides = Count $l 'hide reason='
Add-Result "DC 面板关着时双击图标：打开并停留（最后开着=$up，开 $shows 次 / 关 $hides 次，系统双击时间 $doubleClickMs ms）" (
    $up -and $shows -eq 1 -and $hides -eq 0) (Tray-Lines $l)
Save-Screen (Join-Path $OutDir "$Tag-dblclick-open.png")
if (-not $up) { Click $ix $iy; Pump 1500 } # DC2 starts from an open panel
New-LogLines | Out-Null
Double-Click $ix $iy
Pump 600
$up = Panel-Up
Add-Result "DC2 面板开着时双击图标：最后仍开着（最后开着=$up）" $up (Tray-Lines (New-LogLines))
if (-not $up) { Click $ix $iy; Pump 1500 }
New-LogLines | Out-Null
Click $ix $iy
Pump 1500
$up = Panel-Up
$l = New-LogLines
Add-Result "DC3 双击后马上单击图标：照常收起（最后开着=$up）" ((-not $up) -and (Any $l 'hide reason=')) (Tray-Lines $l)
if ($up) { Click $ix $iy; Pump 1500 } # F starts from a closed panel

# F4-F6 close on the first frame eligible for the ink check and reopen.
Add-Type -Path "$PSScriptRoot/PanelHostEdges.cs","$PSScriptRoot/PanelFrameProbe.cs","$PSScriptRoot/PanelFrameSampler.cs" -ReferencedAssemblies @(
    'System.Collections', 'System.Drawing.Primitives', 'System.Numerics.Vectors', 'System.Threading.Thread', 'System.Runtime.InteropServices', [System.Drawing.Bitmap].Assembly.Location)
try {
    $openingHandle = [IntPtr]((Read-Numbers $rectFile)[0])
    foreach ($withMotion in $false, $true) {
        $beforeOpeningChecks = $script:Results.Count
        . "$PSScriptRoot/panel-opening.ps1" -Rect $pr -PanelHandle $openingHandle -Scale $s -IconX $ix -IconY $iy -Animated:$withMotion -Prefix (Join-Path $OutDir "$Tag-tray-open-$withMotion")
        $openingChecks = $script:Results.Count - $beforeOpeningChecks
        Add-Result "F 动画=$withMotion 六次打开的采样结果已记入汇总（$openingChecks / 18）" ($openingChecks -eq 18)
        if ($withMotion) { Add-Result 'F 正常速度的六次打开中采到淡入' $sampledFade }
        # The window is hidden by now, but its last 「hide」 line may still be on its way to the file.
        $l = @(Read-LogUntil { param($l) (Count $l 'show source=TrayMouse') -ge 6 -and (Count $l 'hide reason=') -ge 6 })
        $shows = Count $l 'show source=TrayMouse'; $hides = Count $l 'hide reason='
        Add-Result "F 连续切换：开 $shows 次 / 关 $hides 次（应各 6 次），最终隐藏=$lastCloseReady" ($shows -eq 6 -and $hides -eq 6 -and $lastCloseReady) ($l | Where-Object { $_ -match 'tray select|show source=|hide reason=' })
        Add-Result 'F 合成器提交与 DWM 等待成功' (-not (Any $l 'panel composition commit failed|panel DwmFlush failed'))
    }
} finally { Set-DarkTheme }

# X: 「› 详情」 inside the non-activated panel: it stays open and grows away from the taskbar.
# The row closes 近期消耗, 16 DIP above the card's bottom and the 38 DIP footer: its centre 64 DIP up.
Click $ix $iy
Pump 1500
New-LogLines | Out-Null
$before = Get-PanelRect
Click ($before[0] + [int](48 * $s)) ($before[1] + $before[3] - [int](64 * $s))
Pump 1500
$l = New-LogLines
$after = Get-PanelRect
$pass = (Any $l 'details expanded') -and -not (Any $l 'hide reason=') -and
    [Math]::Abs(($after[1] + $after[3]) - ($before[1] + $before[3])) -le 1 -and $after[1] -lt $before[1]
Add-Result "X 点面板里的「› 详情」：不收起，底边不动往上长（$($before -join ',') → $($after -join ',')）" $pass $l
Save-Screen (Join-Path $OutDir "$Tag-7-expanded-in-place.png")

# W: the wheel scrolls the middle of the non-activated panel. Since the 订阅配额 rows (#145 W2)
# the expanded panel can fit on a 1080-line screen at 100 %: then there is nothing to scroll.
$work = [System.Windows.Forms.Screen]::PrimaryScreen.WorkingArea
if ($after[1] -gt $work.Top + [Math]::Ceiling(8 * $s) + 2) {
    Add-Result "W 展开后面板放得下（顶边 $($after[1])，工作区顶边 $($work.Top)），中间不用滚动，这个缩放下不验证滚轮" $true
} else {
    Move-Cursor ($after[0] + [int]($after[2] / 2)) ($after[1] + [int]($after[3] / 2))
    Pump 300
    Wheel -5
    Pump 1200
    Check 'W 不激活时滚轮能滚动中间区' (New-LogLines) 'panel scroll offset='
}
# Clicking its buttons leaves the keyboard where it was (the taskbar): Esc still does nothing,
# which is also what keeps the input method's 中/英 as it was.
Key 0x1B
Pump 1000
Add-Result "X' 点过面板里的按钮后键盘仍留在原处（按 Esc 不收起）" (-not (Any (New-LogLines) 'hide reason='))
Close-Panel

# Dismiss from a mouse-opened panel, then use the same tray icon and settings link.
Click $ix $iy
Pump 1500
New-LogLines | Out-Null
$headerElements = Join-Path $OutDir "$Tag-header-elements.txt"
& powershell.exe -NoProfile -ExecutionPolicy Bypass -File "$PSScriptRoot/ui-elements.ps1" -ProcessId $proc.Id -OutFile $headerElements
if ($LASTEXITCODE -ne 0) { throw 'Could not read header buttons' }
$dismiss = Get-ButtonRect $headerElements '收起面板'
$settingsButton = Get-ButtonRect $headerElements '设置'
$hwnd = [IntPtr]((Read-Numbers $rectFile)[0])
$dx = [int]($dismiss[0] + $dismiss[2] / 2)
$dy = [int]($dismiss[1] + $dismiss[3] / 2)
Move-Cursor $dx $dy
Pump 2500
Check '顶栏 × 悬停显示收起提示' (New-LogLines) 'panel tooltip dismiss'
Click $dx $dy
Pump 1000
$l = New-LogLines
Add-Result '点击 × 收起面板，原进程继续运行' ((Any $l 'hide reason=dismiss-button auto=False') -and
    -not [VuNative]::IsWindowVisible($hwnd) -and -not $proc.HasExited) $l
Click $ix $iy
Pump 1500
Add-Result '收起后点托盘图标重新显示同一面板' ((Any (New-LogLines) 'show source=TrayMouse') -and
    [VuNative]::IsWindowVisible($hwnd) -and -not $proc.HasExited)

# P: 「设置」 in the panel: the panel closes, settings comes to the front.
Click ($settingsButton[0] + $settingsButton[2] / 2) ($settingsButton[1] + $settingsButton[3] / 2)
Pump 2000
$l = New-LogLines
Add-Result 'P 点面板「设置」：面板收起，通用设置到最前面' ((Any $l 'hide reason=open-settings') -and
    (Any $l 'settings opened page=general') -and (Any $l 'settings shown foreground=True')) $l
Save-Screen (Join-Path $OutDir "$Tag-8-settings.png")
Key 0x73 @(0x12)
Pump 1000
Check "P' Alt+F4 关闭设置窗口只是隐藏" (New-LogLines) 'settings hidden'

# G: right-click: native menu against the taskbar's inner edge, at the click.
Click $ix $iy -Right
Pump 1200
Save-Screen (Join-Path $OutDir "$Tag-9-right-click-menu.png")
$menu = Find-Window '#32768'
if ($menu -ne [IntPtr]::Zero) {
    $mr = [VuNative]::Rect($menu)
    Add-Result "G' 右键菜单底边贴着任务栏上沿、在点击处（菜单底 $($mr[3]) / 任务栏上沿 $($work.Bottom)）" ([Math]::Abs($mr[3] - $work.Bottom) -le 2 -and $mr[0] -le $ix + 2 -and $mr[2] -ge $ix - 2)
} else {
    Add-Result "G' 右键菜单窗口没找到" $false
}
Key 0x1B
Pump 800
$l = New-LogLines
Check 'G 右键：系统原生菜单' $l 'menu: owner foreground=True'
Check "G'' 鼠标右键打开的菜单认作鼠标入口" $l 'tray menu requested keyboard=False'

# M: the menu's actions.
Click $ix $iy -Right; Select-MenuCommand $proc.Id 2 | Out-Null; Pump 2500
$l = New-LogLines
Add-Result 'M1 菜单「立即同步」：用量同步完成，不刷新额度、不开面板' ((Any $l 'command=2') -and (Any $l 'sync: syncing') -and (Any $l 'sync: success') -and -not (Any $l 'quota refresh requested|show source=')) $l
Click $ix $iy -Right; Select-MenuCommand $proc.Id 1 | Out-Null; Pump 1500
$l = New-LogLines
Add-Result 'M2 右键菜单「打开面板」：面板弹出，前台还给原处（不拿键盘）' (Any $l 'show source=Menu .*activate=no isForeground=False') $l
Close-Panel

# M2k: the same menu from the keyboard (menu key or Shift+F10 on the icon after Win+B). The test
# plays Explorer's part: it passes the foreground right on and posts the icon's WM_CONTEXTMENU,
# which, unlike a right click, comes without WM_RBUTTONDOWN/UP.
Focus-Form
$trayHost = Find-Window 'VibeUsage.Native.TrayHost'
$appPid = (Get-Process -Name 'vibe-usage-app' | Select-Object -First 1).Id
[VuNative]::AllowSetForegroundWindow([uint32]$appPid) | Out-Null
[VuNative]::PostMessageW($trayHost, 0x8001, [IntPtr](($iy -shl 16) -bor ($ix -band 0xFFFF)), [IntPtr]((1 -shl 16) -bor 0x7B)) | Out-Null
Select-MenuCommand $appPid 1 | Out-Null
Pump 1500
$l = New-LogLines
Add-Result 'M2k 键盘打开的菜单「打开面板」：面板拿到键盘，焦点框落在第一个控件' ((Any $l 'tray menu requested keyboard=True') -and (Any $l 'show source=MenuKeyboard.*activate=True.*isForeground=True') -and (Any $l 'focus \S+ ring=True ok=True')) $l
Key 0x1B
Pump 1000
Check "M2k' 键盘菜单打开后按 Esc：面板收起" (New-LogLines) 'hide reason=esc'
Close-Panel

Click $ix $iy -Right; Select-MenuCommand $proc.Id 3 | Out-Null; Pump 2000
$l = New-LogLines
Add-Result 'M3 菜单「设置」：通用设置到最前面' ((Any $l 'settings opened page=general') -and
    (Any $l 'settings shown foreground=True')) $l
# M3': settings stays open, the panel is opened from the tray, then the settings window is clicked.
# The tray open never activated the panel, so only the foreground hook can notice.
Click $ix $iy
Wait-Shown | Out-Null
Pump 300
New-LogLines | Out-Null
Click ([int]($work.Left + $work.Width / 2)) ([int]($work.Top + $work.Height / 2))
Pump 1200
Check "M3' 设置窗口开着时从托盘点开面板，再点设置窗口：面板收起" (New-LogLines) 'hide reason=foreground-changed fg=WinUIDesktopWin32WindowClass'
$about = & powershell.exe -NoProfile -ExecutionPolicy Bypass -File "$PSScriptRoot/uia-invoke.ps1" -ProcessId $proc.Id -WindowName 'Vibe Usage 设置' -Name '关于'
Pump 500
$l = New-LogLines
Add-Result 'M3a 切到关于' ($about -eq 'selected' -and (Any $l 'settings page about')) $l
$settingsHwnd = [VuNative]::FindWindowW([NullString]::Value, 'Vibe Usage 设置')
$l = @(Select-TraySettings 'M3b')
$selected = Any $l 'menu: .*command=3$'
$front = $settingsHwnd -ne [IntPtr]::Zero -and [VuNative]::GetForegroundWindow() -eq $settingsHwnd
$copy = if ($selected -and $front) {
    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File "$PSScriptRoot/uia-invoke.ps1" -ProcessId $proc.Id -WindowName 'Vibe Usage 设置' -Name '复制诊断信息' -ReadButtonPrefix
} else { 'not checked' }
Add-Result 'M3b 关于开着时再点「设置」：窗口前置并留在关于' (
    $selected -and $front -and (Any $l 'settings shown foreground=True') -and $copy -eq '复制诊断信息'
) ($l + "menu selected=$selected, settings hwnd=$settingsHwnd, settings foreground=$front, About button=$copy")

# Alt+F4 must go to the About window, never to a menu that failed to close.
$l = @(
    if ($copy -eq '复制诊断信息' -and [VuNative]::GetForegroundWindow() -eq $settingsHwnd) {
        Key 0x73 @(0x12)
        Wait-SettingsLog 'settings hidden'
    } else { 'Alt+F4 skipped: About was not confirmed in the foreground' }
)
$visible = [VuNative]::IsWindowVisible($settingsHwnd)
$closed = (Any $l 'settings hidden') -and -not $visible
Add-Result 'M3c 关闭关于所在的设置窗口' $closed ($l + "settings visible=$visible, foreground=$([VuNative]::GetForegroundWindow())")

$l = @(if ($closed) { Select-TraySettings 'M3d' } else { 'Reopen skipped: Settings was not confirmed closed' })
$selected = Any $l 'menu: .*command=3$'
$front = $settingsHwnd -ne [IntPtr]::Zero -and [VuNative]::GetForegroundWindow() -eq $settingsHwnd
Add-Result 'M3d 关掉关于后重开「设置」：显示通用' (
    $selected -and $front -and (Any $l 'settings opened page=general') -and (Any $l 'settings shown foreground=True')
) ($l + "menu selected=$selected, settings foreground=$front")
if ($front) {
    Key 0x73 @(0x12)
    Wait-SettingsLog 'settings hidden' | Out-Null
}

# K: keyboard open. Win+B moves focus into the notification area, but which icon gets it
# varies, so the test plays Explorer's part: it passes the foreground right on and posts
# NIN_KEYSELECT, the message documented for the keyboard. It says nothing about what this
# Windows sends for a real Enter; Windows 11 sends K2's messages. Both carry the icon's centre, as measured
# there for the keyboard, read again right before each: the icon may have moved, and K2 is judged by it.
Focus-Form
$ic = Wait-IconCenter 5000
if ($ic) { $ix = $ic[0]; $iy = $ic[1] }
$trayHost = Find-Window 'VibeUsage.Native.TrayHost'
$appPid = (Get-Process -Name 'vibe-usage-app' | Select-Object -First 1).Id
[VuNative]::AllowSetForegroundWindow([uint32]$appPid) | Out-Null
$wp = [IntPtr](($iy -shl 16) -bor ($ix -band 0xFFFF))
$lp = [IntPtr]((1 -shl 16) -bor 0x401)
[VuNative]::PostMessageW($trayHost, 0x8001, $wp, $lp) | Out-Null
Pump 1500
$l = New-LogLines
Add-Result 'K 键盘选中托盘图标回车：面板拿到键盘，焦点框落在第一个控件' ((Any $l 'show source=TrayKeyboard.*activate=True.*isForeground=True') -and (Any $l 'focus \S+ ring=True ok=True')) $l
Check-OpenFocus '10-keyboard-open' 'Claude，Max'
Key 0x09
Pump 300
Key 0x1B
Pump 1000
Check "K' 键盘打开后按 Esc：面板收起" (New-LogLines) 'hide reason=esc'

# K2: Windows 11 sends a click's messages for Enter and Space (#191, measured in the VM): the press, the
# release, NIN_SELECT. Only their place (the icon's centre), the pointer (still on the test window, not suppressed
# by a touch) and the taskbar in front tell it from a click.
Focus-Form
$ic = Wait-IconCenter 5000
if ($ic) { $ix = $ic[0]; $iy = $ic[1] }
$wp = [IntPtr](($iy -shl 16) -bor ($ix -band 0xFFFF))
$taskbar = Find-Window 'Shell_TrayWnd'
[VuNative]::AllowSetForegroundWindow([uint32]$appPid) | Out-Null # now, with the test window in front, and again below
[VuNative]::SetForegroundWindow($taskbar) | Out-Null
Pump 300
$trayFront = [VuNative]::GetForegroundWindow() -eq $taskbar
$allowed = [VuNative]::AllowSetForegroundWindow([uint32]$appPid)
New-LogLines | Out-Null
foreach ($sent in 0x201, 0x202, 0x400) {
    [VuNative]::PostMessageW($trayHost, 0x8001, $wp, [IntPtr]((1 -shl 16) -bor $sent)) | Out-Null
}
Pump 1500
$l = New-LogLines
Add-Result 'K2 回车按 NIN_SELECT 发来、鼠标不在图标上：面板拿到键盘，焦点框落在第一个控件' (
    (Any $l 'tray select keyboard=True message=NIN_SELECT') -and (Any $l 'show source=TrayKeyboard.*activate=True.*isForeground=True') -and
    (Any $l 'focus \S+ ring=True ok=True')) (@("taskbar in front=$trayFront, app allowed the foreground=$allowed") + $l)
Key 0x1B
Pump 1000
Check "K2' 按 Esc：面板收起" (New-LogLines) 'hide reason=esc'

# The header's last button comes two Shift+Tabs before the first 订阅配额 row: 刷新额度 sits between.
foreach ($key in 0x20, 0x0D) {
    Focus-Form
    [VuNative]::AllowSetForegroundWindow([uint32]$appPid) | Out-Null
    [VuNative]::PostMessageW($trayHost, 0x8001, $wp, $lp) | Out-Null
    Pump 1500
    Key 0x09 @(0x10)
    Pump 300
    Key 0x09 @(0x10)
    Pump 300
    Check-OpenFocus "dismiss-key-$key" '收起面板'
    Key $key
    Pump 1000
    Add-Result "键盘激活收起按钮（VK $key），面板隐藏、进程仍在" (
        (Any (New-LogLines) 'hide reason=dismiss-button') -and
        -not [VuNative]::IsWindowVisible($hwnd) -and -not $proc.HasExited)
}

# R: a second start of the exe (Start menu, shortcut, restart after an update),
# launched from the test window so the launcher is the foreground process, as Explorer is.
Focus-Form
Start-App @('--fake-backend', "--test-log-dir=$logDir") | Out-Null
Pump 3500
$l = New-LogLines
Add-Result 'R1 再次启动：交给已运行的实例，面板打开并拿到键盘' ((Any $l 'second start: asked') -and (Any $l 'show source=Relaunch.*activate=True.*isForeground=True')) $l
Key 0x1B
Pump 1000
Check 'R2 再次启动打开后按 Esc：面板收起' (New-LogLines) 'hide reason=esc'
Focus-Form
Start-App @('--fake-backend', "--test-log-dir=$logDir") | Out-Null
Pump 3500
New-LogLines | Out-Null
Click $fx $fy
Pump 1500
Check 'R3 再次启动打开后点回原窗口：面板收起' (New-LogLines) 'hide reason=(deactivated|foreground-changed)'
$late = Start-App @('--fake-backend', "--test-log-dir=$logDir", '--autostart')
$exited = $late.WaitForExit(10000)
Pump 1000
$l = New-LogLines
Add-Result 'R4 带 --autostart 的晚到启动：不弹面板，自己退出' ($exited -and -not (Any $l 'show source=')) $l

# Q: 退出 from the menu closes the backend, then the process ends.
Click $ix $iy -Right; Select-MenuCommand $proc.Id 4 | Out-Null
$exited = $proc.WaitForExit(10000)
Add-Result 'Q 菜单「退出」：关闭后端后进程结束' ($exited -and (Wait-LogLine 'quit: backend closed in' 2000)) (New-LogLines)

# S: a start by the user opens the panel with the keyboard; clicking back to the previous window closes it.
Focus-Form
$proc = Start-App $base
Pump 5000
$l = New-LogLines
Add-Result 'S1 手动启动：面板打开并拿到键盘' (Any $l 'show source=Startup.*activate=True.*isForeground=True') $l
Check-OpenFocus 'startup-open'
Click $fx $fy
Pump 1500
Check 'S2 手动启动后点回原窗口：面板收起' (New-LogLines) 'hide reason=(deactivated|foreground-changed)'

# S3: Windows refuses the foreground when the starter is not in front (here the runner's
# terminal is); clicking back into the window that stayed in front still closes the panel.
$termX = 200; $termY = 150
Click $termX $termY
Pump 800
Stop-App
New-LogLines | Out-Null
$proc = Start-App $base
Pump 5000
$l = New-LogLines
$denied = Any $l 'show source=Startup.*activate=False'
Click $termX $termY
Pump 1500
$l2 = New-LogLines
if ($denied) {
    Add-Result 'S3 启动时没拿到前台：点回留在前面的窗口也收起' (Any $l2 'hide reason=foreground-app-pressed') ($l + $l2)
} else {
    Write-Host 'S3 skipped: the start got the foreground this time'
}
Close-Panel

# S4: the panel shown while another program's window stays in front (here: this script's form, which
# locks the foreground first, so the start's request for it is refused for sure): a click in that
# window closes the panel. S3 depends on Windows refusing on its own, which CI rarely does.
if (-not ('VuForegroundLock' -as [type])) {
    Add-Type -TypeDefinition @"
using System.Runtime.InteropServices;
public static class VuForegroundLock {
    [DllImport("user32.dll")] public static extern bool LockSetForegroundWindow(uint code);
}
"@
}
Stop-App
Focus-Form
New-LogLines | Out-Null
$foregroundLocked = [VuForegroundLock]::LockSetForegroundWindow(1)
$proc = Start-App $base
Pump 5000
$l = New-LogLines
Click $fx $fy
Pump 1500
$l2 = New-LogLines
[VuForegroundLock]::LockSetForegroundWindow(2) | Out-Null
Add-Result 'S4 面板显示时前台留在别的程序窗口：点那个窗口，面板收起' (
    (Any $l 'show source=Startup.*activate=False') -and (Any $l 'another program in front of the panel: watching presses') -and
    (Any $l2 'hide reason=foreground-app-pressed')) (@("foreground locked: $foregroundLocked") + $l + $l2)
Close-Panel

# B4: B3 with a set order. The UI thread is held 150 ms when the tray's click comes (--test-tray-select-delay,
# a busy UI thread), so the press on the form 30 ms after the icon's surely lands before the open begins:
# the form is in front from the start and stays, and only the window under the click as the open began
# (the taskbar) tells it from the tray the user clicked. Each try closes through the open's own check and
# never shows. B5: the control with the same delay, B0's icon alone with the form in front: opens and stays.
# B6: only the pointer leaves the icon during the delay, no click elsewhere: the taskbar is still in front, as for
# a keyboard open (#191), and the press on the icon keeps it a mouse one: opens and stays, without the keyboard.
Stop-App
New-LogLines | Out-Null
if (Test-Path $iconFile) { Remove-Item $iconFile }
$proc = Start-App ($base + @('--autostart', '--test-tray-select-delay=150'))
$ic = Wait-IconCenter 15000
if ($ic) { $ix = $ic[0]; $iy = $ic[1] }
Pump 1500
$early = @()
for ($try = 1; $try -le 3; $try++) {
    Focus-Form
    New-LogLines | Out-Null
    Press-Now $ix $iy
    $gapTimer = [System.Diagnostics.Stopwatch]::StartNew()
    while ($gapTimer.ElapsedMilliseconds -lt 30) { }
    Press-Now $fx $fy
    [System.Windows.Forms.Application]::DoEvents()
    Pump 2500
    $l = New-LogLines
    $up = Panel-Up
    # Closed by the rule for Explorer's tray, not #183's (which never closes this one): the switch or the rule gone shows here.
    $early += [pscustomobject]@{ Try = $try; Pass = ((Any $l 'tray select .*-> Open') -and (Any $l 'hide reason=clicked-away') -and
        -not (Any $l 'show source=TrayMouse') -and -not $up); Lines = $l }
    if ($up) { Click $ix $iy; Pump 1000 }
}
Add-Result 'B4 托盘点击晚到 150 毫秒（界面线程忙）、点托盘后 30 毫秒点别的窗口：三次都在显示前收起' (@($early | Where-Object { -not $_.Pass }).Count -eq 0) (
    @($early | ForEach-Object { "try $($_.Try): $(if ($_.Pass) { 'closed before it showed' } else { 'not closed before it showed' })" }) + @($early | ForEach-Object { $_.Lines }))
Open-Kept 'B5 托盘点击晚到 150 毫秒、别的程序窗口在前台时只点托盘图标：三次都弹出并留住'
# 80 ms: after Explorer has passed the press on, and well before the delayed select looks for the pointer.
$movedOff = @()
for ($try = 1; $try -le 3; $try++) {
    Focus-Form
    New-LogLines | Out-Null
    Press-Now $ix $iy
    $gapTimer = [System.Diagnostics.Stopwatch]::StartNew()
    while ($gapTimer.ElapsedMilliseconds -lt 80) { }
    Move-Cursor $fx $fy
    Pump 2000
    $l = New-LogLines
    $up = Panel-Up
    $panelHwnd = (Read-Numbers $rectFile) | Select-Object -First 1
    $panelInFront = [VuNative]::GetForegroundWindow().ToInt64() -eq $panelHwnd
    $movedOff += [pscustomobject]@{ Try = $try; Up = $up; InFront = $panelInFront; Lines = $l
        Pass = ((Any $l 'tray select keyboard=False message=NIN_SELECT pressedOnIcon=True .*-> Open') -and
            (Any $l 'show source=TrayMouse .*activate=no isForeground=False') -and -not (Any $l 'hide reason=|focus \S+ ring=True') -and
            $up -and -not $panelInFront) }
    if ($up) { Click $ix $iy; Pump 1000 }
}
Focus-Form
New-LogLines | Out-Null
Add-Result 'B6 托盘点击晚到 150 毫秒、点托盘后只把鼠标移开：三次都按鼠标打开，面板弹出并留住，不拿键盘' (@($movedOff | Where-Object { -not $_.Pass }).Count -eq 0) (
    @($movedOff | ForEach-Object { "try $($_.Try): pass=$($_.Pass) shown=$($_.Up) panel in front=$($_.InFront)" }) + @($movedOff | ForEach-Object { $_.Lines }))

# B7: the UI thread is busy before the click comes, so the press as well as the select is handled after the pointer
# has left (4 of 25 quick clicks in the VM, 2026-12-23). B6's delay sits in the select, after the press has seen the
# pointer on the icon, so this needs its own (--test-tray-press-delay). The clicks land a few pixels off the icon's
# centre: left, right, below, by more than counts as the centre (OpenPolicy.CentreTolerancePx: 1 px at 100 %, 2 at
# 150 %, the scales this runs at, and 3 up to 300 %), also when Explorer reports a click 1 px up or left of the
# pointer, as in the VM. The log must show everything else as for the keyboard, so that only the click's place keeps
# it a mouse one.
Stop-App
New-LogLines | Out-Null
if (Test-Path $iconFile) { Remove-Item $iconFile }
$proc = Start-App ($base + @('--autostart', '--test-tray-press-delay=150'))
$ic = Wait-IconCenter 15000
if ($ic) { $ix = $ic[0]; $iy = $ic[1] }
Pump 1500
$besideCentre = @()
foreach ($beside in @(-5, 0), @(5, 0), @(0, 7)) {
    Focus-Form
    New-LogLines | Out-Null
    Press-Now ($ix + $beside[0]) ($iy + $beside[1])
    $gapTimer = [System.Diagnostics.Stopwatch]::StartNew()
    while ($gapTimer.ElapsedMilliseconds -lt 30) { }
    Move-Cursor $fx $fy
    Pump 2000
    $l = New-LogLines
    $up = Panel-Up
    $panelHwnd = (Read-Numbers $rectFile) | Select-Object -First 1
    $panelInFront = [VuNative]::GetForegroundWindow().ToInt64() -eq $panelHwnd
    $besideCentre += [pscustomobject]@{ Click = "$($beside -join ',')"; Up = $up; InFront = $panelInFront; Lines = $l
        Pass = ((Any $l 'tray press visible=False cursorOnIcon=False') -and
            (Any $l ('tray select keyboard=False message=NIN_SELECT pressedOnIcon=False cursorOnIcon=False anchorAtCentre=False ' +
                'cursorSuppressed=False fg=Shell_TrayWnd .*-> Open')) -and
            (Any $l 'show source=TrayMouse .*activate=no isForeground=False') -and -not (Any $l 'hide reason=|focus \S+ ring=True') -and
            $up -and -not $panelInFront) }
    if ($up) { Click $ix $iy; Pump 1000 }
}
Focus-Form
New-LogLines | Out-Null
Add-Result 'B7 托盘点击的按下和选中都晚到 150 毫秒、点在图标上偏离中心几像素后只把鼠标移开：三次都按鼠标打开，面板弹出并留住，不拿键盘' (@($besideCentre | Where-Object { -not $_.Pass }).Count -eq 0) (
    @($besideCentre | ForEach-Object { "click at centre + ($($_.Click)): pass=$($_.Pass) shown=$($_.Up) panel in front=$($_.InFront)" }) + @($besideCentre | ForEach-Object { $_.Lines }))

# P2: the footer's power button quits.
$ic = Wait-IconCenter 5000
if ($ic) { $ix = $ic[0]; $iy = $ic[1] }
Click $ix $iy
Pump 1500
$pr = Get-PanelRect
New-LogLines | Out-Null
Click ($pr[0] + $pr[2] - [int](34 * $s)) ($pr[1] + $pr[3] - [int](19 * $s))
$exited = $proc.WaitForExit(10000)
$l = New-LogLines
Add-Result 'P2 底栏电源键：后端关闭前窗口已隐藏，随后进程退出' ($exited -and
    (Any $l 'click quit') -and (Any $l 'quit: panel visible before backend close=False') -and
    (Any $l 'quit: backend closed in')) $l

# A classic filter's options belong only to the current open of the panel.
function Read-ClassicButtons([string]$File) {
    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File "$PSScriptRoot/ui-elements.ps1" -ProcessId $proc.Id -OutFile $File
    if ($LASTEXITCODE -ne 0) { throw "Could not read classic panel controls into $File" }
    $buttons = @(Get-Content $File -Encoding utf8 | Where-Object { $_.StartsWith("Button`t") } | ForEach-Object { $_.Split("`t")[1] })
    Write-Host "classic filter UIA $File, buttons=$($buttons.Count) Laptop=$($buttons -contains 'Laptop')"
    return $buttons
}
$classicStep = '经典终端筛选：打开列表后点窗外收起，再点托盘打开，旧选项已消失'
try {
    Stop-App
    if (Test-Path $rectFile) { Remove-Item $rectFile }
    # Reproduce the empty read between the icon timer's truncate and write.
    [IO.File]::WriteAllText($iconFile, '')
    Add-Result '托盘坐标文件尚未写入时，图标位置待重试' ($null -eq (Get-IconCenter))
    Focus-Form
    $proc = Start-App ($base + @('--test-demo=classic'))
    $deadline = [DateTime]::UtcNow.AddSeconds(8)
    do { Pump 100; $panel = Read-Numbers $rectFile } until ($panel.Count -eq 5 -or [DateTime]::UtcNow -ge $deadline)
    Write-Host "classic filter pid=$($proc.Id) $rectFile=[$panel] outside=($fx,$fy)"
    if ($panel.Count -ne 5) { throw "Missing classic panel rectangle in $rectFile" }
    $panelHandle = [IntPtr]$panel[0]

    $elements = Join-Path $OutDir "$Tag-classic-filter.txt"
    Read-ClassicButtons $elements | Out-Null
    $filter = Get-ButtonRect $elements '终端 全部'
    $filterX = [int]($filter[0] + $filter[2] / 2)
    $filterY = [int]($filter[1] + $filter[3] / 2)
    Write-Host "classic filter button=[$filter] click=($filterX,$filterY)"
    Click $filterX $filterY
    Pump 700
    $open = Read-ClassicButtons (Join-Path $OutDir "$Tag-classic-filter-open.txt")
    if ($open -notcontains 'Laptop') { throw 'Laptop missing after clicking the terminal filter' }

    Click $fx $fy
    Pump 1200
    if ([VuNative]::IsWindowVisible($panelHandle)) { throw "Classic panel $panelHandle still visible after clicking ($fx,$fy)" }
    $ic = Wait-IconCenter
    Write-Host "classic filter panel hidden, tray center=[$ic] from $iconFile"
    if (-not $ic) { throw "Timed out waiting for tray icon coordinates in $iconFile" }
    Click $ic[0] $ic[1]
    Pump 1500
    $reopenedElements = Join-Path $OutDir "$Tag-classic-filter-reopened.txt"
    $reopened = Read-ClassicButtons $reopenedElements
    if ($reopened -notcontains '终端 全部') { throw 'Terminal filter missing after reopening the panel' }
    if ($reopened -contains 'Laptop') { throw 'Terminal options still open after reopening the panel' }
    Add-Result $classicStep $true

    $classicStep = '经典灰色 ZCode 标签：直达订阅配额'
    $gray = Get-ButtonRect $reopenedElements 'ZCode · 未启用'
    New-LogLines | Out-Null
    Click ($gray[0] + $gray[2] / 2) ($gray[1] + $gray[3] / 2)
    Pump 1500
    $l = New-LogLines
    Add-Result $classicStep ((Any $l 'settings opened page=quotas') -and (Any $l 'settings shown foreground=True')) $l
} catch {
    Add-Result $classicStep $false (@($_.Exception.Message, $_.InvocationInfo.PositionMessage, $_.ScriptStackTrace) + @(New-LogLines))
}

# DC for the classic panel: it shares the tray window, so a double-click leaves it open too.
$ic = Wait-IconCenter 5000
if ($ic) {
    Focus-Form
    Pump 800
    New-LogLines | Out-Null
    Double-Click $ic[0] $ic[1]
    Pump 1500
    $up = Panel-Up
    $l = New-LogLines
    $shows = Count $l 'show source=TrayMouse'; $hides = Count $l 'hide reason='
    Add-Result "DC 经典面板关着时双击图标：打开并停留（最后开着=$up，开 $shows 次 / 关 $hides 次）" (
        $up -and $shows -eq 1 -and $hides -eq 0) (Tray-Lines $l)
    Save-Screen (Join-Path $OutDir "$Tag-classic-dblclick-open.png")
} else {
    Add-Result 'DC 经典面板双击图标（拿不到托盘图标位置）' $false (New-LogLines)
}

# SU: the icon is up before the panel can open (#225): the start waits for the backend, held back here
# (--test-start-delay; the real one takes a second or two at sign-in). What the icon is asked meanwhile is
# noted, and the panel opens for it once when it is ready: SU1 at sign-in, SU2 when the start opens the panel
# itself anyway. SU3: not over a window the user went to since. SU4: 「退出」 in the right-click menu works already.
# Start-HeldBack starts the app so, the test window in front, and returns the icon's place, or $null.
function Start-HeldBack([string[]]$Extra) {
    Stop-App
    if (Test-Path $iconFile) { Remove-Item $iconFile }
    Focus-Form
    New-LogLines | Out-Null
    $script:proc = Start-App ($base + @('--test-start-delay=8000') + $Extra)
    if (-not (Wait-IconCenter 7000)) { return $null }
    Pump 700 # Explorer may still be making room for it: the rectangle once more
    return Wait-IconCenter 2000
}
foreach ($case in @(
        @{ Step = 'SU1 开机自启、后端还没准备好时点两下托盘图标：准备好后面板弹出一次并停留'; Extra = @('--autostart'); Source = 'TrayMouse' },
        @{ Step = 'SU2 手动启动、后端还没准备好时点两下托盘图标：面板只弹出一次并停留'; Extra = @(); Source = 'Startup' })) {
    $ic = Start-HeldBack $case.Extra
    if (-not $ic) { Add-Result "$($case.Step)（拿不到托盘图标位置）" $false (New-LogLines); continue }
    Click $ic[0] $ic[1]
    Pump 1000 # two clicks, not a double-click
    Click $ic[0] $ic[1]
    $l = @(Read-LogUntil { param($l) (Any $l 'show source=') -or (Any $l 'early open dropped') } 20000)
    Pump 1500
    $l += @(New-LogLines)
    $up = Panel-Up
    $notes = Count $l 'early open noted during the start: source=TrayMouse'; $shows = Count $l 'show source='; $hides = Count $l 'hide reason='
    Add-Result "$($case.Step)（记下 $notes 次，开 $shows 次 / 关 $hides 次，最后开着=$up）" (
        $notes -ge 2 -and $shows -eq 1 -and (Any $l "show source=$($case.Source)") -and $hides -eq 0 -and $up) $l
    Save-Screen (Join-Path $OutDir "$Tag-early-click-$($case.Source).png")
}
$ic = Start-HeldBack @('--autostart')
if ($ic) {
    Click $ic[0] $ic[1]
    Pump 500
    Click $fx $fy
    $l = @(Read-LogUntil { param($l) (Any $l 'show source=') -or (Any $l 'early open dropped') } 20000)
    Pump 1000
    $l += @(New-LogLines)
    $up = Panel-Up
    Add-Result "SU3 后端还没准备好时点托盘图标、再点别的窗口：准备好后面板不弹出（最后开着=$up）" (
        (Any $l 'early open noted during the start: source=TrayMouse') -and (Any $l 'early open dropped, (clicked-away|foreground-changed)') -and
        -not (Any $l 'show source=') -and -not $up) $l
} else { Add-Result 'SU3 点托盘图标、再点别的窗口（拿不到托盘图标位置）' $false (New-LogLines) }
$ic = Start-HeldBack @('--autostart')
if ($ic) {
    Click $ic[0] $ic[1] -Right
    $picked = Select-MenuCommand $proc.Id 4
    $exited = $proc.WaitForExit(10000)
    $l = @(Read-LogUntil { param($l) Any $l 'quit: backend closed in' } 2000)
    Add-Result 'SU4 后端还没准备好时右键菜单「退出」：进程结束，不等面板' (
        $picked -and $exited -and (Any $l 'quit: backend closed in') -and -not (Any $l 'warm-up done')) $l
} else { Add-Result 'SU4 右键菜单「退出」（拿不到托盘图标位置）' $false (New-LogLines) }

# ES: shutdown or sign-out: the app closes the backend and leaves in time.
Stop-App
$proc = Start-App ($base + @('--autostart'))
Pump 5000
New-LogLines | Out-Null
$trayHost = Find-Window 'VibeUsage.Native.TrayHost'
$r = [IntPtr]::Zero
$q = [VuNative]::SendMessageTimeoutW($trayHost, 0x11, [IntPtr]::Zero, [IntPtr]::Zero, 2, 5000, [ref]$r)
Write-Host "tray host $trayHost; WM_QUERYENDSESSION sent=$q answer=$r"
$e = [VuNative]::SendMessageTimeoutW($trayHost, 0x16, [IntPtr]1, [IntPtr]::Zero, 2, 5000, [ref]$r)
Write-Host "WM_ENDSESSION sent=$e"
$exited = $proc.WaitForExit(8000)
Add-Result 'ES 关机或注销：关闭后端后及时退出' ($exited -and (Wait-LogLine 'session ending: backend closed=True' 2000)) (New-LogLines)

# EX: Explorer restarts: the icon comes back.
$proc = Start-App ($base + @('--autostart'))
Pump 5000
New-LogLines | Out-Null
Stop-Process -Name explorer -Force -ErrorAction SilentlyContinue
Pump 8000
if (-not (Get-Process explorer -ErrorAction SilentlyContinue)) { Start-Process explorer.exe; Pump 8000 }
$ok = Wait-LogLine 'TaskbarCreated' 15000
Pump 1500
$l = New-LogLines
Add-Result 'EX Explorer 重启后托盘图标自动回来' ($ok -and (Any $l 'tray: added')) $l
$ic = Wait-IconCenter 10000
if ($ic) {
    Click $ic[0] $ic[1]
    Pump 1500
    $l = New-LogLines
    Add-Result "EX' Explorer 重启后点图标：面板打开并保持开着" ((Any $l 'show source=TrayMouse') -and -not (Any $l 'hide reason=')) $l
    Click $ic[0] $ic[1]
    Pump 1500
    $l = New-LogLines
    Add-Result "EX'' Explorer 重启后再点图标：面板收起并保持关着" ((Any $l 'hide reason=') -and -not (Any $l 'show source=')) $l
} else {
    Add-Result "EX' Explorer 重启后点图标（图标位置拿不到）" $false
    Add-Result "EX'' Explorer 重启后再点图标（图标位置拿不到）" $false
}

Stop-App
# Starts the motion fixture on the 6x clock, opens and closes it once and
# returns the settled reference: the panel handle and the card's rect.
function Start-MotionFixture([string[]]$Extra) {
    Remove-Item $rectFile, $iconFile -ErrorAction SilentlyContinue
    $script:proc = Start-App ($base + @('--autostart', '--test-slow-panel-motion') + $Extra)
    $script:ic = Wait-IconCenter
    if (-not $script:ic) { throw 'Missing tray icon for the motion capture' }
    Click $script:ic[0] $script:ic[1]
    $deadline = [DateTime]::UtcNow.AddSeconds(8)
    do { Pump 100; $n = Read-Numbers $rectFile } until ($n -or [DateTime]::UtcNow -gt $deadline)
    if (-not $n) { throw 'The motion fixture did not open' }
    # Let the first fake usage reply and the 6 x 220 ms open finish before
    # taking the reference geometry used by subsequent opens.
    Pump 1600
    $n = Read-Numbers $rectFile
    $panelHandle = [IntPtr]$n[0]
    Click $script:ic[0] $script:ic[1]
    $deadline = [DateTime]::UtcNow.AddSeconds(5)
    while ([VuNative]::IsWindowVisible($panelHandle) -and [DateTime]::UtcNow -lt $deadline) { Pump 50 }
    if ([VuNative]::IsWindowVisible($panelHandle)) { throw 'The motion fixture did not close' }
    return $n
}
try {
    Set-RunnerTheme -Light
    $n = Start-MotionFixture @()
    . "$PSScriptRoot/panel-motion.ps1" -Rect $n[1..4] -PanelHandle ([IntPtr]$n[0]) -Scale $s -IconX $ic[0] -IconY $ic[1] -Prefix (Join-Path $OutDir "$Tag-motion")
    # 「› 其余 5 个」 needs five or more subscriptions: scene 04 has eight.
    Stop-App
    $n = Start-MotionFixture @('--test-demo=04')
    . "$PSScriptRoot/panel-motion.ps1" -Rect $n[1..4] -PanelHandle ([IntPtr]$n[0]) -Scale $s -IconX $ic[0] -IconY $ic[1] -Prefix (Join-Path $OutDir "$Tag-fold-motion") `
        -Steps @('show', 'fold-expand', 'fold-collapse', 'snap-fold-expand', 'snap-fold-collapse') -SkipGutter
    # The same panel with at most 64 DIP left above it, less than the box's 184 DIP (a 1080p
    # laptop at 150 % has about 60 already): the screen starts lower for the app where needed.
    $usable = [System.Windows.Forms.Screen]::PrimaryScreen.WorkingArea.Top
    $room = [int][Math]::Floor(($n[2] - $usable) / $s) - 8
    $screenTop = [Math]::Max(0, $room - 64)
    Stop-App
    if ($room -ge 24) {
        $n = Start-MotionFixture @('--test-demo=04', "--test-screen-top=$screenTop")
        . "$PSScriptRoot/panel-motion.ps1" -Rect $n[1..4] -PanelHandle ([IntPtr]$n[0]) -Scale $s -IconX $ic[0] -IconY $ic[1] -Prefix (Join-Path $OutDir "$Tag-fold-limited") `
            -Steps @('show', 'fold-limited') -SkipGutter -ScreenTopDip $screenTop
    } else {
        Add-Result "其余 上方空间不够时（面板上方只剩 $room DIP，看不出顶边先跟着长）" $false
    }
} finally {
    Stop-App
    Set-DarkTheme
}
$form.Close()
Write-Summary (Join-Path $OutDir "tray-results-$Tag.json")
Write-Host '----- shell.log -----'
if (Test-Path $log) { Get-Content $log -Encoding utf8 | ForEach-Object { Write-Host $_ } }
if ($script:Results | Where-Object { -not $_.Pass }) { exit 1 }
