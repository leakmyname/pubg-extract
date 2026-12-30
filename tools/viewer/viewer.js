import * as THREE from './vendor/three.module.js';
import { GLTFLoader } from './vendor/examples/jsm/loaders/GLTFLoader.js';
import { OrbitControls } from './vendor/examples/jsm/controls/OrbitControls.js';

const sceneMeta = await (await fetch('scene-global.json')).json();
const places = await (await fetch('places.json')).json();
const proxies = await (await fetch('proxies.json')).json();
const terrainMeta = sceneMeta.terrain;

const WORLD = terrainMeta.worldSizeM;
const HEIGHT_STEP = terrainMeta.heightmapStepM;
const HEIGHT_SCALE = terrainMeta.heightScaleM;
const HEIGHT_OFFSET = terrainMeta.heightOffsetM;

const statusEl = document.getElementById('status');
const progressEl = document.getElementById('progress');
const loadMsgEl = document.getElementById('loadmsg');

const renderer = new THREE.WebGLRenderer({ antialias: true, powerPreference: 'high-performance' });
renderer.setPixelRatio(1);
renderer.setSize(innerWidth, innerHeight);
renderer.outputColorSpace = THREE.SRGBColorSpace;
renderer.toneMapping = THREE.ACESFilmicToneMapping;
renderer.toneMappingExposure = 1.05;
document.getElementById('canvas-host').appendChild(renderer.domElement);

const scene = new THREE.Scene();
scene.background = new THREE.Color(0x8fb4d9);
scene.fog = new THREE.Fog(0x9dbfe0, 4000, 22000);

const camera = new THREE.PerspectiveCamera(55, innerWidth / innerHeight, 1, 20000);
camera.position.set(WORLD * 0.12, 2100, WORLD * 0.95);

const controls = new OrbitControls(camera, renderer.domElement);
controls.enableDamping = true;
controls.dampingFactor = 0.08;
controls.maxPolarAngle = Math.PI * 0.495;
controls.minDistance = 20;
controls.maxDistance = 18000;
controls.target.set(WORLD / 2, 0, WORLD / 2);

scene.add(new THREE.HemisphereLight(0xbfd8f5, 0x4a5a3c, 2.1));
const sun = new THREE.DirectionalLight(0xfff2dc, 2.4);
sun.position.set(WORLD * 0.25, 1800, WORLD * 0.35);
scene.add(sun);

let heightGrid = null;

async function loadHeightmap() {
  const response = await fetch(terrainMeta.heightmap);
  const buffer = await response.arrayBuffer();
  const raw = new Uint16Array(buffer);
  const size = terrainMeta.heightmapWidth;
  heightGrid = new Float32Array(size * size);
  for (let i = 0; i < size * size; i++) heightGrid[i] = raw[i];
  buildTerrain();
}

function heightAt(x, z) {
  const size = terrainMeta.heightmapWidth;
  const col = Math.round(x / HEIGHT_STEP);
  const row = Math.round(z / HEIGHT_STEP);
  const c = Math.max(0, Math.min(size - 1, col));
  const r = Math.max(0, Math.min(size - 1, row));
  return heightGrid[r * size + c] * HEIGHT_SCALE + HEIGHT_OFFSET;
}

function buildTerrain() {
  const size = terrainMeta.heightmapWidth;
  const segments = 384;
  const geo = new THREE.PlaneGeometry(WORLD, WORLD, segments, segments);
  geo.rotateX(-Math.PI / 2);
  const pos = geo.attributes.position;
  for (let i = 0; i < pos.count; i++) {
    const x = pos.getX(i) + WORLD / 2;
    const z = pos.getZ(i) + WORLD / 2;
    pos.setX(i, x);
    pos.setZ(i, z);
    pos.setY(i, heightAt(x, z));
  }
  geo.computeVertexNormals();

  const texture = new THREE.TextureLoader().load(terrainMeta.satelliteTexture);
  texture.colorSpace = THREE.SRGBColorSpace;
  texture.flipY = false;
  texture.anisotropy = renderer.capabilities.getMaxAnisotropy();

  const material = new THREE.MeshStandardMaterial({
    map: texture,
    roughness: 0.95,
    metalness: 0.0,
  });
  const mesh = new THREE.Mesh(geo, material);
  mesh.name = 'terrain';
  scene.add(mesh);

  const water = new THREE.Mesh(
    new THREE.PlaneGeometry(WORLD, WORLD).rotateX(-Math.PI / 2),
    new THREE.MeshStandardMaterial({
      color: 0x3f7082,
      transparent: true,
      opacity: 0.82,
      roughness: 0.25,
      metalness: 0.1,
    }),
  );
  water.position.set(WORLD / 2, terrainMeta.waterLevelM, WORLD / 2);
  water.name = 'water';
  scene.add(water);
}

