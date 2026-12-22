# Drives 近期消耗 and 展开详情 with real (injected) pointer and keyboard input
# on the fake backend and judges each step from the app's log and UI
# Automation (what Narrator reads): Narrator names, picking a period, the
# curve figure's unit, picking another figure (缓存 too), the curve's hover,
# the subscription chip's ×, the
# filter menu (a tool, Esc closing only the menu), custom dates, 「› 详情」,
# its one Token / 费用 switch, the footer's 「更新数据」, 「其余 N 个」 and a click outside it, and the
# tool locked inside a subscription. Runner only (see common.ps1).
param(
    [Parameter(Mandatory = $true)][string]$AppDir,
    [Parameter(Mandatory = $true)][string]$OutDir
)

. "$PSScriptRoot/common.ps1"
$script:Exe = Join-Path $AppDir 'vibe-usage-app.exe'
$shots = Join-Path $OutDir 'usage-smoke'
$logDir = Join-Path $OutDir 'logs-usage-smoke'
New-Item -ItemType Directory -Force -Path $shots, $logDir | Out-Null
$log = Join-Path $logDir 'shell.log'
$rectFile = Join-Path $shots 'panel-rect.txt'
Use-Log $log
Set-Resolution @('1920x1200', '1920x1080')
Set-DarkTheme

function Any([string[]]$Lines, [string]$Pattern) { return [bool]($Lines | Where-Object { $_ -match $Pattern }) }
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
# Reads the tree again until the named texts and buttons are all in it, or the
# time is up. Each short read is written out (how many elements and buttons it
# had, what was missing), so a failure shows whether the whole tree came back
# short or only the new part. Returns the last read.
function Wait-Elements([int]$ProcessId, [string[]]$Texts = @(), [string[]]$Buttons = @(), [int]$TimeoutMs = 5000) {
    $end = [DateTime]::UtcNow.AddMilliseconds($TimeoutMs)
    $script:UiReads = 0
    while ($true) {
        $list = @(Elements $ProcessId)
        $script:UiReads++
        $missing = @($Texts | Where-Object { $t = $_; -not ($list | Where-Object { $_.Type -eq 'Text' -and $_.Name -eq $t }) }) +
            @($Buttons | Where-Object { $b = $_; -not ($list | Where-Object { $_.Type -eq 'Button' -and $_.Name -eq $b }) })
        if ($missing.Count -eq 0 -or [DateTime]::UtcNow -ge $end) { break }
        Write-Host ("uia read {0}: {1} elements, {2} buttons, missing {3}" -f $script:UiReads, $list.Count,
            @($list | Where-Object { $_.Type -eq 'Button' }).Count, ($missing -join ', '))
        Pump 250
    }
    return ,$list
}
function Find($List, [string]$Pattern) { return $List | Where-Object { $_.Name -match $Pattern } | Select-Object -First 1 }
function FindButton($List, [string]$Pattern) { return $List | Where-Object { $_.Type -eq 'Button' -and $_.Name -match $Pattern } | Select-Object -First 1 }
function Center($E) { return @([int]($E.X + $E.W / 2), [int]($E.Y + $E.H / 2)) }
function Tap($E) { if ($E) { $c = Center $E; Click $c[0] $c[1]; Pump 700 } }
# Taps a button on a fresh read until the app logs the click (its 「click <id>」 line), twice at
# most. A redraw (a reading arriving; before #161, the panel's 30 s clock) can replace the button
# between the read and the click; the tap
# then finds nothing or presses the one going away. A retry is a workflow warning, so a first
# tap that stops working shows on the run page. A button already in -Done (say 「› 详情」 already
# 已展开: the first tap worked, its log was slow) is not tapped again. Returns the log lines.
function Tap-Logged([int]$ProcessId, [string]$Button, [string]$Clicked, [string]$Done = '') {
    $lines = @()
    for ($try = 1; $try -le 2; $try++) {
        $target = FindButton (Elements $ProcessId) $Button
        if ($try -gt 1 -and $Done -and $target.Status -eq $Done) {
            Write-Host "tap $Button`: already $Done, not tapping again"
            $lines += @(New-LogLines)
            break
        }
        Tap $target
        $lines += @(New-LogLines)
        if (Any $lines $Clicked) { break }
        Write-Host "::warning::usage smoke: tap $Button not logged (button found: $([bool]$target)); $(if ($try -eq 1) { 'tapping again on a fresh read' } else { 'giving up' })"
    }
    return ,$lines
}
function Has-LabelTail($List, $Button, [string]$Tail) {
    return [bool]($Button -and ($List | Where-Object {
        $_.Type -eq 'Text' -and $_.Name -eq $Tail -and
        $_.X -ge $Button.X -and ($_.X + $_.W) -le ($Button.X + $Button.W) -and
        $_.Y -ge $Button.Y -and ($_.Y + $_.H) -le ($Button.Y + $Button.H)
    }))
}
function Shot([string]$Name) {
    $n = Read-Numbers $rectFile
    if ($n) { Save-Window $n[0] @([int]$n[1], [int]$n[2], [int]$n[3], [int]$n[4]) (Join-Path $shots "$Name.png") | Out-Null }
}
function Start-Scene([string]$Scene) {
    Stop-App
    Remove-Item $rectFile -ErrorAction SilentlyContinue
    $p = Start-App @('--fake-backend', '--test-pin', "--test-demo=$Scene", "--test-rect-file=$rectFile", "--test-log-dir=$logDir")
    $end = [DateTime]::UtcNow.AddSeconds(15)
    while (-not (Test-Path $rectFile) -and [DateTime]::UtcNow -lt $end) { Pump 200 }
    Pump 1500
    New-LogLines | Out-Null
    return $p
}

