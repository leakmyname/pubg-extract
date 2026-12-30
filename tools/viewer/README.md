# 海岛图浏览器 3D 场景

这个目录是查看器源码。`scripts/03_prepare_map_viewer.py` 会把这里复制到
输出目录，并生成场景所需的 JSON 文件。

## 启动

在仓库根目录完成提取后执行：

```bash
./scripts/04_serve_viewer.sh output 8188
```

打开 `http://127.0.0.1:8188/04_Maps/3D/`。

## 场景内容

- 地形：`../PUBG_Forest.raw`，2017×2017 的 16 位高度图，浏览器实时生成
  384×384 网格。
- 地表贴图：`../../02_Textures_PNG/.../Bro_Island_Satllite.png`。
- 烘焙建筑：`proxies.json` 中列出的 51 个 `SM_PROXY_PUBG_Forest_*_LOD1` 地图块。
- 高精度小物件：`scene-global.json` 中 266 种模型、24,437 个实例；默认关闭，可在界面打开。
- 地名：`places.json` 中的 45 个中文地点。

## 文件

| 文件 | 用途 |
| --- | --- |
| `index.html` | 3D 查看器页面 |
| `viewer.js` | Three.js 场景组装、模型加载、地形生成和交互 |
| `vendor/` | 本地 Three.js、GLTFLoader 和 OrbitControls |
| `places-public-map-tool.json` | 公开地图工具提供的地点名称和平面坐标 |

生成后的输出目录还会包含：

| 文件 | 用途 |
| --- | --- |
| `scene-global.json` | 所有道具实例的全局坐标、旋转和缩放 |
| `scene.json` | CUE4Parse 世界遍历导出的原始场景数据（地块局部坐标） |
| `proxies.json` | LOD1 烘焙地图块清单，由导出目录自动扫描生成 |
| `places.json` | 根据公开地点坐标和高度图生成的 45 个地点 |

## 坐标与验证

- 地图边长：8064 米
- 单个地块边长：1008 米
- UE 厘米转米：×0.01，并交换 Y/Z 轴以匹配 glTF
- 地形高度拟合：`height = raw * 0.00785744707 - 257.031857`
- 21,851 个建筑/道具采样点与高度图拟合相关系数：`0.998`

地块坐标转换：

```text
globalX = localX + tileX * 1008
globalZ = localZ + (7 - tileY) * 1008
```

## 限制

- 烘焙建筑使用 LOD1，远看和全图浏览完整，但靠近后细节低于游戏原版。
- 高精度小物件模式能补充独立道具，但原包里部分大型蓝图建筑的内部组件没有单独序列化，仍以 LOD1 烘焙块为准。
- 场景保存的是静态摆放结果，不包含车辆、玩家、动画和游戏逻辑。
- 当前输出的贴图和模型分别位于 `02_Textures_PNG` 和 `03_Models_GLTF`，
  不能只复制 `04_Maps` 目录使用。