const loader = new GLTFLoader();
const meshRoot = new URL(sceneMeta.meshRoot, import.meta.url).href;
const cache = new Map();
const proxyMaterial = new THREE.MeshStandardMaterial({
  color: 0xa89c82,
  roughness: 0.94,
  metalness: 0.0,
  side: THREE.DoubleSide,
  polygonOffset: true,
  polygonOffsetFactor: 1,
  polygonOffsetUnits: 1,
});

async function loadMesh(relativePath) {
  if (cache.has(relativePath)) return cache.get(relativePath);
  const promise = loader.loadAsync(new URL(relativePath, meshRoot).href).then(gltf => {
    gltf.scene.traverse(node => {
      if (node.isMesh) {
        node.frustumCulled = false;
      }
    });
    return gltf.scene;
  }).catch(error => {
    console.warn('failed to load', relativePath, error);
    return null;
  });
  cache.set(relativePath, promise);
  return promise;
}

async function buildProxyScene() {
  const group = new THREE.Group();
  group.name = 'baked-buildings';
  scene.add(group);
  let done = 0;

  async function worker() {
    while (cursor < proxies.length) {
      const path = proxies[cursor++];
      try {
        const gltf = await loader.loadAsync(new URL(path, meshRoot).href);
        gltf.scene.traverse(node => {
          if (!node.isMesh) return;
          node.material = proxyMaterial;
          node.frustumCulled = false;
        });
        group.add(gltf.scene);
      } catch (error) {
        console.warn('failed to load baked tile', path, error);
      }
      done++;
      statusEl.textContent = `载入烘焙地图 ${done} / ${proxies.length}`;
      loadMsgEl.textContent = `烘焙地图 ${done} / ${proxies.length}`;
    }
  }

  let cursor = 0;
  await Promise.all(Array.from({ length: 4 }, worker));
}

const instances = sceneMeta.instances;
const uniqueMeshes = Object.keys(sceneMeta.meshes);
const instancesByMesh = new Map();
for (const instance of instances) {
  if (!instancesByMesh.has(instance.Mesh)) instancesByMesh.set(instance.Mesh, []);
  instancesByMesh.get(instance.Mesh).push(instance);
}

const tempMatrix = new THREE.Matrix4();
const tempPos = new THREE.Vector3();
const tempQuat = new THREE.Quaternion();
const tempScale = new THREE.Vector3();

async function buildScene() {
  statusEl.textContent = `载入模型 0 / ${uniqueMeshes.length}`;
  let done = 0;
  let loaded = 0;
  let cursor = 0;
  const concurrency = 8;
  const templates = new Map();

  async function worker() {
    while (cursor < uniqueMeshes.length) {
      const path = uniqueMeshes[cursor++];
      const object = await loadMesh(path);
      if (object) {
        templates.set(path, object);
        loaded++;
      }
      done++;
      progressEl.style.width = `${(done / uniqueMeshes.length) * 100}%`;
      statusEl.textContent = `载入模型 ${loaded} / ${uniqueMeshes.length}（场景 ${instances.length} 处）`;
      loadMsgEl.textContent = `${done} / ${uniqueMeshes.length} 个模型`;
    }
  }

  await Promise.all(Array.from({ length: concurrency }, worker));

  statusEl.textContent = '生成实例网格…';
  const worldGroup = new THREE.Group();
  worldGroup.name = 'map-objects';
  worldGroup.visible = document.getElementById('toggle-objects').checked;
  scene.add(worldGroup);

  for (const path of uniqueMeshes) {
    const object = templates.get(path);
    if (!object) continue;
    const meshInstances = instancesByMesh.get(path) ?? [];
    object.updateMatrixWorld(true);
    const primitiveNodes = [];
    object.traverse(node => {
      if (node.isMesh) primitiveNodes.push(node);
    });

    for (const node of primitiveNodes) {
      const instanced = new THREE.InstancedMesh(node.geometry, node.material, meshInstances.length);
      instanced.name = path;
      instanced.frustumCulled = false;
      for (let i = 0; i < meshInstances.length; i++) {
        const instance = meshInstances[i];
        const [x, y, z] = instance.Position;
        const [qx, qy, qz, qw] = instance.Rotation;
        tempPos.set(x, y, z);
        tempQuat.set(qx, qy, qz, qw);
        tempScale.set(instance.Scale[0], instance.Scale[1], instance.Scale[2]);
        tempMatrix.compose(tempPos, tempQuat, tempScale).multiply(node.matrixWorld);
        instanced.setMatrixAt(i, tempMatrix);
      }
      instanced.instanceMatrix.needsUpdate = true;
      worldGroup.add(instanced);
    }
  }

  statusEl.textContent = `完成：${uniqueMeshes.length} 个模型 / ${instances.length} 处摆放`;
  document.getElementById('loading').style.display = 'none';
  window.__mapReady = true;
  window.__mapStats = { meshes: uniqueMeshes.length, instances: instances.length, proxies: proxies.length };
  renderReady = true;
}