# --- win-usage-today: today ----------------------------------------------------------------
$proc = Start-Scene 'win-usage-today'
$ui = Elements $proc.Id
$ui | Where-Object { $_.Type -eq 'Button' } | ForEach-Object { Write-Host ("  {0}  ({1},{2} {3}x{4}) enabled={5}" -f $_.Name, $_.X, $_.Y, $_.W, $_.H, $_.Enabled) }
$names = @('^预估费用 \$41\.2$', '^总 Token 65\.5M$', '^缓存 Token 62\.5M$', '^活跃时长 3\.2h$', '^今天$', '^24H$', '^7D$', '^30D$', '^90D$', '^筛选$', '^详情$', '^更新数据$', '^退出 Vibe Usage$')
$missing = @($names | Where-Object { -not (Find $ui $_) })
Add-Result "U1 讲述人名字：四个数字、周期、筛选、详情、更新数据、退出都在，缺 $($missing.Count) 个" ($missing.Count -eq 0) $missing
$texts = @($ui | Where-Object { $_.Type -eq 'Text' } | ForEach-Object { $_.Name })
Add-Result 'U2 当日数字照 Mac 样例：一位小数 $ 41.2、65.5 M、62.5 M、3.2 h，峰值 $9.4，坐标「现在」' ((@('$ 41.2', '65.5 M', '62.5 M', '3.2 h', '现在', '$9.4') | Where-Object { $texts -notcontains $_ }).Count -eq 0) ($texts | Select-Object -First 30)

