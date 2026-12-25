# Requires PowerShell 7, Python 3.11+ and the .NET 10 SDK.
param([switch]$Verify)
$ErrorActionPreference = 'Stop'
$guard = Join-Path $PSScriptRoot '../tools/build.py'
$action = if ($Verify) { 'verify' } else { 'build' }
if (Get-Command uv -ErrorAction SilentlyContinue) {
    $pythonPath = uv python find --offline
    if ($LASTEXITCODE) { throw 'Install Python 3.11 or later.' }
    & $pythonPath -I -B $guard $action windows
} elseif (Get-Command py -ErrorAction SilentlyContinue) {
    py -3 -I -B $guard $action windows
} else {
    python -I -B $guard $action windows
}
if ($LASTEXITCODE) { throw 'JAM APImagen verification failed.' }
