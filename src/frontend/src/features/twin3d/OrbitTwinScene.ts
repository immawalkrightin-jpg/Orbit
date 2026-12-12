import * as THREE from 'three';
import { OrbitControls } from 'three/examples/jsm/controls/OrbitControls.js';
import type { DeploymentInstanceDto } from '../../shared/types';
import { ArenaGrid, BASE_ARENA_RADIUS } from './arenaGrid';
import {
  createControlHubRig, createServerRackRig, createWorkloadPodMesh, disposeObject, disposeSharedToonAssets,
  ensureServerVfx, getToonMaterial, instantiateCustomModel, setWorkloadPodStatus, tryLoadCustomGlb,
} from './toonAssets';
import type { PlacementNodeState, ServerArchetype, TwinNodeModel, TwinSceneCallbacks } from './twinTypes';

const BACKGROUND = 0x0b0f17;
const CAMERA_TARGET = new THREE.Vector3(0, 0.8, 0);
const CAMERA_OFFSET = new THREE.Vector3(0, 11.2, 13);
const RING_FRACTION = 0.72;
const CLICK_SLOP_PX = 6;
const HOVER_LIFT = 0.16;
const POD_LAYER_HEIGHT = 0.36;

const COLOR_TEAL = new THREE.Color(0x2de2c0);
const COLOR_AMBER = new THREE.Color(0xffb454);
const COLOR_RED = new THREE.Color(0xff5468);
const COLOR_DIM_RED = new THREE.Color(0x7a2030);
const COLOR_BLUE = new THREE.Color(0x39a7ff);
const COLOR_CYAN = new THREE.Color(0x5ce1ff);
const COLOR_GREEN = new THREE.Color(0x3dff9a);
const COLOR_PURPLE = new THREE.Color(0xa78bfa);
const COLOR_GPU_IDLE = new THREE.Color(0xffa631);
const COLOR_MAGENTA = new THREE.Color(0xff2fb9);
const COLOR_GOLD = new THREE.Color(0xffd23d);
const COLOR_DIM_TARGET = new THREE.Color(0x05070c);

const DEFAULT_BAYS = [new THREE.Vector3(-0.36, 2.28, 0), new THREE.Vector3(0, 2.28, 0), new THREE.Vector3(0.36, 2.28, 0)];

interface ServerParts {
  cpu: THREE.Mesh | null;
  ram: THREE.Mesh | null;
  gpu: THREE.Mesh | null;
  strip: THREE.Mesh | null;
  halo: THREE.Object3D | null;
  haloMaterial: THREE.MeshBasicMaterial | null;
  ring: THREE.Mesh | null;
  controlSocket: THREE.Object3D | null;
  dataSocket: THREE.Object3D | null;
  bays: (THREE.Object3D | null)[];
  fans: THREE.Object3D[];
}

interface HubParts {
  ring: THREE.Object3D | null;
  core: THREE.Mesh | null;
  origin: THREE.Object3D | null;
  coreBaseY: number;
}

interface StaticMaterial {
  material: THREE.MeshToonMaterial;
  base: THREE.Color;
}

interface PodEntry {
  instanceId: string;
  status: string;
  group: THREE.Group;
  beacon: THREE.Mesh | null;
  slot: number;
  spawn: number;
}

interface ServerEntry {
  nodeId: string;
  root: THREE.Group;
  visual: THREE.Object3D;
  hitbox: THREE.Mesh;
  podLayer: THREE.Group;
  parts: ServerParts;
  staticMaterials: StaticMaterial[];
  bayLocal: THREE.Vector3[];
  archetype: ServerArchetype;
  model: TwinNodeModel;
  pods: Map<string, PodEntry>;
  podSignature: string;
  position: THREE.Vector3;
  target: THREE.Vector3;
  order: number;
  scale: number;
  lift: number;
  dim: number;
  appliedDim: number;
  ringOpacity: number;
  ringColor: THREE.Color;
  haloOpacity: number;
  cpuColor: THREE.Color;
  ramColor: THREE.Color;
  ramFill: number;
  gpuBlend: number;
  removing: boolean;
  fresh: boolean;
  disposed: boolean;
  visualToken: number;
}

interface CameraTween {
  elapsed: number;
  duration: number;
  fromOffset: THREE.Vector3;
  fromTarget: THREE.Vector3;
}

const emptyParts = (): ServerParts => ({
  cpu: null, ram: null, gpu: null, strip: null, halo: null, haloMaterial: null, ring: null,
  controlSocket: null, dataSocket: null, bays: [null, null, null], fans: [],
});

