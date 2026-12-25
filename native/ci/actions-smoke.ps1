# Exercise the panel's device link and update buttons through UI Automation, the classic panel's sign-in included.
# Scene numbers match PanelSnapshotTests.swift. The backend is entirely in memory.
param([string]$AppDir, [string]$OutDir, [string]$Tag)
. "$PSScriptRoot/common.ps1"
$script:Exe = Join-Path $AppDir 'vibe-usage-app.exe'
$shots = Join-Path $OutDir "actions-$Tag"
$logDir = Join-Path $shots 'logs'
New-Item -ItemType Directory -Force -Path $logDir | Out-Null
$rect = Join-Path $shots 'panel.rect'
$elements = Join-Path $shots 'uia.txt'
Use-Log (Join-Path $logDir 'shell.log')

function Open-Scene([string]$Scene, [string[]]$Extra = @()) {
    Stop-App
    Remove-Item $rect -ErrorAction SilentlyContinue
    $p = Start-App (@("--test-demo=$Scene", '--test-pin', "--test-log-dir=$logDir", "--test-rect-file=$rect") + $Extra)
    $end = [DateTime]::UtcNow.AddSeconds(20)
    while (-not (Test-Path $rect) -and [DateTime]::UtcNow -lt $end) { Pump 200 }
    if (-not (Test-Path $rect)) { throw "$Scene did not open" }
    Pump 700
    return $p
}
# Waits until the lines written after the last New-LogLines match every pattern; returns them, or null.
function Wait-NewLogLines([string[]]$Patterns, [int]$TimeoutMs = 5000) {
    $lines = @()
    $end = [DateTime]::UtcNow.AddMilliseconds($TimeoutMs)
    do {
        $lines += @(New-LogLines)
        if (@($Patterns | Where-Object { -not (Any $lines $_) }).Count -eq 0) { return $lines }
        Pump 100
    } while ([DateTime]::UtcNow -lt $end)
    $lines | ForEach-Object { Write-Host "  log: $_" }
    return $null
}
function Press([string]$Name) {
    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File "$PSScriptRoot/uia-invoke.ps1" -ProcessId $proc.Id -WindowName 'Vibe Usage' -Name $Name
    if ($LASTEXITCODE -ne 0) { throw "Cannot invoke $Name" }
    Pump 350
}
function Expect-Panel([string]$Scene, [string[]]$Names, [string[]]$Absent = @(), [string]$Disabled = '') {
    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File "$PSScriptRoot/ui-elements.ps1" -ProcessId $proc.Id -OutFile $elements
    if ($LASTEXITCODE -ne 0) { throw 'Could not read panel controls' }
    $rows = @(Get-Content $elements -Encoding utf8 | ForEach-Object {
        $f = $_.Split([char]9)
        [pscustomobject]@{ Name = $f[1]; Type = $f[0]; Enabled = $f[6] }
    })
    foreach ($name in $Names) { if ($rows.Name -notcontains $name) { throw "$Scene missing $name" } }
    foreach ($name in $Absent) { if ($rows.Name -contains $name) { throw "$Scene still shows $name" } }
    if ($Disabled -and -not ($rows | Where-Object { $_.Name -eq $Disabled -and $_.Type -eq 'Button' -and $_.Enabled -eq 'False' })) {
        throw "$Scene did not disable $Disabled"
    }
    $n = Read-Numbers $rect
    if (-not $n -or -not (Save-Window $n[0] $n[1..4] (Join-Path $shots "$Scene.png"))) { throw "Cannot capture $Scene" }
    Write-Host "PASS $Scene"
}

