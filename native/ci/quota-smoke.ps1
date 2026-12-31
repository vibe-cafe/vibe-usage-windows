# Drives the 订阅配额 card (one row per subscription, #145 W2) with real
# (injected) pointer and keyboard input on the fake backend and judges each
# step from the app's log and from UI Automation (the names Narrator reads):
# the rows and what they read, the popover under a row, a click picking a
# row and a second click dropping it, 「刷新额度」 reading every subscription
# whichever row is picked, 「其余 N 个」 opening and closing, each row's way
# out (去登录 / 重试 / 去设置), and the keyboard. Screens of the live states go
# next to the scene screenshots.
# Runner only (see common.ps1).
param(
    [Parameter(Mandatory = $true)][string]$AppDir,
    [Parameter(Mandatory = $true)][string]$OutDir
)

. "$PSScriptRoot/common.ps1"
$script:Exe = Join-Path $AppDir 'vibe-usage-app.exe'
$shots = Join-Path $OutDir 'quota-smoke'
$logDir = Join-Path $OutDir 'logs-quota-smoke'
New-Item -ItemType Directory -Force -Path $shots, $logDir | Out-Null
$log = Join-Path $logDir 'shell.log'
$rectFile = Join-Path $shots 'panel-rect.txt'
Use-Log $log
Set-Resolution @('1920x1200', '1920x1080')
Set-DarkTheme

function Elements([int]$ProcessId) {
    $file = Join-Path $shots 'uia.txt'
    for ($read = 1; $read -le 2; $read++) {
        # Never read the previous read back: a failed one leaves no file and counts as an empty tree.
        Remove-Item $file -ErrorAction SilentlyContinue
        $said = @(& powershell.exe -NoProfile -ExecutionPolicy Bypass -File "$PSScriptRoot/ui-elements.ps1" -ProcessId $ProcessId -OutFile $file 2>&1 | ForEach-Object { "$_" })
        $said | ForEach-Object { Write-Host "uia: $_" }
        if ($LASTEXITCODE -ne 0) { Write-Host "uia: read exited with $LASTEXITCODE"; return @() }
        # Elements replaced mid-read: a redraw (a reading arriving, or 订阅配额 changing shape on the
        # panel's clock) ran during it, so the read holds part of the old tree and none of the new. Read again.
        if ($read -eq 1 -and ($said -match 'replaced during the read')) { Write-Host 'uia: reading again after a redraw'; Pump 300; continue }
        break
    }
    if (-not (Test-Path $file)) { return @() }
    return @(Get-Content $file -Encoding utf8 | ForEach-Object {
        $f = $_.Split("`t")
        [pscustomobject]@{ Type = $f[0]; Name = $f[1]; X = [int]$f[2]; Y = [int]$f[3]; W = [int]$f[4]; H = [int]$f[5]; Enabled = $f[6] -eq 'True'; Focusable = $f[7] -eq 'True'; Status = $f[8]; Id = $f[9]; Focused = $f[10] -eq 'True' }
    })
}
function Any([string[]]$Lines, [string]$Pattern) { return [bool]($Lines | Where-Object { $_ -match $Pattern }) }
function Find($List, [string]$Pattern) { return $List | Where-Object { $_.Name -match $Pattern } | Select-Object -First 1 }
function FindButton($List, [string]$Pattern) { return $List | Where-Object { $_.Type -eq 'Button' -and $_.Name -match $Pattern } | Select-Object -First 1 }
function Center($E) { return @([int]($E.X + $E.W / 2), [int]($E.Y + $E.H / 2)) }
function Shot([string]$Name) {
    $n = Read-Numbers $rectFile
    if ($n) { Save-Window $n[0] @([int]$n[1], [int]$n[2], [int]$n[3], [int]$n[4]) (Join-Path $shots "$Name.png") | Out-Null }
}
function ClickOn($E) {
    if (-not $E) { return }
    $c = Center $E
    Click $c[0] $c[1]
}
function Start-Scene([string]$Scene, [string[]]$Extra = @()) {
    Stop-App
    Remove-Item $rectFile -ErrorAction SilentlyContinue
    $p = Start-App (@('--fake-backend', '--test-pin', "--test-demo=$Scene", "--test-rect-file=$rectFile", "--test-log-dir=$logDir") + $Extra)
    $end = [DateTime]::UtcNow.AddSeconds(15)
    while (-not (Test-Path $rectFile) -and [DateTime]::UtcNow -lt $end) { Pump 200 }
    Pump 1500
    New-LogLines | Out-Null
    return $p
}

# --- 01: four subscriptions, one row each ----------------------------------------------------
Move-Cursor 0 0
$proc = Start-Scene '01'
$ui = Elements $proc.Id
$ui | ForEach-Object { Write-Host ("  {0,-10} {1}  ({2},{3} {4}x{5}) enabled={6} focusable={7} status={8}" -f $_.Type, $_.Name, $_.X, $_.Y, $_.W, $_.H, $_.Enabled, $_.Focusable, $_.Status) }
$names = @('^Claude，Max，5h 已用 64%，.*，需要留意$', '^Codex，Plus，5h 已用 88%，.*7d 已用 21%，.*，需要留意$',
    '^Cursor，Pro，mo 已用 59%，', '^Grok，7d 已用 12%，', '^刷新额度$')
$missing = @($names | Where-Object { -not (FindButton $ui $_) })
$gone = @('^概览$', '^打开订阅配额设置$', '个订阅要留意', '超额', '进度正常', '余量' | Where-Object { Find $ui $_ })
Add-Result "Q1 讲述人名字：四行（名字、套餐、两根条、重置、要留意）和刷新额度都在，缺 $($missing.Count) 个；概览那一排、齿轮、评语都没了" ($missing.Count -eq 0 -and $gone.Count -eq 0) ($missing + $gone)
$rows = @($ui | Where-Object { $_.Type -eq 'Button' -and $_.Name -match '^(Claude|Codex|Cursor|Grok)，' })
$keyboard = @($rows + @(FindButton $ui '^刷新额度$') | Where-Object { $_ -and -not $_.Focusable } | ForEach-Object { $_.Name })
if ($rows.Count -ne 4) { $keyboard += "订阅行按钮 $($rows.Count) 个，应为 4" }
Add-Result 'Q2 四行和刷新额度都能用键盘聚焦' ($keyboard.Count -eq 0) $keyboard

$codex = FindButton $ui '^Codex，Plus，'
if ($codex) {
    $c = Center $codex
    Move-Cursor $c[0] $c[1]
    Pump 1200
    $l = New-LogLines
    Add-Result 'Q3 指着 Codex 那一行：行亮起，图标下挂出浮层' ((Any $l 'panel hover row-Codex') -and (Any $l 'panel popover row-Codex')) $l
    Shot 'hover-codex'
    Click $c[0] $c[1]
    Pump 1000
    $l = New-LogLines
    $picked = FindButton (Elements $proc.Id) '^Codex，Plus，'
    Add-Result 'Q4 点 Codex 那一行：选中它，近期消耗只算 Codex' ((Any $l 'click row-Codex') -and (Any $l 'subscription Codex') -and $picked.Status -eq '已选中') $l
    Shot 'picked-codex'

    # The click rebuilt the row under a still pointer; leaving the window in one jump puts the popover
    # away (the row's own exit or, if the rebuilt row never saw the pointer, the window's).
    $before = @(Elements $proc.Id | Where-Object { $_.Name -eq '5h 额度快用完了' }).Count
    Move-Cursor 0 0
    Pump 800
    $l = New-LogLines
    $after = @(Elements $proc.Id | Where-Object { $_.Name -eq '5h 额度快用完了' }).Count
    Add-Result "Q4b 点行后鼠标直接移出窗口：浮层收起（浮层文字 $before → $after）" ($before -gt 0 -and $after -eq 0) $l

    # 「刷新额度」 with Codex picked still reads every subscription.
    $refresh = FindButton (Elements $proc.Id) '^刷新额度$'
    if ($refresh) {
        ClickOn $refresh
        Pump 400
        Shot 'refreshing'
        $busy = FindButton (Elements $proc.Id) '^刷新额度$'
        Pump 4000
        $l = New-LogLines
        $back = FindButton (Elements $proc.Id) '^刷新额度$'
        Add-Result 'Q5 选中 Codex 时点刷新额度：读全部订阅，转圈、禁用，读完恢复' ((Any $l 'quota refresh requested scope=all') -and (Any $l 'quotas: refreshing=True scope=all') -and
            $busy.Status -eq '正在读取' -and -not $busy.Enabled -and $back.Enabled -and -not $back.Status) $l
    }

    $picked = FindButton (Elements $proc.Id) '^Codex，Plus，'
    ClickOn $picked
    Pump 1000
    $l = New-LogLines
    $dropped = FindButton (Elements $proc.Id) '^Codex，Plus，'
    Add-Result 'Q6 再点 Codex 那一行：取消选中，回到全部' ((Any $l 'click row-Codex') -and (Any $l 'subscription none') -and -not $dropped.Status) $l
}