const clamp = (value: number, min: number, max: number) => Math.min(max, Math.max(min, value));

export class OrbitTwinScene {
  private readonly container: HTMLElement;
  private readonly callbacks: TwinSceneCallbacks;
  private readonly renderer: THREE.WebGLRenderer;
  private readonly scene = new THREE.Scene();
  private readonly camera: THREE.PerspectiveCamera;
  private readonly controls: OrbitControls;
  private readonly arena = new ArenaGrid();
  private readonly nodeGroup = new THREE.Group();
  private readonly hubRoot = new THREE.Group();
  private readonly raycaster = new THREE.Raycaster();
  private readonly resizeObserver: ResizeObserver;
  private readonly entries = new Map<string, ServerEntry>();
  private readonly pointerNdc = new THREE.Vector2();
  private readonly tmpOffset = new THREE.Vector3();
  private readonly tmpColor = new THREE.Color();

  private hubVisual: THREE.Object3D = new THREE.Group();
  private hubParts: HubParts = { ring: null, core: null, origin: null, coreBaseY: 0 };
  private hubBoost = 1;
  private hubBoostTarget = 1;
  private hubToken = 0;

  private hoveredId: string | null = null;
  private selectedId: string | null = null;
  private overlay: Record<string, PlacementNodeState> | null = null;
  private frameHook: ((dt: number, elapsed: number) => void) | null = null;

  private pointerDown = false;
  private hoverDirty = false;
  private pointerInside = false;
  private downX = 0;
  private downY = 0;

  private cameraTween: CameraTween | null = null;
  private framedFactor = 1;
  private frameId = 0;
  private lastTime = performance.now();
  private elapsed = 0;
  private disposed = false;

  constructor(container: HTMLElement, callbacks: TwinSceneCallbacks = {}) {
    this.container = container;
    this.callbacks = callbacks;

    this.renderer = new THREE.WebGLRenderer({ antialias: true });
    this.renderer.setPixelRatio(Math.min(window.devicePixelRatio || 1, 2));
    this.renderer.setClearColor(BACKGROUND, 1);
    const canvas = this.renderer.domElement;
    canvas.style.display = 'block';
    canvas.style.width = '100%';
    canvas.style.height = '100%';
    container.appendChild(canvas);

    this.scene.background = new THREE.Color(BACKGROUND);

    const width = Math.max(1, container.clientWidth);
    const height = Math.max(1, container.clientHeight);
    this.renderer.setSize(width, height, false);
    this.camera = new THREE.PerspectiveCamera(42, width / height, 0.5, 400);
    this.camera.position.copy(CAMERA_TARGET).add(CAMERA_OFFSET);

    this.controls = new OrbitControls(this.camera, canvas);
    this.controls.enableDamping = true;
    this.controls.dampingFactor = 0.08;
    this.controls.minPolarAngle = 0.25;
    this.controls.maxPolarAngle = 1.32;
    this.controls.enablePan = true;
    this.controls.screenSpacePanning = false;
    this.controls.minDistance = 4;
    this.controls.maxDistance = 34;
    this.controls.target.copy(CAMERA_TARGET);
    this.controls.update();

    const hemisphere = new THREE.HemisphereLight(0xbcd7ff, 0x1a2233, 0.95);
    const key = new THREE.DirectionalLight(0xffffff, 1.7);
    key.position.set(6, 12, 8);
    const fill = new THREE.DirectionalLight(0x5aa7ff, 0.55);
    fill.position.set(-8, 5, -6);
    this.scene.add(hemisphere, key, fill);

    this.scene.add(this.arena.group);
    this.nodeGroup.name = 'ServerNodes';
    this.scene.add(this.nodeGroup);
    this.hubRoot.name = 'ControlHub';
    this.scene.add(this.hubRoot);
    this.mountHubVisual(createControlHubRig());
    const hubToken = ++this.hubToken;
    void tryLoadCustomGlb('/models/control-hub.glb').then((template) => {
      if (!template || this.disposed || this.hubToken !== hubToken) return;
      this.mountHubVisual(instantiateCustomModel(template));
    });

    canvas.addEventListener('pointermove', this.handlePointerMove);
    canvas.addEventListener('pointerdown', this.handlePointerDown);
    canvas.addEventListener('pointerup', this.handlePointerUp);
    canvas.addEventListener('pointercancel', this.handlePointerCancel);
    canvas.addEventListener('pointerleave', this.handlePointerLeave);

    this.resizeObserver = new ResizeObserver(() => this.resize());
    this.resizeObserver.observe(container);

    this.lastTime = performance.now();
    this.frameId = requestAnimationFrame(this.tick);
  }

