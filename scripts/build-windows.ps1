# Requires PowerShell 7 and the .NET 10 SDK.
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$stage = Join-Path $root 'build/Windows_NT/publish'
$target = Join-Path $root 'dist/windows/JAM APImagen'
$support = Join-Path $target 'app'
$project = Join-Path $root 'src/APImagen.csproj'
$lock = Join-Path $root 'build/Windows_NT/publish.lock.json'

dotnet restore $project --locked-mode
if ($LASTEXITCODE) { throw 'Restore failed.' }
dotnet publish $project -c Release -r win-x64 --self-contained true -o $stage `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:DebugType=None -p:DebugSymbols=false "-p:NuGetLockFilePath=$lock"
if ($LASTEXITCODE) { throw 'Publish failed.' }

New-Item -ItemType Directory -Path (Join-Path $support 'docs/screenshots') -Force | Out-Null
foreach ($file in 'LICENSE','README.md','THIRD-PARTY-NOTICES.txt') {
    Copy-Item -LiteralPath (Join-Path $root $file) -Destination $support -Force
}
Copy-Item -Path (Join-Path $root 'docs/screenshots/*.png') -Destination (Join-Path $support 'docs/screenshots') -Force
Copy-Item -LiteralPath (Join-Path $root 'docs/DEVELOPMENT.md') -Destination (Join-Path $support 'docs') -Force
Copy-Item -LiteralPath (Join-Path $stage 'JAM APImagen.exe') -Destination $target -Force
Write-Output "Built $target"