# Keyboard: a click puts the keyboard on Cursor's row; Tab moves to Grok's, which shows its popover; Enter picks it.
$ui = Elements $proc.Id
$cursor = FindButton $ui '^Cursor，Pro，'
if ($cursor) {
    Move-Cursor 0 0
    Pump 300
    ClickOn $cursor
    Pump 600
    New-LogLines | Out-Null
    Move-Cursor 0 0
    Key 0x09
    Pump 600
    $l = New-LogLines
    Add-Result 'Q7 键盘：从 Cursor 那一行按 Tab 到 Grok，挂出 Grok 的浮层' (Any $l 'panel popover row-Grok') $l
    Shot 'keyboard-grok'

    # Across the panel's 30 s clock (words in place since #161; before, a full redraw) the keyboard
    # stays on Grok's row, not on the last clicked one.
    Pump 32000
    New-LogLines | Out-Null
    Key 0x0D
    Pump 800
    $l = New-LogLines
    Add-Result 'Q8 键盘停在 Grok 那一行过了 30 秒到点刷新：回车选中 Grok，不跳回 Cursor' ((Any $l 'click row-Grok') -and (Any $l 'subscription Grok') -and -not (Any $l 'click row-Cursor')) $l
}

# --- 04: eight subscriptions, the last five folded --------------------------------------------
Move-Cursor 0 0
$proc = Start-Scene '04'
$ui = Elements $proc.Id
$firstThree = @('^Claude，', '^Codex，', '^Antigravity / AGY，' | Where-Object { FindButton $ui $_ })
$fold = FindButton $ui '^其余 5 个订阅，其中有需要留意的$'
Add-Result 'Q9 8 个订阅：按设置顺序露出前 3 家，其余 5 个收起、带要留意' ($firstThree.Count -eq 3 -and $fold -and $fold.Status -eq '已收起' -and -not (FindButton $ui '^Kimi Code，')) @($ui | ForEach-Object { $_.Name })
if ($fold) {
    $f = Center $fold
    Move-Cursor $f[0] $f[1]
    Pump 1200
    $l = New-LogLines
    Add-Result 'Q10 指着「其余 5 个」：挂出收起几家的摘要' ((Any $l 'panel hover fold') -and (Any $l 'panel popover fold')) $l
    Shot 'hover-fold'
    Click $f[0] $f[1]
    Pump 1000
    $l = New-LogLines
    $ui = Elements $proc.Id
    $open = FindButton $ui '^其余 5 个订阅'
    $kimi = FindButton $ui '^Kimi Code，'
    Add-Result 'Q11 点「其余 5 个」：其余几家在卡片里展开，行能点' ((Any $l 'quota fold opened') -and $open.Status -eq '已展开' -and [bool]$kimi -and $kimi.Focusable) $l
    Shot 'fold-open'
    ClickOn $open
    Pump 1000
    $l = New-LogLines
    # One read for all three, so a tree that came back empty does not pass for a closed box.
    $ui = Elements $proc.Id
    $closed = FindButton $ui '^其余 5 个订阅'
    Add-Result 'Q12 再点：收起' ((Any $l 'quota fold closed') -and [bool]$closed -and $closed.Status -eq '已收起' -and -not (FindButton $ui '^Kimi Code，')) $l
}

# The keyboard on 「其余 5 个」 with its summary up, Enter opens it: the summary goes, and the first
# folded row (Kimi Code, now a row of the card) does not hang its popover while the keyboard stays
# on 「其余」. Enter again closes it: while Kimi Code's row shrinks away its popover does not show
# either, and once settled the summary hangs under 「其余」, which keeps the keyboard. A fresh
# open, so each popover's first placement is logged.
Move-Cursor 0 0
$proc = Start-Scene '04'
$agy = FindButton (Elements $proc.Id) '^Antigravity / AGY，'
if ($agy) {
    ClickOn $agy
    Pump 600
    Move-Cursor 0 0
    Pump 300
    New-LogLines | Out-Null
    Key 0x09
    Pump 600
    $summary = New-LogLines
    Key 0x0D
    Pump 1000
    $l = New-LogLines
    Add-Result 'Q12b 键盘停在「其余 5 个」、挂着摘要时回车展开：摘要收起，不换成 Kimi 那一行的浮层' (
        (Any $summary 'panel popover fold') -and (Any $l 'quota fold opened') -and -not (Any $l 'panel popover row-KimiCode')) @(@($summary) + @($l))
    Key 0x0D
    Pump 1000
    $l = New-LogLines
    $ui = Elements $proc.Id
    $closed = FindButton $ui '^其余 5 个订阅'
    # 「OpenCode Go」 is only in the summary: its row says 「OpenCode」, and the box has gone.
    $summaryUp = [bool]($ui | Where-Object { $_.Type -eq 'Text' -and $_.Name -eq 'OpenCode Go' })
    Add-Result 'Q12c 再按回车收起：退场的 Kimi 那一行不挂浮层，停稳后摘要挂在「其余 5 个」下面' (
        (Any $l 'quota fold closed') -and -not (Any $l 'panel popover row-KimiCode') -and [bool]$closed -and $closed.Status -eq '已收起' -and
        -not (FindButton $ui '^Kimi Code，') -and $summaryUp) @(@($l) + "summary=$summaryUp fold=$($closed.Status)")
} else {
    Add-Result 'Q12b 键盘停在「其余 5 个」、挂着摘要时回车展开（找不到 Antigravity 那一行）' $false
}

# Scene 07 opens with 「其余 5 个」 open. A click closes it: the panel's top comes down, so 「其余」
# passes under the still pointer; Kimi Code's row, shrinking away, hangs no popover, and once the
# pointer goes the summary goes too. A fresh open, so each popover's first placement is logged.
Move-Cursor 0 0
$proc = Start-Scene '07'
$open = FindButton (Elements $proc.Id) '^其余 5 个订阅'
if ($open -and $open.Status -eq '已展开') {
    $o = Center $open
    Move-Cursor $o[0] $o[1]
    Pump 300
    New-LogLines | Out-Null
    Click $o[0] $o[1]
    Pump 1000
    $l = New-LogLines
    $ui = Elements $proc.Id
    $closed = FindButton $ui '^其余 5 个订阅'
    Move-Cursor 0 0
    Pump 600
    # One read for the summary's absence and 「其余」's presence, so an empty read does not pass.
    $after = Elements $proc.Id
    $gone = [bool](FindButton $after '^其余 5 个订阅') -and -not ($after | Where-Object { $_.Type -eq 'Text' -and $_.Name -eq 'OpenCode Go' })
    Add-Result 'Q12d 鼠标点「其余 5 个」收起：退场的 Kimi 那一行不挂浮层，指针离开后摘要也收起' (
        (Any $l 'quota fold closed') -and -not (Any $l 'panel popover row-KimiCode') -and [bool]$closed -and $closed.Status -eq '已收起' -and
        -not (FindButton $ui '^Kimi Code，') -and $gone) @(@($l) + "fold=$($closed.Status) summary gone=$gone")
} else {
    Add-Result 'Q12d 鼠标点「其余 5 个」收起（场景 07 没有展开的「其余 5 个」）' $false
}

# Scene 07 again, the keyboard on 「其余 5 个」: Enter closes it (the summary comes up under 「其余」),
# and Enter again before it settles opens it back. The summary goes, and Kimi Code's row, back in
# the card, does not hang its popover.
Move-Cursor 0 0
$proc = Start-Scene '07'
$agy = FindButton (Elements $proc.Id) '^Antigravity / AGY，'
if ($agy) {
    ClickOn $agy
    Pump 600
    Move-Cursor 0 0
    Pump 300
    Key 0x09
    Pump 600
    New-LogLines | Out-Null
    Key 0x0D
    Pump 80
    Key 0x0D
    Pump 1000
    $l = New-LogLines
    $ui = Elements $proc.Id
    $open = FindButton $ui '^其余 5 个订阅'
    $summaryUp = [bool]($ui | Where-Object { $_.Type -eq 'Text' -and $_.Name -eq 'OpenCode Go' })
    Add-Result 'Q12e 键盘收起「其余 5 个」还没停稳又回车展开：摘要收起，不换成 Kimi 那一行的浮层' (
        (Any $l 'quota fold closed') -and (Any $l 'quota fold opened') -and -not (Any $l 'panel popover row-KimiCode') -and
        [bool]$open -and $open.Status -eq '已展开' -and [bool](FindButton $ui '^Kimi Code，') -and -not $summaryUp) @(
        @($l) + "fold=$($open.Status) summary=$summaryUp")
} else {
    Add-Result 'Q12e 键盘收起「其余 5 个」还没停稳又回车展开（找不到 Antigravity 那一行）' $false
}

