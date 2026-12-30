#!/usr/bin/env bash
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
TOOLS="$ROOT/.tools"

APK="${1:-}"
WORK="${2:-$ROOT/work}"

if [[ -z "$APK" || ! -f "$APK" ]]; then
  echo "用法: $0 <APK 路径> [工作目录]" >&2
  exit 2
fi

if [[ ! -x "$TOOLS/repak" ]]; then
  echo "找不到 $TOOLS/repak，请先运行 scripts/00_setup_tools.sh" >&2
  exit 1
fi

APK="$(realpath "$APK")"
WORK="$(realpath -m "$WORK")"
if [[ "$WORK" == "/" ]]; then
  echo "工作目录不能是根目录" >&2
  exit 2
fi
rm -rf "$WORK/apk" "$WORK/apk-decoded" "$WORK/obb" "$WORK/pak-original" "$WORK/pak-clean"
mkdir -p "$WORK/apk" "$WORK/obb" "$WORK/pak-original" "$WORK/pak-clean"

echo "[1/5] 解压 APK"
unzip -q -o "$APK" -d "$WORK/apk"

echo "[2/5] 反编译 APK"
if [[ -f "$TOOLS/apktool.jar" ]] && command -v java >/dev/null 2>&1; then
  java -jar "$TOOLS/apktool.jar" d -f -o "$WORK/apk-decoded" "$APK" \
    >"$WORK/apktool.log" 2>&1 || {
      echo "apktool 返回错误，日志见 $WORK/apktool.log，继续处理资源包" >&2
    }
else
  echo "跳过 apktool：缺少 Java 或 .tools/apktool.jar"
fi

echo "[3/5] 解开 OBB"
OBB="$(find "$WORK/apk" -type f \( -name 'main.obb.png' -o -name 'main.*.obb.png' \) -print -quit)"
if [[ -z "$OBB" ]]; then
  echo "APK 中找不到 assets/main.obb.png" >&2
  exit 1
fi
unzip -q -o "$OBB" -d "$WORK/obb"

PAK="$(find "$WORK/obb" -type f -name '*.pak' -print -quit)"
if [[ -z "$PAK" ]]; then
  echo "OBB 中找不到 .pak 文件" >&2
  exit 1
fi

PAK_NAME="$(basename "$PAK")"
cp -f "$PAK" "$WORK/pak-original/$PAK_NAME"
cp -f "$PAK" "$WORK/pak-clean/$PAK_NAME"

PAK_SIZE="$(stat -c '%s' "$PAK")"
echo "PAK: $PAK_NAME ($PAK_SIZE bytes)"
if [[ "$PAK_SIZE" != "663975148" ]]; then
  echo "提示：这个版本预期大小为 663975148 bytes，当前包大小不同。"
fi

echo "[4/5] 修正 PAK 文件尾 magic"
python3 - "$WORK/pak-clean/$PAK_NAME" <<'PY'
import sys
from pathlib import Path

path = Path(sys.argv[1])
if path.stat().st_size < 4:
    raise SystemExit("PAK 文件过短")

tencent = bytes.fromhex("16 12 17 20")
ue4 = bytes.fromhex("e1 12 6f 5a")

with path.open("r+b") as handle:
    handle.seek(-4, 2)
    tail = handle.read(4)
    if tail == tencent:
        handle.seek(-4, 2)
        handle.write(ue4)
        print("magic: 16 12 17 20 -> e1 12 6f 5a")
    elif tail == ue4:
        print("magic: 已经是标准 UE4 格式")
    else:
        print(f"警告：未知 magic {tail.hex(' ')}，保持原样")
PY

echo "[5/5] 解包 PAK"
"$TOOLS/repak" unpack "$WORK/pak-clean/$PAK_NAME" \
  -o "$WORK/pak-clean" \
  -f

COUNT="$(find "$WORK/pak-clean" -type f ! -name '*.pak' | wc -l)"
echo "解包完成：$COUNT 个文件（参考版本为 25563 个）"
echo "输出目录：$WORK/pak-clean"