# The curve's hover: the curve starts 64 DIP under the figures' top and runs the card's width.
$hero = Find $ui '^预估费用 '
if ($hero) {
    Move-Cursor ($hero.X + 250) ($hero.Y + 120)
    Pump 900
    $l = New-LogLines
    Add-Result 'U3 鼠标停在曲线上：吸到一格并出提示' (Any $l 'panel hover curve-slot') $l
    Shot 'hover-curve'
}
# Switch back to the already cached Today so a backend wait cannot hide the roll.
$week = FindButton $ui '^7D$'
if ($week) {
    Tap $week
    $today = FindButton (Elements $proc.Id) '^今天$'
    $c = Center $today
    Shot 'cost-roll-before'
    Click $c[0] $c[1]
    Pump 90
    Shot 'cost-roll-switch'
    Pump 400
    Shot 'cost-roll-after'
    $hero = Find (Elements $proc.Id) '^预估费用 '
}
# The curve figure's unit, then 缓存 and Token as the curve.
Tap $hero
$l = New-LogLines
$ui = Elements $proc.Id
Add-Result 'U4 点曲线画的数字：费用换成人民币' ((Any $l 'usage unit cny=True') -and [bool](Find $ui '^预估费用 ¥288\.4$')) $l
Tap (FindButton $ui '^缓存 Token 62\.5M$')
$l = New-LogLines
$ui = Elements $proc.Id
Add-Result 'U4b 点缓存：曲线画缓存' ((Any $l '\] usage hero changed$') -and (FindButton $ui '^缓存 Token 62\.5M$').Status -eq '已选中') $l
Shot 'cached-curve'
Tap (FindButton $ui '^总 Token 65\.5M$')
$l = New-LogLines
$ui = Elements $proc.Id
Add-Result 'U5 点 Token：曲线画 Token' ((Any $l '\] usage hero changed$') -and (FindButton $ui '^总 Token 65\.5M$').Status -eq '已选中') $l
# A period.
Tap (FindButton $ui '^7D$')
Pump 600
$l = New-LogLines
$ui = Elements $proc.Id
Add-Result 'U6 点 7D：读 7 天，数字换成这 7 天的' ((Any $l 'usage period 7D') -and [bool](Find $ui '^总 Token 426\.1M$')) $l
Shot 'period-7d'

# The filter menu: a tool, then Esc closes only the menu.
Tap (FindButton $ui '^筛选$')
$ui = Elements $proc.Id
Tap (FindButton $ui '^工具 全部$')
$ui = Elements $proc.Id
Tap (FindButton $ui '^Codex$')
$l = New-LogLines
Shot 'menu-tool-codex'
Add-Result 'U7 筛选菜单：工具里选 Codex，标题行出现 Codex' ((Any $l 'filter menu open main') -and (Any $l 'filter menu tool') -and (Any $l 'usage filters terminal=0 tool=1 model=0')) $l
Key 0x1B
Pump 700
$l = New-LogLines
$ui = Elements $proc.Id
Add-Result 'U8 按 Esc：只收起菜单，面板还在' (-not (Find $ui '^清除筛选$') -and -not (Any $l 'hide reason=esc') -and [bool](FindButton $ui '^Codex$')) $l
# Custom dates.
Tap (FindButton $ui '^筛选$')
$ui = Elements $proc.Id
Tap (FindButton $ui '^时间 ')
$ui = Elements $proc.Id
Tap (FindButton $ui '^自定义日期$')
$ui = Elements $proc.Id
Shot 'menu-custom'
Tap (FindButton $ui '^应用$')
$l = New-LogLines
# The log names the kind of period, not the dates picked (native/README.md: no input or settings values):
# the whole line is matched, so a value added to it fails.
Add-Result 'U9 自定义日期：点应用，切到自定义日期，日志只记周期种类、不写日期' (
    Any $l '\] usage period 自定义日期 cachedUsage=(True|False) cachedActivity=(True|False) checkingAccount=(True|False)$') $l
Shot 'custom-applied'

