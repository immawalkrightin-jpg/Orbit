import * as THREE from 'three';
import { GLTFLoader } from 'three/examples/jsm/loaders/GLTFLoader.js';
import type { ServerArchetype } from './twinTypes';

export const INK_COLOR = 0x090d14;

export interface ToonOptions {
  emissive?: number;
  emissiveIntensity?: number;
  transparent?: boolean;
  opacity?: number;
  depthWrite?: boolean;
  animated?: boolean;
  map?: THREE.Texture | null;
}

type Vec3 = [number, number, number];

let gradientTexture: THREE.DataTexture | null = null;
const outlineMaterials = new Map<number, THREE.MeshBasicMaterial>();
const glbCache = new Map<string, Promise<THREE.Group | null>>();

export function getToonGradient(): THREE.DataTexture {
  if (!gradientTexture) {
    const texture = new THREE.DataTexture(new Uint8Array([64, 128, 196, 255]), 4, 1, THREE.RedFormat);
    texture.minFilter = THREE.NearestFilter;
    texture.magFilter = THREE.NearestFilter;
    texture.generateMipmaps = false;
    texture.needsUpdate = true;
    gradientTexture = texture;
  }
  return gradientTexture;
}

export function createToonMaterial(color: THREE.ColorRepresentation, opts: ToonOptions = {}): THREE.MeshToonMaterial {
  const material = new THREE.MeshToonMaterial({
    color,
    gradientMap: getToonGradient(),
    emissive: opts.emissive ?? 0x000000,
    emissiveIntensity: opts.emissiveIntensity ?? 1,
    transparent: opts.transparent ?? false,
    opacity: opts.opacity ?? 1,
    depthWrite: opts.depthWrite ?? true,
    map: opts.map ?? null,
  });
  if (opts.animated) material.userData.animated = true;
  return material;
}

export function getToonMaterial(mesh: THREE.Mesh | null | undefined): THREE.MeshToonMaterial | null {
  if (!mesh) return null;
  const material = Array.isArray(mesh.material) ? mesh.material[0] : mesh.material;
  return material instanceof THREE.MeshToonMaterial ? material : null;
}

function getOutlineMaterial(color: number): THREE.MeshBasicMaterial {
  let material = outlineMaterials.get(color);
  if (!material) {
    material = new THREE.MeshBasicMaterial({ color, side: THREE.BackSide });
    material.userData.shared = true;
    outlineMaterials.set(color, material);
  }
  return material;
}

export function addInkOutline(mesh: THREE.Mesh, thickness = 1.045, color = INK_COLOR): THREE.Mesh {
  const geometry = mesh.geometry;
  if (!geometry.boundingBox) geometry.computeBoundingBox();
  const center = new THREE.Vector3();
  geometry.boundingBox?.getCenter(center);
  const hull = new THREE.Mesh(geometry, getOutlineMaterial(color));
  hull.name = 'InkOutline';
  hull.scale.setScalar(thickness);
  hull.position.copy(center).multiplyScalar(1 - thickness);
  hull.userData.isOutline = true;
  hull.raycast = () => undefined;
  mesh.add(hull);
  return hull;
}

function addBox(
  parent: THREE.Object3D, name: string, size: Vec3, position: Vec3, material: THREE.Material, outline = true,
): THREE.Mesh {
  const mesh = new THREE.Mesh(new THREE.BoxGeometry(size[0], size[1], size[2]), material);
  mesh.name = name;
  mesh.position.set(position[0], position[1], position[2]);
  parent.add(mesh);
  if (outline) addInkOutline(mesh);
  return mesh;
}

function addMesh(
  parent: THREE.Object3D, name: string, geometry: THREE.BufferGeometry, material: THREE.Material, position: Vec3,
  outline = true,
): THREE.Mesh {
  const mesh = new THREE.Mesh(geometry, material);
  mesh.name = name;
  mesh.position.set(position[0], position[1], position[2]);
  parent.add(mesh);
  if (outline) addInkOutline(mesh);
  return mesh;
}

function addAnchor(parent: THREE.Object3D, name: string, x: number, y: number, z: number): THREE.Object3D {
  const anchor = new THREE.Object3D();
  anchor.name = name;
  anchor.position.set(x, y, z);
  parent.add(anchor);
  return anchor;
}

const SILHOUETTE_SCALE = 1.065;
const SILHOUETTE_EXCLUDED_NAMES = new Set(['Hitbox', 'GlassFront', 'RamSlot', 'FloorRing', 'HoverHalo']);

