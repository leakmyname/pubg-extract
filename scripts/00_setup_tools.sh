#!/usr/bin/env bash
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
EXTERNAL="$ROOT/external"
TOOLS="$ROOT/.tools"

mkdir -p "$EXTERNAL" "$TOOLS"

for command_name in git curl unzip g++ python3; do
  if ! command -v "$command_name" >/dev/null 2>&1; then
    echo "缺少命令：$command_name" >&2
    exit 1
  fi
done

log() {
  printf '[setup] %s\n' "$*"
}

download() {
  local url="$1"
  local output="$2"
  if [[ -s "$output" ]]; then
    return
  fi
  log "下载 $(basename "$output")"
  curl -fL --retry 3 --connect-timeout 20 "$url" -o "$output"
}

clone_at() {
  local url="$1"
  local dest="$2"
  local commit="$3"

  if [[ -d "$dest/.git" ]]; then
    log "更新 $(basename "$dest")"
    git -C "$dest" fetch --tags origin
  else
    log "克隆 $(basename "$dest")"
    git clone "$url" "$dest"
  fi

  if ! git -C "$dest" cat-file -e "$commit^{commit}" 2>/dev/null; then
    git -C "$dest" fetch origin "$commit"
  fi
  git -C "$dest" checkout --detach "$commit"
}

find_dotnet() {
  if command -v dotnet >/dev/null 2>&1 &&
    dotnet --list-sdks 2>/dev/null |
      awk '$1 ~ /^10\./ { found = 1 } END { exit found ? 0 : 1 }'; then
    command -v dotnet
    return
  fi
  if [[ -x "$TOOLS/dotnet/dotnet" ]] &&
    "$TOOLS/dotnet/dotnet" --list-sdks 2>/dev/null |
      awk '$1 ~ /^10\./ { found = 1 } END { exit found ? 0 : 1 }'; then
    printf '%s\n' "$TOOLS/dotnet/dotnet"
    return
  fi

  log "安装 .NET SDK 10"
  download "https://dot.net/v1/dotnet-install.sh" "$TOOLS/dotnet-install.sh"
  bash "$TOOLS/dotnet-install.sh" --channel 10.0 --install-dir "$TOOLS/dotnet" >&2
  printf '%s\n' "$TOOLS/dotnet/dotnet"
}

setup_rust() {
  if command -v cargo >/dev/null 2>&1; then
    return
  fi

  log "安装 Rust 工具链"
  export CARGO_HOME="$TOOLS/cargo"
  export RUSTUP_HOME="$TOOLS/rustup"
  download "https://sh.rustup.rs" "$TOOLS/rustup-init.sh"
  sh "$TOOLS/rustup-init.sh" -y --profile minimal
  export PATH="$CARGO_HOME/bin:$PATH"
}

DOTNET="$(find_dotnet)"
setup_rust

clone_at \
  "https://github.com/FabianFG/CUE4Parse.git" \
  "$EXTERNAL/CUE4Parse" \
  "1021e392e88be75a603a1fd05e67e99f4daa8acb"

clone_at \
  "https://github.com/trumank/repak.git" \
  "$EXTERNAL/repak" \
  "355b5f62f51959c7cc6dd5a51708646ef483065d"

clone_at \
  "https://github.com/eXpl0it3r/bnkextr.git" \
  "$EXTERNAL/bnkextr" \
  "c44c42451cb2435554515c039e21244c8e39bf7b"

PATCH="$ROOT/tools/repak-xor.patch"
if ! git -C "$EXTERNAL/repak" apply --reverse --check "$PATCH" >/dev/null 2>&1; then
  log "应用 repak 0x79 XOR 补丁"
  git -C "$EXTERNAL/repak" apply "$PATCH"
fi

log "编译 repak"
cargo build --release --manifest-path "$EXTERNAL/repak/Cargo.toml" -p repak_cli
cp -f "$EXTERNAL/repak/target/release/repak" "$TOOLS/repak"

log "编译 bnkextr"
g++ "$EXTERNAL/bnkextr/bnkextr.cpp" -std=c++17 -O2 -o "$TOOLS/bnkextr"

VG_ZIP="$TOOLS/vgmstream-linux.zip"
VG_DIR="$TOOLS/vgmstream"
download "https://github.com/vgmstream/vgmstream/releases/download/r2168/vgmstream-linux.zip" "$VG_ZIP"
if [[ ! -x "$TOOLS/vgmstream-cli" ]]; then
  rm -rf "$VG_DIR"
  mkdir -p "$VG_DIR"
  unzip -q -o "$VG_ZIP" -d "$VG_DIR"
  VG_BIN="$(find "$VG_DIR" -type f -name vgmstream-cli -print -quit)"
  if [[ -z "$VG_BIN" ]]; then
    echo "vgmstream-linux.zip 中找不到 vgmstream-cli" >&2
    exit 1
  fi
  cp -f "$VG_BIN" "$TOOLS/vgmstream-cli"
  chmod +x "$TOOLS/vgmstream-cli"
fi

download \
  "https://github.com/iBotPeaches/Apktool/releases/download/v2.9.3/apktool_2.9.3.jar" \
  "$TOOLS/apktool.jar"

log "编译 PubgExtract"
"$DOTNET" publish "$ROOT/tools/PubgExtract/PubgExtract.csproj" \
  -c Release \
  -m:1 \
  -p:ProduceReferenceAssembly=true \
  -o "$TOOLS/pubgextract"

log "编译 UAssetJson"
"$DOTNET" publish "$ROOT/tools/UAssetJson/UAssetJson.csproj" \
  -c Release \
  -m:1 \
  -p:ProduceReferenceAssembly=true \
  -o "$TOOLS/uassetjson"

if ! python3 -c 'import PIL' >/dev/null 2>&1; then
  echo "提示：没有找到 Pillow。高度图仍可导出为 RAW，但不会生成 PNG。"
  echo "可执行：python3 -m pip install Pillow"
fi

cat >"$TOOLS/env.sh" <<EOF
export PUBG_EXTRACT_ROOT="$ROOT"
export PUBG_EXTRACT_TOOLS="$TOOLS"
export PUBG_DOTNET="$DOTNET"
EOF

log "完成。工具位于 $TOOLS"