  getScene(): THREE.Scene {
    return this.scene;
  }

  getCamera(): THREE.PerspectiveCamera {
    return this.camera;
  }

  getDomElement(): HTMLCanvasElement {
    return this.renderer.domElement;
  }

  getArenaRadius(): number {
    return this.arena.getCurrentRadius();
  }

  getHubOriginWorld(out: THREE.Vector3): THREE.Vector3 {
    const origin = this.hubParts.origin;
    if (origin) return origin.getWorldPosition(out);
    return out.set(0, 0.35, 0);
  }

  getServerSocketWorld(nodeId: string, socket: 'control' | 'data', out: THREE.Vector3): THREE.Vector3 | null {
    const entry = this.entries.get(nodeId);
    if (!entry || entry.removing) return null;
    const anchor = socket === 'control' ? entry.parts.controlSocket : entry.parts.dataSocket;
    if (!anchor) return null;
    return anchor.getWorldPosition(out);
  }

  setHubSpinBoost(multiplier: number): void {
    this.hubBoostTarget = Math.max(0, multiplier);
  }

  setFrameHook(fn: ((dt: number, elapsed: number) => void) | null): void {
    this.frameHook = fn;
  }

  setSelectedNode(nodeId: string | null): void {
    this.selectedId = nodeId;
  }

  setPlacementOverlay(overlay: Record<string, PlacementNodeState> | null): void {
    this.overlay = overlay;
  }

  resetCamera(): void {
    this.cameraTween = {
      elapsed: 0,
      duration: 0.8,
      fromOffset: this.camera.position.clone().sub(this.controls.target),
      fromTarget: this.controls.target.clone(),
    };
  }

  syncNodes(nodes: TwinNodeModel[]): void {
    if (this.disposed) return;
    const seen = new Set<string>();
    nodes.forEach((node, index) => {
      seen.add(node.nodeId);
      let entry = this.entries.get(node.nodeId);
      if (!entry) {
        entry = this.createEntry(node);
        this.entries.set(node.nodeId, entry);
        this.nodeGroup.add(entry.root);
      } else if (entry.archetype !== node.archetype) {
        entry.archetype = node.archetype;
        this.mountServerVisual(entry, createServerRackRig(node.archetype));
        this.upgradeServerVisual(entry);
      }
      entry.removing = false;
      entry.model = node;
      entry.order = index;
      this.syncPods(entry, node.activeInstances);
    });
    this.entries.forEach((entry, id) => {
      if (!seen.has(id)) entry.removing = true;
    });

    const direction = this.arena.setNodeCount(nodes.length);
    if (direction) this.callbacks.onArenaResize?.(this.arena.getTargetRadius(), nodes.length, direction);

    this.assignTargets();
    this.entries.forEach((entry) => {
      if (!entry.fresh) return;
      entry.fresh = false;
      entry.position.copy(entry.target);
      this.applyTransform(entry);
    });
  }

  dispose(): void {
    if (this.disposed) return;
    this.disposed = true;
    cancelAnimationFrame(this.frameId);
    const canvas = this.renderer.domElement;
    canvas.removeEventListener('pointermove', this.handlePointerMove);
    canvas.removeEventListener('pointerdown', this.handlePointerDown);
    canvas.removeEventListener('pointerup', this.handlePointerUp);
    canvas.removeEventListener('pointercancel', this.handlePointerCancel);
    canvas.removeEventListener('pointerleave', this.handlePointerLeave);
    this.resizeObserver.disconnect();
    this.controls.dispose();
    this.frameHook = null;
    this.entries.forEach((entry) => {
      entry.disposed = true;
      disposeObject(entry.root);
    });
    this.entries.clear();
    disposeObject(this.hubRoot);
    this.arena.dispose();
    disposeSharedToonAssets();
    this.scene.clear();
    this.renderer.dispose();
    this.renderer.forceContextLoss();
    canvas.remove();
  }

  private readonly tick = (): void => {
    if (this.disposed) return;
    this.frameId = requestAnimationFrame(this.tick);
    const now = performance.now();
    const dt = Math.min(0.05, (now - this.lastTime) / 1000);
    this.lastTime = now;
    this.elapsed += dt;
    this.update(dt, this.elapsed);
    this.renderer.render(this.scene, this.camera);
  };