export function createHoverSilhouette(root: THREE.Object3D): THREE.Group {
  const silhouetteMaterial = new THREE.MeshBasicMaterial({
    color: 0x5ce1ff,
    transparent: true,
    opacity: 0,
    side: THREE.BackSide,
    depthWrite: false,
    blending: THREE.AdditiveBlending,
  });

  const group = new THREE.Group();
  group.name = 'HoverHalo';
  group.visible = false;
  group.userData.silhouetteMaterial = silhouetteMaterial;
  group.userData.isOutline = true;

  root.updateMatrixWorld(true);
  const rootInverse = new THREE.Matrix4().copy(root.matrixWorld).invert();

  const sources: THREE.Mesh[] = [];
  root.traverse((object) => {
    const mesh = object as THREE.Mesh;
    if (!mesh.isMesh || mesh.userData.isOutline || SILHOUETTE_EXCLUDED_NAMES.has(mesh.name)) return;
    if ((mesh as THREE.SkinnedMesh).isSkinnedMesh === true) return;
    const materials = Array.isArray(mesh.material) ? mesh.material : [mesh.material];
    if (materials.some((material) => material.transparent)) return;
    sources.push(mesh);
  });

  const center = new THREE.Vector3();
  const negCenter = new THREE.Vector3();
  const localMatrix = new THREE.Matrix4();
  const expand = new THREE.Matrix4();
  const scaleMatrix = new THREE.Matrix4().makeScale(SILHOUETTE_SCALE, SILHOUETTE_SCALE, SILHOUETTE_SCALE);
  const toCenter = new THREE.Matrix4();
  const fromCenter = new THREE.Matrix4();

  sources.forEach((mesh) => {
    const geometry = mesh.geometry;
    if (!geometry.boundingBox) geometry.computeBoundingBox();
    center.set(0, 0, 0);
    geometry.boundingBox?.getCenter(center);
    negCenter.copy(center).negate();

    const clone = new THREE.Mesh(geometry, silhouetteMaterial);
    clone.name = 'HoverSilhouette';
    clone.userData.isOutline = true;
    clone.userData.sharedGeometry = true;
    clone.renderOrder = 3;
    clone.raycast = () => undefined;

    localMatrix.multiplyMatrices(rootInverse, mesh.matrixWorld);
    toCenter.makeTranslation(center.x, center.y, center.z);
    fromCenter.makeTranslation(negCenter.x, negCenter.y, negCenter.z);
    expand.copy(toCenter).multiply(scaleMatrix).multiply(fromCenter);
    localMatrix.multiply(expand);
    localMatrix.decompose(clone.position, clone.quaternion, clone.scale);

    group.add(clone);
  });

  return group;
}

export function createFloorRing(radius = 1.15): THREE.Mesh {
  const ring = new THREE.Mesh(
    new THREE.RingGeometry(Math.max(0.1, radius - 0.1), radius, 64),
    new THREE.MeshBasicMaterial({
      color: 0x2de2c0,
      transparent: true,
      opacity: 0,
      depthWrite: false,
      side: THREE.DoubleSide,
      polygonOffset: true,
      polygonOffsetFactor: -2,
      polygonOffsetUnits: -2,
    }),
  );
  ring.name = 'FloorRing';
  ring.rotation.x = -Math.PI / 2;
  ring.position.y = 0.03;
  ring.visible = false;
  ring.renderOrder = 2;
  ring.raycast = () => undefined;
  return ring;
}

const PALETTES: Record<ServerArchetype, { body: number; accent: number; trim: number; glass: number }> = {
  general: { body: 0x34456a, accent: 0x4a5f8c, trim: 0x8aa4d6, glass: 0x7fb6ff },
  gpu: { body: 0x45345f, accent: 0x5f4783, trim: 0xffa631, glass: 0xc59bff },
  highmem: { body: 0x2c4f58, accent: 0x3f7480, trim: 0x7fd8e6, glass: 0x7ff0dc },
};