# The panel's clock (#161; Mac: TimelineView every 30 s on the sync line and 订阅配额). Scene 07,
# its 15:42 running at four times real time, so the 30 s tick 30 s after the open moves it on two
# minutes: 「上次同步」 says two minutes more in the same text element, while every control (the
# rows, a folded row in the open box, 「其余 5 个」, 「更新数据」), the keyboard on Codex's row and the
# open box stay as they were: the same UI Automation runtime ids, nothing drawn again.
Move-Cursor 0 0
$proc = Start-Scene '07' @('--test-clock-rate=4')
$opened = [DateTime]::UtcNow
# The keyboard on Codex's row through UI Automation, read back (a Tab would assume the panel got the
# foreground and the keyboard sat on Claude's row); once more if Windows did not let it through.
for ($try = 1; $try -le 2; $try++) {
    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File "$PSScriptRoot/uia-invoke.ps1" -ProcessId $proc.Id -WindowName 'Vibe Usage' -Name 'Codex，' -Focus | ForEach-Object { Write-Host "uia focus: $_" }
    Pump 500
    $before = Elements $proc.Id
    if (($before | Where-Object { $_.Focused } | Select-Object -First 1).Name -match '^Codex，') { break }
}
New-LogLines | Out-Null
$wait = 33000 - ([DateTime]::UtcNow - $opened).TotalMilliseconds
if ($wait -gt 0) { Pump ([int]$wait) }
$after = Elements $proc.Id
$l = New-LogLines
$watch = @('^Claude，', '^Codex，', '^Kimi Code，', '^ZCode，', '^其余 5 个订阅', '^更新数据$')
$kept = @($watch | Where-Object {
    $b = FindButton $before $_
    $a = FindButton $after $_
    $b -and $a -and $b.Id -and $b.Id -eq $a.Id
})
$syncBefore = $before | Where-Object { $_.Type -eq 'Text' -and $_.Name -match '^上次同步 ' } | Select-Object -First 1
$syncAfter = if ($syncBefore) { $after | Where-Object { $_.Id -eq $syncBefore.Id } | Select-Object -First 1 }
$focusBefore = $before | Where-Object { $_.Focused } | Select-Object -First 1
$focusAfter = $after | Where-Object { $_.Focused } | Select-Object -First 1
$fold = FindButton $after '^其余 5 个订阅'
Add-Result 'Q12f 面板时钟到点只改文字：同步时间换了字，各行、展开里的行、其余和更新数据都没换，键盘还在 Codex 那一行，其余还展开着' (
    $kept.Count -eq $watch.Count -and $syncAfter -and $syncAfter.Name -ne $syncBefore.Name -and
    $focusBefore -and $focusBefore.Name -match '^Codex，' -and $focusAfter -and $focusAfter.Id -eq $focusBefore.Id -and
    $fold.Status -eq '已展开' -and -not (Any $l 'panel clock: 订阅配额 changed shape') -and -not (Any $l 'quota card: new frame') -and -not (Any $l 'sync label')) @(
    @($l) + "kept $($kept.Count)/$($watch.Count): $($kept -join ' ')" + "sync: '$($syncBefore.Name)' -> '$($syncAfter.Name)' (id $($syncBefore.Id))" +
    "focus: '$($focusBefore.Name)' ($($focusBefore.Id)) -> '$($focusAfter.Name)' ($($focusAfter.Id))" + "fold=$($fold.Status)")

# The same on the classic panel: its 「上次同步: N 分钟前」 says two minutes more in the same element,
# and 「更新数据」, 「设置」 and 「关闭」 stay; nothing drawn again.
Move-Cursor 0 0
$proc = Start-Scene 'classic' @('--test-clock-rate=4')
$opened = [DateTime]::UtcNow
$before = Elements $proc.Id
New-LogLines | Out-Null
$wait = 33000 - ([DateTime]::UtcNow - $opened).TotalMilliseconds
if ($wait -gt 0) { Pump ([int]$wait) }
$after = Elements $proc.Id
$l = New-LogLines
$watch = @('^更新数据$', '^设置$', '^关闭$')
$kept = @($watch | Where-Object {
    $b = FindButton $before $_
    $a = FindButton $after $_
    $b -and $a -and $b.Id -and $b.Id -eq $a.Id
})
$syncBefore = $before | Where-Object { $_.Type -eq 'Text' -and $_.Name -match '^上次同步: ' } | Select-Object -First 1
$syncAfter = if ($syncBefore) { $after | Where-Object { $_.Id -eq $syncBefore.Id } | Select-Object -First 1 }
Add-Result 'Q12g 经典面板时钟到点只改文字：同步时间换了字，更新数据、设置、关闭都没换' (
    $kept.Count -eq $watch.Count -and $syncAfter -and $syncAfter.Name -ne $syncBefore.Name -and -not (Any $l 'panel clock: .*drawing')) @(
    @($l) + "kept $($kept.Count)/$($watch.Count): $($kept -join ' ')" + "sync: '$($syncBefore.Name)' -> '$($syncAfter.Name)' (id $($syncBefore.Id))")

# Backend events (#163; Mac: only the views that read what changed). Scene 07 with the keyboard on
# Codex's row and the pointer on it (its popover up): 「更新数据」 (Mac #258: the sync goes syncing, then
# success, and every subscription reads), then 「刷新额度」 (every subscription reads again). The fake
# backend answers each full read with Codex's 5h 5 points higher: 88% → 93% after 「更新数据」, → 98%
# after 「刷新额度」. Both through UI Automation so the pointer stays. Each reaches only its parts: the
# sync line takes 「刚刚」 in its place; Codex's row reads 93%, then 98%, on the same control and its
# popover, still up, shows the same; no control is replaced (the rows, a row in the open box, 「其余 5
# 个」, 「刷新额度」, 「更新数据」, 「› 详情」, the periods and 「设置」 keep their runtime ids), the box
# stays open. One sync and two full quota reads in all. Invoking a button puts the keyboard on it, as a
# click does. 「更新数据」 keeps it while it waits (Q12r-Q12u); 「刷新额度」 waits disabled, Windows hands the
# keyboard on (#164), and once it takes clicks again the keyboard is back on it. So the keyboard is on
# 「更新数据」 after its round and on 「刷新额度」 at the end. Each step polls for its end state (up to 15 s)
# rather than reading once after a fixed wait.
function Invoke-Named([int]$ProcessId, [string]$Name) {
    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File "$PSScriptRoot/uia-invoke.ps1" -ProcessId $ProcessId -WindowName 'Vibe Usage' -Name $Name |
        ForEach-Object { Write-Host "uia $Name -> $_" }
}
function Wait-Ui([int]$ProcessId, [scriptblock]$Done, [int]$Seconds = 15) {
    $end = [DateTime]::UtcNow.AddSeconds($Seconds)
    do {
        Pump 300
        $ui = Elements $ProcessId
        if (& $Done $ui) { return $ui }
    } while ([DateTime]::UtcNow -lt $end)
    Write-Host "wait: end state not reached in $Seconds s"
    return $ui
}
function Percents($List, [string]$Text) { return @($List | Where-Object { $_.Type -eq 'Text' -and $_.Name -match "(^|\D)$Text$" }).Count }
Move-Cursor 0 0
$proc = Start-Scene '07'
for ($try = 1; $try -le 2; $try++) {
    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File "$PSScriptRoot/uia-invoke.ps1" -ProcessId $proc.Id -WindowName 'Vibe Usage' -Name 'Codex，' -Focus | ForEach-Object { Write-Host "uia focus: $_" }
    Pump 500
    $before = Elements $proc.Id
    if (($before | Where-Object { $_.Focused } | Select-Object -First 1).Name -match '^Codex，') { break }
}
$codex = FindButton $before '^Codex，'
if ($codex) {
    $c = Center $codex
    Move-Cursor $c[0] $c[1]
}
# The popover is up before the snapshot that counts its 88%.
$hover = @()
$end = [DateTime]::UtcNow.AddSeconds(5)
while (-not (Any $hover 'panel popover row-Codex') -and [DateTime]::UtcNow -lt $end) { Pump 200; $hover += @(New-LogLines) }
Pump 300
$before = Elements $proc.Id
$n88 = Percents $before '88%'
# 「更新数据」: the sync and a full quota read, done when the sync line says 「刚刚」, Codex reads 93% and
# 「刷新额度」 takes clicks again. The row's name changes before its new texts are laid out: wait for them too.
Invoke-Named $proc.Id '更新数据'
$synced = Wait-Ui $proc.Id { param($ui)
    $row = FindButton $ui '^Codex，'
    $refresh = FindButton $ui '^刷新额度$'
    [bool]($ui | Where-Object { $_.Type -eq 'Text' -and $_.Name -eq '上次同步 刚刚' }) -and $row -and $row.Name -match '5h 已用 93%' -and
    (Percents $ui '93%') -ge $n88 -and (Percents $ui '88%') -eq 0 -and
    $refresh -and $refresh.Enabled -and -not $refresh.Status -and [bool]($ui | Where-Object { $_.Focused -and $_.Name -eq '更新数据' }) }
