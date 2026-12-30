# PUBG Mobile 0.3.2 资源提取与地图查看流程

这个仓库保存一套可以从《绝地求生：刺激战场》0.3.2（versionCode 2578）
Android 安装包中提取资源、转换模型和贴图、拆出 Wwise 音频，并生成浏览器
3D 海岛地图的脚本和工具源码。

仓库不包含 APK、OBB、PAK、UE4 原始资产、导出的模型、贴图、音频或地图数据。
仓库只提供代码、脚本、补丁和查看器。运行时需要你自行准备合法取得的 APK。

## 仓库内容

| 路径 | 用途 |
| --- | --- |
| `scripts/00_setup_tools.sh` | 下载并编译第三方工具 |
| `scripts/01_extract_apk.sh` | 解 APK、拆 OBB、修正 PAK magic、解包 PAK |
| `scripts/02_export_assets.sh` | 转换贴图、模型、JSON、表格、音频和地图 |
| `scripts/03_prepare_map_viewer.py` | 生成全局坐标场景和浏览器 3D 地图 |
| `scripts/04_serve_viewer.sh` | 在本机启动查看器 HTTP 服务 |
| `tools/PubgExtract/` | CUE4Parse 导出程序和地图场景遍历器 |
| `tools/UAssetJson/` | 用 UAssetAPI 导出 UE4 属性 JSON |
| `tools/repak-xor.patch` | repak 的 0x79 单字节 XOR 解密补丁 |
| `tools/viewer/` | Three.js 3D 地图查看器源码 |
| `docs/PIPELINE.md` | 完整流程、参数和已知限制 |

## 环境要求

- Linux x86_64
- .NET SDK 10
- Rust 工具链（`cargo`、`rustc`）
- `git`、`curl`、`unzip`、`g++`、`java`
- Python 3 和 Pillow（用于生成高度图 PNG）
- 建议至少 12 GiB 可用磁盘空间和 8 GiB 可用内存

如果本机需要代理，先设置环境变量：

```bash
export HTTPS_PROXY=http://127.0.0.1:7893
export HTTP_PROXY=http://127.0.0.1:7893
```

## 快速开始

所有命令都在仓库根目录执行。

### 1. 安装工具

```bash
./scripts/00_setup_tools.sh
```

脚本会把第三方源码放到 `external/`，把编译结果和下载的工具放到 `.tools/`。
这两个目录都不会提交到 git。

### 2. 解开 APK 和 PAK

```bash
./scripts/01_extract_apk.sh \
  /path/to/original-0.3.2_2578.apk \
  work
```

执行后得到：

```text
work/apk/
work/apk-decoded/
work/obb/
work/pak-original/ShadowTrackerExtra-Android_ETC2.pak
work/pak-clean/ShadowTrackerExtra-Android_ETC2.pak
work/pak-clean/ShadowTrackerExtra/Content/...
```

`pak-clean` 是修正了文件尾 magic 的 PAK，解包结果也在同一个目录下。

### 3. 导出资源

```bash
./scripts/02_export_assets.sh work output
```

输出目录按资源类型分开：

```text
output/02_Textures_PNG/
output/03_Models_GLTF/
output/04_Maps/
output/05_Audio_WAV/
output/06_Audio_Wwise_Banks/
output/07_Audio_Standalone_WEM/
output/08_Video/
output/09_Data_CSV/
output/10_Scripts_Lua/
output/11_Config_Text/
output/12_UI_Images_Fonts/
output/13_Properties_JSON/
output/14_UE4_Raw_Packages/
output/15_Other_Raw/
output/16_Complete_Raw_Dump/
```

### 4. 生成地图查看器

```bash
python3 scripts/03_prepare_map_viewer.py --work work --output output
```

这一步会生成：