export function createServerRackRig(archetype: ServerArchetype): THREE.Group {
  const palette = PALETTES[archetype];
  const rig = new THREE.Group();
  rig.name = `ServerRig_${archetype}`;

  const body = createToonMaterial(palette.body);
  const accent = createToonMaterial(palette.accent);
  const trim = createToonMaterial(palette.trim);
  const dark = createToonMaterial(0x161d2c);
  const metal = createToonMaterial(0x8d9bb5);
  const led = createToonMaterial(0x1d4f4a, { emissive: 0x2de2c0, emissiveIntensity: 1 });

  const highmem = archetype === 'highmem';

  addBox(rig, 'Chassis', [1.4, 1.98, 0.12], [0, 1.11, -0.54], body);
  addBox(rig, 'Frame', [1.4, 0.12, 1.2], [0, 0.06, 0], accent);
  addBox(rig, 'Frame', [0.1, 1.98, 1.2], [-0.65, 1.11, 0], body);
  addBox(rig, 'Frame', [0.1, 1.98, 1.2], [0.65, 1.11, 0], body);

  if (archetype === 'gpu') {
    addBox(rig, 'Frame', [1.4, 0.06, 1.2], [0, 2.07, 0], accent);
    const shroud = addBox(rig, 'CoolingShroud', [1.4, 0.1, 1.02], [0, 2.14, -0.02], accent);
    shroud.rotation.x = 0.16;
    addBox(shroud, 'Vent', [0.4, 0.02, 0.34], [-0.32, 0.06, 0.02], dark, false);
    addBox(shroud, 'Vent', [0.4, 0.02, 0.34], [0.32, 0.06, 0.02], dark, false);
    addBox(rig, 'Fin', [0.06, 0.5, 0.7], [-0.7, 1.3, -0.05], trim);
    addBox(rig, 'Fin', [0.06, 0.5, 0.7], [0.7, 1.3, -0.05], trim);
  } else if (highmem) {
    addBox(rig, 'Frame', [1.4, 0.1, 1.2], [0, 2.15, 0], accent);
    addBox(rig, 'Frame', [0.06, 1.98, 1.2], [0, 1.11, 0], accent);
    [-0.35, 0.35].forEach((x) => {
      addMesh(rig, 'Duct', new THREE.CylinderGeometry(0.13, 0.15, 0.08, 12), dark, [x, 2.24, -0.1]);
    });
  } else {
    addBox(rig, 'Frame', [1.4, 0.1, 1.2], [0, 2.15, 0], accent);
    for (let i = 0; i < 5; i += 1) {
      addBox(rig, 'Blade', [0.04, 1.7, 0.05], [-0.5 + i * 0.25, 1.1, -0.46], accent, false);
    }
  }

  [0.88, 1.52].forEach((y) => {
    addBox(rig, 'ShelfRail', [0.04, 0.04, 1.1], [-0.58, y, 0], trim, false);
    addBox(rig, 'ShelfRail', [0.04, 0.04, 1.1], [0.58, y, 0], trim, false);
    addBox(rig, 'ShelfBar', [1.16, 0.04, 0.04], [0, y, 0.58], trim, false);
  });

  const cpuX = highmem ? -0.32 : 0;
  const cpuSize = highmem ? 0.4 : 0.52;
  const cpuMaterial = createToonMaterial(0x1d4f4a, { emissive: 0x2de2c0, emissiveIntensity: 0.9, animated: true });
  addBox(rig, 'CpuPlate', [highmem ? 0.5 : 0.82, 0.03, 0.7], [cpuX, 1.645, -0.08], dark, false);
  const cpu = addBox(rig, 'CpuCore', [cpuSize, 0.2, cpuSize], [cpuX, 1.76, -0.08], cpuMaterial);
  for (let i = 0; i < 5; i += 1) {
    addBox(cpu, 'CpuFin', [cpuSize * 0.9, 0.1, 0.025], [0, 0.15, -cpuSize * 0.4 + i * cpuSize * 0.2], metal, false);
  }

  const ramX = highmem ? -0.32 : 0;
  const ramWidth = highmem ? 0.34 : 0.26;
  const ramHeight = 0.5;
  const ramBaseY = 0.96;
  const ramMaterial = createToonMaterial(0x1b3f66, { emissive: 0x39a7ff, emissiveIntensity: 0.6, animated: true });
  const ramGeometry = new THREE.BoxGeometry(ramWidth, ramHeight, 0.3);
  ramGeometry.translate(0, ramHeight / 2, 0);
  const ram = new THREE.Mesh(ramGeometry, ramMaterial);
  ram.name = 'RamBank';
  ram.position.set(ramX, ramBaseY, 0.02);
  ram.scale.y = 0.4;
  rig.add(ram);
  addInkOutline(ram);

  const slotGeometry = new THREE.BoxGeometry(ramWidth + 0.08, ramHeight + 0.06, 0.4);
  const slot = new THREE.Mesh(
    slotGeometry,
    new THREE.MeshBasicMaterial({ color: 0x0a1220, transparent: true, opacity: 0.45, depthWrite: false }),
  );
  slot.name = 'RamSlot';
  slot.position.set(ramX, ramBaseY + ramHeight / 2, 0.02);
  slot.raycast = () => undefined;
  slot.add(new THREE.LineSegments(
    new THREE.EdgesGeometry(slotGeometry),
    new THREE.LineBasicMaterial({ color: 0x56668a }),
  ));
  rig.add(slot);

  if (highmem) {
    for (let i = 0; i < 4; i += 1) {
      addBox(rig, 'RamStickDecor', [0.08, 0.46, 0.28], [0.12 + i * 0.13, ramBaseY + 0.23, 0.02], accent);
    }
  } else {
    [-0.42, -0.3, 0.3, 0.42].forEach((x) => {
      addBox(rig, 'RamStickDecor', [0.07, 0.46, 0.28], [x, ramBaseY + 0.23, 0.02], accent);
    });
  }

  if (archetype === 'gpu') {
    const gpuMaterial = createToonMaterial(0x6b3d10, { emissive: 0xffa631, emissiveIntensity: 0.4, animated: true });
    addBox(rig, 'GpuHeatsink', [0.92, 0.4, 0.36], [0, 0.5, -0.18], dark);
    const gpu = addBox(rig, 'GpuModule', [1.0, 0.5, 0.1], [0, 0.5, 0.3], gpuMaterial);
    addBox(gpu, 'GpuGlow', [0.9, 0.04, 0.12], [0, 0.27, 0], gpuMaterial, false);
    [-0.25, 0.25].forEach((x) => {
      const fan = new THREE.Group();
      fan.name = 'Fan';
      fan.position.set(x, 0, 0.075);
      const housing = new THREE.Mesh(new THREE.CylinderGeometry(0.19, 0.19, 0.03, 20), dark);
      housing.rotation.x = Math.PI / 2;
      fan.add(housing);
      addInkOutline(housing);
      for (let i = 0; i < 3; i += 1) {
        const blade = new THREE.Mesh(new THREE.BoxGeometry(0.32, 0.05, 0.02), metal);
        blade.rotation.z = (i * Math.PI) / 3;
        blade.position.z = 0.02;
        fan.add(blade);
      }
      const hub = new THREE.Mesh(new THREE.CylinderGeometry(0.04, 0.04, 0.04, 10), trim);
      hub.rotation.x = Math.PI / 2;
      hub.position.z = 0.03;
      fan.add(hub);
      gpu.add(fan);
    });
  } else {
    const columns: number[] = highmem ? [-0.3, 0.3] : [0];
    const sledWidth = highmem ? 0.46 : 1.0;
    [0.24, 0.42, 0.6].forEach((y) => {
      columns.forEach((x) => {
        addBox(rig, 'DriveSled', [sledWidth, 0.14, 0.5], [x, y, 0.15], dark);
        addBox(rig, 'DriveLed', [0.05, 0.03, 0.02], [x + sledWidth / 2 - 0.08, y, 0.41], led, false);
      });
    });
  }

  const stripMaterial = createToonMaterial(0x1d4f4a, { emissive: 0x2de2c0, emissiveIntensity: 0.9, animated: true });
  addBox(rig, 'StatusStrip', [0.9, 0.05, 0.04], [0, 2.03, 0.58], stripMaterial, false);

  const glass = new THREE.Mesh(
    new THREE.BoxGeometry(1.2, 1.9, 0.02),
    new THREE.MeshBasicMaterial({ color: palette.glass, transparent: true, opacity: 0.2, depthWrite: false }),
  );
  glass.name = 'GlassFront';
  glass.position.set(0, 1.06, 0.595);
  glass.renderOrder = 1;
  glass.raycast = () => undefined;
  rig.add(glass);

  addAnchor(rig, 'CableSocket_Control', 0, 0.25, 0.62);
  addAnchor(rig, 'CableSocket_Data', 0, 1.55, 0.62);
  addAnchor(rig, 'WorkloadBay_0', -0.36, 2.28, 0);
  addAnchor(rig, 'WorkloadBay_1', 0, 2.28, 0);
  addAnchor(rig, 'WorkloadBay_2', 0.36, 2.28, 0);

  rig.add(createHoverSilhouette(rig));
  rig.add(createFloorRing(1.15));

  return rig;
}