$updateLines = @(Read-LogUntil { param($l) (Any $l 'sync: success') -and (Any $l 'quotas: refreshing=False') })
$focusSynced = $synced | Where-Object { $_.Focused } | Select-Object -First 1
$codexSynced = FindButton $synced '^Codex，'
$n93 = Percents $synced '93%'
$n88Synced = Percents $synced '88%'
Invoke-Named $proc.Id '刷新额度'
Pump 400
$focusBusy = Elements $proc.Id | Where-Object { $_.Focused } | Select-Object -First 1
$after = Wait-Ui $proc.Id { param($ui)
    $row = FindButton $ui '^Codex，'
    $refresh = FindButton $ui '^刷新额度$'
    $row -and $row.Name -match '5h 已用 98%' -and $refresh -and $refresh.Enabled -and -not $refresh.Status -and (Percents $ui '98%') -ge $n88 -and
    [bool]($ui | Where-Object { $_.Focused -and $_.Name -eq '刷新额度' }) }
$refreshLines = @(Read-LogUntil { param($l) Any $l 'quotas: refreshing=False' })
$l = @($updateLines) + @($refreshLines)
$watch = @('^Claude，', '^Codex，', '^Kimi Code，', '^ZCode，', '^其余 5 个订阅', '^刷新额度$', '^更新数据$', '^详情$', '^今天$', '^7D$', '^设置$')
$kept = @($watch | Where-Object {
    $b = FindButton $before $_
    $a = FindButton $after $_
    $b -and $a -and $b.Id -and $b.Id -eq $a.Id
})
$syncBefore = $before | Where-Object { $_.Type -eq 'Text' -and $_.Name -match '^上次同步 ' } | Select-Object -First 1
$syncAfter = $after | Where-Object { $_.Type -eq 'Text' -and $_.Name -match '^上次同步 ' } | Select-Object -First 1
$focusBefore = $before | Where-Object { $_.Focused } | Select-Object -First 1
$focusAfter = $after | Where-Object { $_.Focused } | Select-Object -First 1
$codexBefore = FindButton $before '^Codex，'
$codexAfter = FindButton $after '^Codex，'
$n98 = Percents $after '98%'
$fold = FindButton $after '^其余 5 个订阅'
$refreshBefore = FindButton $before '^刷新额度$'
$updateBefore = FindButton $before '^更新数据$'
Add-Result 'Q12h 更新数据一次（同步并刷新全部额度，Codex 88% → 93%），这一轮额度读完再点刷新额度一次（93% → 98%）：各自只动自己那块，Codex 那一行原地读出新数、开着的浮层跟着换，各行、展开里的行、其余、刷新额度、更新数据、详情、周期、设置都没换；键盘更新完回到更新数据、读完回到刷新额度' (
    (Any $hover 'panel popover row-Codex') -and (Any $updateLines 'update data requested') -and (Any $l 'sync: success') -and
    @($l | Where-Object { $_ -match 'sync requested' }).Count -eq 1 -and
    @($updateLines | Where-Object { $_ -match 'quota refresh requested scope=all' }).Count -eq 1 -and
    @($refreshLines | Where-Object { $_ -match 'quota refresh requested scope=all' }).Count -eq 1 -and
    (Any $refreshLines 'quotas: refreshing=False') -and $kept.Count -eq $watch.Count -and
    $syncAfter -and $syncAfter.Name -eq '上次同步 刚刚' -and $syncBefore -and $syncBefore.Name -ne $syncAfter.Name -and
    $codexBefore.Name -match '5h 已用 88%' -and $codexSynced -and $codexSynced.Name -match '5h 已用 93%' -and $codexAfter.Name -match '5h 已用 98%' -and
    $n88 -ge 1 -and $n93 -ge $n88 -and $n88Synced -eq 0 -and $n98 -ge $n88 -and (Percents $after '88%') -eq 0 -and
    $focusBefore -and $focusBefore.Name -match '^Codex，' -and $focusSynced -and $updateBefore -and $focusSynced.Id -eq $updateBefore.Id -and
    $focusAfter -and $refreshBefore -and $focusAfter.Id -eq $refreshBefore.Id -and
    $fold.Status -eq '已展开' -and -not (Any $l 'quota card: new frame')) @(
    @($hover) + @($l) + "kept $($kept.Count)/$($watch.Count): $($kept -join ' ')" + "sync: '$($syncBefore.Name)' -> '$($syncAfter.Name)'" +
    "codex: '$($codexBefore.Name)' -> after 更新数据 '$($codexSynced.Name)' -> '$($codexAfter.Name)'" +
    "88% texts before $n88, after 更新数据 $n88Synced; 93% texts after 更新数据 $n93; 98% texts at the end $n98" +
    "popover alert texts before $(@($before | Where-Object { $_.Name -eq '5h 额度快用完了' }).Count), after $(@($after | Where-Object { $_.Name -eq '5h 额度快用完了' }).Count)" +
    "focus: '$($focusBefore.Name)' ($($focusBefore.Id)) -> after sync '$($focusSynced.Name)' ($($focusSynced.Id)) -> while reading '$($focusBusy.Name)' ($($focusBusy.Id)) -> '$($focusAfter.Name)' ($($focusAfter.Id))" + "fold=$($fold.Status)")
Shot 'events-codex-98'

# The classic panel: its 「更新数据」 syncs and reads the quotas. The footer takes the new state in place
# (its sync words in the same element, 「更新数据」 and 「关闭」 kept), the header's 「设置」 stays.
Move-Cursor 0 0
$proc = Start-Scene 'classic'
$before = Elements $proc.Id
New-LogLines | Out-Null
Invoke-Named $proc.Id '更新数据'
$syncBefore = $before | Where-Object { $_.Type -eq 'Text' -and $_.Name -match '^上次同步: ' } | Select-Object -First 1
$after = Wait-Ui $proc.Id { param($ui)
    $refresh = FindButton $ui '^更新数据$'
    $syncBefore -and ($ui | Where-Object { $_.Id -eq $syncBefore.Id -and $_.Name -eq '上次同步: 刚刚' }) -and $refresh -and $refresh.Enabled }
$l = @(Read-LogUntil { param($l) Any $l 'sync: success' })
$watch = @('^更新数据$', '^设置$', '^关闭$')
$kept = @($watch | Where-Object {
    $b = FindButton $before $_
    $a = FindButton $after $_
    $b -and $a -and $b.Id -and $b.Id -eq $a.Id
})
$syncAfter = if ($syncBefore) { $after | Where-Object { $_.Id -eq $syncBefore.Id } | Select-Object -First 1 }
Add-Result 'Q12i 经典面板点更新数据：页脚原地换成新的同步时间，更新数据、设置、关闭都没换' (
    (Any $l 'sync: success') -and $kept.Count -eq $watch.Count -and $syncAfter -and $syncAfter.Name -eq '上次同步: 刚刚') @(
    @($l) + "kept $($kept.Count)/$($watch.Count): $($kept -join ' ')" + "sync: '$($syncBefore.Name)' -> '$($syncAfter.Name)' (id $($syncBefore.Id))")

