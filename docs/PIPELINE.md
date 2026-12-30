# 处理流程

本文记录 0.3.2 / 2578 国服包的完整处理方式。仓库只保存工具源码和脚本，
APK、PAK、贴图、模型、音频和地图数据都不进入 git。

## 目录约定

```text
repo/
  scripts/                 处理脚本
  tools/                   自有工具源码
  external/                第三方源码，git 忽略
  .tools/                  编译产物和下载的工具，git 忽略
  work/                    解包和中间文件，git 忽略
  output/                  最终导出，git 忽略
```

## 1. 准备工具

```bash
./scripts/00_setup_tools.sh
```

固定依赖版本：

| 工具 | 版本或 commit | 用途 |
| --- | --- | --- |
| CUE4Parse | `1021e392e88be75a603a1fd05e67e99f4daa8acb` | UE4 资源解析、贴图和模型转换 |
| repak | `355b5f62f51959c7cc6dd5a51708646ef483065d` | PAK 读写 |
| bnkextr | `c44c42451cb2435554515c039e21244c8e39bf7b` | Wwise BNK 拆分 |
| vgmstream | `r2168` | WEM 转 WAV |
| Apktool | `2.9.3` | APK 反编译 |
| UAssetAPI | NuGet `1.1.0` | UE4 属性 JSON |

如果 GitHub 访问慢，先设置：

```bash
export HTTPS_PROXY=http://127.0.0.1:7893
export HTTP_PROXY=http://127.0.0.1:7893
```

## 2. APK、OBB 和 PAK

```bash
./scripts/01_extract_apk.sh /path/to/original-0.3.2_2578.apk work
```

流程：

1. `unzip` 解开 APK 到 `work/apk`。
2. Apktool 解码到 `work/apk-decoded`，用于查看 AndroidManifest、资源和 smali。
3. `assets/main.obb.png` 实际是 ZIP 容器，解到 `work/obb`。
4. 取出 `ShadowTrackerExtra-Android_ETC2.pak`，原始副本放 `work/pak-original`。
5. 复制到 `work/pak-clean`，把尾部 4 字节改成标准 UE4 magic。
6. 用打过补丁的 repak 解包。

预期 PAK 大小：

```text
663,975,148 bytes
```

预期完整解包：

```text
25,563 files
```

## 3. PAK magic 与 XOR

标准 UE4 PAK 尾巴：

```text
e1 12 6f 5a
```

这个腾讯包的尾巴：

```text
16 12 17 20
```

仅修改 magic 后，repak 还会因为 entry 的 encrypted 标记而验证失败。这个包
没有使用 AES，而是对 entry 数据逐字节异或：

```text
plain = encrypted ^ 0x79
```

`tools/repak-xor.patch` 在 `repak/src/entry.rs` 里把 AES 分支换成上述 XOR，
然后按原始 `compressed` 长度截断。脚本会在固定提交上应用补丁并重新编译。

## 4. 资源转换

```bash
./scripts/02_export_assets.sh work output
```

主要命令：

```bash
dotnet .tools/pubgextract/pubgextract.dll work/pak-clean output/.tmp-textures textures
dotnet .tools/pubgextract/pubgextract.dll work/pak-clean output/.tmp-models models
dotnet .tools/uassetjson/UAssetJson.dll batch work/pak-clean output/13_Properties_JSON
dotnet .tools/pubgextract/pubgextract.dll work/pak-clean output/.tmp-localization locres
```

CUE4Parse 会在输出中加一层输入目录名，例如：

```text
Textures/pak-clean/ShadowTrackerExtra/...
Models/pak-clean/ShadowTrackerExtra/...
```

脚本会自动去掉这一层，把内容移动为：

```text
output/02_Textures_PNG/ShadowTrackerExtra/...
output/03_Models_GLTF/ShadowTrackerExtra/...
```

分类规则：

