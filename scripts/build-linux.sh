#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."
case "$*" in
    "") action=build ;;
    --verify) action=verify ;;
    *) echo "Usage: bash scripts/build-linux.sh [--verify]" >&2; exit 2 ;;
esac
exec python3 -I -B tools/build.py "$action" linux