  private update(dt: number, elapsed: number): void {
    this.arena.update(dt, elapsed);
    this.updateFraming(dt);
    this.controls.update();
    this.assignTargets();
    this.processHover();

    const finished: ServerEntry[] = [];
    this.entries.forEach((entry) => {
      this.updateEntry(entry, dt, elapsed);
      if (entry.removing && entry.scale < 0.03) finished.push(entry);
    });
    finished.forEach((entry) => this.removeEntry(entry));

    this.updateHub(dt, elapsed);
    this.frameHook?.(dt, elapsed);
  }

  private framingFactor(): number {
    return Math.pow(this.arena.getCurrentRadius() / BASE_ARENA_RADIUS, 0.85);
  }

  private updateFraming(dt: number): void {
    const factor = this.framingFactor();
    const tween = this.cameraTween;
    if (tween) {
      tween.elapsed += dt;
      const t = Math.min(1, tween.elapsed / tween.duration);
      const eased = 1 - Math.pow(1 - t, 3);
      this.controls.target.lerpVectors(tween.fromTarget, CAMERA_TARGET, eased);
      this.tmpOffset.copy(CAMERA_OFFSET).multiplyScalar(factor);
      this.tmpOffset.lerpVectors(tween.fromOffset, this.tmpOffset, eased);
      this.camera.position.copy(this.controls.target).add(this.tmpOffset);
      if (t >= 1) this.cameraTween = null;
    } else if (Math.abs(factor / this.framedFactor - 1) > 1e-5) {
      this.tmpOffset.copy(this.camera.position).sub(this.controls.target).multiplyScalar(factor / this.framedFactor);
      this.camera.position.copy(this.controls.target).add(this.tmpOffset);
    }
    this.framedFactor = factor;
    this.controls.minDistance = 4 * Math.max(1, factor * 0.75);
    this.controls.maxDistance = 34 * factor;
  }

  private assignTargets(): void {
    const live: ServerEntry[] = [];
    this.entries.forEach((entry) => {
      if (!entry.removing) live.push(entry);
    });
    live.sort((a, b) => a.order - b.order);
    const count = live.length;
    const ringRadius = this.arena.getCurrentRadius() * RING_FRACTION;
    live.forEach((entry, index) => {
      const slot = count === 2 ? index + 0.5 : index;
      const angle = -Math.PI / 2 + (slot / count) * Math.PI * 2;
      entry.target.set(Math.cos(angle) * ringRadius, 0, Math.sin(angle) * ringRadius);
    });
  }

  private createEntry(model: TwinNodeModel): ServerEntry {
    const root = new THREE.Group();
    root.name = `Server_${model.nodeId}`;
    const hitbox = new THREE.Mesh(new THREE.BoxGeometry(1.5, 2.3, 1.3), new THREE.MeshBasicMaterial({ visible: false }));
    hitbox.name = 'Hitbox';
    hitbox.position.y = 1.15;
    hitbox.userData.nodeId = model.nodeId;
    root.add(hitbox);
    const podLayer = new THREE.Group();
    podLayer.name = 'PodLayer';
    root.add(podLayer);
    root.scale.setScalar(0.001);

    const entry: ServerEntry = {
      nodeId: model.nodeId,
      root,
      visual: new THREE.Group(),
      hitbox,
      podLayer,
      parts: emptyParts(),
      staticMaterials: [],
      bayLocal: DEFAULT_BAYS.map((bay) => bay.clone()),
      archetype: model.archetype,
      model,
      pods: new Map(),
      podSignature: '',
      position: new THREE.Vector3(),
      target: new THREE.Vector3(),
      order: 0,
      scale: 0,
      lift: 0,
      dim: 0,
      appliedDim: 0,
      ringOpacity: 0,
      ringColor: COLOR_TEAL.clone(),
      haloOpacity: 0,
      cpuColor: COLOR_TEAL.clone(),
      ramColor: COLOR_BLUE.clone(),
      ramFill: 0.1,
      gpuBlend: 0,
      removing: false,
      fresh: true,
      disposed: false,
      visualToken: 0,
    };
    this.mountServerVisual(entry, createServerRackRig(model.archetype));
    this.upgradeServerVisual(entry);
    return entry;
  }

  private upgradeServerVisual(entry: ServerEntry): void {
    const token = ++entry.visualToken;
    void tryLoadCustomGlb(`/models/server-${entry.archetype}.glb`).then((template) => {
      if (!template || this.disposed || entry.disposed || entry.visualToken !== token) return;
      this.mountServerVisual(entry, instantiateCustomModel(template));
    });
  }

