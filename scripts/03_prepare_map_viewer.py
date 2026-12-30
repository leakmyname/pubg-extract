#!/usr/bin/env python3
"""Turn one CUE4Parse map-scene dump into the browser viewer and heightmaps."""

from __future__ import annotations

import argparse
import array
import json
import os
import re
import shutil
import sys
from pathlib import Path

WORLD_SIZE_M = 8064.0
TILE_SIZE_M = 1008.0
HEIGHTMAP_WIDTH = 2017
HEIGHTMAP_STEP_M = 4.0
HEIGHT_SCALE_M = 0.00785744707
HEIGHT_OFFSET_M = -257.031857
WATER_LEVEL_M = -2.3
MAX_ABS_SCALE = 200.0

EXCLUDED_MESH_PARTS = (
    "/Maps/",
    "/Meshs/LandScape/",
    "/Meshs/Road/",
)

TILE_RE = re.compile(r"^(\d+)_(\d+)$")


def parse_args() -> argparse.Namespace:
    parser = argparse.ArgumentParser(
        description="Build scene-global.json, proxies.json, places.json and heightmap PNGs."
    )
    parser.add_argument("--work", required=True, help="Extraction work directory")
    parser.add_argument("--output", required=True, help="Output directory")
    parser.add_argument(
        "--places",
        default=None,
        help="Public map-tool location JSON (default: tools/viewer/places-public-map-tool.json)",
    )
    parser.add_argument(
        "--heightmap",
        default=None,
        help="Optional path to PUBG_Forest.raw",
    )
    return parser.parse_args()


def load_scene(work: Path) -> dict:
    candidates = [
        work / "MapScene" / "scene.json",
        work / "scene.json",
    ]
    for candidate in candidates:
        if candidate.is_file():
            print(f"scene: {candidate}")
            return json.loads(candidate.read_text(encoding="utf-8"))
    raise SystemExit("找不到 MapScene/scene.json，请先运行 scripts/02_export_assets.sh")


def is_excluded_mesh(mesh: str) -> bool:
    normalized = mesh.replace("\\", "/")
    return any(part in normalized for part in EXCLUDED_MESH_PARTS)


def scale_is_extreme(scale: list[float]) -> bool:
    return any(abs(float(value)) > MAX_ABS_SCALE for value in scale)


def globalize_instances(scene: dict) -> tuple[list[dict], dict[str, dict]]:
    instances: list[dict] = []
    counts: dict[str, int] = {}

    for source in scene.get("instances", []):
        mesh = source.get("Mesh", "")
        scale = [float(value) for value in source.get("Scale", [1, 1, 1])]
        if not mesh or is_excluded_mesh(mesh) or scale_is_extreme(scale):
            continue

        position = [float(value) for value in source.get("Position", [0, 0, 0])]
        tile = str(source.get("Tile", "main"))
        match = TILE_RE.match(tile)
        if match:
            tile_x = int(match.group(1))
            tile_y = int(match.group(2))
            position[0] += tile_x * TILE_SIZE_M
            position[2] += (7 - tile_y) * TILE_SIZE_M

        instance = {
            "Mesh": mesh,
            "Tile": tile,
            "Position": [round(value, 3) for value in position],
            "Rotation": [float(value) for value in source.get("Rotation", [0, 0, 0, 1])],
            "Scale": scale,
        }
        instances.append(instance)
        counts[mesh] = counts.get(mesh, 0) + 1

    meshes = {
        mesh: {"count": counts[mesh]}
        for mesh in sorted(counts)
    }
    return instances, meshes


def find_proxies(model_root: Path) -> list[str]:
    if not model_root.is_dir():
        return []
    proxies = []
    for path in model_root.rglob("SM_PROXY_PUBG_Forest_*_LOD1.glb"):
        relative = path.relative_to(model_root).as_posix()
        if "/Maps/PUBG_Forest/PUBG_Forest/" in relative:
            proxies.append(relative)
    return sorted(proxies)


def locate_heightmap(work: Path, output: Path, explicit: str | None) -> Path:
    candidates = []
    if explicit:
        candidates.append(Path(explicit))
    candidates.extend(
        [
            output / "04_Maps" / "PUBG_Forest.raw",
            work
            / "pak-clean"
            / "ShadowTrackerExtra"
            / "Content"
            / "Heightmaps"
            / "PUBG_Forest.raw",
        ]
    )
    for candidate in candidates:
        if candidate.is_file():
            return candidate.resolve()
    raise SystemExit("找不到 PUBG_Forest.raw")


def load_heightmap(path: Path) -> list[int]:
    data = path.read_bytes()
    expected = HEIGHTMAP_WIDTH * HEIGHTMAP_WIDTH * 2
    if len(data) != expected:
        raise SystemExit(
            f"高度图大小不对：{len(data)}，预期 {expected} (2017×2017×2)"
        )
    values = array.array("H")
    values.frombytes(data)
    if sys.byteorder != "little":
        values.byteswap()
    return values


def height_at(raw: list[int], x: float, z: float) -> float:
    col = max(0, min(HEIGHTMAP_WIDTH - 1, int(x / HEIGHTMAP_STEP_M)))
    row = max(0, min(HEIGHTMAP_WIDTH - 1, int(z / HEIGHTMAP_STEP_M)))
    return raw[row * HEIGHTMAP_WIDTH + col] * HEIGHT_SCALE_M + HEIGHT_OFFSET_M