# 「› 详情」: AI 工时 and the four distributions in the box, then the one Token / 费用 switch.
# These steps fall about 30 s after the scene opened, on the panel's clock (#161: since then it
# changes words in place; the retries stay for a reading that redraws the panel meanwhile).
$l = Tap-Logged $proc.Id '^详情$' 'click details' -Done '已展开'
$boxParts = @('AI 工时', '模型分布', 'Token 构成', '终端分布', '工具分布')
$ui = Wait-Elements $proc.Id -Texts $boxParts -Buttons @('费用')
$texts2 = @($ui | Where-Object { $_.Type -eq 'Text' } | ForEach-Object { $_.Name })
$parts = $boxParts | Where-Object { $texts2 -contains $_ }
$l = @($l) + @(New-LogLines)
Add-Result "U10 点「› 详情」：盒子里有 AI 工时和四块分布（找到 $($parts.Count) 个）" ((Any $l 'details expanded') -and $parts.Count -eq 5) @(
    @($parts) + "UI Automation reads=$script:UiReads, elements=$($ui.Count)")
$l = Tap-Logged $proc.Id '^费用$' 'click metric-Cost'
Add-Result 'U11 详情的开关换成费用：三块分布一起换' (Any $l 'details metric Cost') $l
Shot 'details'

# The footer's 「更新数据」 (Mac #258): the usage sync and every enabled quota, once each.
$l = Tap-Logged $proc.Id '^更新数据$' 'click update-data'
Pump 1500
$l = @($l) + @(New-LogLines)
Add-Result 'U18 页脚「更新数据」：同步用量，同时刷新全部额度' ((Any $l 'update data requested') -and (Any $l 'sync requested') -and (Any $l 'sync: syncing') -and
    @($l | Where-Object { $_ -match 'sync requested' }).Count -eq 1 -and @($l | Where-Object { $_ -match 'quota refresh requested scope=all' }).Count -eq 1) $l
Shot 'footer-update'

# --- win-details-many: 其余 N 个 ------------------------------------------------------------
$proc = Start-Scene 'win-details-many'
$ui = Elements $proc.Id
$rest = @($ui | Where-Object { $_.Type -eq 'Button' -and $_.Name -match '^其余 \d+ 个$' }) | Select-Object -First 1
Tap $rest
$l = New-LogLines
Shot 'remainder-open'
Add-Result 'U12 点「其余 N 个」：列表打开' (Any $l 'remainder Model opened') $l
$n = Read-Numbers $rectFile
if ($n) { Click ([int]$n[1] + 60) ([int]$n[2] + 30); Pump 700 }
$l = New-LogLines
Add-Result 'U13 点列表以外：列表收起，这一下照常落到下面' (Any $l 'remainder Model closed \(outside\)') $l

