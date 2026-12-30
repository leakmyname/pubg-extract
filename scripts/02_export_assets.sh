#!/usr/bin/env bash
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
TOOLS="$ROOT/.tools"
WORK="${1:-$ROOT/work}"
OUT="${2:-$ROOT/output}"

if [[ ! -d "$WORK/pak-clean" ]]; then
  echo "找不到 $WORK/pak-clean，请先运行 scripts/01_extract_apk.sh" >&2
  exit 1
fi

if [[ ! -f "$TOOLS/pubgextract/pubgextract.dll" ]]; then
  echo "找不到 PubgExtract，请先运行 scripts/00_setup_tools.sh" >&2
  exit 1
fi

WORK="$(realpath "$WORK")"
OUT="$(realpath -m "$OUT")"
PAK_ROOT="$WORK/pak-clean"

if [[ -f "$TOOLS/env.sh" ]]; then
  # shellcheck source=/dev/null
  source "$TOOLS/env.sh"
fi

DOTNET="${PUBG_DOTNET:-dotnet}"
PUBG_DLL="$TOOLS/pubgextract/pubgextract.dll"
UASSET_DLL="$TOOLS/uassetjson/UAssetJson.dll"

mkdir -p \
  "$OUT/02_Textures_PNG" \
  "$OUT/03_Models_GLTF" \
  "$OUT/04_Maps" \
  "$OUT/05_Audio_WAV" \
  "$OUT/06_Audio_Wwise_Banks" \
  "$OUT/07_Audio_Standalone_WEM" \
  "$OUT/08_Video" \
  "$OUT/09_Data_CSV" \
  "$OUT/10_Scripts_Lua" \
  "$OUT/11_Config_Text" \
  "$OUT/12_UI_Images_Fonts" \
  "$OUT/13_Properties_JSON" \
  "$OUT/14_UE4_Raw_Packages" \
  "$OUT/15_Other_Raw" \
  "$OUT/16_Complete_Raw_Dump"