# The classic panel signed out (Mac ClassicPanelSizing, vibe-usage-app#304): at every step of 136j's
# sign-in it is as tall as its content and footer (the footer stays signed out on Windows: 「更新数据」
# refreshes the quotas), and the edge against the taskbar stays; the link makes it the 620 DIP dashboard,
# and after a reset in Settings the next open is signed out again. Getting shorter while it shows (取消
# taking the code away) is followed as growing is, and a success straight from the code goes to 620 in one
# step (136j-land). Problems are gathered and reported at the end, so every step leaves its picture and its
# controls (classic-*.png, classic-*.uia.txt).
$classicProblems = New-Object System.Collections.Generic.List[string]
$screen = [System.Windows.Forms.Screen]::PrimaryScreen
# Where the taskbar is: the side where the work area is smaller than the screen (PanelPlacement.EdgeOf).
$taskbarEdge = $null
$workArea = $screen.WorkingArea; $bounds = $screen.Bounds
if ($workArea.Bottom -lt $bounds.Bottom) { $taskbarEdge = 'bottom' }
elseif ($workArea.Top -gt $bounds.Top) { $taskbarEdge = 'top' }
elseif ($workArea.Left -gt $bounds.Left) { $taskbarEdge = 'left' }
elseif ($workArea.Right -lt $bounds.Right) { $taskbarEdge = 'right' }
$script:classicSide = $null
# The panel's edge against the taskbar (rect file: hwnd, x, y, width, height).
function Get-TaskbarSide([long[]]$n) {
    switch ($taskbarEdge) { 'bottom' { $n[2] + $n[4] } 'top' { $n[2] } 'left' { $n[1] } 'right' { $n[1] + $n[3] } default { $null } }
}
# The panel follows a new height on the dispatcher's next turn: the rectangle once two reads agree.
function Wait-SettledRect([int]$TimeoutMs = 4000) {
    $end = [DateTime]::UtcNow.AddMilliseconds($TimeoutMs)
    $last = $null
    do {
        Pump 250
        $n = Read-Numbers $rect
        if ($n -and $last -and ($n -join ',') -eq ($last -join ',')) { return $n }
        $last = $n
    } while ([DateTime]::UtcNow -lt $end)
    return $last
}
# -SameHeightAs: the panel is that tall again (the idle height, after 取消 or a reset); -TallerThan: it is
# taller than that (waiting, the code, a failure). Every control in -Names lies wholly inside the panel.
function Classic-Step([string]$Scene, [string[]]$Names, [bool]$Linked, [long]$SameHeightAs = 0, [long]$TallerThan = 0) {
    $n = Wait-SettledRect
    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File "$PSScriptRoot/ui-elements.ps1" -ProcessId $proc.Id -OutFile $elements
    if ($LASTEXITCODE -ne 0) { throw 'Could not read panel controls' }
    Copy-Item $elements (Join-Path $shots "$Scene.uia.txt")
    $rows = @(Get-Content $elements -Encoding utf8 | ForEach-Object {
        $f = $_.Split([char]9)
        [pscustomobject]@{ Type = $f[0]; Name = $f[1]; X = [int]$f[2]; Y = [int]$f[3]; W = [int]$f[4]; H = [int]$f[5] }
    })
    foreach ($name in $Names) { if ($rows.Name -notcontains $name) { throw "$Scene missing $name" } }
    if ($Linked -and $rows.Name -contains '登录并链接数据') { throw "$Scene is still signed out" }
    if (-not $n -or -not (Save-Window $n[0] $n[1..4] (Join-Path $shots "$Scene.png"))) { throw "Cannot capture $Scene" }
    $s = $n[3] / 520.0
    $work = $screen.WorkingArea
    # FlyoutController: 620 DIP, at most the work area less 8 DIP and the 6 DIP gap to the taskbar.
    $dashboard = [math]::Min([math]::Ceiling(620 * $s), $work.Height - [math]::Round(8 * $s) - [math]::Round(6 * $s))
    $left = $n[1]; $top = $n[2]; $right = $n[1] + $n[3]; $bottom = $n[2] + $n[4]
    $inside = New-Object System.Collections.Generic.List[object]
    foreach ($name in $Names) { $inside.Add(($rows | Where-Object { $_.Name -eq $name } | Select-Object -First 1)) }
    # The footer, each part by its name: the buttons 更新数据 and 关闭 and, signed out, 本地配额可直接使用.
    $footer = @()
    foreach ($name in @('更新数据', '关闭')) {
        $button = $rows | Where-Object { $_.Type -eq 'Button' -and $_.Name -eq $name } | Select-Object -First 1
        if ($button) { $footer += $button; $inside.Add($button) } else { $classicProblems.Add("${Scene}: the footer's $name button is missing") }
    }
    if (-not $Linked) {
        $localText = $rows | Where-Object { $_.Name -eq '本地配额可直接使用' } | Select-Object -First 1
        if ($localText) { $inside.Add($localText) } else { $classicProblems.Add("${Scene}: the footer's 本地配额可直接使用 is missing") }
    }
    foreach ($e in $inside) {
        if ($e.X -lt $left -or $e.Y -lt $top -or $e.X + $e.W -gt $right + 1 -or $e.Y + $e.H -gt $bottom + 1) {
            $classicProblems.Add("${Scene}: $($e.Name) ($($e.X),$($e.Y) $($e.W)x$($e.H)) is not wholly inside the panel ($left,$top - $right,$bottom)")
        }
    }
    # The empty band between the last control above the footer and the footer's buttons.
    $footerTop = if ($footer.Count) { ($footer | Measure-Object -Property Y -Minimum).Minimum } else { $bottom }
    $last = ($rows | Where-Object { $_.Type -in @('Button', 'Text') -and $_.Y -ge $top -and $_.Y + $_.H -le $footerTop } |
        ForEach-Object { $_.Y + $_.H } | Measure-Object -Maximum).Maximum
    $gap = $footerTop - $last
    $side = Get-TaskbarSide $n
    Write-Host "classic $Scene : rect $($n[1..4] -join ','), taskbar $taskbarEdge at $side, $gap px between the last control and the footer, dashboard $dashboard px, footer buttons $($footer.Count)"
    if ($null -eq $script:classicSide) { $script:classicSide = $side }
    elseif ($side -ne $script:classicSide) { $classicProblems.Add("${Scene}: the edge against the taskbar ($taskbarEdge) moved from $($script:classicSide) to $side") }
    if ($Linked) {
        if ($n[4] -ne $dashboard) { $classicProblems.Add("${Scene}: linked, the panel is $($n[4]) px, not the dashboard's $dashboard") }
    } else {
        if ($n[4] -ge $dashboard) { $classicProblems.Add("${Scene}: signed out, the panel is $($n[4]) px, as tall as the dashboard ($dashboard)") }
        # Under the sign-in box: its 12 DIP padding and border, the cards' 16 DIP, the footer's rule and 8 DIP: about 38 DIP.
        # Much more is empty panel; much less, the footer measured short and the content cut under it.
        if ($gap -gt [math]::Ceiling(56 * $s)) { $classicProblems.Add("${Scene}: signed out, $gap px of empty panel above the footer") }
        if ($gap -lt [math]::Floor(30 * $s)) { $classicProblems.Add("${Scene}: signed out, only $gap px above the footer (about 38 DIP expected): the content may be cut") }
        if ($SameHeightAs -gt 0 -and $n[4] -ne $SameHeightAs) { $classicProblems.Add("${Scene}: signed out, the panel is $($n[4]) px, not the idle $SameHeightAs") }
        if ($TallerThan -gt 0 -and $n[4] -le $TallerThan) { $classicProblems.Add("${Scene}: signed out, the panel is $($n[4]) px, not taller than $TallerThan") }
    }
    return [long]$n[4]
}
function Invoke-Settings([string]$Name) {
    $end = [DateTime]::UtcNow.AddSeconds(8)
    do {
        $out = & powershell.exe -NoProfile -ExecutionPolicy Bypass -File "$PSScriptRoot/uia-invoke.ps1" -ProcessId $proc.Id -WindowName 'Vibe Usage 设置' -Name $Name 2>&1
        if ($LASTEXITCODE -eq 0) { Write-Host "settings $Name -> $out"; Pump 700; return }
        Pump 300
    } while ([DateTime]::UtcNow -lt $end)
    throw "Cannot invoke $Name in Settings ($out)"
}
try {
    $proc = Open-Scene '136j'
    Expect-Panel '136j' @('订阅配额', '近期消耗', '登录后可以看用量', '登录并链接数据', '退出 Vibe Usage') @('详情', '筛选', '更新数据')
    Press '登录并链接数据'
    Expect-Panel '136k-asking' @('等待浏览器确认…', '浏览器里显示的验证码和下面一样，再点确认。', '取消，重新开始')
    Press '取消，重新开始'
    Press '登录并链接数据'
    # Starting the second attempt releases the first attempt's old reply.
    Expect-Panel '136k' @('验证码 WDJB-MJHT', '取消，重新开始') @('验证码 OLD-CODE')
    Key 0x1B
    if (-not (Wait-LogLine 'hide reason=esc')) { throw 'Esc did not hide the panel' }
    Start-App @('--fake-backend', "--test-log-dir=$logDir") | Out-Null
    if (-not (Wait-LogLine 'show source=Relaunch')) { throw 'Second launch did not reopen the panel' }
    Pump 500
    Expect-Panel '136k-reopened' @('验证码 WDJB-MJHT', '取消，重新开始')
    Press '取消，重新开始'
    Press '登录并链接数据'
    Expect-Panel '136l' @('登录没成功', '验证码已过期，请重新登录。', '重新登录')
    Press '重新登录'
    Expect-Panel 'linked' @('详情', '筛选', '更新数据', '退出 Vibe Usage') @('重新登录')

    # Approved, but the login file cannot be written here: the file and the system's reason.
    $notSaved = '没能写入 C:\Users\demo\.vibe-usage\config.json：另一个程序正在使用此文件，进程无法访问。 (os error 32)'
    Move-Cursor 0 0
    $proc = Open-Scene 'win-link-not-saved'
    Press '登录并链接数据'
    Expect-Panel 'win-link-not-saved' @('登录没成功', $notSaved, '重新登录')

    # The same sign-in on the classic panel (the demo's four starts: no code yet, the code, expired, linked).
    Move-Cursor 0 0
    New-LogLines | Out-Null
    $proc = Open-Scene '136j' @('--test-style=classic')
    $opened = @(New-LogLines)
    $idle = @(Classic-Step 'classic-signed-out' @('登录并链接数据') $false)[-1]
    # The keyboard: a start activates the panel and puts it on 详情 (FocusFirst), as before; Tab from there
    # reaches 登录并链接数据. (#191, Enter on the tray icon not activating the panel on some systems, is about
    # the open, not the panel, and stays as it is.)
    if (-not (Any $opened 'focus web ring=False ok=True')) {
        $opened | Where-Object { $_ -match 'show source|focus ' } | ForEach-Object { Write-Host "  log: $_" }
        $classicProblems.Add('classic-signed-out: the start did not put the keyboard on 详情')
    }
    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File "$PSScriptRoot/uia-invoke.ps1" -ProcessId $proc.Id -WindowName 'Vibe Usage' -Name '详情' -Focus | Out-Null
    Pump 400
    $trail = @()
    $onLink = $false
    for ($tab = 1; $tab -le 20 -and -not $onLink; $tab++) {
        Key 0x09
        Pump 300
        & powershell.exe -NoProfile -ExecutionPolicy Bypass -File "$PSScriptRoot/ui-elements.ps1" -ProcessId $proc.Id -OutFile $elements
        $focused = @(Get-Content $elements -Encoding utf8 | Where-Object { $_.Split([char]9)[10] -eq 'True' } | ForEach-Object { $_.Split([char]9)[1] })
        $trail += ($focused -join '/')
        $onLink = $focused -contains '登录并链接数据'
    }
    Write-Host "classic signed out, Tab from 详情: $($trail -join ' → ')"
    if (-not $onLink) { $classicProblems.Add("classic-signed-out: Tab from 详情 did not reach 登录并链接数据 ($($trail -join ' → '))") }
    # 「更新数据」 signed out: the quotas read once and no usage sync, nothing being linked (ClassicFooter). The
    # demo's quota read takes 2.5 s; the next step starts after it.
    New-LogLines | Out-Null
    Press '更新数据'
    Pump 3000
    $updated = @(New-LogLines)
    $quotaReads = Count $updated 'quota refresh requested scope=all'
    $syncs = Count $updated 'sync requested'
    $ignored = Count $updated '(quota refresh|update data) ignored'
    Write-Host "classic signed out, 更新数据: $quotaReads quota refresh, $syncs sync, $ignored ignored"
    if ($quotaReads -ne 1 -or $syncs -ne 0 -or $ignored -ne 0) {
        $updated | ForEach-Object { Write-Host "  log: $_" }
        $classicProblems.Add("classic-signed-out: 更新数据 asked $quotaReads quota refresh(es) and $syncs sync(s), $ignored ignored (1 and 0, 0 ignored expected)")
    }
    Press '登录并链接数据'
    $waiting = @(Classic-Step 'classic-waiting' @('等待浏览器确认…', '取消，重新开始') $false -TallerThan $idle)[-1]
    Press '取消，重新开始'
    Press '登录并链接数据'
    $code = @(Classic-Step 'classic-code' @('请确认浏览器中显示的验证码与下方一致', 'WDJB-MJHT', '取消，重新开始') $false -TallerThan $idle)[-1]
    # Shorter while it shows: 取消 takes the code away, back to the idle height.
    Press '取消，重新开始'
    Classic-Step 'classic-cancelled' @('登录并链接数据') $false -SameHeightAs $idle | Out-Null
    Press '登录并链接数据'
    $failed = @(Classic-Step 'classic-failed' @('验证码已过期，请重新登录。', '登录并链接数据') $false -TallerThan $idle)[-1]
    Press '登录并链接数据'
    $dashboard = @(Classic-Step 'classic-linked' @('详情', '排行榜', '设置') $true)[-1]
    # Signing out: Settings → 数据同步 → 重置… → 重置. 「设置」 puts the panel away (pinned or not), so a start of
    # the exe opens it again, signed out.
    Press '设置'
    Invoke-Settings '数据同步'
    Invoke-Settings '重置…'
    Invoke-Settings '重置'
    New-LogLines | Out-Null
    Start-App @('--fake-backend', "--test-log-dir=$logDir") | Out-Null
    if (-not (Wait-NewLogLines @('show source=Relaunch'))) { throw 'A start after the reset did not open the panel' }
    Classic-Step 'classic-reset' @('登录并链接数据') $false -SameHeightAs $idle | Out-Null

    # A success straight from the code, its account read 1.5 s late (136j-land): from the code's height
    # to the dashboard's in one step, never back to a signed-out height between (AppModel.LandLinkAsync).
    # The heights are the ones measured above: idle, then the code (the waiting height may show while the
    # code is read), then the dashboard, and nothing else.
    $proc = Open-Scene '136j-land' @('--test-style=classic')
    $heights = New-Object System.Collections.Generic.List[long]
    $heights.Add([long](Wait-SettledRect)[4])
    Press '登录并链接数据'
    $until = [DateTime]::UtcNow.AddSeconds(8)
    do {
        $n = Read-Numbers $rect
        if ($n -and $n.Count -ge 5 -and [long]$n[4] -ne $heights[$heights.Count - 1]) { $heights.Add([long]$n[4]) }
        Pump 30
    } while ([DateTime]::UtcNow -lt $until)
    Write-Host "classic landing, heights in order: $($heights -join ' → ') px"
    if (($heights -join ',') -notin @("$idle,$code,$dashboard", "$idle,$waiting,$code,$dashboard")) {
        $classicProblems.Add("classic-landed: $($heights -join ' → ') px, not $idle → $code (the code, as in classic-code) → $dashboard (with $waiting before the code at most)")
    }
    Classic-Step 'classic-landed' @('详情', '排行榜', '设置') $true | Out-Null

    # The login file cannot be written here: the reason wraps, so the panel is taller than with a reason of one line.
    Move-Cursor 0 0
    $proc = Open-Scene 'win-link-not-saved' @('--test-style=classic')
    Press '登录并链接数据'
    Classic-Step 'classic-not-saved' @($notSaved, '登录并链接数据') $false -TallerThan $failed | Out-Null
    if ($classicProblems.Count -eq 0) { Write-Host 'PASS classic panel signed out: content and footer height, the taskbar edge kept, one step to the dashboard' }

    Move-Cursor 0 0
    $proc = Open-Scene '136b'
    Expect-Panel '136b' @('发现更新')
    $offerHeight = (Read-Numbers $rect)[4]
    $offerButton = Get-ButtonRect $elements '发现更新'
    Press '发现更新'
    Expect-Panel 'update-failed' @('重试更新') @('发现更新', '更新失败：安装包校验失败')
    $failedHeight = (Read-Numbers $rect)[4]
    if ($failedHeight -ne $offerHeight) { throw "Panel height changed from $offerHeight to $failedHeight px" }
    $retryButton = Get-ButtonRect $elements '重试更新'
    if (($retryButton -join ',') -ne ($offerButton -join ',')) { throw "Update button moved or resized: $offerButton -> $retryButton" }
    $beforeHover = [VuNative]::VisibleWindows($proc.Id)
    Move-Cursor ($retryButton[0] + $retryButton[2] / 2) ($retryButton[1] + $retryButton[3] / 2)
    if (-not (Wait-LogLine 'panel tooltip update')) { throw 'Retry button did not show its tooltip' }
    Pump 250
    # WinUI shows the tooltip in a separate top-level window after the hover.
    $popups = @([VuNative]::VisibleWindows($proc.Id) | Where-Object { $_ -notin $beforeHover })
    if ($popups.Count -ne 1) { throw "Expected one tooltip window after hover, found $($popups.Count)" }
    $n = Read-Numbers $rect
    if (-not (Save-Window $n[0] $n[1..4] (Join-Path $shots 'update-failed-tooltip.png') -Popup $popups[0])) {
        throw 'Cannot capture the panel and its update tooltip'
    }
    Press '重试更新'
    Expect-Panel 'update-busy' @('正在下载更新…') @('发现更新', '重试更新') '正在下载更新…'

    # The 年终总结 entry (the usage reply's yearReview switched on): a capsule after the title. Beside
    # 「发现更新」 it keeps clear of it and of 「网页版」, and the panel is as tall as 136b (same data).
    Move-Cursor 0 0
    $proc = Open-Scene 'win-year-review-update'
    Expect-Panel 'win-year-review-update' @('2026 年终总结', '发现更新', '网页版')
    $yearButton = Get-ButtonRect $elements '2026 年终总结'
    $offerButton = Get-ButtonRect $elements '发现更新'
    $webButton = Get-ButtonRect $elements '网页版'
    if ($yearButton[0] -lt $offerButton[0] + $offerButton[2]) { throw "年终总结 overlaps 发现更新: $yearButton / $offerButton" }
    if ($yearButton[0] + $yearButton[2] -gt $webButton[0]) { throw "年终总结 runs into 网页版: $yearButton / $webButton" }
    if ((Read-Numbers $rect)[4] -ne $offerHeight) { throw "Panel height changed from $offerHeight to $((Read-Numbers $rect)[4]) px with the entry" }
    Write-Host "PASS year review beside the update offer: $yearButton, update $offerButton, web $webButton"

    # By keyboard: on 「网页版」 (through UI Automation, read back), Shift+Tab reaches the entry, Enter opens
    # <server>/usage/2026 through the fake backend's open_external (no browser here).
    $proc = Open-Scene 'win-year-review'
    Expect-Panel 'win-year-review' @('2026 年终总结') @('发现更新')
    $trail = @()
    $onEntry = $false
    for ($try = 1; $try -le 2 -and -not $onEntry; $try++) {
        & powershell.exe -NoProfile -ExecutionPolicy Bypass -File "$PSScriptRoot/uia-invoke.ps1" -ProcessId $proc.Id -WindowName 'Vibe Usage' -Name '网页版' -Focus | Out-Null
        Pump 400
        Key 0x09 @(0x10)
        Pump 400
        & powershell.exe -NoProfile -ExecutionPolicy Bypass -File "$PSScriptRoot/ui-elements.ps1" -ProcessId $proc.Id -OutFile $elements
        $focused = @(Get-Content $elements -Encoding utf8 | Where-Object { $_.Split([char]9)[10] -eq 'True' } | ForEach-Object { $_.Split([char]9)[1] })
        $trail += "try ${try}: keyboard on '$($focused -join ', ')'"
        $onEntry = $focused -contains '2026 年终总结'
    }
    $trail | ForEach-Object { Write-Host $_ }
    if (-not $onEntry) { throw 'Shift+Tab from 网页版 did not reach 2026 年终总结' }
    New-LogLines | Out-Null
    Key 0x0D
    if (-not (Wait-NewLogLines @('click year-review', 'open web usage/2026'))) { throw 'Enter on 2026 年终总结 did not open usage/2026' }
    Write-Host 'PASS year review by keyboard'

    # The tray icon's menu: 「2026 年终总结」 heads it, then the usual items, and choosing it opens the same page.
    # The test posts the icon's WM_CONTEXTMENU as Explorer does for the menu key (tray-smoke M2k), next to the panel.
    $n = Read-Numbers $rect
    $ax = [int]$n[1] + [int]$n[3] - 20; $ay = [int]$n[2] + [int]$n[4] - 20
    $trayHost = Find-Window 'VibeUsage.Native.TrayHost'
    if ($trayHost -eq [IntPtr]::Zero) { throw 'No tray host window' }
    [VuNative]::AllowSetForegroundWindow([uint32]$proc.Id) | Out-Null
    # Only what this menu writes counts below (the header's Enter above already opened the same page).
    New-LogLines | Out-Null
    [VuNative]::PostMessageW($trayHost, 0x8001, [IntPtr](($ay -shl 16) -bor ($ax -band 0xFFFF)), [IntPtr]((1 -shl 16) -bor 0x7B)) | Out-Null
    $popup = Wait-AppMenu $proc.Id
    if ($popup -eq [IntPtr]::Zero) { throw 'The tray menu did not open' }
    Pump 400
    Save-Screen (Join-Path $shots 'win-year-review-tray-menu.png')
    # By command id (TrayMenu): 年终总结 first, then a separator, then 打开面板 … 退出; and each item's words
    # as the menu holds them (GetMenuStringW; "" is a separator).
    $yearPlace = [VuNative]::MenuCommandPlace($popup, 5)
    $openPlace = [VuNative]::MenuCommandPlace($popup, 1)
    $quitPlace = [VuNative]::MenuCommandPlace($popup, 4)
    $menuTexts = @([VuNative]::MenuItemTexts($popup))
    Write-Host "tray menu: [$($menuTexts -join '|')] (年终总结 at $($yearPlace -join '/'), 打开面板 at $($openPlace -join '/'), 退出 at $($quitPlace -join '/'))"
    if (($yearPlace -join ',') -ne '1,1' -or ($openPlace -join ',') -ne '3,2' -or ($quitPlace -join ',') -ne '8,5') { Key 0x1B; throw 'Tray menu order by command id is not 年终总结, separator, 打开面板 … 退出' }
    if (($menuTexts -join '|') -ne '2026 年终总结||打开面板||立即同步|设置||退出') { Key 0x1B; throw "Tray menu items: [$($menuTexts -join '|')]" }
    if (-not (Select-MenuCommand $proc.Id 5)) { throw 'Could not choose 2026 年终总结 in the tray menu' }
    if (-not (Wait-NewLogLines @('menu: .*command=5$', 'open web usage/2026'))) { throw 'The tray menu item did not open usage/2026' }
    Write-Host 'PASS year review in the tray menu'

    # Light (Settings → 外观 → 浅色), for the record beside the dark one above.
    $proc = Open-Scene 'win-year-review' @('--test-appearance=light')
    Expect-Panel 'win-year-review-light' @('2026 年终总结')

    if ($classicProblems.Count -gt 0) {
        $classicProblems | ForEach-Object { Write-Host "::error::classic signed out: $_" }
        throw "The classic panel signed out: $($classicProblems.Count) problem(s)"
    }
}
finally { Stop-App }
