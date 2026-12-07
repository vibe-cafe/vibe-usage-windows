# Each open keeps the panel cloaked until its card's first frame is presented (OpeningFrame) and
# has a 1 s fallback (FlyoutController). The fallback is a last resort: a warning for every open
# that used it, and a count of how the opens were revealed (a Rendered event, a look again, the
# 300 ms timeout), so either becoming the rule shows on the run page. Never fails the job.
param([Parameter(Mandatory = $true)][string]$OutDir)
$logs = @(Get-ChildItem -Path $OutDir -Recurse -Filter 'shell.log' -ErrorAction SilentlyContinue)
$lines = @(foreach ($log in $logs) { Select-String -Path $log.FullName -Pattern 'revealBy=|reveal fallback' })
$shows = @($lines | Where-Object { $_.Line -match 'revealBy=' })
$byLook = @($shows | Where-Object { $_.Line -match 'revealBy=look' })
$timeouts = @($shows | Where-Object { $_.Line -match 'reveal=timeout' })
$fallbacks = @($lines | Where-Object { $_.Line -match 'reveal fallback' })
Write-Host ("opens revealed: {0}; by a look again: {1}; at the 300 ms timeout: {2}; by the fallback: {3}" -f
    $shows.Count, $byLook.Count, $timeouts.Count, $fallbacks.Count)
foreach ($f in $fallbacks) { Write-Host "::warning::reveal fallback in $($f.Path): $($f.Line.Trim())" }
exit 0
