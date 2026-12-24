# Opens the published app on the Actions runner with the fake backend's
# sample data and saves the panel at original size with PrintWindow, one
# image per state, for side-by-side comparison with the Mac new panel.
# Runner only (see common.ps1).
param(
    [Parameter(Mandatory = $true)][string]$AppDir,
    [Parameter(Mandatory = $true)][string]$OutDir,
    [string]$Tag = '100',
    [switch]$ClassicOnly
)

. "$PSScriptRoot/common.ps1"
$script:Exe = Join-Path $AppDir 'vibe-usage-app.exe'
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$logDir = Join-Path $OutDir "logs-screenshot-$Tag"
New-Item -ItemType Directory -Force -Path $logDir | Out-Null

# Tall enough for more of the expanded panel when the runner allows it.
if (!$ClassicOnly) { Set-Resolution @('1920x1200', '1920x1080') }
Set-DarkTheme
Write-Host "os: $([Environment]::OSVersion.VersionString)"

$failed = 0
function Test-DismissButton([string]$Png, [int[]]$Visible, [int]$ProcessId) {
    $elements = [IO.Path]::ChangeExtension($Png, 'uia.txt')
    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File "$PSScriptRoot/ui-elements.ps1" -ProcessId $ProcessId -OutFile $elements
    if ($LASTEXITCODE -ne 0) { throw 'Could not read panel controls' }
    $settings = Get-ButtonRect $elements '设置'
    $button = Get-ButtonRect $elements '收起面板'
    $scale = $Visible[2] / 520.0
    if ($button[0] -le $settings[0] + $settings[2] -or
        $button[2] -lt 32 * $scale -or $button[3] -lt 32 * $scale) {
        throw "Dismiss target overlaps settings or is smaller than 32 DIP: $button"
    }
    # Look inside the hit target in the saved panel image: UIA alone would also find a blank button.
    $bmp = [Drawing.Bitmap]::new($Png)
    try {
        $cx = [int]($button[0] - $Visible[0] + $button[2] / 2)
        $cy = [int]($button[1] - $Visible[1] + $button[3] / 2)
        $radius = [int](7 * $scale)
        $ink = 0
        for ($y = $cy - $radius; $y -le $cy + $radius; $y++) {
            for ($x = $cx - $radius; $x -le $cx + $radius; $x++) {
                if ($bmp.GetPixel($x, $y).R -gt 80) { $ink++ }
            }
        }
        if ($ink -lt 5) { throw 'Dismiss glyph is missing from the panel screenshot' }
    } finally { $bmp.Dispose() }
}

# The 9 DIP disk has a check in the panel's colour inside it. Count its green
# pixels in the 12 DIP icon slot, centered about 16 DIP above the bottom.
function Test-ClassicSyncDot([string]$Png, [double]$Scale, [switch]$Light) {
    $bmp = [Drawing.Bitmap]::new($Png)
    try {
        $green = 0
        for ($y = $bmp.Height - [int](23 * $Scale); $y -lt $bmp.Height - [int](9 * $Scale); $y++) {
            for ($x = [int](16 * $Scale); $x -lt 28 * $Scale; $x++) {
                $p = $bmp.GetPixel($x, $y)
                # Dark: #33CC80 blended with the dark footer still has G > B > R.
                # Light: #0B783B, darker than dark's green (G 120 against 204); its edge pixels fade to the
                # light footer, so only the solid disk counts.
                if ($Light) { if ($p.G -ge 95 -and $p.G -le 145 -and $p.G - $p.R -ge 60 -and $p.G - $p.B -ge 30) { $green++ } }
                elseif ($p.G - $p.B -ge 30 -and $p.B - $p.R -ge 25) { $green++ }
            }
        }
        $minimum = $(if ($Light) { 28 } else { 40 }) * $Scale * $Scale
        if ($green -lt $minimum) { throw "Missing solid green sync dot in $Png ($green green pixels, expected at least $minimum)" }
    } finally { $bmp.Dispose() }
}