| 输出目录 | 来源 |
| --- | --- |
| `02_Textures_PNG` | CUE4Parse 贴图导出 |
| `03_Models_GLTF` | CUE4Parse 静态、骨骼模型和动画导出 |
| `04_Maps` | `Content/Maps/PUBG_Forest` 和高度图 |
| `05_Audio_WAV` | BNK 内 WEM 和独立 WEM 的转码 |
| `06_Audio_Wwise_Banks` | 原始 BNK 和 bnkextr 拆出的 WEM |
| `07_Audio_Standalone_WEM` | `Content/WwiseAudio` 下的独立 WEM |
| `08_Video` | APK 和 PAK 中的视频文件 |
| `09_Data_CSV` | `Content/lua/LuaCSV/*.csv` |
| `10_Scripts_Lua` | PAK 中全部 Lua |
| `11_Config_Text` | ini、xml、本地化 JSON |
| `12_UI_Images_Fonts` | UI 贴图和字体 |
| `13_Properties_JSON` | UAssetAPI 属性 JSON |
| `14_UE4_Raw_Packages` | uasset、uexp、ubulk、umap |
| `15_Other_Raw` | 未归类的原始文件 |
| `16_Complete_Raw_Dump` | 完整原始解包 |

## 5. 地图场景导出

```bash
PUBG_MAP='Maps/PUBG_Forest/' \
PUBG_MESHROOT="$PWD/output/03_Models_GLTF" \
dotnet .tools/pubgextract/pubgextract.dll \
  "$PWD/work/pak-clean" \
  "$PWD/work/MapScene" \
  mapscene
```

遍历的关卡：

- `PUBG_Forest.umap`
- `PUBG_Forest_xN_yN.umap`

输出 `work/MapScene/scene.json`，坐标仍是每个地块的局部坐标。

## 6. 转成全局场景

```bash
python3 scripts/03_prepare_map_viewer.py --work work --output output
```

转换规则：

```text
世界边长 = 8064 米
地块边长 = 1008 米
globalX = localX + tileX * 1008
globalZ = localZ + (7 - tileY) * 1008
```

过滤掉：

- `/Maps/` 下的地图自身对象
- `/Meshs/LandScape/` 地形网格
- `/Meshs/Road/` 道路网格
- 缩放绝对值大于 200 的巨型对象

生成：

```text
output/04_Maps/3D/scene-global.json
output/04_Maps/3D/proxies.json
output/04_Maps/3D/places.json
output/04_Maps/3D/index.html
output/04_Maps/3D/viewer.js
output/04_Maps/3D/vendor/
output/04_Maps/PUBG_Forest.raw
output/04_Maps/PUBG_Forest_heightmap_16bit.png
output/04_Maps/PUBG_Forest_heightmap_preview.png
```

验证值：

```text
instances 24437
meshes    266
proxies   51
places    45
```

## 7. 高度图和地名

原始高度图：

```text
ShadowTrackerExtra/Content/Heightmaps/PUBG_Forest.raw
2017 × 2017 uint16 little-endian
```

世界高度：

```text
height = raw * 0.00785744707 - 257.031857
```

地名来源是公开的 `pubg-map-tool` 项目，数据存放在：

```text
tools/viewer/places-public-map-tool.json
```

脚本只读取 x/z，然后用高度图计算 y，并额外抬高 15 米作为标注位置。

## 8. 运行查看器

```bash
./scripts/04_serve_viewer.sh output 8188
```

浏览器打开：

```text
http://127.0.0.1:8188/04_Maps/3D/
```

查看器必须通过 HTTP 打开，不能直接双击 `index.html`，否则浏览器会拒绝加载
heightmap、GLB 和贴图。

## 限制

- 只针对 0.3.2 / 2578 国服海岛图，其他版本需要重新确认 PAK magic、XOR
  和地图资源路径。
- 贴图是 Android ETC2/ASTC 移动端资源，按 `DesktopMobile` 平台解码。
- 只有骨骼的 glTF 和动画无法完整导出，原始资产仍保存在原始包目录。
- 3D 场景是静态摆放结果，不包含玩家、载具、动画和游戏逻辑。
