# Puts each Windows panel screenshot beside the Mac render of the same scene
# (vibe-usage-app PanelSnapshotTests, 「NN-<title>.png」 from the
# mac-reference job). Left: the Mac panel at the Windows scale (its 2× render
# drawn at -Tag percent, the design board's margin cut off). Right: Windows at
# original size.
#
# A Windows scene pairs by its id: 「NN」 or 「NN-…」 is the Mac number. Older
# ids pair through panel-compare-legacy.psd1 until #145 W2–W4 rename them;
# win-* and the rest have no Mac counterpart and are left out. -PairMap names
# the pairs outright instead (the classic panel's screenshots beside
# ClassicPanelSnapshotTests, whose renders have no board: -MacMargin 0). Reads
# image files only: no app start, no network. Writes <OutDir>/<file>.png,
# pairs.json and, on Actions, a line to the job summary.
param(
    # Folders of Windows screenshots (<id>.png, titles from scenes.json when present).
    [Parameter(Mandatory = $true)][string[]]$WinDir,
    [Parameter(Mandatory = $true)][string]$MacDir,
    [Parameter(Mandatory = $true)][string]$OutDir,
    [string]$Tag = '100',
    [string]$Label = 'Mac 新版',
    [string]$Legacy = (Join-Path $PSScriptRoot 'panel-compare-legacy.psd1'),
    # Windows id → Mac number; when given, only these pair and the legacy file is not read.
    [hashtable]$PairMap,
    # Points of design board around the Mac panel in its renders.
    [int]$MacMargin = 24,
    # The Mac job did not finish (often no Mac runner was free): without its renders, warn and skip.
    [switch]$MacMayBeMissing
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

# PanelSnapshot in PanelSnapshotTests.swift: 2× renders, 24 pt of board around the panel.
$MacPixelsPerPoint = 2.0
$MacMarginPoints = $MacMargin
$scale = [double]$Tag / 100

$mac = @{}
foreach ($f in Get-ChildItem -LiteralPath $MacDir -Filter '*.png' -File -ErrorAction Ignore) {
    if ($f.BaseName -match '^(\d{2})-(.+)$') { $mac[$Matches[1]] = [pscustomobject]@{ File = $f.FullName; Title = $f.BaseName } }
}
if ($mac.Count -eq 0) {
    if (-not $MacMayBeMissing) { Write-Host "::error::no 「NN-<title>.png」 Mac renders at $MacDir"; exit 1 }
    $line = "$Tag%: no Mac renders at $MacDir (see mac-reference), comparison skipped"
    Write-Host "::warning::$line"
    if ($env:GITHUB_STEP_SUMMARY) { "- $line" | Add-Content -LiteralPath $env:GITHUB_STEP_SUMMARY -Encoding utf8 }
    exit 0
}

$legacyMap = if ($PairMap) { $PairMap } elseif ($Legacy -and (Test-Path -LiteralPath $Legacy)) { Import-PowerShellDataFile -LiteralPath $Legacy } else { @{} }
foreach ($id in $legacyMap.Keys) {
    if (-not $mac.ContainsKey([string]$legacyMap[$id])) { Write-Host "::warning::panel-compare-legacy.psd1: $id points at Mac $($legacyMap[$id]), which has no render" }
}

function Get-MacNumber([string]$Id) {
    if ($PairMap) { return $(if ($PairMap.ContainsKey($Id)) { [string]$PairMap[$Id] } else { $null }) }
    if ($Id -match '^(\d{2})(?!\d)') { return $Matches[1] }
    if ($legacyMap.ContainsKey($Id)) { return [string]$legacyMap[$Id] }
    return $null
}

function Compose([string]$MacFile, [string]$WinFile, [string]$OutFile, [string]$MacTitle, [string]$WinTitle) {
    $win = [System.Drawing.Image]::FromFile($WinFile)
    $macImage = [System.Drawing.Image]::FromFile($MacFile)
    try {
        $m = [int][Math]::Round($MacMarginPoints * $MacPixelsPerPoint)
        $src = [System.Drawing.Rectangle]::new($m, $m, $macImage.Width - 2 * $m, $macImage.Height - 2 * $m)
        $k = $scale / $MacPixelsPerPoint
        $mw = [int][Math]::Round($src.Width * $k)
        $mh = [int][Math]::Round($src.Height * $k)
        $gap = [int](24 * $scale); $head = [int](30 * $scale)
        $bmp = [System.Drawing.Bitmap]::new($mw + $gap + $win.Width, $head + [Math]::Max($mh, $win.Height))
        $g = [System.Drawing.Graphics]::FromImage($bmp)
        try {
            $g.Clear([System.Drawing.Color]::FromArgb(255, 8, 9, 11))
            $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
            $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
            $g.TextRenderingHint = [System.Drawing.Text.TextRenderingHint]::AntiAliasGridFit
            $font = [System.Drawing.Font]::new('Microsoft YaHei UI', [float](11 * $scale), [System.Drawing.FontStyle]::Regular, [System.Drawing.GraphicsUnit]::Pixel)
            $brush = [System.Drawing.SolidBrush]::new([System.Drawing.Color]::FromArgb(255, 160, 166, 172))
            $format = [System.Drawing.StringFormat]::new([System.Drawing.StringFormatFlags]::NoWrap)
            $format.Trimming = [System.Drawing.StringTrimming]::EllipsisCharacter
            $g.DrawString("$Label · $MacTitle", $font, $brush, [System.Drawing.RectangleF]::new([float](4 * $scale), [float](8 * $scale), [float]($mw - 4 * $scale), [float](20 * $scale)), $format)
            $g.DrawString("Windows 原生 · $WinTitle · $Tag%", $font, $brush, [System.Drawing.RectangleF]::new([float]($mw + $gap + 4 * $scale), [float](8 * $scale), [float]($win.Width - 4 * $scale), [float](20 * $scale)), $format)
            $g.DrawImage($macImage, [System.Drawing.Rectangle]::new(0, $head, $mw, $mh), $src, [System.Drawing.GraphicsUnit]::Pixel)
            $g.DrawImage($win, $mw + $gap, $head, $win.Width, $win.Height)
            $font.Dispose(); $brush.Dispose(); $format.Dispose()
        } finally { $g.Dispose() }
        $bmp.Save($OutFile, [System.Drawing.Imaging.ImageFormat]::Png)
        $bmp.Dispose()
    } finally {
        $win.Dispose(); $macImage.Dispose()
    }
}

New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$pairs = New-Object System.Collections.Generic.List[object]
$shots = 0
$failed = 0
$found = 0
foreach ($dir in $WinDir) {
    if (-not (Test-Path -LiteralPath $dir)) { Write-Host "::warning::no Windows screenshots at $dir"; continue }
    $found++
    $before = $pairs.Count
    $titles = @{}
    $manifest = Join-Path $dir 'scenes.json'
    if (Test-Path -LiteralPath $manifest) {
        foreach ($s in @(Get-Content -LiteralPath $manifest -Raw -Encoding utf8 | ConvertFrom-Json)) { $titles[$s.id] = $s.title }
    }
    foreach ($f in Get-ChildItem -LiteralPath $dir -Filter '*.png' -File | Sort-Object Name) {
        $shots++
        $id = $f.BaseName
        $number = Get-MacNumber $id
        if (-not $number) { continue }
        if (-not $mac.ContainsKey($number)) { Write-Host "::warning::$id pairs with Mac $number, which has no render"; continue }
        $legacyId = $id -notmatch '^\d{2}(?!\d)'
        $file = if ($legacyId) { "$number-$id.png" } else { "$id.png" }
        $winTitle = if ($titles[$id]) { "$id $($titles[$id])" } else { $id }
        try {
            Compose $mac[$number].File $f.FullName (Join-Path $OutDir $file) $mac[$number].Title $winTitle
            $pairs.Add([pscustomobject]@{ mac = $number; macTitle = $mac[$number].Title; win = $id; winTitle = $titles[$id]; legacy = $legacyId; file = $file })
            Write-Host "compared $file"
        } catch {
            Write-Host "::error::${id}: $_"
            $failed++
        }
    }
    if ($pairs.Count -eq $before) { Write-Host "::warning::nothing in $dir pairs with a Mac scene" }
}
if ($found -eq 0) { Write-Host "::error::none of the Windows screenshot folders exist"; exit 1 }

ConvertTo-Json -InputObject @($pairs | Sort-Object mac, win) | Set-Content (Join-Path $OutDir 'pairs.json') -Encoding utf8
$covered = @($pairs | ForEach-Object { $_.mac } | Sort-Object -Unique)
$missing = @($mac.Keys | Where-Object { $covered -notcontains $_ } | Sort-Object)
$legacyCount = @($pairs | Where-Object { $_.legacy }).Count
$line = "$Tag%: $($pairs.Count) pairs from $shots Windows screenshots ($legacyCount through old ids); Mac scenes $($covered.Count) of $($mac.Count) covered. Not yet: $($missing -join ' ')"
Write-Host $line
if ($env:GITHUB_STEP_SUMMARY) { "- $line" | Add-Content -LiteralPath $env:GITHUB_STEP_SUMMARY -Encoding utf8 }
if ($failed -gt 0) { exit 1 }
exit 0