# -Plain: the picture only (the appearance thumbnails), without the panel checks the named cases get.
function Invoke-Case([string]$Name, [string[]]$Extra, [switch]$Plain) {
    Stop-App
    $rect = Join-Path $OutDir "$Tag-$Name.rect.txt"
    Remove-Item $rect -ErrorAction SilentlyContinue
    $appArgs = @('--fake-backend', '--test-pin', "--test-rect-file=$rect", "--test-log-dir=$logDir") + $Extra
    $proc = Start-App $appArgs
    Start-Sleep -Seconds 8
    if ($proc.HasExited) { Write-Host "::warning::${Name}: app exited early, code $($proc.ExitCode)" }
    $n = Read-Numbers $rect
    if (-not $n) {
        Write-Host "::error::${Name}: the panel did not open (no rect file)"
        $script:failed++
    } else {
        $visible = @([int]$n[1], [int]$n[2], [int]$n[3], [int]$n[4])
        Write-Host "${Name}: panel visible rect $($visible -join ' ')"
        $png = Join-Path $OutDir "$Tag-$Name.png"
        if (Save-Window $n[0] $visible $png) {
            if (-not $Plain) { try {
                if ($Name -like 'classic*') {
                    if ([Math]::Abs($visible[2] - 520 * [int]$Tag / 100) -gt 1) { throw "Unexpected DPI in $png" }
                    $elements = [IO.Path]::ChangeExtension($png, 'uia.txt')
                    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File "$PSScriptRoot/ui-elements.ps1" -ProcessId $proc.Id -OutFile $elements
                    $expected = if ($Name -like 'classic*-end') { '项目分布' } else { '预估费用' }
                    if ($LASTEXITCODE -ne 0) { throw "Could not read classic panel controls" }
                    $controls = Get-Content -Encoding utf8 -LiteralPath $elements
                    $inView = $controls | Where-Object {
                        $fields = $_ -split "`t"
                        $fields[1] -like "*$expected*" -and [int]$fields[3] -ge $visible[1] -and
                            ([int]$fields[3] + [int]$fields[5]) -le ($visible[1] + $visible[3])
                    }
                    if (!$inView) { throw "Missing visible $expected in $png" }
                    $scale = [int]$Tag / 100.0
                    Test-ClassicSyncDot $png $scale -Light:($Name -like 'classic-light*')
                    if ($Name -like 'classic*-end') {
                        # This legend value sizes to its text: six 0.6 em advances at 11 DIP.
                        $mono = $controls | Where-Object {
                            $f = $_ -split "`t"
                            $f[0] -eq 'Text' -and $f[1] -eq '577.0K' -and
                                [Math]::Abs([int]$f[4] / $scale - 39.6) -le 3
                        }
                        if (!$mono) { throw "Expected a monospace 577.0K legend value in $png" }
                    }
                } else { Test-DismissButton $png $visible $proc.Id }
            }
            catch { Write-Host "::error::${Name}: $_"; $script:failed++ } }
        } else { $script:failed++ }
        # The same area from the screen, in case PrintWindow and the composed screen ever differ.
        $full = Join-Path $OutDir "$Tag-$Name-screen-full.png"
        Save-Screen $full
    }
    Stop-App
}