# The classic panel takes a reading in place (Mac's classic panel; until now its quotas were drawn
# again, closing a hover line that was up). Scene 07 in the classic style: Codex's card to the front
# (its tab), the real pointer on its 5h meter until the hover line is up, then 「更新数据」 through UI
# Automation so the pointer stays. The quotas read (Codex's 5h answers 93% instead of 88%): the hover
# line stays up (its window still shown, never closed) and its words turn from 88% to 93%, the figure
# reads 93% on the same element, and the quotas are not drawn again as a whole (a card or tab whose
# words change may be, alone). The hover line's words are read through UI Automation from its own
# window; should that read none of them, a warning says so and the rest is still judged.
Move-Cursor 0 0
$proc = Start-Scene '07' @('--test-style=classic')
Invoke-Named $proc.Id 'Codex'
$panelBox = Read-Numbers $rectFile
function InPanel($E) { return [bool]($panelBox -and $E.X -ge $panelBox[1] -and $E.X + $E.W -le $panelBox[1] + $panelBox[3]) }
function TipText([long]$Handle) {
    return (@(& powershell.exe -NoProfile -ExecutionPolicy Bypass -File "$PSScriptRoot/uia-window-text.ps1" -Handle $Handle 2>&1 | ForEach-Object { "$_" }) -join ' | ')
}
$front = Wait-Ui $proc.Id { param($ui) [bool]($ui | Where-Object { $_.Type -eq 'Text' -and $_.Name -eq '88%' -and (InPanel $_) }) } 10
$figure = $front | Where-Object { $_.Type -eq 'Text' -and $_.Name -eq '88%' -and (InPanel $_) } | Select-Object -First 1
$meterLabel = $front | Where-Object { $_.Type -eq 'Text' -and $_.Name -eq '5h' -and (InPanel $_) } | Select-Object -First 1
$tipBefore = [VuNative]::VisibleWindows($proc.Id)
New-LogLines | Out-Null
if ($meterLabel) { $c = Center $meterLabel; Move-Cursor $c[0] $c[1] }
# Codex's first meter (its 5h): the hover line's key names the card and the meter's place on it.
$tipShown = Wait-LogLine 'panel meter-tooltip classic-meter-Codex-0' 5000
Pump 300
$tipWindows = @([VuNative]::VisibleWindows($proc.Id) | Where-Object { $_ -notin $tipBefore })
$tipTextBefore = if ($tipWindows.Count -eq 1) { TipText $tipWindows[0] } else { '' }
# Where the hover line hangs: under its row, as on Mac (WinUI would put it over the card's title).
$tipRect = if ($tipWindows.Count -eq 1) { [VuNative]::Rect([IntPtr]$tipWindows[0]) } else { $null }
$hoverLines = New-LogLines
Invoke-Named $proc.Id '更新数据'
$after = Wait-Ui $proc.Id { param($ui) [bool]($figure -and ($ui | Where-Object { $_.Id -eq $figure.Id -and $_.Name -eq '93%' })) }
Pump 500
$l = New-LogLines
$stillUp = @($tipWindows | Where-Object { $_ -in [VuNative]::VisibleWindows($proc.Id) })
$figureAfter = if ($figure) { $after | Where-Object { $_.Id -eq $figure.Id } | Select-Object -First 1 }
$tipTextAfter = if ($stillUp.Count -eq 1) { TipText $stillUp[0] } else { '' }
$tipWords = if ($tipTextBefore -match '已使用') { $tipTextBefore -match '已使用 88%' -and $tipTextAfter -match '已使用 93%' } else {
    Write-Host '::warning::Q12l: UI Automation read no words from the hover line''s window; its words were not checked'
    $true
}
$n = Read-Numbers $rectFile
if ($n -and $stillUp.Count -eq 1) { Save-Window $n[0] @([int]$n[1], [int]$n[2], [int]$n[3], [int]$n[4]) (Join-Path $shots 'classic-hover-after-reading.png') -Popup $stillUp[0] | Out-Null }
Add-Result 'Q12l 经典面板指着 Codex 的 5h 时读到新额度（88% → 93%）：悬停提示一直开着、文字换成 93%，数字在同一个元素上换成 93%，额度区没有整块重画' (
    $tipShown -and $tipWindows.Count -eq 1 -and $stillUp.Count -eq 1 -and $tipWords -and (Any $l 'quotas: refreshing=False') -and
    -not (Any (@($hoverLines) + @($l)) 'panel meter-tooltip-closed') -and -not (Any $l 'classic quotas: drawn again$') -and
    $figureAfter -and $figureAfter.Name -eq '93%') @(
    @($hoverLines) + @($l) + "meter label: $(if ($meterLabel) { "($($meterLabel.X),$($meterLabel.Y))" } else { 'not found' })" +
    "tooltip windows: $($tipWindows.Count), still up after the reading: $($stillUp.Count)" +
    "hover line before: '$tipTextBefore'" + "hover line after: '$tipTextAfter'" +
    "figure: '$($figure.Name)' ($($figure.Id)) -> '$($figureAfter.Name)'")
# Under the row, as on Mac, so it covers neither the card's title nor the tabs. Across, WinUI centres
# a pointer's tooltip on the pointer (Mac starts it at the row's left): not checked.
Add-Result 'Q12p 经典进度条的悬停提示挂在这一行下方，不挡卡片标题和标签' (
    [bool]((Any $hoverLines 'panel meter-tooltip classic-meter-Codex-0') -and $tipRect -and $meterLabel -and $tipRect[1] -ge $meterLabel.Y + $meterLabel.H)) @(
    "meter label: $(if ($meterLabel) { "x $($meterLabel.X), y $($meterLabel.Y)..$($meterLabel.Y + $meterLabel.H)" } else { 'not found' })",
    "panel: $(if ($panelBox) { "x $($panelBox[1])..$($panelBox[1] + $panelBox[3])" } else { 'unknown' })",
    "hover line window: $(if ($tipRect) { "($($tipRect -join ',')), $($tipRect[1] - $meterLabel.Y - $meterLabel.H) px under the label" } else { 'none' })")
Move-Cursor 0 0

# A reading that changes a card's or a tab's words draws that one again alone, as every start does
# (reading, then figures): scene 05 in the classic style has Claude unauthorized, Cursor unreadable
# and Kimi without plan limits, whose tabs drop their warning dot while reading and whose Kimi card
# says 「正在读取订阅配额…」. Cursor's card goes to the front first, through its tab: the strip then
# shows Cursor's and Kimi's cards, and UI Automation reads only the cards in view. Then 「更新数据」
# through UI Automation: the log names what was drawn again alone, Kimi's card among them; nothing
# drew the quotas again as a whole or failed; once read every tab is back as it was and the two cards
# in view read as before (their titles and words, no 「正在读取」 left).
Move-Cursor 0 0
$proc = Start-Scene '05' @('--test-style=classic')
Invoke-Named $proc.Id 'Cursor · 数据异常'
# The new front tab is a settings change, which moves the highlight: wait for it to be done.
$frontLines = @()
$end = [DateTime]::UtcNow.AddSeconds(8)
do { Pump 200; $frontLines += @(New-LogLines) } while (-not (Any $frontLines 'classic quotas: front Cursor$') -and [DateTime]::UtcNow -lt $end)
$panelBox = Read-Numbers $rectFile
$tabPattern = '^(Codex|Claude|Cursor|Kimi Code|Grok|OpenCode Go|ZCode|Antigravity / AGY)( · .+)?$'
# The words of the cards in view: every text in the panel from the cards' title row down to their foot.
function CardTexts($Ui) {
    $title = $Ui | Where-Object { $_.Type -eq 'Text' -and $_.Name -eq 'Kimi Code' -and (InPanel $_) } | Select-Object -First 1
    if (-not $title) { return @() }
    return @($Ui | Where-Object { $_.Type -eq 'Text' -and (InPanel $_) -and $_.Y -ge $title.Y - 4 -and $_.Y -le $title.Y + 90 } |
        ForEach-Object { $_.Name } | Sort-Object)
}
$before = Wait-Ui $proc.Id { param($ui) (CardTexts $ui).Count -gt 0 } 10
Pump 1000
$frontLines += @(New-LogLines)
$tabsBefore = @($before | Where-Object { $_.Type -eq 'Button' -and $_.Name -match $tabPattern } | ForEach-Object { $_.Name } | Sort-Object)
$cardsBefore = CardTexts $before
New-LogLines | Out-Null
Invoke-Named $proc.Id '更新数据'
$l = @()
$end = [DateTime]::UtcNow.AddSeconds(15)
do { Pump 300; $l += @(New-LogLines) } while (-not (Any $l 'quotas: refreshing=False') -and [DateTime]::UtcNow -lt $end)
Pump 800
$l += @(New-LogLines)
$after = Elements $proc.Id
$tabsAfter = @($after | Where-Object { $_.Type -eq 'Button' -and $_.Name -match $tabPattern } | ForEach-Object { $_.Name } | Sort-Object)
$cardsAfter = CardTexts $after
Add-Result 'Q12m 经典面板读额度时有卡片和标签变字：只单独重画变了的（含 Kimi 那张卡），额度区没有整块重画，读完标签和视口里的卡片都和读之前一样' (
    (Any $frontLines 'classic quotas: front Cursor$') -and -not (Any (@($frontLines) + @($l)) 'classic quotas: front KimiCode') -and
    (Any $l 'quotas: refreshing=False') -and (Any $l 'classic quotas: drawn again alone .*card KimiCode') -and
    -not (Any $l 'classic quotas: drawn again$') -and -not (Any $l 'unhandled') -and
    $tabsAfter.Count -eq 8 -and ($tabsAfter -join '|') -eq ($tabsBefore -join '|') -and
    ($cardsAfter -contains 'Cursor') -and ($cardsAfter -contains 'Kimi Code') -and ($cardsAfter -join '|') -eq ($cardsBefore -join '|') -and
    -not (Find $after '^正在读取订阅配额…$')) @(
    @($frontLines | Select-Object -Last 3) + @($l) + "tabs before: $($tabsBefore -join ', ')" + "tabs after: $($tabsAfter -join ', ')" +
    "cards in view before: $($cardsBefore -join ' | ')" + "cards in view after: $($cardsAfter -join ' | ')")
Shot 'classic-05-after-reading'
Move-Cursor 0 0