```text
output/04_Maps/PUBG_Forest.raw
output/04_Maps/PUBG_Forest_heightmap_16bit.png
output/04_Maps/PUBG_Forest_heightmap_preview.png
output/04_Maps/3D/index.html
output/04_Maps/3D/scene-global.json
output/04_Maps/3D/proxies.json
output/04_Maps/3D/places.json
```

### 5. 打开查看器

```bash
./scripts/04_serve_viewer.sh output 8188
```

浏览器打开：

```text
http://127.0.0.1:8188/04_Maps/3D/
```

## 地图查看器

查看器包含四层：

- 2017×2017 的 16 位高度图生成的地形
- 51 个 `SM_PROXY_PUBG_Forest_*_LOD1.glb` 烘焙地图块
- 266 种独立模型、24437 处静态摆放
- 45 个中文地名

界面支持旋转、平移、缩放、俯视全图、地点跳转和图层开关。

查看器依赖两个导出目录：

```text
output/02_Textures_PNG/
output/03_Models_GLTF/
```

因此不能只把 `output/04_Maps` 单独搬走。要单独分发，需要把
`Bro_Island_Satllite.png` 和用到的 GLB 一起复制进 `04_Maps`，并修改
`scene-global.json` 里的 `satelliteTexture` 和 `meshRoot`。

## PAK 格式说明

这个版本的 `ShadowTrackerExtra-Android_ETC2.pak` 不是标准 UE4 AES 包。
它有两处特殊处理：

1. PAK 文件尾 magic 被改成腾讯格式：

   ```text
   16 12 17 20
   ```

   标准 UE4 magic 是：

   ```text
   e1 12 6f 5a
   ```

2. 被标记为加密的条目实际使用单字节 XOR：

   ```text
   byte ^= 0x79
   ```

`tools/repak-xor.patch` 修改 repak 的 entry 读取逻辑，让它处理这种格式。
补丁固定对应 repak commit `355b5f62f51959c7cc6dd5a51708646ef483065d`。

## 地图坐标

转换参数：

```text
地图边长       8064 米
单块边长       1008 米
高度图         2017×2017 uint16 little-endian
高度换算       height = raw * 0.00785744707 - 257.031857

globalX = localX + tileX * 1008
globalZ = localZ + (7 - tileY) * 1008
```

高度图原始文件在 PAK 内的路径是：

```text
ShadowTrackerExtra/Content/Heightmaps/PUBG_Forest.raw
```

地名坐标来自公开的 `pubg-map-tool` 项目，不是 APK 内容。仓库只保存地点名称和
平面坐标，查看器运行时再用高度图计算 Y 值。

## 已验证结果

在 0.3.2 / 2578 国服包上验证过：

- PAK 完整解包 25563 个文件
- 贴图 PNG、模型 GLB、属性 JSON、WAVE 文件均做过完整性检查
- 3D 地图加载 51 个烘焙块、266 种模型、24437 个实例、45 个地名
- 21851 个采样点的地形高度相关系数为 0.998
- Chromium 实际打开查看器，无控制台报错

这些检查是在最初的本地提取环境里完成的。仓库本身不包含检查用的 APK 和资源。

## 已知限制

- 只有 0.3.2 的海岛图 `PUBG_Forest`，没有后续版本的沙漠和雨林
- 24 个只含骨骼的资产无法导出独立 glTF，但属性 JSON 和原始包仍会保留
- 1184 个动画资产没有独立 glTF，动画信息在原始包和属性 JSON 中
- 部分贴图因源 mip 数据损坏无法转换，原始文件仍会保留
- 烘焙建筑使用 LOD1，远看完整，近距离细节低于游戏原版
- 查看器只显示静态场景，不包含玩家、载具、动画和游戏逻辑

## 版权

游戏资源版权归腾讯及 PUBG Corporation 所有。本仓库只用于学习、研究和
互操作工具开发，不提供游戏资源下载，也不包含 APK。

本仓库中的原创代码使用 MIT License。第三方项目的许可证见
`THIRD_PARTY_NOTICES.md`。