  private mountServerVisual(entry: ServerEntry, visual: THREE.Object3D): void {
    entry.root.remove(entry.visual);
    disposeObject(entry.visual);
    ensureServerVfx(visual);
    entry.visual = visual;
    entry.root.add(visual);
    entry.parts = this.bindServerParts(visual);
    entry.staticMaterials = this.collectStaticMaterials(visual);
    entry.appliedDim = 0;
    entry.bayLocal = this.computeBayLocal(entry);
    entry.pods.forEach((pod) => this.positionPod(entry, pod));
  }

  private bindServerParts(visual: THREE.Object3D): ServerParts {
    const mesh = (name: string): THREE.Mesh | null => {
      const found = visual.getObjectByName(name) as THREE.Mesh | undefined;
      return found && found.isMesh ? found : null;
    };
    const parts = emptyParts();
    parts.cpu = mesh('CpuCore');
    parts.ram = mesh('RamBank');
    parts.gpu = mesh('GpuModule');
    parts.strip = mesh('StatusStrip');
    parts.halo = visual.getObjectByName('HoverHalo') ?? null;
    parts.haloMaterial = (parts.halo?.userData.silhouetteMaterial as THREE.MeshBasicMaterial | undefined)
      ?? ((parts.halo as THREE.Mesh | null)?.material as THREE.MeshBasicMaterial | undefined)
      ?? null;
    parts.ring = mesh('FloorRing');
    parts.controlSocket = visual.getObjectByName('CableSocket_Control') ?? null;
    parts.dataSocket = visual.getObjectByName('CableSocket_Data') ?? null;
    for (let i = 0; i < 3; i += 1) parts.bays[i] = visual.getObjectByName(`WorkloadBay_${i}`) ?? null;
    visual.traverse((object) => {
      if (object.name === 'Fan') parts.fans.push(object);
    });
    [parts.cpu, parts.ram, parts.gpu, parts.strip].forEach((part) => {
      const material = getToonMaterial(part);
      if (material) material.userData.animated = true;
    });
    return parts;
  }

  private collectStaticMaterials(visual: THREE.Object3D): StaticMaterial[] {
    const seen = new Set<THREE.Material>();
    const list: StaticMaterial[] = [];
    visual.traverse((object) => {
      const mesh = object as THREE.Mesh;
      if (!mesh.isMesh || mesh.userData.isOutline) return;
      const materials = Array.isArray(mesh.material) ? mesh.material : [mesh.material];
      materials.forEach((material) => {
        if (material instanceof THREE.MeshToonMaterial && !material.userData.animated && !seen.has(material)) {
          seen.add(material);
          list.push({ material, base: material.color.clone() });
        }
      });
    });
    return list;
  }

  private localPosition(root: THREE.Object3D, object: THREE.Object3D): THREE.Vector3 {
    const out = new THREE.Vector3();
    let current: THREE.Object3D | null = object;
    while (current && current !== root) {
      current.updateMatrix();
      out.applyMatrix4(current.matrix);
      current = current.parent;
    }
    return out;
  }

  private computeBayLocal(entry: ServerEntry): THREE.Vector3[] {
    return DEFAULT_BAYS.map((fallback, index) => {
      const bay = entry.parts.bays[index];
      return bay ? this.localPosition(entry.root, bay) : fallback.clone();
    });
  }

  private syncPods(entry: ServerEntry, instances: DeploymentInstanceDto[]): void {
    const ordered = [...instances].sort(
      (a, b) => a.createdAtUtc.localeCompare(b.createdAtUtc) || a.instanceId.localeCompare(b.instanceId),
    );
    const signature = ordered.map((instance) => `${instance.instanceId}:${instance.status}`).join('|');
    if (signature === entry.podSignature) return;
    entry.podSignature = signature;

    const keep = new Set(ordered.map((instance) => instance.instanceId));
    entry.pods.forEach((pod, id) => {
      if (keep.has(id)) return;
      entry.podLayer.remove(pod.group);
      disposeObject(pod.group);
      entry.pods.delete(id);
    });

    ordered.forEach((instance, index) => {
      let pod = entry.pods.get(instance.instanceId);
      if (!pod) {
        const group = createWorkloadPodMesh(instance.status);
        group.scale.setScalar(0.001);
        entry.podLayer.add(group);
        pod = {
          instanceId: instance.instanceId,
          status: instance.status,
          group,
          beacon: (group.getObjectByName('PodBeacon') as THREE.Mesh | undefined) ?? null,
          slot: index,
          spawn: 0,
        };
        entry.pods.set(instance.instanceId, pod);
      } else if (pod.status !== instance.status) {
        pod.status = instance.status;
        setWorkloadPodStatus(pod.group, instance.status);
      }
      pod.slot = index;
      this.positionPod(entry, pod);
    });
  }