# The front tab: a tab clicked or the strip scrolled moves the
# highlight, and the strip scrolls; nothing is drawn again. Scene 05 in the classic style has four
# cards, two in view. Kimi's tab (the last card, which the strip cannot bring to its leading edge,
# stopping where Cursor's would): Kimi is in front, not Cursor. Codex's tab: Codex. Then the wheel over
# the strip until it reaches its right edge: the last card, Kimi, is in front (Mac picks the last card
# at the right edge). Then Cursor's tab (the strip at its right end, Cursor in front), a real click on
# Cursor's card that never drags, and a real drag of 20 DIP to the left, against the strip's end, which
# cannot scroll further: neither changes the front tab. Last, Kimi's tab (the strip at its right end,
# Kimi in front) and a real drag of 16 DIP to the right, letting go with the strip at 480 DIP:
# the strip follows the pointer
# while held (Kimi's title moves with it), Cursor's card is nearest at the let-go, so Cursor is in front,
# and the strip snapping back to its end does not make it Kimi again. The tabs keep their controls
# throughout.
# The wheel goes to the window under the pointer, so the pointer goes onto Codex's card in the strip:
# its 5h meter's label, found below the tab row. A tab invoked through UI Automation takes the
# keyboard and shows its own tooltip, whose words (the tab's name) hang over the tabs, near the panel's
# top edge: a 「Codex」 text there is that tooltip, not the card (#179: the wheel once went there).
Move-Cursor 0 0
$proc = Start-Scene '05' @('--test-style=classic')
$panelBox = Read-Numbers $rectFile
$tabsBefore = @(Elements $proc.Id | Where-Object { $_.Type -eq 'Button' -and $_.Name -match $tabPattern })
$tabBottom = ($tabsBefore | ForEach-Object { $_.Y + $_.H } | Measure-Object -Maximum).Maximum
$periodRow = Find (Elements $proc.Id) '^24H$'
# Between the tab row and the period row: the card strip (the usage part below has tool names too).
function InStrip($E) { return [bool]((InPanel $E) -and $tabBottom -and $periodRow -and $E.Y -gt $tabBottom -and $E.Y + $E.H -le $periodRow.Y) }
New-LogLines | Out-Null
Invoke-Named $proc.Id 'Kimi Code · 数据异常'
$kimiFront = Wait-Ui $proc.Id { param($ui) [bool]($ui | Where-Object { $_.Type -eq 'Text' -and $_.Name -eq 'Kimi Code' -and (InStrip $_) }) } 10
Pump 1500
$clickLines = @(New-LogLines)
Invoke-Named $proc.Id 'Codex'
$codexFront = Wait-Ui $proc.Id { param($ui) [bool]($ui | Where-Object { $_.Type -eq 'Text' -and $_.Name -eq '5h' -and (InStrip $_) }) } 10
Pump 1500
$codexLines = @(New-LogLines)
$wheelSpot = $codexFront | Where-Object { $_.Type -eq 'Text' -and $_.Name -eq '5h' -and (InStrip $_) } | Select-Object -First 1
if ($wheelSpot) { $c = Center $wheelSpot; Move-Cursor $c[0] $c[1] }
Pump 300
Wheel -15
Pump 2500
$wheelLines = @(New-LogLines)
Move-Cursor 0 0
Invoke-Named $proc.Id 'Cursor · 数据异常'
$cursorFront = Wait-Ui $proc.Id { param($ui) [bool]($ui | Where-Object { $_.Type -eq 'Text' -and $_.Name -eq 'Cursor' -and (InStrip $_) }) } 10
Pump 1500
$cursorLines = @(New-LogLines)
$tapSpot = $cursorFront | Where-Object { $_.Type -eq 'Text' -and $_.Name -eq 'Cursor' -and (InStrip $_) } | Select-Object -First 1
if ($tapSpot) { $c = Center $tapSpot; Click $c[0] $c[1] }
Pump 1500
$tapLines = @(New-LogLines)
if ($tapSpot) {
    $c = Center $tapSpot
    Move-Cursor $c[0] $c[1]
    Pump 120
    [VuNative]::mouse_event(0x02, 0, 0, 0, [UIntPtr]::Zero)
    Pump 80
    for ($step = 1; $step -le 5; $step++) { Move-Cursor ($c[0] - 4 * $step) $c[1]; Pump 40 }
    [VuNative]::mouse_event(0x04, 0, 0, 0, [UIntPtr]::Zero)
}
Pump 1500
$dragLines = @(New-LogLines)
Move-Cursor 0 0
Invoke-Named $proc.Id 'Kimi Code · 数据异常'
$kimiAgain = Wait-Ui $proc.Id { param($ui) [bool]($ui | Where-Object { $_.Type -eq 'Text' -and $_.Name -eq 'Kimi Code' -and (InStrip $_) }) } 10
Pump 1500
$kimiAgainLines = @(New-LogLines)
$pullSpot = $kimiAgain | Where-Object { $_.Type -eq 'Text' -and $_.Name -eq 'Kimi Code' -and (InStrip $_) } | Select-Object -First 1
if ($pullSpot) {
    $c = Center $pullSpot
    Move-Cursor $c[0] $c[1]
    Pump 120
    [VuNative]::mouse_event(0x02, 0, 0, 0, [UIntPtr]::Zero)
    Pump 80
    foreach ($dx in 6, 12, 16) { Move-Cursor ($c[0] + $dx) $c[1]; Pump 60 }
    Pump 300
    # Still holding: has the strip followed the pointer (Kimi's title 16 DIP to the right)?
    $midDrag = Elements $proc.Id
    $kimiMid = $midDrag | Where-Object { $_.Type -eq 'Text' -and $_.Name -eq 'Kimi Code' -and (InPanel $_) } | Select-Object -First 1
    # While held nothing is decided: the front tab waits for the let-go.
    $holdLines = @(New-LogLines)
    [VuNative]::mouse_event(0x04, 0, 0, 0, [UIntPtr]::Zero)
}
Pump 2000
$pullLines = @(New-LogLines)
$followed = [bool]($pullSpot -and $kimiMid -and $kimiMid.X - $pullSpot.X -ge 12)
# Let go, the strip snaps back to its end: Kimi's title where the drag started.
$kimiBack = Elements $proc.Id | Where-Object { $_.Type -eq 'Text' -and $_.Name -eq 'Kimi Code' -and (InPanel $_) } | Select-Object -First 1
$snappedBack = [bool]($pullSpot -and $kimiBack -and [Math]::Abs($kimiBack.X - $pullSpot.X) -le 2)
$pullFront = @($pullLines | Where-Object { $_ -match 'classic quotas: front ' }) | Select-Object -Last 1
$tabsAfter = @(Elements $proc.Id | Where-Object { $_.Type -eq 'Button' -and $_.Name -match $tabPattern })
$keptTabs = @($tabsBefore | Where-Object { $b = $_; $tabsAfter | Where-Object { $_.Name -eq $b.Name -and $_.Id -eq $b.Id } })
$lastFront = @($wheelLines | Where-Object { $_ -match 'classic quotas: front ' }) | Select-Object -Last 1
$frontLines = @($clickLines) + @($codexLines) + @($wheelLines) + @($cursorLines) + @($tapLines) + @($dragLines) + @($kimiAgainLines) + @($holdLines) + @($pullLines)
$kimiInView = [bool]($kimiFront | Where-Object { $_.Type -eq 'Text' -and $_.Name -eq 'Kimi Code' -and (InStrip $_) })
Add-Result 'Q12n 经典面板换前排只换高亮不重画：点最后一张 Kimi 前排就是 Kimi（不是 Cursor）且卡片在视口里，点 Codex 回到 Codex，滚轮滚到最右边前排是最后一张 Kimi，点 Cursor 后在卡片上单击、向左拖到底都不改前排，再点 Kimi 后从右端拖回 16 DIP 松手前排变成 Cursor、吸附回右端也不变回 Kimi，标签控件都没换' (
    (Any $clickLines 'classic quotas: front KimiCode$') -and -not (Any $clickLines 'classic quotas: front Cursor') -and $kimiInView -and
    (Any $codexLines 'classic quotas: front Codex$') -and $lastFront -and $lastFront -match 'classic quotas: front KimiCode$' -and
    (Any $cursorLines 'classic quotas: front Cursor$') -and $tapSpot -and -not (Any $tapLines 'classic quotas: front ') -and
    -not (Any $dragLines 'classic quotas: front ') -and
    (Any $kimiAgainLines 'classic quotas: front KimiCode$') -and $pullSpot -and $followed -and -not (Any $holdLines 'classic quotas: front ') -and
    $pullFront -and $pullFront -match 'classic quotas: front Cursor$' -and $snappedBack -and
    -not (Any $frontLines 'classic quotas: drawn again') -and $tabsBefore.Count -eq 8 -and $keptTabs.Count -eq 8) @(
    @($frontLines) + "tabs kept $($keptTabs.Count)/$($tabsBefore.Count)" +
    "panel: $(if ($panelBox) { "($($panelBox[1..4] -join ','))" } else { 'unknown' }), tab row ends at y $tabBottom, period row at y $($periodRow.Y)" +
    "wheel over Codex's 5h label: $(if ($wheelSpot) { "($($wheelSpot.X),$($wheelSpot.Y))" } else { 'not found' })" +
    "click on Cursor's card: $(if ($tapSpot) { "($($tapSpot.X),$($tapSpot.Y))" } else { 'not found' })" +
    "drag from Kimi's card: $(if ($pullSpot) { "($($pullSpot.X),$($pullSpot.Y)) 16 DIP right" } else { 'not found' })" +
    "Kimi's title while held: $(if ($kimiMid) { "x $($kimiMid.X) (moved $($kimiMid.X - $pullSpot.X))" } else { 'not found' }), strip followed the drag: $followed" +
    "Kimi's title after the let-go: $(if ($kimiBack) { "x $($kimiBack.X)" } else { 'not found' }), snapped back: $snappedBack" +
    "front lines while held: $(@($holdLines | Where-Object { $_ -match 'classic quotas: front ' }).Count)")
