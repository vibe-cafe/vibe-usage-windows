# Exercise the panel's device link and update buttons through UI Automation.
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
    Key 0x0D
    if (-not (Wait-LogLine 'open web usage/2026')) { throw 'Enter on 2026 年终总结 did not open usage/2026' }
    Write-Host 'PASS year review by keyboard'

    # Light (Settings → 外观 → 浅色), for the record beside the dark one above.
    $proc = Open-Scene 'win-year-review' @('--test-appearance=light')
    Expect-Panel 'win-year-review-light' @('2026 年终总结')
}
finally { Stop-App }