export function createControlHubRig(): THREE.Group {
  const rig = new THREE.Group();
  rig.name = 'ControlHubRig';

  const base = createToonMaterial(0x23304d);
  const body = createToonMaterial(0x34456a);
  const dark = createToonMaterial(0x161d2c);
  const ringMaterial = createToonMaterial(0x7a5a16, { emissive: 0xffb454, emissiveIntensity: 0.7 });
  const coreMaterial = createToonMaterial(0x1d4f4a, { emissive: 0x2de2c0, emissiveIntensity: 1.1, animated: true });

  addMesh(rig, 'HubBase', new THREE.CylinderGeometry(1.1, 1.1, 0.2, 10), base, [0, 0.1, 0]);
  addMesh(rig, 'HubBody', new THREE.CylinderGeometry(0.72, 0.95, 1.1, 8), body, [0, 0.75, 0]);
  addMesh(rig, 'HubPylon', new THREE.CylinderGeometry(0.12, 0.16, 0.5, 8), dark, [0, 1.55, 0]);
  addMesh(rig, 'HubCore', new THREE.IcosahedronGeometry(0.34, 0), coreMaterial, [0, 2.05, 0]);

  const ring = addMesh(rig, 'HubRing', new THREE.TorusGeometry(0.9, 0.05, 8, 48), ringMaterial, [0, 1.45, 0]);
  ring.rotation.x = Math.PI / 2;
  ring.userData.spinAxis = 'z';
  for (let i = 0; i < 4; i += 1) {
    const angle = (i / 4) * Math.PI * 2;
    addBox(ring, 'HubRingNub', [0.16, 0.16, 0.16], [Math.cos(angle) * 0.9, Math.sin(angle) * 0.9, 0], ringMaterial);
  }

  addAnchor(rig, 'CableOrigin', 0, 0.35, 0);
  return rig;
}