def make_places(source_path: Path, raw: list[int]) -> list[dict]:
    source = json.loads(source_path.read_text(encoding="utf-8"))
    places = []
    for entry in source:
        x = float(entry["x"])
        z = float(entry.get("z", entry.get("y")))
        places.append(
            {
                "id": entry["id"],
                "label": entry["label"],
                "x": round(x, 1),
                "y": round(height_at(raw, x, z) + 15.0, 1),
                "z": round(z, 1),
            }
        )
    return places


def generate_heightmap_images(
    raw_path: Path,
    target_raw: Path,
    map_dir: Path,
    raw_values: array.array,
) -> None:
    if raw_path != target_raw:
        target_raw.parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(raw_path, target_raw)

    try:
        from PIL import Image
    except ImportError:
        print("Pillow 未安装，跳过高度图 PNG", file=sys.stderr)
        return

    data = target_raw.read_bytes()
    image = Image.frombytes("I;16", (HEIGHTMAP_WIDTH, HEIGHTMAP_WIDTH), data)
    image.save(map_dir / "PUBG_Forest_heightmap_16bit.png")

    low = min(raw_values)
    high = max(raw_values)
    span = max(1, high - low)
    preview_bytes = bytes(
        (value - low) * 255 // span
        for value in raw_values
    )
    preview = Image.frombytes(
        "L",
        (HEIGHTMAP_WIDTH, HEIGHTMAP_WIDTH),
        preview_bytes,
    )
    preview.save(map_dir / "PUBG_Forest_heightmap_preview.png")


def copy_viewer(tools_viewer: Path, target: Path) -> None:
    target.mkdir(parents=True, exist_ok=True)
    for name in ("index.html", "viewer.js", "README.md"):
        source = tools_viewer / name
        if source.is_file():
            shutil.copy2(source, target / name)
    vendor = tools_viewer / "vendor"
    if vendor.is_dir():
        if (target / "vendor").exists():
            shutil.rmtree(target / "vendor")
        shutil.copytree(vendor, target / "vendor")


def write_json(path: Path, payload: object) -> None:
    path.write_text(
        json.dumps(payload, ensure_ascii=False, separators=(",", ":")),
        encoding="utf-8",
    )


def main() -> None:
    args = parse_args()
    repo_root = Path(__file__).resolve().parents[1]
    work = Path(args.work).resolve()
    output = Path(args.output).resolve()
    map_dir = output / "04_Maps"
    viewer_dir = map_dir / "3D"
    model_root = output / "03_Models_GLTF"

    map_dir.mkdir(parents=True, exist_ok=True)
    viewer_dir.mkdir(parents=True, exist_ok=True)

    raw_path = locate_heightmap(work, output, args.heightmap)
    raw_values = load_heightmap(raw_path)
    raw_target = map_dir / "PUBG_Forest.raw"
    generate_heightmap_images(raw_path, raw_target, map_dir, raw_values)

    scene = load_scene(work)
    instances, meshes = globalize_instances(scene)
    proxies = find_proxies(model_root)

    satellite = (
        output
        / "02_Textures_PNG"
        / "ShadowTrackerExtra"
        / "Content"
        / "Arts_Scenes"
        / "Textures"
        / "LandScape"
        / "Bro_Island_Satllite.png"
    )
    satellite_relative = (
        Path(os.path.relpath(satellite, viewer_dir)).as_posix()
        if satellite.is_file()
        else "../../02_Textures_PNG/ShadowTrackerExtra/Content/Arts_Scenes/Textures/LandScape/Bro_Island_Satllite.png"
    )
    mesh_root_relative = Path(
        os.path.relpath(model_root, viewer_dir)
    ).as_posix() + "/"
    heightmap_relative = Path(os.path.relpath(raw_target, viewer_dir)).as_posix()

    scene_global = {
        "terrain": {
            "worldSizeM": int(WORLD_SIZE_M),
            "heightmap": heightmap_relative,
            "heightmapWidth": HEIGHTMAP_WIDTH,
            "heightmapStepM": int(HEIGHTMAP_STEP_M),
            "heightScaleM": HEIGHT_SCALE_M,
            "heightOffsetM": HEIGHT_OFFSET_M,
            "satelliteTexture": satellite_relative,
            "waterLevelM": WATER_LEVEL_M,
        },
        "meshRoot": mesh_root_relative,
        "instances": instances,
        "meshes": meshes,
    }

    places_source = (
        Path(args.places).resolve()
        if args.places
        else repo_root / "tools" / "viewer" / "places-public-map-tool.json"
    )
    if not places_source.is_file():
        raise SystemExit(f"找不到地名文件：{places_source}")
    places = make_places(places_source, raw_values)

    copy_viewer(repo_root / "tools" / "viewer", viewer_dir)
    write_json(viewer_dir / "scene-global.json", scene_global)
    write_json(viewer_dir / "proxies.json", proxies)
    write_json(viewer_dir / "places.json", places)

    source_scene = next(
        (
            path
            for path in (work / "MapScene" / "scene.json", work / "scene.json")
            if path.is_file()
        ),
        None,
    )
    if source_scene:
        shutil.copy2(source_scene, viewer_dir / "scene.json")

    print(f"instances: {len(instances)}")
    print(f"meshes: {len(meshes)}")
    print(f"proxies: {len(proxies)}")
    print(f"places: {len(places)}")
    print(f"viewer: {viewer_dir}")


if __name__ == "__main__":
    main()