const labelGroup = new THREE.Group();
scene.add(labelGroup);

function addPlaceLabels() {
  const select = document.getElementById('jump-place');
  for (const place of places) {
    const sprite = new THREE.Sprite(new THREE.SpriteMaterial({
      map: makeLabelTexture(place.label),
      transparent: true,
      depthTest: false,
    }));
    sprite.position.set(place.x, place.y, place.z);
    sprite.scale.set(170, 50, 1);
    labelGroup.add(sprite);

    const option = document.createElement('option');
    option.value = place.id;
    option.textContent = place.label;
    select.appendChild(option);
  }
}

function makeLabelTexture(text) {
  const canvas = document.createElement('canvas');
  canvas.width = 320;
  canvas.height = 96;
  const ctx = canvas.getContext('2d');
  ctx.font = 'bold 44px "Microsoft YaHei", sans-serif';
  ctx.textAlign = 'center';
  ctx.textBaseline = 'middle';
  ctx.lineWidth = 8;
  ctx.strokeStyle = 'rgba(0,0,0,0.85)';
  ctx.strokeText(text, 160, 48);
  ctx.fillStyle = '#ffe9a8';
  ctx.fillText(text, 160, 48);
  const texture = new THREE.CanvasTexture(canvas);
  texture.colorSpace = THREE.SRGBColorSpace;
  return texture;
}

document.getElementById('toggle-labels').addEventListener('change', event => {
  labelGroup.visible = event.target.checked;
  requestRender();
});

document.getElementById('toggle-objects').addEventListener('change', event => {
  const group = scene.getObjectByName('map-objects');
  if (group) group.visible = event.target.checked;
  requestRender();
});

document.getElementById('toggle-proxies').addEventListener('change', event => {
  const group = scene.getObjectByName('baked-buildings');
  if (group) group.visible = event.target.checked;
  requestRender();
});

document.getElementById('toggle-terrain').addEventListener('change', event => {
  const terrain = scene.getObjectByName('terrain');
  if (terrain) terrain.visible = event.target.checked;
  requestRender();
});

document.getElementById('jump-place').addEventListener('change', event => {
  const place = places.find(p => p.id === event.target.value);
  if (!place) return;
  controls.target.set(place.x, place.y, place.z);
  camera.position.set(place.x + 280, place.y + 220, place.z + 280);
  requestRender();
});

document.getElementById('view-top').addEventListener('click', () => {
  controls.target.set(WORLD / 2, 0, WORLD / 2);
  camera.position.set(WORLD / 2, 6200, WORLD / 2 + 1);
  requestRender();
});

document.getElementById('view-angle').addEventListener('click', () => {
  controls.target.set(WORLD / 2, 0, WORLD / 2);
  camera.position.set(WORLD * 0.12, 2100, WORLD * 0.95);
  requestRender();
});

addEventListener('resize', () => {
  camera.aspect = innerWidth / innerHeight;
  camera.updateProjectionMatrix();
  renderer.setSize(innerWidth, innerHeight);
  requestRender();
});

let renderReady = false;
let needsRender = true;

function requestRender() {
  needsRender = true;
}

controls.addEventListener('change', requestRender);

function animate() {
  requestAnimationFrame(animate);
  if (renderReady && needsRender) {
    needsRender = false;
    controls.update();
    renderer.render(scene, camera);
  }
}
animate();

await loadHeightmap();
addPlaceLabels();
await buildProxyScene();
await buildScene();
