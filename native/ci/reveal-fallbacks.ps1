# Each open keeps the panel cloaked until its card's first frame is presented (OpeningFrame) and
# has a 1 s fallback (FlyoutController). The fallback is a last resort: a warning for every open
# that used it, and a count of how the opens were revealed (a Rendered event, a look again, the
# 300 ms timeout), so either becoming the rule shows on the run page. The UI thread's own lines
# (#158: an open step over 500 ms or all of them over 1 s, a tray icon rect over 200 ms, the thread
# not answering for 1 s) are warnings too, and how long a stall lasted is a notice. So is a file
# write over 500 ms (WriteQueue): the runner's disk, which the UI thread no longer waits for. Reads
# the rolled-over shell.old.log as well. Never fails the job.
param([Parameter(Mandatory = $true)][string]$OutDir)
$logs = @(Get-ChildItem -Path $OutDir -Recurse -File -ErrorAction SilentlyContinue | Where-Object { $_.Name -in 'shell.log', 'shell.old.log' })
$lines = @(foreach ($log in $logs) { Select-String -Path $log.FullName -Pattern 'revealBy=|reveal fallback|open steps slow|tray icon rect slow|ui thread stalled|ui thread answering again|file write slow' })
$shows = @($lines | Where-Object { $_.Line -match 'revealBy=' })
$byLook = @($shows | Where-Object { $_.Line -match 'revealBy=look' })
$timeouts = @($shows | Where-Object { $_.Line -match 'reveal=timeout' })
$fallbacks = @($lines | Where-Object { $_.Line -match 'reveal fallback' })
Write-Host ("opens revealed: {0}; by a look again: {1}; at the 300 ms timeout: {2}; by the fallback: {3}" -f
    $shows.Count, $byLook.Count, $timeouts.Count, $fallbacks.Count)
foreach ($f in $fallbacks) { Write-Host "::warning::reveal fallback in $($f.Path): $($f.Line.Trim())" }
$slow = @($lines | Where-Object { $_.Line -match 'open steps slow|tray icon rect slow|ui thread stalled' })
Write-Host ("UI thread lines (open step over 500 ms or open over 1 s, tray icon rect over 200 ms, no answer for 1 s): {0}" -f $slow.Count)
foreach ($hit in $slow) { Write-Host "::warning::slow UI thread in $($hit.Path): $($hit.Line.Trim())" }
foreach ($back in @($lines | Where-Object { $_.Line -match 'ui thread answering again' })) { Write-Host "::notice::UI thread back in $($back.Path): $($back.Line.Trim())" }
foreach ($held in @($lines | Where-Object { $_.Line -match 'file write slow' })) { Write-Host "::notice::slow disk in $($held.Path): $($held.Line.Trim())" }
exit 0