# The Mac new panel's states, in dark (the light ones are the quota and usage jobs' light passes).
if (!$ClassicOnly) {
    Invoke-Case '1-collapsed' @()
    Invoke-Case '2-expanded' @('--test-expand')
    Invoke-Case '3-expanded-end' @('--test-expand', '--test-scroll-end')
    Invoke-Case '4-single' @('--test-demo=single')
}
Invoke-Case 'classic' @('--test-demo=classic')
Invoke-Case 'classic-end' @('--test-demo=classic', '--test-scroll-end')
# The classic panel in light (Settings → 外观 → 浅色, Mac ClassicPalette.light): the same checks, and the
# background beside the cards is the classic panel's own, #0A0A0A in dark and #E8E8ED in light (not the
# new panel's #131619 or #E4E6E9).
if (!$ClassicOnly) {
    Invoke-Case 'classic-light' @('--test-demo=classic', '--test-appearance=light')
    Invoke-Case 'classic-light-end' @('--test-demo=classic', '--test-appearance=light', '--test-scroll-end')
    function Get-ClassicBackground([string]$Png) {
        if (-not (Test-Path $Png)) { return $null }
        $bmp = [Drawing.Bitmap]::new($Png)
        try { return $bmp.GetPixel([int](6 * [int]$Tag / 100), [int]($bmp.Height / 2)) }
        finally { $bmp.Dispose() }
    }
    function Test-Near($Pixel, [int]$Rgb) {
        $Pixel -and [Math]::Abs($Pixel.R - (($Rgb -shr 16) -band 255)) -le 3 -and
            [Math]::Abs($Pixel.G - (($Rgb -shr 8) -band 255)) -le 3 -and [Math]::Abs($Pixel.B - ($Rgb -band 255)) -le 3
    }
    foreach ($case in @(@('classic', 0x0A0A0A), @('classic-light', 0xE8E8ED))) {
        $p = Get-ClassicBackground (Join-Path $OutDir "$Tag-$($case[0]).png")
        Write-Host "$($case[0]) background $(if ($p) { "$($p.R),$($p.G),$($p.B)" } else { 'missing' }), expected #$('{0:X6}' -f $case[1])"
        if (-not (Test-Near $p $case[1])) { Write-Host "::error::$($case[0]): not the classic panel's background"; $script:failed++ }
    }
}
# Claude's rows on the classic card from the backend's real shapes (Mac RateLimitCardView.allRows): scene 10's
# extra usage keeps 5h and 7d (5h, 7d, 额外; Fable stays off the classic card), win-claude-models folds
# 5h, 7d, Opus, Sonnet, 额外 after three rows, and win-claude-cache-reset keeps a cached 5h past its reset
# (its percentage without the time bar, Mac QuotaRow). win-desktop-* are Claude Desktop's record behind a
# read that failed or paused: the reason and the record time under its rows. Pictures to look at, without the panel checks.
if (!$ClassicOnly -and $Tag -eq '100') {
    Invoke-Case 'classic-claude-extra' @('--test-demo=10', '--test-style=classic') -Plain
    Invoke-Case 'classic-claude-models' @('--test-demo=win-claude-models', '--test-style=classic') -Plain
    Invoke-Case 'classic-claude-cache-reset' @('--test-demo=win-claude-cache-reset', '--test-style=classic') -Plain
    Invoke-Case 'classic-claude-desktop-timeout' @('--test-demo=win-desktop-timeout', '--test-style=classic') -Plain
    Invoke-Case 'classic-claude-desktop-paused' @('--test-demo=win-desktop-paused', '--test-style=classic') -Plain
}