  private positionPod(entry: ServerEntry, pod: PodEntry): void {
    const bay = entry.bayLocal[pod.slot % 3] ?? DEFAULT_BAYS[0];
    const layer = Math.floor(pod.slot / 3);
    pod.group.position.set(bay.x, bay.y - 0.07 + layer * POD_LAYER_HEIGHT, bay.z);
  }

  private removeEntry(entry: ServerEntry): void {
    entry.disposed = true;
    this.nodeGroup.remove(entry.root);
    disposeObject(entry.root);
    this.entries.delete(entry.nodeId);
    if (this.hoveredId === entry.nodeId) {
      this.hoveredId = null;
      this.renderer.domElement.style.cursor = '';
      this.callbacks.onHoverNode?.(null);
    }
    if (this.selectedId === entry.nodeId) {
      this.selectedId = null;
      this.callbacks.onSelectNode?.(null);
    }
  }

  private applyTransform(entry: ServerEntry): void {
    entry.root.position.set(entry.position.x, entry.lift, entry.position.z);
    if (Math.hypot(entry.position.x, entry.position.z) > 1e-3) {
      entry.root.rotation.y = Math.atan2(-entry.position.x, -entry.position.z);
    }
    entry.root.scale.setScalar(Math.max(entry.scale, 0.001));
  }

  private updateEntry(entry: ServerEntry, dt: number, elapsed: number): void {
    const move = 1 - Math.exp(-dt * 3.2);
    entry.position.x += (entry.target.x - entry.position.x) * move;
    entry.position.z += (entry.target.z - entry.position.z) * move;

    const hovered = this.hoveredId === entry.nodeId;
    const selected = this.selectedId === entry.nodeId;
    entry.lift += ((hovered ? HOVER_LIFT : 0) - entry.lift) * (1 - Math.exp(-dt * 8));
    entry.scale += ((entry.removing ? 0 : 1) - entry.scale) * (1 - Math.exp(-dt * 5));
    entry.dim += ((this.hoveredId && !hovered ? 1 : 0) - entry.dim) * (1 - Math.exp(-dt * 8));
    this.applyTransform(entry);

    if (Math.abs(entry.dim - entry.appliedDim) > 0.01) {
      entry.appliedDim = entry.dim;
      entry.staticMaterials.forEach(({ material, base }) => {
        material.color.copy(base).lerp(COLOR_DIM_TARGET, 0.45 * entry.dim);
      });
    }

    this.updateTelemetryVisuals(entry, dt, elapsed);
    this.updateEffects(entry, dt, elapsed, hovered, selected);

    entry.pods.forEach((pod) => {
      pod.spawn = Math.min(1, pod.spawn + dt * 3.5);
      pod.group.scale.setScalar(Math.max(0.001, 1 - Math.pow(1 - pod.spawn, 3)));
      const beacon = getToonMaterial(pod.beacon);
      if (beacon) beacon.emissiveIntensity = 0.6 + 0.5 * Math.sin(elapsed * 3 + pod.slot);
    });
  }