unwrap_tree() {
  local source="$1"
  local destination="$2"

  [[ -d "$source" ]] || return 0

  # CUE4Parse 会把输入目录名（例如 pak-clean）放在导出路径最前面一层，
  # 这一层要去掉，但更深的目录结构要原样保留。
  local entries=("$source"/*)
  if [[ ${#entries[@]} -eq 1 && -d "${entries[0]}" ]]; then
    source="${entries[0]}"
  fi

  mkdir -p "$destination"
  cp -a "$source/." "$destination/"
}

copy_extension() {
  local source="$1"
  local extension="$2"
  local destination="$3"
  local flatten="${4:-false}"

  mkdir -p "$destination"
  while IFS= read -r -d '' file; do
    local relative="${file#"$source"/}"
    local target
    if [[ "$flatten" == "true" ]]; then
      target="$destination/$(basename "$file")"
    else
      target="$destination/$relative"
      mkdir -p "$(dirname "$target")"
    fi
    cp -f "$file" "$target"
  done < <(find "$source" -type f -iname "*.$extension" -print0)
}

copy_ui_images() {
  local source="$1"
  local destination="$2"
  mkdir -p "$destination"
  while IFS= read -r -d '' file; do
    local relative="${file#"$source"/}"
    case "$relative" in
      */Arts/UI/*|*/UMG/*|*/Font/*|*/Fonts/*|*/EngineFonts/*)
        mkdir -p "$destination/$(dirname "$relative")"
        cp -f "$file" "$destination/$relative"
        ;;
    esac
  done < <(find "$source" -type f \( -iname '*.png' -o -iname '*.jpg' -o -iname '*.jpeg' -o -iname '*.ttf' -o -iname '*.otf' \) -print0)
}

run_export() {
  local mode="$1"
  local destination="$2"
  mkdir -p "$destination"
  echo "[pubgextract] $mode"
  PUBG_MAP='Maps/PUBG_Forest/' \
  PUBG_MESHROOT="$OUT/03_Models_GLTF" \
    "$DOTNET" "$PUBG_DLL" "$PAK_ROOT" "$destination" "$mode"
}

echo "[1/8] 导出贴图"
TEXTURE_TMP="$OUT/.tmp-textures"
rm -rf "$TEXTURE_TMP"
run_export textures "$TEXTURE_TMP"
unwrap_tree "$TEXTURE_TMP/Textures" "$OUT/02_Textures_PNG"
rm -rf "$TEXTURE_TMP"

echo "[2/8] 导出模型"
MODEL_TMP="$OUT/.tmp-models"
rm -rf "$MODEL_TMP"
run_export models "$MODEL_TMP"
unwrap_tree "$MODEL_TMP/Models" "$OUT/03_Models_GLTF"
rm -rf "$MODEL_TMP"

echo "[3/8] 导出属性 JSON"
if [[ -f "$UASSET_DLL" ]]; then
  "$DOTNET" "$UASSET_DLL" batch "$PAK_ROOT" "$OUT/13_Properties_JSON"
else
  echo "警告：缺少 UAssetJson，跳过属性 JSON" >&2
fi

echo "[4/8] 导出本地化文本"
LOC_TMP="$OUT/.tmp-localization"
rm -rf "$LOC_TMP"
run_export locres "$LOC_TMP"
unwrap_tree "$LOC_TMP/Localization" "$OUT/11_Config_Text/Localization"
rm -rf "$LOC_TMP"

echo "[5/8] 分类原始文件"
copy_extension "$PAK_ROOT" "csv" "$OUT/09_Data_CSV" true
copy_extension "$PAK_ROOT" "lua" "$OUT/10_Scripts_Lua" true
copy_extension "$PAK_ROOT" "ini" "$OUT/11_Config_Text" false
copy_extension "$PAK_ROOT" "xml" "$OUT/11_Config_Text" false
copy_extension "$PAK_ROOT" "mp4" "$OUT/08_Video" false
copy_extension "$WORK/apk" "mp4" "$OUT/08_Video" false

for extension in uasset uexp ubulk umap; do
  copy_extension "$PAK_ROOT" "$extension" "$OUT/14_UE4_Raw_Packages" false
done

copy_ui_images "$OUT/02_Textures_PNG" "$OUT/12_UI_Images_Fonts"
copy_extension "$PAK_ROOT" "ttf" "$OUT/12_UI_Images_Fonts" false
copy_extension "$PAK_ROOT" "otf" "$OUT/12_UI_Images_Fonts" false
copy_extension "$PAK_ROOT" "json" "$OUT/11_Config_Text" false

for extension in locres locmeta ttf otf ini xml json bnk wem shader icu uplugin bytes; do
  copy_extension "$PAK_ROOT" "$extension" "$OUT/15_Other_Raw" false
done

echo "[6/8] 复制地图、高度图和完整原始包"
MAP_SOURCE="$PAK_ROOT/ShadowTrackerExtra/Content/Maps/PUBG_Forest"
if [[ -d "$MAP_SOURCE" ]]; then
  mkdir -p "$OUT/04_Maps/ShadowTrackerExtra/Content/Maps"
  cp -a "$MAP_SOURCE" "$OUT/04_Maps/ShadowTrackerExtra/Content/Maps/"
else
  echo "警告：找不到 $MAP_SOURCE" >&2
fi

HEIGHTMAP="$PAK_ROOT/ShadowTrackerExtra/Content/Heightmaps/PUBG_Forest.raw"
if [[ -f "$HEIGHTMAP" ]]; then
  cp -f "$HEIGHTMAP" "$OUT/04_Maps/PUBG_Forest.raw"
else
  echo "警告：找不到高度图 $HEIGHTMAP" >&2
fi

(
  cd "$PAK_ROOT"
  tar --exclude='*.pak' -cf - .
) | (
  cd "$OUT/16_Complete_Raw_Dump"
  tar -xf -
)

echo "[7/8] 拆 Wwise BNK 并转换音频"
BNKEXTR="$TOOLS/bnkextr"
VGMSTREAM="$TOOLS/vgmstream-cli"
WWISE_PREFIX="ShadowTrackerExtra/Content/WwiseAudio/"

if [[ -x "$BNKEXTR" ]]; then
  while IFS= read -r -d '' bnk; do
    relative="${bnk#"$PAK_ROOT"/}"
    relative="${relative#"$WWISE_PREFIX"}"
    target_dir="$OUT/06_Audio_Wwise_Banks/$(dirname "$relative")"
    mkdir -p "$target_dir"
    cp -f "$bnk" "$target_dir/"
    (
      cd "$target_dir"
      "$BNKEXTR" "$(basename "$bnk")" >/dev/null 2>&1 || true
    )
  done < <(find "$PAK_ROOT" -type f -iname '*.bnk' -print0)
else
  echo "警告：缺少 bnkextr，跳过 BNK 拆分" >&2
fi

while IFS= read -r -d '' wem; do
  relative="${wem#"$PAK_ROOT"/}"
  case "$relative" in
    "$WWISE_PREFIX"*)
      relative="${relative#"$WWISE_PREFIX"}"
      target_dir="$OUT/07_Audio_Standalone_WEM/$(dirname "$relative")"
      mkdir -p "$target_dir"
      cp -f "$wem" "$target_dir/"
      ;;
  esac
done < <(find "$PAK_ROOT" -type f -iname '*.wem' -print0)

if [[ -x "$VGMSTREAM" ]]; then
  while IFS= read -r -d '' wem; do
    relative="${wem#"$OUT/06_Audio_Wwise_Banks"/}"
    target="$OUT/05_Audio_WAV/Banks/${relative%.wem}.wav"
    mkdir -p "$(dirname "$target")"
    "$VGMSTREAM" -o "$target" "$wem" >/dev/null 2>&1 || true
  done < <(find "$OUT/06_Audio_Wwise_Banks" -type f -iname '*.wem' -print0)

  while IFS= read -r -d '' wem; do
    relative="${wem#"$OUT/07_Audio_Standalone_WEM"/}"
    target="$OUT/05_Audio_WAV/Standalone/${relative%.wem}.wav"
    mkdir -p "$(dirname "$target")"
    "$VGMSTREAM" -o "$target" "$wem" >/dev/null 2>&1 || true
  done < <(find "$OUT/07_Audio_Standalone_WEM" -type f -iname '*.wem' -print0)
else
  echo "警告：缺少 vgmstream-cli，跳过 WEM 转 WAV" >&2
fi

echo "[8/8] 生成场景数据"
MAP_SCENE="$WORK/MapScene"
rm -rf "$MAP_SCENE"
PUBG_MAP='Maps/PUBG_Forest/' PUBG_MESHROOT="$OUT/03_Models_GLTF" \
  "$DOTNET" "$PUBG_DLL" "$PAK_ROOT" "$MAP_SCENE" mapscene

echo "导出完成：$OUT"
