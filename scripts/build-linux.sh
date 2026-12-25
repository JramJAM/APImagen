#!/usr/bin/env bash
set -euo pipefail
root="$(cd "$(dirname "$0")/.." && pwd)"
cd "$root"
target="$root/dist/linux/JAM APImagen"
support="$target/app"

dotnet restore src/APImagen.csproj --locked-mode
dotnet publish src/APImagen.csproj -c Release -r linux-x64 --self-contained true \
    -p:DebugType=None -p:DebugSymbols=false -p:NuGetLockFilePath="$root/build/Unix/publish.lock.json" \
    -o "$support"
mkdir -p "$support/docs/screenshots"
cp LICENSE README.md THIRD-PARTY-NOTICES.txt "$support/"
cp docs/screenshots/*.png "$support/docs/screenshots/"
cp docs/DEVELOPMENT.md "$support/docs/"
cp packaging/linux/launch.sh "$target/JAM APImagen"
chmod +x "$target/JAM APImagen" "$support/JAM APImagen"
printf 'Built %s\n' "$target"
