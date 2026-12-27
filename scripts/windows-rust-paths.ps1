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

# Remap paths for this build only; encoded arguments preserve spaces in paths.
function Invoke-VibeRustPathRemapping {
  param(
    [Parameter(Mandatory = $true)][string]$Workspace,
    [Parameter(Mandatory = $true)][scriptblock]$Build
  )
  $oldEncoded = [Environment]::GetEnvironmentVariable('CARGO_ENCODED_RUSTFLAGS', 'Process')
  $oldFlags = [Environment]::GetEnvironmentVariable('RUSTFLAGS', 'Process')
  $separator = [string][char]31
  $flags = @()
  if ($null -ne $oldEncoded) {
    if ($oldEncoded.Length) { $flags += $oldEncoded.Split([char]31) }
  } elseif (-not [string]::IsNullOrWhiteSpace($oldFlags)) {
    $flags += @($oldFlags -split '\s+' | Where-Object { $_.Length })
  }
  $roots = @(
    @{ Source = $env:USERPROFILE; Destination = '/vbu/home' },
    @{ Source = $env:CARGO_HOME; Destination = '/vbu/cargo' },
    @{ Source = $env:RUSTUP_HOME; Destination = '/vbu/rustup' },
    @{ Source = $Workspace; Destination = '/vbu/source' }
  )
  foreach ($root in $roots) {
    if ([string]::IsNullOrWhiteSpace($root.Source)) { continue }
    $source = [IO.Path]::GetFullPath($root.Source).TrimEnd('\', '/')
    foreach ($variant in @($source, $source.Replace('\', '/')) | Select-Object -Unique) {
      $flags += '--remap-path-prefix'
      $flags += "$variant=$($root.Destination)"
    }
  }
  try {
    [Environment]::SetEnvironmentVariable('CARGO_ENCODED_RUSTFLAGS', ($flags -join $separator), 'Process')
    & $Build
  } finally {
    if ($null -eq $oldEncoded) { Remove-Item Env:CARGO_ENCODED_RUSTFLAGS -ErrorAction SilentlyContinue }
    else { [Environment]::SetEnvironmentVariable('CARGO_ENCODED_RUSTFLAGS', $oldEncoded, 'Process') }
    if ($null -eq $oldFlags) { Remove-Item Env:RUSTFLAGS -ErrorAction SilentlyContinue }
    else { [Environment]::SetEnvironmentVariable('RUSTFLAGS', $oldFlags, 'Process') }
  }
}