const POD_STATUS_COLORS: Record<string, number> = {
  Running: 0x2de2c0,
  Starting: 0x4aa8ff,
  Stopping: 0xffb454,
  Failed: 0xff5468,
  Pending: 0x8a97ad,
  Stopped: 0x59657a,
};

export function setWorkloadPodStatus(pod: THREE.Object3D, status: string): void {
  const color = new THREE.Color(POD_STATUS_COLORS[status] ?? 0x8a97ad);
  const bodyMaterial = getToonMaterial(pod.getObjectByName('PodBody') as THREE.Mesh | undefined);
  if (bodyMaterial) bodyMaterial.color.copy(color).multiplyScalar(0.7);
  const beaconMaterial = getToonMaterial(pod.getObjectByName('PodBeacon') as THREE.Mesh | undefined);
  if (beaconMaterial) {
    beaconMaterial.color.copy(color).multiplyScalar(0.3);
    beaconMaterial.emissive.copy(color);
  }
}

export function createWorkloadPodMesh(status: string): THREE.Group {
  const pod = new THREE.Group();
  pod.name = 'WorkloadPod';
  addBox(pod, 'PodBody', [0.42, 0.22, 0.42], [0, 0.11, 0], createToonMaterial(0x2a8f7e));
  addMesh(
    pod,
    'PodBeacon',
    new THREE.CylinderGeometry(0.05, 0.06, 0.1, 10),
    createToonMaterial(0x1d4f4a, { emissive: 0x2de2c0, emissiveIntensity: 1 }),
    [0, 0.27, 0],
  );
  setWorkloadPodStatus(pod, status);
  return pod;
}

function toToonMaterial(source: THREE.Material): THREE.MeshToonMaterial {
  const standard = source as THREE.MeshStandardMaterial;
  const toon = createToonMaterial(standard.color ? standard.color.clone() : 0xffffff, {
    map: standard.map ?? null,
    transparent: standard.transparent,
    opacity: standard.opacity,
    depthWrite: standard.depthWrite,
  });
  if (standard.emissive && standard.emissive.getHex() !== 0) {
    toon.emissive.copy(standard.emissive);
    toon.emissiveIntensity = standard.emissiveIntensity ?? 1;
  }
  return toon;
}