  private updateTelemetryVisuals(entry: ServerEntry, dt: number, elapsed: number): void {
    const model = entry.model;
    const { parts } = entry;
    const offline = model.status === 'Offline';
    const degraded = model.status === 'Degraded';
    const ease = 1 - Math.exp(-dt * 6);
    const dimFactor = 1 - 0.55 * entry.dim;

    const cpuMaterial = getToonMaterial(parts.cpu);
    if (cpuMaterial) {
      const cpu = offline ? 0 : clamp(model.liveCpuPercent, 0, 100);
      const target = cpu > 85 ? COLOR_RED : cpu > 65 ? COLOR_AMBER : COLOR_TEAL;
      entry.cpuColor.lerp(target, ease);
      cpuMaterial.emissive.copy(entry.cpuColor);
      cpuMaterial.color.copy(entry.cpuColor).multiplyScalar(0.35);
      const pulse = 0.08 * Math.sin(elapsed * (2 + cpu * 0.06));
      cpuMaterial.emissiveIntensity = (offline ? 0.08 : 0.45 + (cpu / 100) * 0.9 + pulse) * dimFactor;
    }

    const ramMaterial = getToonMaterial(parts.ram);
    if (parts.ram && ramMaterial) {
      const fraction = offline || model.totalRamMb <= 0 ? 0 : model.liveUsedRamMb / model.totalRamMb;
      entry.ramFill += (clamp(fraction, 0.08, 1) - entry.ramFill) * ease;
      parts.ram.scale.y = entry.ramFill;
      const target = fraction > 0.85 ? COLOR_RED : fraction > 0.65 ? COLOR_AMBER : COLOR_BLUE;
      entry.ramColor.lerp(target, ease);
      ramMaterial.emissive.copy(entry.ramColor);
      ramMaterial.color.copy(entry.ramColor).multiplyScalar(0.35);
      ramMaterial.emissiveIntensity = (offline ? 0.1 : 0.6) * dimFactor;
    }

    const gpuMaterial = getToonMaterial(parts.gpu);
    if (gpuMaterial) {
      entry.gpuBlend += ((model.hasExclusiveGpuLease && !offline ? 1 : 0) - entry.gpuBlend) * ease;
      const blend = entry.gpuBlend;
      this.tmpColor.copy(COLOR_MAGENTA).lerp(COLOR_GOLD, 0.5 + 0.5 * Math.sin(elapsed * 5));
      gpuMaterial.emissive.copy(COLOR_GPU_IDLE).lerp(this.tmpColor, blend);
      gpuMaterial.color.copy(gpuMaterial.emissive).multiplyScalar(0.3);
      const idle = 0.35 + 0.1 * Math.sin(elapsed * 1.4);
      const vivid = 1.1 + 0.5 * Math.sin(elapsed * 6);
      gpuMaterial.emissiveIntensity = (idle * (1 - blend) + vivid * blend) * (offline ? 0.2 : 1) * dimFactor;
    }

    const stripMaterial = getToonMaterial(parts.strip);
    if (stripMaterial) {
      const color = offline ? COLOR_DIM_RED : degraded ? COLOR_AMBER : COLOR_TEAL;
      stripMaterial.emissive.copy(color);
      stripMaterial.color.copy(color).multiplyScalar(0.3);
      const intensity = offline ? 0.35 : degraded ? 0.35 + 0.85 * (0.5 + 0.5 * Math.sin(elapsed * 5)) : 0.9;
      stripMaterial.emissiveIntensity = intensity * dimFactor;
    }

    const fanSpeed = entry.gpuBlend > 0.5 ? 9 : offline ? 0 : 3;
    parts.fans.forEach((fan) => {
      fan.rotation.z += dt * fanSpeed;
    });
  }

  private updateEffects(entry: ServerEntry, dt: number, elapsed: number, hovered: boolean, selected: boolean): void {
    const ease = 1 - Math.exp(-dt * 10);
    const state = this.overlay?.[entry.nodeId];
    const pulse = 0.85 + 0.15 * Math.sin(elapsed * 3);

    let ringColor = COLOR_TEAL;
    let ringOpacity = 0;
    let haloOpacity = 0;

    if (entry.model.isPreview) {
      ringColor = COLOR_PURPLE;
      ringOpacity = 0.4;
    }
    if (hovered) {
      ringColor = COLOR_TEAL;
      ringOpacity = 0.9;
      haloOpacity = 0.45;
    }
    if (selected) {
      ringColor = COLOR_CYAN;
      ringOpacity = 0.95 * pulse;
      haloOpacity = Math.max(haloOpacity, 0.28);
    }
    if (state) {
      ringColor = state.eligible || state.selected ? COLOR_GREEN : COLOR_RED;
      ringOpacity = (state.selected ? 1 : state.eligible ? 0.6 : 0.85) * pulse;
      haloOpacity = state.selected ? 0.3 : 0.14;
    }

    entry.ringColor.lerp(ringColor, ease);
    entry.ringOpacity += (ringOpacity - entry.ringOpacity) * ease;
    entry.haloOpacity += (haloOpacity - entry.haloOpacity) * ease;

    const ring = entry.parts.ring;
    if (ring) {
      const material = ring.material as THREE.MeshBasicMaterial;
      material.color.copy(entry.ringColor);
      material.opacity = entry.ringOpacity;
      ring.visible = entry.ringOpacity > 0.01;
    }
    const halo = entry.parts.halo;
    const haloMaterial = entry.parts.haloMaterial;
    if (halo && haloMaterial) {
      haloMaterial.color.copy(entry.ringColor);
      haloMaterial.opacity = Math.min(0.95, entry.haloOpacity * 1.75);
      halo.visible = entry.haloOpacity > 0.01;
    }
  }

