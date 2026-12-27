# Runs on Windows PowerShell 5.1 / PowerShell 7 without downloads or a compiler.
# Exercises the Cargo wrapper with a fake cargo command.
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'windows-build-paths.ps1')
$testRoot = Join-Path ([System.IO.Path]::GetTempPath()) ('vbu-path-test-' + [Guid]::NewGuid().ToString('N'))
$previousLocation = (Get-Location).Path
$environmentNames = @('CARGO_TARGET_DIR', 'LOCALAPPDATA')
$previousEnvironment = @{}
foreach ($name in $environmentNames) { $previousEnvironment[$name] = [Environment]::GetEnvironmentVariable($name, 'Process') }
$testState = @{ Checks = 0; CargoArgs = @(); CargoTarget = ''; CargoExit = 0 }
function Assert-PathTest([bool]$Condition, [string]$Message) {
  if (-not $Condition) { throw $Message }
  $testState.Checks += 1
  Write-Host "PASS $Message"
}
try {
  New-Item -ItemType Directory -Path $testRoot -Force | Out-Null
  $shortWorkspace = Join-Path $testRoot 'source'
  $longWorkspace = Join-Path $testRoot ('long workspace ' + ('x' * 100))
  $localCache = Join-Path $testRoot 'local'
  $plain = Resolve-VibeBuildPaths -Workspace $shortWorkspace -CargoTargetDir '' -LocalAppData $localCache
  Assert-PathTest ($plain.TargetDirectory -eq (Join-Path $shortWorkspace 'target')) 'short workspaces keep target/'
  $short = Resolve-VibeBuildPaths -Workspace $longWorkspace -CargoTargetDir '' -LocalAppData $localCache
  Assert-PathTest $short.AutomaticShortTarget 'long workspaces choose a short target automatically'
  Assert-PathTest ($short.TargetDirectory.Length -le 120) 'automatic target reserves space for MSVC output names'
  $again = Resolve-VibeBuildPaths -Workspace $longWorkspace -CargoTargetDir '' -LocalAppData $localCache
  Assert-PathTest ($again.TargetDirectory -eq $short.TargetDirectory) 'target is stable across builds'
  $other = Resolve-VibeBuildPaths -Workspace ($longWorkspace + '-other') -CargoTargetDir '' -LocalAppData $localCache
  Assert-PathTest ($other.TargetDirectory -ne $short.TargetDirectory) 'different workspaces do not share targets'
  $relative = Resolve-VibeBuildPaths -Workspace $longWorkspace -CargoTargetDir 'custom-target' -LocalAppData $localCache
  Assert-PathTest ($relative.ExplicitTarget -and $relative.TargetDirectory -eq (Join-Path $longWorkspace 'custom-target')) 'relative user override is resolved against source and preserved'
  $fixtureScripts = Join-Path $longWorkspace 'scripts'
  New-Item -ItemType Directory -Path $fixtureScripts -Force | Out-Null
  foreach ($file in @('windows-build-paths.ps1', 'cargo-windows.ps1')) {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot $file) -Destination $fixtureScripts
  }
  function cargo {
    $testState.CargoArgs = @($args)
    $testState.CargoTarget = $env:CARGO_TARGET_DIR
    $global:LASTEXITCODE = $testState.CargoExit
  }
  $env:LOCALAPPDATA = $localCache
  $env:CARGO_TARGET_DIR = $null
  $testState.CargoExit = 101
  & (Join-Path $fixtureScripts 'cargo-windows.ps1') test --workspace --features external-test-diagnostics
  Assert-PathTest ($LASTEXITCODE -eq 101) 'Cargo wrapper preserves a native failure exit code'
  Assert-PathTest (($testState.CargoArgs -join '|') -eq 'test|--workspace|--features|external-test-diagnostics') 'Cargo wrapper forwards all arguments'
  Assert-PathTest ($testState.CargoTarget -eq $short.TargetDirectory) 'Cargo tests use the same automatic short target'
  Assert-PathTest ([string]::IsNullOrEmpty($env:CARGO_TARGET_DIR)) 'Cargo wrapper restores caller target environment'
  $env:CARGO_TARGET_DIR = Join-Path $testRoot 'explicit-cargo-target'
  $testState.CargoExit = 0
  & (Join-Path $fixtureScripts 'cargo-windows.ps1') check --workspace
  Assert-PathTest ($LASTEXITCODE -eq 0 -and $testState.CargoTarget -eq $env:CARGO_TARGET_DIR) 'Cargo wrapper preserves explicit target and success exit code'
  Write-Host "Build path regression: $($testState.Checks) checks passed."
} finally {
  Set-Location $previousLocation
  foreach ($name in $environmentNames) { [Environment]::SetEnvironmentVariable($name, $previousEnvironment[$name], 'Process') }
  Remove-Item -LiteralPath $testRoot -Recurse -Force -ErrorAction SilentlyContinue
}