function convertModelToToon(root: THREE.Object3D): void {
  const meshes: THREE.Mesh[] = [];
  root.traverse((object) => {
    const mesh = object as THREE.Mesh;
    if (mesh.isMesh) meshes.push(mesh);
  });
  meshes.forEach((mesh) => {
    const converted = Array.isArray(mesh.material) ? mesh.material.map(toToonMaterial) : toToonMaterial(mesh.material);
    mesh.material = converted;
    const opaque = !(Array.isArray(converted) ? converted : [converted]).some((material) => material.transparent);
    const skinned = (mesh as THREE.SkinnedMesh).isSkinnedMesh === true;
    if (opaque && !skinned) addInkOutline(mesh);
  });
}

function ensureAnchors(root: THREE.Object3D, url: string): void {
  root.updateMatrixWorld(true);
  const box = new THREE.Box3().setFromObject(root);
  if (box.isEmpty()) return;
  const size = box.getSize(new THREE.Vector3());
  const center = box.getCenter(new THREE.Vector3());
  const ensure = (name: string, x: number, y: number, z: number) => {
    if (!root.getObjectByName(name)) addAnchor(root, name, x, y, z);
  };
  if (url.includes('control-hub')) {
    ensure('CableOrigin', center.x, box.min.y + size.y * (0.35 / 2.4), center.z);
    return;
  }
  if (!url.includes('server-')) return;
  ensure('CableSocket_Control', center.x, box.min.y + size.y * (0.25 / 2.2), box.max.z + 0.02);
  ensure('CableSocket_Data', center.x, box.min.y + size.y * (1.55 / 2.2), box.max.z + 0.02);
  for (let i = 0; i < 3; i += 1) {
    ensure(`WorkloadBay_${i}`, center.x + (i - 1) * size.x * 0.26, box.max.y + 0.08, center.z);
  }
}

async function loadCustomGlb(url: string): Promise<THREE.Group | null> {
  try {
    const head = await fetch(url, { method: 'HEAD' });
    const contentType = head.headers.get('content-type') ?? '';
    if (head.status !== 200 || contentType.includes('text/html')) return null;
    const gltf = await new GLTFLoader().loadAsync(url);
    const root = gltf.scene;
    convertModelToToon(root);
    ensureAnchors(root, url);
    return root;
  } catch {
    return null;
  }
}

export function tryLoadCustomGlb(url: string): Promise<THREE.Group | null> {
  let pending = glbCache.get(url);
  if (!pending) {
    pending = loadCustomGlb(url);
    glbCache.set(url, pending);
  }
  return pending;
}

export function instantiateCustomModel(template: THREE.Group): THREE.Group {
  const clone = template.clone(true);
  clone.traverse((object) => {
    const mesh = object as THREE.Mesh;
    if (!mesh.isMesh || mesh.userData.isOutline) return;
    mesh.material = Array.isArray(mesh.material) ? mesh.material.map((m) => m.clone()) : mesh.material.clone();
  });
  return clone;
}

export function ensureServerVfx(root: THREE.Object3D): void {
  const hasHalo = !!root.getObjectByName('HoverHalo');
  const hasRing = !!root.getObjectByName('FloorRing');
  if (hasHalo && hasRing) return;
  root.updateMatrixWorld(true);
  const box = new THREE.Box3().setFromObject(root);
  const size = box.isEmpty() ? new THREE.Vector3(1.4, 2.2, 1.2) : box.getSize(new THREE.Vector3());
  const center = box.isEmpty() ? new THREE.Vector3(0, 1.1, 0) : box.getCenter(new THREE.Vector3());
  if (!hasHalo) {
    const halo = createHoverSilhouette(root);
    root.add(halo);
  }
  if (!hasRing) {
    const ring = createFloorRing(Math.max(size.x, size.z) * 0.82);
    ring.position.x = center.x;
    ring.position.z = center.z;
    root.add(ring);
  }
}

export function disposeObject(root: THREE.Object3D, includeShared = false): void {
  root.traverse((object) => {
    const target = object as THREE.Mesh;
    if (target.geometry && target.userData.sharedGeometry !== true) target.geometry.dispose();
    if (!target.material) return;
    const materials = Array.isArray(target.material) ? target.material : [target.material];
    materials.forEach((material) => {
      if (includeShared || !material.userData.shared) material.dispose();
    });
  });
}

export function disposeSharedToonAssets(): void {
  outlineMaterials.forEach((material) => material.dispose());
  gradientTexture?.dispose();
}