# The panel pictures Settings → 外观 shows (Mac AppearancePanelThumbnails renders its panel off screen on
# AppearancePanelSample; Windows ships pictures of its own panel on the same sample, the scene
# 「appearance-sample」): the new and the classic panel, dark and light, at 100 % (520 DIP wide, 1x). They
# are saved under appearance-thumbnails/ and must still look like the shipped ones in
# native/src/VibeUsage.App/Assets/AppearanceThumbnails: a pixel counts when a channel moved by more than
# 8 of 255, and more than 0.1 % of the pixels (about 315 of a 520 x 606 panel) fails. Two runs of the same
# code (8c269e1 and 40b92f9, every panel screenshot at 100 %) moved at most 33 pixels that way, all of
# them a spinner's phase, which these still panels do not have; antialiasing and rounded corners move by 1-7.
# A full-width 1 px line (520 pixels), a colour block or a moved layout does not pass.
# A picture's pixels as B, G, R, A bytes.
function Get-PixelBytes([string]$Path) {
    $bmp = [Drawing.Bitmap]::new($Path)
    try {
        $data = $bmp.LockBits([Drawing.Rectangle]::new(0, 0, $bmp.Width, $bmp.Height), [Drawing.Imaging.ImageLockMode]::ReadOnly,
            [Drawing.Imaging.PixelFormat]::Format32bppArgb)
        try {
            $row = $bmp.Width * 4
            $bytes = [byte[]]::new($row * $bmp.Height)
            for ($y = 0; $y -lt $bmp.Height; $y++) {
                [Runtime.InteropServices.Marshal]::Copy([IntPtr]::Add($data.Scan0, $y * $data.Stride), $bytes, $y * $row, $row)
            }
            return , $bytes
        } finally { $bmp.UnlockBits($data) }
    } finally { $bmp.Dispose() }
}
# Pixels with a colour channel apart by more than $Level.
function Get-MovedPixels([byte[]]$P, [byte[]]$Q, [int]$Level) {
    $moved = 0; $low = 0 - $Level
    for ($i = 0; $i -lt $P.Length; $i += 4) {
        $b = [int]$P[$i] - $Q[$i]; $g = [int]$P[$i + 1] - $Q[$i + 1]; $r = [int]$P[$i + 2] - $Q[$i + 2]
        if ($b -gt $Level -or $b -lt $low -or $g -gt $Level -or $g -lt $low -or $r -gt $Level -or $r -lt $low) { $moved++ }
    }
    return $moved
}
if (!$ClassicOnly -and $Tag -eq '100') {
    $thumbs = Join-Path $OutDir 'appearance-thumbnails'
    New-Item -ItemType Directory -Force -Path $thumbs | Out-Null
    $shipped = Join-Path $PSScriptRoot '../src/VibeUsage.App/Assets/AppearanceThumbnails'
    $cases = @(
        @('thumb-modern-dark', 'modern-dark', @('--test-demo=appearance-sample')),
        @('thumb-modern-light', 'modern-light', @('--test-demo=appearance-sample', '--test-appearance=light')),
        @('thumb-classic-dark', 'classic-dark', @('--test-demo=appearance-sample', '--test-style=classic')),
        @('thumb-classic-light', 'classic-light', @('--test-demo=appearance-sample', '--test-style=classic', '--test-appearance=light'))
    )
    # Every picture is saved first; the comparisons come after, so a failing one still leaves the new pictures.
    foreach ($case in $cases) {
        Invoke-Case $case[0] $case[2] -Plain
        $shot = Join-Path $OutDir "$Tag-$($case[0]).png"
        if (Test-Path $shot) { Copy-Item $shot (Join-Path $thumbs "$($case[1]).png") -Force }
        else { Write-Host "::error::no screenshot for the $($case[1]) thumbnail"; $script:failed++ }
    }
    foreach ($case in $cases) {
        $file = "$($case[1]).png"
        $new = Join-Path $thumbs $file
        if (-not (Test-Path $new)) { continue }
        $fix = "Take appearance-thumbnails/$file from this run's native-ui-results artifact and put it at native/src/VibeUsage.App/Assets/AppearanceThumbnails/$file."
        $old = Join-Path $shipped $file
        if (-not (Test-Path $old)) { Write-Host "::error::appearance thumbnail $file is missing. $fix"; $script:failed++; continue }
        try {
            $a = [Drawing.Image]::FromFile($new); $b = [Drawing.Image]::FromFile($old)
            $now = "$($a.Width)x$($a.Height)"; $was = "$($b.Width)x$($b.Height)"; $pixels = $a.Width * $a.Height
            $a.Dispose(); $b.Dispose()
            if ($now -ne $was) { Write-Host "::error::appearance thumbnail $file is out of date: $now now, $was shipped. $fix"; $script:failed++; continue }
            $moved = Get-MovedPixels (Get-PixelBytes $new) (Get-PixelBytes $old) 8
            $limit = [int]($pixels * 0.001)
            Write-Host "appearance thumbnail ${file}: $moved of $pixels pixels moved by more than 8 (limit $limit)"
            if ($moved -gt $limit) { Write-Host "::error::appearance thumbnail $file is out of date ($moved pixels moved, limit $limit). $fix"; $script:failed++ }
        } catch { Write-Host "::error::appearance thumbnail ${file}: could not compare: $_"; $script:failed++ }
    }
}

$log = Join-Path $logDir 'shell.log'
if (Test-Path $log) {
    Write-Host '----- shell.log -----'
    Get-Content $log -Encoding utf8 | ForEach-Object { Write-Host $_ }
}
if ($failed -gt 0) { exit 1 }