Move-Cursor 0 0

# A new hour on the panel's clock (the classic fixture at 60 times the clock: the first tick, 30 s
# after the open, is half an hour on, past 16:00): the 24H trend moves on, so the usage part alone is
# drawn again; the header, the quota tabs and figures and the footer keep their controls. The real
# pointer rests on a meter (Codex's 5h) with its hover line up before the hour: the same hover line's
# window is still up after it, and it never closed (Q12q).
Move-Cursor 0 0
$proc = Start-Scene 'classic' @('--test-clock-rate=60')
$opened = [DateTime]::UtcNow
$before = Elements $proc.Id
New-LogLines | Out-Null
$periodRow = Find $before '^24H$'
$panelBox = Read-Numbers $rectFile
$tabBottom = (@($before | Where-Object { $_.Type -eq 'Button' -and $_.Name -match $tabPattern }) | ForEach-Object { $_.Y + $_.H } | Measure-Object -Maximum).Maximum
$quotaParts = @($before | Where-Object { $periodRow -and $_.Y -lt $periodRow.Y -and (($_.Type -eq 'Button' -and $_.Name -match $tabPattern) -or ($_.Type -eq 'Text' -and $_.Name -match '%$')) })
$fixed = @($before | Where-Object { $_.Type -eq 'Button' -and $_.Name -match '^(设置|更新数据|关闭)$' })
$hoverSpot = $before | Where-Object { $_.Type -eq 'Text' -and $_.Name -eq '5h' -and (InStrip $_) } | Select-Object -First 1
$hourTipBefore = [VuNative]::VisibleWindows($proc.Id)
if ($hoverSpot) { $c = Center $hoverSpot; Move-Cursor $c[0] $c[1] }
$hourLines = @()
$end = [DateTime]::UtcNow.AddSeconds(5)
do { Pump 200; $hourLines += @(New-LogLines) } while (-not (Any $hourLines 'panel meter-tooltip classic-meter-') -and [DateTime]::UtcNow -lt $end)
Pump 300
$hourTip = @([VuNative]::VisibleWindows($proc.Id) | Where-Object { $_ -notin $hourTipBefore })
$wait = 34000 - ([DateTime]::UtcNow - $opened).TotalMilliseconds
if ($wait -gt 0) { Pump ([int]$wait) }
$after = Elements $proc.Id
$hourTipStill = @($hourTip | Where-Object { $_ -in [VuNative]::VisibleWindows($proc.Id) })
$l = @($hourLines) + @(New-LogLines)
$keptParts = @(@($quotaParts) + @($fixed) | Where-Object { $b = $_; $after | Where-Object { $_.Id -eq $b.Id -and $_.Name -eq $b.Name } })
Add-Result 'Q12o 经典面板跨整点只重画用量区：页头、额度标签和数字、页脚的控件都没换' (
    (Any $l 'panel clock: classic usage moved on, drawing the usage part again') -and (Any $l 'classic usage: drawn again alone') -and
    -not (Any $l 'classic quotas: drawn again') -and $quotaParts.Count -gt 0 -and $fixed.Count -eq 3 -and
    $keptParts.Count -eq ($quotaParts.Count + $fixed.Count)) @(
    @($l) + "kept $($keptParts.Count)/$($quotaParts.Count + $fixed.Count): $(@(@($quotaParts) + @($fixed) | ForEach-Object { $_.Name }) -join ', ')")
Add-Result 'Q12q 经典面板跨整点时，指针停着的额度悬停提示一直开着' (
    (Any $l 'panel clock: classic usage moved on') -and (Any $hourLines 'panel meter-tooltip classic-meter-') -and
    $hourTip.Count -eq 1 -and $hourTipStill.Count -eq 1 -and -not (Any $l 'panel meter-tooltip-closed')) @(
    "meter label: $(if ($hoverSpot) { "($($hoverSpot.X),$($hoverSpot.Y))" } else { 'not found' })",
    "hover line windows: $($hourTip.Count), still up after the hour: $($hourTipStill.Count)",
    "hover lines logged: $(@($l | Where-Object { $_ -match 'meter-tooltip' }) -join ' / ')")
Move-Cursor 0 0

# 「刷新额度」 used with the keyboard and with the mouse (#164): the button waits disabled while quotas
# read, so Windows hands the keyboard on to the next control (Claude's row); once it takes clicks again
# it gets the keyboard back. Claude's row, only passed the keyboard, neither lights nor hangs its popover.
function FocusedOn([int]$ProcessId) { return Elements $ProcessId | Where-Object { $_.Focused } | Select-Object -First 1 }
function Waited($Ui) {
    $b = FindButton $Ui '^刷新额度$'
    $f = $Ui | Where-Object { $_.Focused } | Select-Object -First 1
    return [bool]($b -and $b.Enabled -and -not $b.Status -and $f -and $f.Name -eq '刷新额度')
}
# Keyboard: on Claude's row through UI Automation (which lights nothing), Shift+Tab to 「刷新额度」, Enter.
# No key goes until the keyboard is read back on 「刷新额度」 (twice at most).
Move-Cursor 0 0
$proc = Start-Scene '07'
$onRefresh = $null
$focusTrail = @()
for ($try = 1; $try -le 2 -and -not $onRefresh; $try++) {
    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File "$PSScriptRoot/uia-invoke.ps1" -ProcessId $proc.Id -WindowName 'Vibe Usage' -Name 'Claude，' -Focus | ForEach-Object { Write-Host "uia focus: $_" }
    Pump 500
    $f = FocusedOn $proc.Id
    $focusTrail += "try $try after the focus: '$($f.Name)'"
    if ($f.Name -notmatch '^Claude，') { continue }
    Key 0x09 @(0x10)
    Pump 500
    $f = FocusedOn $proc.Id
    $focusTrail += "try $try after Shift+Tab: '$($f.Name)'"
    if ($f.Name -eq '刷新额度') { $onRefresh = $f }
}
if ($onRefresh) {
    # Each popover is logged once per open: one already hung on Claude's row would hide a second.
    $pre = New-LogLines
    Key 0x0D
    Pump 400
    $busy = FocusedOn $proc.Id
    $after = Wait-Ui $proc.Id { param($ui) Waited $ui }
    $l = @(Read-LogUntil { param($l) Any $l 'quotas: refreshing=False' })
    $back = $after | Where-Object { $_.Focused } | Select-Object -First 1
    Add-Result 'Q12j 键盘在刷新额度上按回车：读取中键盘暂交给下一个控件，Claude 那一行不亮、不挂浮层，读完键盘回到刷新额度' (
        (Any $l 'quota refresh requested scope=all') -and (Any $l 'quotas: refreshing=False') -and $back -and $back.Id -eq $onRefresh.Id -and
        -not (Any $pre 'panel (hover|popover) row-ClaudeCode') -and -not (Any $l 'panel (hover|popover) row-ClaudeCode')) @(@($pre) + @($l) + $focusTrail + "while reading: '$($busy.Name)'" + "after: '$($back.Name)' ($($back.Id)), before $($onRefresh.Id)")
} else {
    Add-Result 'Q12j 键盘在刷新额度上按回车：读取中键盘暂交给下一个控件，Claude 那一行不亮、不挂浮层，读完键盘回到刷新额度' $false (@('the keyboard never got onto 刷新额度, no key pressed') + $focusTrail)
}

# Mouse: a click puts the keyboard on 「刷新额度」 as well; it is back there once quotas are read.
Move-Cursor 0 0
$proc = Start-Scene '07'
$refresh = FindButton (Elements $proc.Id) '^刷新额度$'
New-LogLines | Out-Null
ClickOn $refresh
Pump 400
$busy = FocusedOn $proc.Id
$after = Wait-Ui $proc.Id { param($ui) Waited $ui }
$l = @(Read-LogUntil { param($l) Any $l 'quotas: refreshing=False' })
$back = $after | Where-Object { $_.Focused } | Select-Object -First 1
Add-Result 'Q12k 鼠标点刷新额度：读完键盘回到刷新额度，Claude 那一行不挂浮层' (
    (Any $l 'click refresh') -and (Any $l 'quotas: refreshing=False') -and $back -and $refresh -and $back.Id -eq $refresh.Id -and
    -not (Any $l 'panel popover row-ClaudeCode')) @(@($l) + "while reading: '$($busy.Name)'" + "after: '$($back.Name)' ($($back.Id)), button $($refresh.Id)")