  private mountHubVisual(visual: THREE.Object3D): void {
    this.hubRoot.remove(this.hubVisual);
    disposeObject(this.hubVisual);
    this.hubVisual = visual;
    this.hubRoot.add(visual);
    const core = visual.getObjectByName('HubCore') as THREE.Mesh | undefined;
    const coreMaterial = getToonMaterial(core);
    if (coreMaterial) coreMaterial.userData.animated = true;
    this.hubParts = {
      ring: visual.getObjectByName('HubRing') ?? null,
      core: core && core.isMesh ? core : null,
      origin: visual.getObjectByName('CableOrigin') ?? null,
      coreBaseY: core ? core.position.y : 0,
    };
  }

  private updateHub(dt: number, elapsed: number): void {
    this.hubBoost += (this.hubBoostTarget - this.hubBoost) * (1 - Math.exp(-dt * 4));
    const { ring, core, coreBaseY } = this.hubParts;
    if (ring) {
      const axis = ring.userData.spinAxis === 'z' ? 'z' : 'y';
      ring.rotation[axis] += dt * 0.45 * this.hubBoost;
    }
    if (core) {
      core.rotation.y += dt * 0.9 * this.hubBoost;
      core.position.y = coreBaseY + 0.04 * Math.sin(elapsed * 1.5);
      const material = getToonMaterial(core);
      if (material) {
        material.emissiveIntensity = 0.9 + 0.35 * Math.sin(elapsed * 2.2) + clamp(this.hubBoost - 1, 0, 4) * 0.15;
      }
    }
  }

  private updatePointer(event: PointerEvent): void {
    const rect = this.renderer.domElement.getBoundingClientRect();
    if (rect.width <= 0 || rect.height <= 0) return;
    this.pointerNdc.set(
      ((event.clientX - rect.left) / rect.width) * 2 - 1,
      -((event.clientY - rect.top) / rect.height) * 2 + 1,
    );
  }

  private pickNode(): string | null {
    const hitboxes: THREE.Object3D[] = [];
    this.entries.forEach((entry) => {
      if (!entry.removing) hitboxes.push(entry.hitbox);
    });
    if (hitboxes.length === 0) return null;
    this.raycaster.setFromCamera(this.pointerNdc, this.camera);
    const hits = this.raycaster.intersectObjects(hitboxes, false);
    return hits.length > 0 ? (hits[0].object.userData.nodeId as string) : null;
  }

  private processHover(): void {
    if (!this.hoverDirty || this.pointerDown) return;
    this.hoverDirty = false;
    const id = this.pointerInside ? this.pickNode() : null;
    this.setHovered(id);
  }

  private setHovered(id: string | null): void {
    if (id === this.hoveredId) return;
    this.hoveredId = id;
    this.renderer.domElement.style.cursor = id ? 'pointer' : '';
    this.callbacks.onHoverNode?.(id);
  }

  private readonly handlePointerMove = (event: PointerEvent): void => {
    this.pointerInside = true;
    this.updatePointer(event);
    if (this.pointerDown) return;
    this.hoverDirty = true;
  };

  private readonly handlePointerDown = (event: PointerEvent): void => {
    if (event.button !== 0) return;
    this.pointerDown = true;
    this.downX = event.clientX;
    this.downY = event.clientY;
  };

  private readonly handlePointerUp = (event: PointerEvent): void => {
    if (event.button !== 0) return;
    const wasDown = this.pointerDown;
    this.pointerDown = false;
    this.updatePointer(event);
    const moved = Math.hypot(event.clientX - this.downX, event.clientY - this.downY);
    if (wasDown && moved < CLICK_SLOP_PX) {
      const id = this.pickNode();
      this.selectedId = id;
      this.callbacks.onSelectNode?.(id);
    }
    this.hoverDirty = true;
  };

  private readonly handlePointerCancel = (): void => {
    this.pointerDown = false;
    this.hoverDirty = true;
  };

  private readonly handlePointerLeave = (): void => {
    this.pointerInside = false;
    if (this.pointerDown) return;
    this.hoverDirty = true;
  };

  private resize(): void {
    if (this.disposed) return;
    const width = Math.max(1, this.container.clientWidth);
    const height = Math.max(1, this.container.clientHeight);
    this.renderer.setSize(width, height, false);
    this.camera.aspect = width / height;
    this.camera.updateProjectionMatrix();
  }
}
