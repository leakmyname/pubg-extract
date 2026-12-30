#!/usr/bin/env bash
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
OUT="${1:-$ROOT/output}"
PORT="${2:-8188}"

if [[ ! -d "$OUT/04_Maps/3D" ]]; then
  echo "找不到 $OUT/04_Maps/3D，请先运行 scripts/03_prepare_map_viewer.py" >&2
  exit 1
fi

cd "$OUT"
echo "打开 http://127.0.0.1:${PORT}/04_Maps/3D/"
exec python3 -m http.server "$PORT" --bind 127.0.0.1