# 「更新数据」 with the keyboard, in both panels: Enter starts the update and the button waits, but the
# keyboard stays on it (disabled, XAML handed it on to the next control, 「退出」 / 「关闭」, where a second
# Enter quit the app). A second Enter right away reaches it while it waits and does nothing (logged as
# ignored) and quits nothing; once the sync is done the keyboard is still on it. How it reads while it
# waits is read on scene 30, which stays syncing: a read takes about 0.45 s, the fake sync 1.5 s.
function Focus-Update([int]$ProcessId, [ref]$Trail) {
    for ($try = 1; $try -le 2; $try++) {
        & powershell.exe -NoProfile -ExecutionPolicy Bypass -File "$PSScriptRoot/uia-invoke.ps1" -ProcessId $ProcessId -WindowName 'Vibe Usage' -Name '更新数据' -Focus | ForEach-Object { Write-Host "uia focus: $_" }
        Pump 500
        $f = FocusedOn $ProcessId
        $Trail.Value += "try $try after the focus: '$($f.Name)'"
        if ($f.Name -eq '更新数据') { return $f }
    }
    return $null
}
function Check-UpdateKeyboard([string]$Step, [string]$Scene) {
    Move-Cursor 0 0
    $proc = Start-Scene $Scene
    $trail = @()
    $onUpdate = Focus-Update $proc.Id ([ref]$trail)
    if (-not $onUpdate) {
        Add-Result $Step $false (@('the keyboard never got onto 更新数据, no key pressed') + $trail)
        return
    }
    New-LogLines | Out-Null
    Key 0x0D
    Pump 150
    Key 0x0D
    $done = Wait-Ui $proc.Id { param($ui)
        $u = FindButton $ui '^更新数据$'
        $u -and -not $u.Status -and [bool]($ui | Where-Object { $_.Focused -and $_.Name -eq '更新数据' }) }
    $l = @(Read-LogUntil { param($l) Any $l 'sync: success' })
    $focusDone = $done | Where-Object { $_.Focused } | Select-Object -First 1
    Add-Result $Step (
        -not $proc.HasExited -and -not (Any $l 'click quit') -and @($l | Where-Object { $_ -match 'sync requested' }).Count -eq 1 -and
        (Any $l 'update data ignored: syncing') -and (Any $l 'sync: success') -and $focusDone -and $focusDone.Id -eq $onUpdate.Id) (
        @($l) + $trail + "app running: $(-not $proc.HasExited)" +
        "after the sync: focus '$($focusDone.Name)' ($($focusDone.Id)), before $($onUpdate.Id)")
}
function Check-UpdateWaiting([string]$Step, [string[]]$Extra = @()) {
    Move-Cursor 0 0
    $proc = Start-Scene '30' $Extra
    $trail = @()
    $onUpdate = Focus-Update $proc.Id ([ref]$trail)
    if (-not $onUpdate) {
        Add-Result $Step $false (@('the keyboard never got onto 更新数据, no key pressed') + $trail)
        return
    }
    $update = FindButton (Elements $proc.Id) '^更新数据$'
    New-LogLines | Out-Null
    Key 0x0D
    Pump 400
    $after = FocusedOn $proc.Id
    $l = New-LogLines
    Add-Result $Step (
        $update -and $update.Status -eq '正在更新' -and $update.Enabled -and (Any $l 'update data ignored: syncing') -and
        -not (Any $l 'sync requested') -and -not (Any $l 'click quit') -and -not $proc.HasExited -and $after -and $after.Id -eq $onUpdate.Id) (
        @($l) + $trail + "更新数据: status '$($update.Status)', enabled $($update.Enabled)" +
        "after Enter: focus '$($after.Name)' ($($after.Id)), before $($onUpdate.Id)")
}
Check-UpdateKeyboard 'Q12r 键盘在新版页脚「更新数据」上连按两下回车：第二下落在等待中的更新数据上不起作用、不退出，同步一次，完成后键盘还在' '07'
Check-UpdateKeyboard 'Q12s 键盘在经典页脚「更新数据」上连按两下回车：第二下落在等待中的更新数据上不起作用、不关闭，同步一次，完成后键盘还在' 'classic'
Check-UpdateWaiting 'Q12t 新版页脚同步中：更新数据仍可用、读作正在更新，回车不起作用，键盘留在上面' @()
Check-UpdateWaiting 'Q12u 经典页脚同步中：更新数据仍可用、读作正在更新，回车不起作用，键盘留在上面' @('--test-style=classic')

# --- 05: no numbers → the reason in the bar's place and a way out -----------------------------
Move-Cursor 0 0
$proc = Start-Scene '05'
$ui = Elements $proc.Id
$fixes = @('^Cursor，重试$', '^Kimi Code，去设置$' | Where-Object { -not (FindButton $ui $_) })
# Claude signs in inside Claude Code: the row says where, with no button that could not sign in.
$claude = FindButton $ui '^Claude，在 Claude Code 里登录$'
Add-Result 'Q13 读不到数字的行：写原因，右边是重试 / 去设置；要在 Claude Code 里登录的只写去哪，没有按钮' ($fixes.Count -eq 0 -and [bool]$claude -and -not (FindButton $ui '^Claude，去登录$')) $fixes
$retry = FindButton $ui '^Cursor，重试$'
if ($retry) {
    ClickOn $retry
    Pump 800
}
$reads = @(New-LogLines | Where-Object { $_ -match 'quota refresh requested scope=' })
Add-Result 'Q14 点 Cursor 的重试：只读 Cursor 一次' ($reads.Count -eq 1 -and $reads[0] -match 'scope=Cursor$') $reads

# No Claude Code and no cache: the backend will not retry, so the row offers no 「重试」.
$proc = Start-Scene 'win-claude-not-found'
$ui = Elements $proc.Id
Add-Result 'Q14b 本机没有 Claude Code：只写读取失败，没有重试' ([bool](FindButton $ui '^Claude，未找到 Claude Code$') -and -not (FindButton $ui '^Claude，重试$')) @()

$proc = Start-Scene 'win-retry-busy'
$ui = Elements $proc.Id
$retry = FindButton $ui '^Cursor，重试$'
Add-Result 'Q15 Codex 在读、Cursor 读取失败：重试和刷新额度都不可点' ([bool]$retry -and -not $retry.Enabled -and -not (FindButton $ui '^刷新额度$').Enabled) @()

$proc = Start-Scene 'win-http-502'
$ui = Elements $proc.Id
$retry = FindButton $ui '^Codex，重试$'
$before = New-LogLines
if ($retry -and $retry.Enabled) { ClickOn $retry; Pump 800 }
$reads = @(New-LogLines | Where-Object { $_ -match 'quota refresh requested scope=' })
Add-Result 'Q16 Codex 接口报错后点一次重试，只刷新 Codex 一次' ($retry.Enabled -and
    -not (Any $before 'quota refresh requested') -and $reads.Count -eq 1 -and $reads[0] -match 'scope=Codex$') $reads

# --- Sign-in start waiting for the proxy: refreshing with no providers named -----------------
$proc = Start-Scene 'win-starting'
$ui = Elements $proc.Id
$reading = @($ui | Where-Object { $_.Type -eq 'Button' -and $_.Name -match '^(Claude|Codex|Cursor|Grok)，正在读取…$' })
$refresh = FindButton $ui '^刷新额度$'
Add-Result "Q17 开机等代理：$($reading.Count) 行写正在读取（应为 4），刷新额度不可点" ($reading.Count -eq 4 -and [bool]$refresh -and -not $refresh.Enabled) ($reading | ForEach-Object { $_.Name })
Shot 'starting'

# --- One subscription: a row to read, nothing to pick ----------------------------------------
$proc = Start-Scene 'win-single'
$ui = Elements $proc.Id
$only = Find $ui '^Claude，Max，'
ClickOn $only
Pump 800
$l = New-LogLines
Add-Result 'Q18 只有一个订阅：这一行讲述人读作文本、能聚焦，点了不筛' ($only -and $only.Type -eq 'Text' -and $only.Focusable -and -not (Any $l 'subscription ')) $l

$proc = Start-Scene 'win-remaining'
$ui = Elements $proc.Id
Add-Result 'Q19 剩余模式：Codex 那一行读出同一份额度的剩余比例' ([bool](FindButton $ui '^Codex，Plus，5h 剩余 12%，.*7d 剩余 79%')) @()
Stop-App
$all = if (Test-Path $log) { @(Get-Content $log -Encoding utf8) } else { @() }
$bad = @($all | Where-Object { $_ -match 'unhandled|launch failed|backend: native' })
Add-Result 'Q20 整个过程走假后端、没有未处理的异常' ($bad.Count -eq 0 -and [bool]($all | Where-Object { $_ -match 'backend: fake \(01\)' })) $bad
Write-Summary (Join-Path $OutDir 'quota-smoke-results.json')
if ($script:Results | Where-Object { -not $_.Pass }) { exit 1 }