# --- A usage reading arriving (#163; Mac ModernRecentUsageBody keeps its controls) ----------------
# win-details-many: the backend syncs on its own 20 s after the panel opened and reads the usage
# again, 10 % more spend (no control used). Before it: 「› 详情」 closed and opened again (its motion
# settled), the distributions on 费用 (so a reading changes them, 「其余 N 个」 included), the keyboard
# on 预估费用 (read back, twice at most), every id and the figure recorded. After it: 预估费用 reads
# its new figure on the same button, the keyboard is still on it, and no control of the card is
# replaced (the periods, 筛选, 「› 详情」, Token / 费用, the four figures, 「其余 N 个」); the card is
# not drawn again.
function Invoke-Named([int]$ProcessId, [string]$Name, [switch]$Focus) {
    $extra = @()
    if ($Focus) { $extra += '-Focus' }
    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File "$PSScriptRoot/uia-invoke.ps1" -ProcessId $ProcessId -WindowName 'Vibe Usage' -Name $Name @extra |
        ForEach-Object { Write-Host "uia $Name $extra -> $_" }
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
$proc = Start-Scene 'win-details-many'
$early = @()
$early += Tap-Logged $proc.Id '^详情$' 'click details' -Done '已收起'
Pump 900
$early += Tap-Logged $proc.Id '^详情$' 'click details' -Done '已展开'
Pump 900
$early += Tap-Logged $proc.Id '^费用$' 'click metric-Cost'
Pump 700
$figureTrail = @()
$before = $null
for ($try = 1; $try -le 2; $try++) {
    Invoke-Named $proc.Id '预估费用 ' -Focus
    Pump 300
    $read = Elements $proc.Id
    $f = $read | Where-Object { $_.Focused } | Select-Object -First 1
    $figureTrail += "try $try`: '$($f.Name)'"
    if ($f.Name -match '^预估费用 ') { $before = $read; break }
}
$early += @(New-LogLines)
$watch = @('^今天$', '^24H$', '^7D$', '^筛选$', '^详情$', '^Token$', '^费用$', '^预估费用 ', '^总 Token ', '^缓存 Token ', '^活跃时长 ', '^其余 \d+ 个$')
$u19 = 'U19 后端自己同步后读数变了（花费多 10%）：详情开合过、分布切到费用，预估费用原地换成新数字、键盘还在它上面，周期、筛选、详情、Token/费用、四个数字、其余都没换'
if (-not $before) {
    Add-Result $u19 $false (@('the keyboard never got onto 预估费用') + $figureTrail + @($early))
} elseif (Any $early 'sync: syncing') {
    Add-Result $u19 $false (@('the backend synced before the ids were recorded') + $figureTrail + @($early))
} else {
    $costBefore = FindButton $before '^预估费用 '
    $focusBefore = $before | Where-Object { $_.Focused } | Select-Object -First 1
    $after = Wait-Ui $proc.Id { param($ui) $c = FindButton $ui '^预估费用 '; $c -and $c.Name -ne $costBefore.Name } 30
    $l = @(Read-LogUntil { param($l) Any $l 'sync: success' })
    $kept = @($watch | Where-Object {
        $b = FindButton $before $_
        $a = FindButton $after $_
        $b -and $a -and $b.Id -and $b.Id -eq $a.Id
    })
    $costAfter = FindButton $after '^预估费用 '
    $focusAfter = $after | Where-Object { $_.Focused } | Select-Object -First 1
    Add-Result $u19 (
        (Any $l 'sync: success') -and $kept.Count -eq $watch.Count -and $costAfter -and $costAfter.Name -ne $costBefore.Name -and
        $focusAfter -and $focusAfter.Id -eq $focusBefore.Id -and -not (Any $l 'usage card: (new frame|a disclosure is moving)')) @(
        @($l) + $figureTrail + "kept $($kept.Count)/$($watch.Count): $($kept -join ' ')" + "cost: '$($costBefore.Name)' -> '$($costAfter.Name)'" +
        "focus: '$($focusBefore.Name)' ($($focusBefore.Id)) -> '$($focusAfter.Name)' ($($focusAfter.Id))")
    Shot 'sync-moves-usage'
}

# The classic panel (classic-sync): the backend's own sync 20 s after it opened reads the usage
# again with more spend; the usage part is drawn again alone. The header's 「设置」, the footer's
# 「更新数据」 and 「关闭」 stay, its sync words change in the same element.
$proc = Start-Scene 'classic-sync'
$before = Elements $proc.Id
$moneyBefore = @($before | Where-Object { $_.Type -eq 'Text' -and $_.Name -match '^\$\d\S*$' } | ForEach-Object { $_.Name }) -join ' '
New-LogLines | Out-Null
$after = Wait-Ui $proc.Id { param($ui)
    (@($ui | Where-Object { $_.Type -eq 'Text' -and $_.Name -match '^\$\d\S*$' } | ForEach-Object { $_.Name }) -join ' ') -ne $moneyBefore } 35
$l = @(Read-LogUntil { param($l) (Any $l 'sync: success') -and (Any $l 'classic usage: drawn again alone') })
$watch = @('^设置$', '^更新数据$', '^关闭$')
$kept = @($watch | Where-Object {
    $b = FindButton $before $_
    $a = FindButton $after $_
    $b -and $a -and $b.Id -and $b.Id -eq $a.Id
})
$syncBefore = $before | Where-Object { $_.Type -eq 'Text' -and $_.Name -match '^上次同步: ' } | Select-Object -First 1
$syncAfter = if ($syncBefore) { $after | Where-Object { $_.Id -eq $syncBefore.Id } | Select-Object -First 1 }
$moneyAfter = @($after | Where-Object { $_.Type -eq 'Text' -and $_.Name -match '^\$\d\S*$' } | ForEach-Object { $_.Name }) -join ' '
Add-Result 'U20 经典面板后端自己同步后读数变了：只重画用量区（花费换了），页头设置、页脚更新数据和关闭都没换，同步时间原地换字' (
    (Any $l 'sync: success') -and (Any $l 'classic usage: drawn again alone') -and $kept.Count -eq $watch.Count -and
    $moneyBefore -and $moneyAfter -ne $moneyBefore -and $syncAfter -and $syncAfter.Name -eq '上次同步: 刚刚') @(
    @($l) + "kept $($kept.Count)/$($watch.Count): $($kept -join ' ')" + "money: '$moneyBefore' -> '$moneyAfter'" +
    "sync: '$($syncBefore.Name)' -> '$($syncAfter.Name)' (id $($syncBefore.Id))")
Shot 'classic-sync-moves-usage'

# --- The subscription chip: 「Codex ×」 beside the title, × back to all --------------------------
$proc = Start-Scene 'win-usage-subscription-active'
$ui = Elements $proc.Id
$clear = FindButton $ui '^取消只看Codex$'
Shot 'subscription-chip'
Tap $clear
$l = New-LogLines
$ui = Elements $proc.Id
Add-Result 'U17 订阅胶囊：标题旁「Codex ×」，点 × 回到全部' ([bool]$clear -and (Any $l 'click subscription-clear') -and -not (FindButton $ui '^取消只看Codex$')) $l

# --- A picked subscription locks the tool ----------------------------------------------------
$proc = Start-Scene '01'
$ui = Elements $proc.Id
Tap (Find $ui '^Codex，Plus，')
$ui = Elements $proc.Id
Tap (FindButton $ui '^筛选$')
$ui = Elements $proc.Id
$tool = Find $ui '^工具 Codex$'
Add-Result 'U14 点 Codex 那一行：工具一行锁在 Codex，点不了' ([bool]$tool -and -not $tool.Enabled) @()
Shot 'locked-tool'

# The text in all three surfaces keeps the end of a long terminal name.
$proc = Start-Scene 'win-usage-long-terminal'
$hostName = 'build-server-shanghai-02.internal'
$hostPattern = [regex]::Escape($hostName)
$ui = Elements $proc.Id
$option = FindButton $ui "^$hostPattern$"
$optionTail = Has-LabelTail $ui $option 'ternal'
Tap $option
$ui = Elements $proc.Id
$valueTail = Has-LabelTail $ui (FindButton $ui "^终端 $hostPattern$") 'ternal'
Shot 'long-terminal-menu'
Key 0x1B
Pump 700
$ui = Elements $proc.Id
$chipTail = Has-LabelTail $ui (FindButton $ui "^$hostPattern$") 'ternal'
Shot 'long-terminal-chip'
Add-Result 'U16 终端长名称：菜单选项、当前值和胶囊都保留尾部' ($optionTail -and $valueTail -and $chipTail) @("option=$optionTail value=$valueTail chip=$chipTail")

Stop-App
$all = if (Test-Path $log) { @(Get-Content $log -Encoding utf8) } else { @() }
$bad = @($all | Where-Object { $_ -match 'unhandled|launch failed|backend: native' })
Add-Result 'U15 整个过程走假后端、没有未处理的异常' ($bad.Count -eq 0 -and [bool]($all | Where-Object { $_ -match 'backend: fake \(win-usage-today\)' })) $bad
Write-Summary (Join-Path $OutDir 'usage-smoke-results.json')
if ($script:Results | Where-Object { -not $_.Pass }) { exit 1 }
