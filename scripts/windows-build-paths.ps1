# Choose the Cargo target directory for Windows builds.
function Resolve-VibeBuildPaths {
  param(
    [Parameter(Mandatory = $true)][string]$Workspace,
    [string]$CargoTargetDir = $env:CARGO_TARGET_DIR,
    [string]$LocalAppData = $env:LOCALAPPDATA
  )

  $workspacePath = [System.IO.Path]::GetFullPath($Workspace)
  $explicitTarget = -not [string]::IsNullOrWhiteSpace($CargoTargetDir)
  $target = if ($explicitTarget) {
    if ([System.IO.Path]::IsPathRooted($CargoTargetDir)) {
      [System.IO.Path]::GetFullPath($CargoTargetDir)
    } else {
      [System.IO.Path]::GetFullPath((Join-Path $workspacePath $CargoTargetDir))
    }
  } else {
    Join-Path $workspacePath 'target'
  }

  # Reserve 140 characters for Cargo's release/build/<crate-hash>/... names.
  # An explicit override is authoritative, even if it is itself long.
  $automaticShortTarget = -not $explicitTarget -and $target.Length -gt 120
  if ($automaticShortTarget) {
    if ([string]::IsNullOrWhiteSpace($LocalAppData)) {
      throw 'LOCALAPPDATA is unavailable; set CARGO_TARGET_DIR to a short writable directory.'
    }
    $sha = [System.Security.Cryptography.SHA256]::Create()
    try {
      $bytes = [System.Text.Encoding]::UTF8.GetBytes($workspacePath.TrimEnd('\', '/').ToLowerInvariant())
      $hash = ([BitConverter]::ToString($sha.ComputeHash($bytes))).Replace('-', '').Substring(0, 12).ToLowerInvariant()
    } finally {
      $sha.Dispose()
    }
    $target = Join-Path (Join-Path ([System.IO.Path]::GetFullPath($LocalAppData)) 'vbu-t') $hash
    if ($target.Length -gt 120) {
      throw 'The per-user Cargo cache path is also too long; set CARGO_TARGET_DIR explicitly to a short writable directory.'
    }
  }

  [PSCustomObject]@{
    Workspace = $workspacePath
    TargetDirectory = $target
    ExplicitTarget = $explicitTarget
    AutomaticShortTarget = $automaticShortTarget
  }
}
