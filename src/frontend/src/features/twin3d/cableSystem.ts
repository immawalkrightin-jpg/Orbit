import * as THREE from 'three';
import type { RoutingSnapshotDto, TrafficPulseDto } from '../../shared/types';
import type { OrbitTwinScene } from './OrbitTwinScene';
import type { CableKind, NodeCableCounts, PeerLinkSpec, TwinCableInfo, TwinNodeModel } from './twinTypes';

export interface CableSystemCallbacks {
  onHoverCable?: (cable: TwinCableInfo | null) => void;
  onSelectCable?: (cable: TwinCableInfo | null) => void;
}

const TUBE_SEGMENTS = 72;
const RADIAL_SEGMENTS = 8;
const PICK_SEGMENTS = 32;
const PICK_RADIAL = 6;
const PICK_RADIUS = 0.14;
const CONTROL_RADIUS = 0.032;
const DATA_RADIUS = 0.04;
const MOVE_EPSILON = 0.015;
const CLICK_SLOP_PX = 6;
const CONTROL_MID_Y = 0.08;
const DATA_MID_Y = 1.85;
const DATA_MID_STEP = 0.25;
const PEER_MID_Y = 2.45;
const PEER_RADIUS = 0.045;
const DATA_LATERAL_STEP = 0.32;
const MAX_PACKETS = 160;
const RATE_TAU = 2.2;
const RETRY_TAU = 6;
const STALE_LATENCY_S = 12;
const INFO_REFRESH_S = 0.25;

const COLOR_PACKET_FAST = 0x4be8ff;
const COLOR_PACKET_SLOW = 0xffb454;
const COLOR_PACKET_ERROR = 0xff4f6d;
const COLOR_CONTROL = 0x20e0c8;
const COLOR_DATA = 0x2fb8ff;
const COLOR_PEER = 0xf5a623;

const colorFor = (kind: CableKind) => (kind === 'control' ? COLOR_CONTROL : kind === 'peer' ? COLOR_PEER : COLOR_DATA);
const flowSpeedFor = (kind: CableKind) => (kind === 'control' ? 0.22 : kind === 'peer' ? 0.5 : 0.65);
const radiusFor = (kind: CableKind) => (kind === 'control' ? CONTROL_RADIUS : kind === 'peer' ? PEER_RADIUS : DATA_RADIUS);

const UNIT_Z = new THREE.Vector3(0, 0, 1);
const CIRCUIT_RANK = { Closed: 0, HalfOpen: 1, Open: 2 } as const;
type CircuitState = keyof typeof CIRCUIT_RANK;

const clamp = (value: number, min: number, max: number) => Math.min(max, Math.max(min, value));

const VERTEX_SHADER = /* glsl */ `
  varying vec2 vUv;
  varying vec3 vNormalV;
  varying vec3 vViewDir;
  void main() {
    vUv = uv;
    vec4 mv = modelViewMatrix * vec4(position, 1.0);
    vNormalV = normalize(normalMatrix * normal);
    vViewDir = normalize(-mv.xyz);
    gl_Position = projectionMatrix * mv;
  }
`;

const FRAGMENT_SHADER = /* glsl */ `
  uniform float uTime;
  uniform vec3 uColor;
  uniform float uHover;
  uniform float uFlowSpeed;
  uniform float uPulseIntensity;
  uniform float uStatus;
  varying vec2 vUv;
  varying vec3 vNormalV;
  varying vec3 vViewDir;

  void main() {
    float facing = clamp(dot(normalize(vNormalV), normalize(vViewDir)), 0.0, 1.0);
    float rim = pow(1.0 - facing, 2.0);

    float phase = vUv.x - uTime * uFlowSpeed;
    float wave = 0.5 + 0.5 * sin(phase * 38.0);
    float band = smoothstep(0.55, 1.0, wave);

    vec3 base = uColor;
    float glow = 0.55;
    float alpha = 1.0;
    float waveGain = 1.0;

    if (uStatus > 1.5) {
      // Offline: dim, broken, dashed red.
      float dash = step(0.5, fract(vUv.x * 26.0 - uTime * 0.15));
      base = vec3(0.62, 0.1, 0.18);
      glow = 0.3;
      alpha = mix(0.12, 0.8, dash);
      waveGain = 0.0;
    } else if (uStatus > 0.5) {
      // Degraded: pulsing amber.
      base = vec3(1.0, 0.71, 0.33);
      glow = 0.5 + 0.35 * sin(uTime * 5.0);
    }

    vec3 col = base * (glow + band * 0.65 * waveGain * (0.55 + uPulseIntensity));
    col += base * rim * 0.9;
    col += base * uPulseIntensity * 0.35;

    // Hover: luminance boost plus a bright scanning highlight end to end.
    float scan = fract(uTime * 1.4);
    float head = smoothstep(0.1, 0.0, abs(vUv.x - scan));
    col *= 1.0 + uHover * 1.6;
    col += vec3(0.78, 1.0, 1.0) * head * uHover * 1.5;

    gl_FragColor = vec4(col * alpha, 1.0);
  }
`;

interface CableSpec {
  id: string;
  nodeId: string;
  targetNodeId?: string;
  kind: CableKind;
  workloadId: string | null;
  workloadName: string | null;
  index: number;
  dataTotal: number;
}

interface CableEntry extends CableSpec {
  mesh: THREE.Mesh;
  pick: THREE.Mesh;
  material: THREE.ShaderMaterial;
  curve: THREE.CatmullRomCurve3 | null;
  hub: THREE.Vector3;
  socket: THREE.Vector3;
  built: boolean;
  dirty: boolean;
  hover: number;
  pulse: number;
}

interface Packet {
  cableId: string;
  reverse: boolean;
  t: number;
  duration: number;
  mesh: THREE.Mesh;
}

interface FlowStat {
  load: number;
  retries: number;
  errors: number;
  latency: number | null;
  lastAt: number;
}

interface RouteAggregate {
  circuit: CircuitState;
  errors: number;
  ewma: number | null;
}

type PacketTone = 'fast' | 'slow' | 'error';

export class OrbitCableSystem {
  private readonly twin: OrbitTwinScene;
  private readonly callbacks: Required<CableSystemCallbacks>;
  private readonly group = new THREE.Group();
  private readonly cables = new Map<string, CableEntry>();
  private readonly packets: Packet[] = [];
  private readonly nodes = new Map<string, TwinNodeModel>();
  private readonly stats = new Map<string, FlowStat>();
  private readonly routeByNode = new Map<string, RouteAggregate>();
  private readonly routeByKey = new Map<string, RouteAggregate>();
  private readonly raycaster = new THREE.Raycaster();
  private readonly ndc = new THREE.Vector2();
  private readonly tmpHub = new THREE.Vector3();
  private readonly tmpSocket = new THREE.Vector3();
  private readonly tmpPoint = new THREE.Vector3();
  private readonly tmpTangent = new THREE.Vector3();
  private readonly packetGeometry = new THREE.SphereGeometry(0.06, 12, 12);
  private readonly haloGeometry = new THREE.SphereGeometry(0.13, 12, 12);
  private readonly packetMaterials: Record<PacketTone, THREE.MeshBasicMaterial>;
  private readonly haloMaterials: Record<PacketTone, THREE.MeshBasicMaterial>;

  private highlightedNode: string | null = null;
  private hoveredCableId: string | null = null;
  private selectedCableId: string | null = null;
  private clock = 0;
  private infoTimer = 0;
  private pointerDown = false;
  private pointerInside = false;
  private hoverDirty = false;
  private cursorOwned = false;
  private downX = 0;
  private downY = 0;
  private disposed = false;

  constructor(twin: OrbitTwinScene, callbacks: CableSystemCallbacks = {}) {
    this.twin = twin;
    this.callbacks = {
      onHoverCable: callbacks.onHoverCable ?? (() => undefined),
      onSelectCable: callbacks.onSelectCable ?? (() => undefined),
    };
    this.group.name = 'CableSystemGroup';
    twin.getScene().add(this.group);

    const tones: PacketTone[] = ['fast', 'slow', 'error'];
    const hex: Record<PacketTone, number> = {
      fast: COLOR_PACKET_FAST, slow: COLOR_PACKET_SLOW, error: COLOR_PACKET_ERROR,
    };
    const make = (tone: PacketTone, opacity: number) =>
      new THREE.MeshBasicMaterial({
        color: hex[tone], transparent: true, opacity, blending: THREE.AdditiveBlending, depthWrite: false,
      });
    this.packetMaterials = { fast: make('fast', 1), slow: make('slow', 1), error: make('error', 1) };
    this.haloMaterials = { fast: make('fast', 0.28), slow: make('slow', 0.28), error: make('error', 0.28) };
    void tones;

    const canvas = twin.getDomElement();
    canvas.addEventListener('pointermove', this.handlePointerMove);
    canvas.addEventListener('pointerdown', this.handlePointerDown);
    canvas.addEventListener('pointerup', this.handlePointerUp);
    canvas.addEventListener('pointerleave', this.handlePointerLeave);
  }

  // ---------------------------------------------------------------- public API

  sync(
    nodes: TwinNodeModel[],
    routingStats: RoutingSnapshotDto[],
    dataFlowActive: boolean,
    peerLinks: PeerLinkSpec[] = [],
  ): void {
    if (this.disposed) return;
    this.nodes.clear();
    this.ingestRouting(routingStats);

    const wanted = new Map<string, CableSpec>();
    nodes.forEach((node) => {
      this.nodes.set(node.nodeId, node);
      wanted.set(`${node.nodeId}:control`, {
        id: `${node.nodeId}:control`, nodeId: node.nodeId, kind: 'control',
        workloadId: null, workloadName: null, index: 0, dataTotal: 0,
      });

      const workloads = new Map<string, string>();
      node.activeInstances.forEach((instance) => {
        if (!workloads.has(instance.workloadId)) workloads.set(instance.workloadId, instance.workloadName);
      });
      const dataSpecs: Omit<CableSpec, 'index' | 'dataTotal'>[] = [];
      workloads.forEach((name, workloadId) => {
        dataSpecs.push({ id: `${node.nodeId}:data:${workloadId}`, nodeId: node.nodeId, kind: 'data', workloadId, workloadName: name });
      });
      if (dataSpecs.length === 0 && dataFlowActive && node.status === 'Online') {
        dataSpecs.push({ id: `${node.nodeId}:data:general`, nodeId: node.nodeId, kind: 'data', workloadId: null, workloadName: null });
      }
      dataSpecs.forEach((spec, index) => {
        wanted.set(spec.id, { ...spec, index, dataTotal: dataSpecs.length });
      });
    });

    // East-West peer cables: only when both endpoints exist and differ.
    peerLinks.forEach((link) => {
      if (link.fromNodeId === link.toNodeId) return;
      if (!this.nodes.has(link.fromNodeId) || !this.nodes.has(link.toNodeId)) return;
      const id = `peer:${link.id}`;
      wanted.set(id, {
        id, nodeId: link.fromNodeId, targetNodeId: link.toNodeId, kind: 'peer',
        workloadId: null, workloadName: null, index: 0, dataTotal: 0,
      });
    });

    wanted.forEach((spec, id) => {
      const existing = this.cables.get(id);
      if (!existing) {
        this.cables.set(id, this.createCable(spec));
        return;
      }
      if (existing.index !== spec.index || existing.dataTotal !== spec.dataTotal) existing.dirty = true;
      existing.index = spec.index;
      existing.dataTotal = spec.dataTotal;
      existing.workloadName = spec.workloadName;
      existing.targetNodeId = spec.targetNodeId;
    });
    Array.from(this.cables.keys()).forEach((id) => {
      if (!wanted.has(id)) this.removeCable(id);
    });
  }

  setSelectedCable(cableId: string | null): void {
    this.selectedCableId = cableId;
  }

  setHighlightedNode(nodeId: string | null): void {
    if (this.highlightedNode === nodeId) return;
    this.highlightedNode = nodeId;
    if (nodeId) this.setHovered(null);
    else this.hoverDirty = true;
  }

  emitPulse(pulse: TrafficPulseDto): void {
    if (this.disposed) return;
    const isError = pulse.errorCount > 0 || pulse.retryCount > 0;
    this.record(pulse.nodeId, pulse.workloadId, pulse.requestCount, pulse.avgLatencyMs, pulse.errorCount, pulse.retryCount);
    const count = clamp(Math.ceil(pulse.requestCount / 2), 1, 6);
    this.spawnPackets(pulse.nodeId, pulse.workloadId, count, pulse.avgLatencyMs, isError);
  }

  emitVisualBurst(nodeId: string, count = 3, latencyMs = 20, isError = false): void {
    if (this.disposed) return;
    const n = clamp(Math.round(count), 1, 6);
    this.record(nodeId, null, n, latencyMs, isError ? n : 0, 0);
    this.spawnPackets(nodeId, null, n, latencyMs, isError);
  }

  /** Spawns glowing East-West packets along the peer cable linking the two nodes (either direction). */
  emitPeerBurst(fromNodeId: string, toNodeId: string, count = 2, latencyMs = 18): void {
    if (this.disposed) return;
    let found: CableEntry | null = null;
    let reverse = false;
    this.cables.forEach((cable) => {
      if (found || cable.kind !== 'peer' || !cable.targetNodeId) return;
      if (cable.nodeId === fromNodeId && cable.targetNodeId === toNodeId) found = cable;
      else if (cable.nodeId === toNodeId && cable.targetNodeId === fromNodeId) {
        found = cable;
        reverse = true;
      }
    });
    const cable = found as CableEntry | null;
    if (!cable || !cable.mesh.visible) return;
    const n = clamp(Math.round(count), 1, 5);
    this.recordCable(cable.id, n, latencyMs, 0, 0);
    this.spawnOnCable(cable, n, latencyMs, false, reverse);
  }

  getCableCountsByNode(): Record<string, NodeCableCounts> {
    const out: Record<string, NodeCableCounts> = {};
    const bucket = (nodeId: string) => (out[nodeId] ??= { total: 0, control: 0, data: 0, peer: 0 });
    this.cables.forEach((cable) => {
      if (cable.kind === 'peer') {
        [cable.nodeId, cable.targetNodeId].forEach((id) => {
          if (!id) return;
          const entry = bucket(id);
          entry.peer += 1;
          entry.total += 1;
        });
        return;
      }
      const entry = bucket(cable.nodeId);
      entry.total += 1;
      if (cable.kind === 'control') entry.control += 1;
      else entry.data += 1;
    });
    return out;
  }

  update(dt: number, elapsed: number): void {
    if (this.disposed) return;
    this.clock = elapsed;
    const ease = 1 - Math.exp(-dt * 10);

    this.cables.forEach((cable) => {
      this.refreshGeometry(cable);
      const target = Math.max(
        cable.id === this.hoveredCableId ? 1 : 0,
        cable.id === this.selectedCableId ? 0.55 : 0,
        this.highlightedNode !== null
          && (this.highlightedNode === cable.nodeId || this.highlightedNode === cable.targetNodeId) ? 0.75 : 0,
      );
      const uniforms = cable.material.uniforms;
      cable.hover += (target - cable.hover) * ease;
      cable.pulse = Math.max(0, cable.pulse - dt * 2.2);
      uniforms.uTime.value = elapsed;
      uniforms.uHover.value = cable.hover;
      uniforms.uPulseIntensity.value += (cable.pulse - uniforms.uPulseIntensity.value) * ease;
      uniforms.uStatus.value = this.statusCode(cable);
      uniforms.uFlowSpeed.value = flowSpeedFor(cable.kind) + cable.pulse * 0.5;
    });

    this.decayStats(dt);
    this.updatePackets(dt);
    this.processHover();

    this.infoTimer += dt;
    if (this.infoTimer >= INFO_REFRESH_S) {
      this.infoTimer = 0;
      if (this.hoveredCableId) this.callbacks.onHoverCable(this.infoFor(this.hoveredCableId));
      if (this.selectedCableId) this.callbacks.onSelectCable(this.infoFor(this.selectedCableId));
    }
  }

  dispose(): void {
    if (this.disposed) return;
    this.disposed = true;
    const canvas = this.twin.getDomElement();
    canvas.removeEventListener('pointermove', this.handlePointerMove);
    canvas.removeEventListener('pointerdown', this.handlePointerDown);
    canvas.removeEventListener('pointerup', this.handlePointerUp);
    canvas.removeEventListener('pointerleave', this.handlePointerLeave);
    if (this.cursorOwned) canvas.style.cursor = '';

    this.packets.forEach((packet) => this.group.remove(packet.mesh));
    this.packets.length = 0;
    Array.from(this.cables.keys()).forEach((id) => this.removeCable(id, true));
    this.group.parent?.remove(this.group);
    this.packetGeometry.dispose();
    this.haloGeometry.dispose();
    Object.values(this.packetMaterials).forEach((material) => material.dispose());
    Object.values(this.haloMaterials).forEach((material) => material.dispose());
  }

  // ----------------------------------------------------------------- cables

  private createCable(spec: CableSpec): CableEntry {
    const material = new THREE.ShaderMaterial({
      uniforms: {
        uTime: { value: 0 },
        uColor: { value: new THREE.Color(colorFor(spec.kind)) },
        uHover: { value: 0 },
        uFlowSpeed: { value: flowSpeedFor(spec.kind) },
        uPulseIntensity: { value: 0 },
        uStatus: { value: 0 },
      },
      vertexShader: VERTEX_SHADER,
      fragmentShader: FRAGMENT_SHADER,
      transparent: true,
      depthWrite: false,
      blending: THREE.AdditiveBlending,
    });
    const mesh = new THREE.Mesh(new THREE.BufferGeometry(), material);
    mesh.name = `Cable_${spec.id}`;
    mesh.renderOrder = 2;
    mesh.visible = false;
    mesh.frustumCulled = false;

    const pick = new THREE.Mesh(
      new THREE.BufferGeometry(),
      new THREE.MeshBasicMaterial({ visible: false, side: THREE.DoubleSide }),
    );
    pick.name = `CablePick_${spec.id}`;
    pick.userData.cableId = spec.id;
    pick.visible = false;
    pick.frustumCulled = false;

    this.group.add(mesh, pick);
    return {
      ...spec, mesh, pick, material, curve: null,
      hub: new THREE.Vector3(Number.NaN, 0, 0), socket: new THREE.Vector3(Number.NaN, 0, 0),
      built: false, dirty: true, hover: 0, pulse: 0,
    };
  }

  private removeCable(id: string, silent = false): void {
    const cable = this.cables.get(id);
    if (!cable) return;
    this.cables.delete(id);
    this.group.remove(cable.mesh, cable.pick);
    cable.mesh.geometry.dispose();
    cable.pick.geometry.dispose();
    cable.material.dispose();
    (cable.pick.material as THREE.Material).dispose();

    for (let i = this.packets.length - 1; i >= 0; i -= 1) {
      if (this.packets[i].cableId !== id) continue;
      this.group.remove(this.packets[i].mesh);
      this.packets.splice(i, 1);
    }
    if (silent) return;
    if (this.hoveredCableId === id) this.setHovered(null);
    if (this.selectedCableId === id) {
      this.selectedCableId = null;
      this.callbacks.onSelectCable(null);
    }
  }

  private refreshGeometry(cable: CableEntry): void {
    let hub: THREE.Vector3 | null;
    let socket: THREE.Vector3 | null;
    if (cable.kind === 'peer') {
      hub = this.twin.getServerSocketWorld(cable.nodeId, 'data', this.tmpHub);
      socket = cable.targetNodeId
        ? this.twin.getServerSocketWorld(cable.targetNodeId, 'data', this.tmpSocket)
        : null;
    } else {
      hub = this.twin.getHubOriginWorld(this.tmpHub);
      socket = this.twin.getServerSocketWorld(cable.nodeId, cable.kind, this.tmpSocket);
    }
    if (!hub || !socket) {
      cable.mesh.visible = false;
      cable.pick.visible = false;
      return;
    }
    const moved = !cable.built
      || cable.hub.distanceTo(hub) > MOVE_EPSILON
      || cable.socket.distanceTo(socket) > MOVE_EPSILON;
    if (moved || cable.dirty) {
      cable.hub.copy(hub);
      cable.socket.copy(socket);
      cable.dirty = false;
      cable.built = true;
      const curve = this.makeCurve(cable, hub, socket);
      cable.curve = curve;
      cable.mesh.geometry.dispose();
      cable.mesh.geometry = new THREE.TubeGeometry(
        curve, TUBE_SEGMENTS, radiusFor(cable.kind), RADIAL_SEGMENTS, false,
      );
      cable.pick.geometry.dispose();
      cable.pick.geometry = new THREE.TubeGeometry(curve, PICK_SEGMENTS, PICK_RADIUS, PICK_RADIAL, false);
    }
    cable.mesh.visible = true;
    cable.pick.visible = true;
  }

  private makeCurve(cable: CableEntry, hub: THREE.Vector3, socket: THREE.Vector3): THREE.CatmullRomCurve3 {
    if (cable.kind === 'peer') {
      const at = (t: number, lift: number): THREE.Vector3 => {
        const point = hub.clone().lerp(socket, t);
        point.y = THREE.MathUtils.lerp(point.y, PEER_MID_Y, lift);
        return point;
      };
      return new THREE.CatmullRomCurve3(
        [hub.clone(), at(0.2, 0.75), at(0.5, 1), at(0.8, 0.75), socket.clone()],
        false,
        'centripetal',
      );
    }

    const isControl = cable.kind === 'control';
    const midY = isControl ? CONTROL_MID_Y : DATA_MID_Y + cable.index * DATA_MID_STEP;
    const lateral = isControl ? 0 : (cable.index - (cable.dataTotal - 1) / 2) * DATA_LATERAL_STEP;

    const dx = socket.x - hub.x;
    const dz = socket.z - hub.z;
    const length = Math.hypot(dx, dz) || 1;
    const perpX = -dz / length;
    const perpZ = dx / length;

    const at = (t: number, lateralScale: number, lift: number): THREE.Vector3 => {
      const point = hub.clone().lerp(socket, t);
      point.y = THREE.MathUtils.lerp(point.y, midY, lift);
      point.x += perpX * lateral * lateralScale;
      point.z += perpZ * lateral * lateralScale;
      return point;
    };
    const points = [
      hub.clone(),
      at(0.2, 0.55, 0.75),
      at(0.5, 1, 1),
      at(0.8, 0.55, 0.75),
      socket.clone(),
    ];
    return new THREE.CatmullRomCurve3(points, false, 'centripetal');
  }

  private statusCode(cable: CableEntry): number {
    if (cable.kind === 'peer') {
      const a = this.nodes.get(cable.nodeId);
      const b = cable.targetNodeId ? this.nodes.get(cable.targetNodeId) : undefined;
      if (!a || !b || a.status === 'Offline' || b.status === 'Offline') return 2;
      if (a.status === 'Degraded' || b.status === 'Degraded') return 1;
      return 0;
    }
    const node = this.nodes.get(cable.nodeId);
    if (!node || node.status === 'Offline') return 2;
    const route = this.routeFor(cable);
    if (node.status === 'Degraded' || (route && route.circuit !== 'Closed')) return 1;
    return 0;
  }

  // ------------------------------------------------------------------ stats

  private ingestRouting(snapshots: RoutingSnapshotDto[]): void {
    this.routeByNode.clear();
    this.routeByKey.clear();
    const merge = (map: Map<string, RouteAggregate>, key: string, circuit: CircuitState, errors: number, ewma: number | null) => {
      const current = map.get(key);
      if (!current) {
        map.set(key, { circuit, errors, ewma });
        return;
      }
      if (CIRCUIT_RANK[circuit] > CIRCUIT_RANK[current.circuit]) current.circuit = circuit;
      current.errors += errors;
      if (ewma !== null) current.ewma = current.ewma === null ? ewma : Math.max(current.ewma, ewma);
    };
    snapshots.forEach((snapshot) => {
      snapshot.instances.forEach((instance) => {
        merge(this.routeByNode, instance.nodeId, instance.circuitState, instance.totalErrors, instance.ewmaLatencyMs);
        merge(this.routeByKey, `${instance.nodeId}|${instance.workloadId}`, instance.circuitState, instance.totalErrors, instance.ewmaLatencyMs);
      });
    });
  }

  private routeFor(cable: CableSpec): RouteAggregate | undefined {
    return cable.workloadId
      ? this.routeByKey.get(`${cable.nodeId}|${cable.workloadId}`)
      : this.routeByNode.get(cable.nodeId);
  }

  private record(
    nodeId: string, workloadId: string | null, count: number, latency: number, errors: number, retries: number,
  ): void {
    const apply = (key: string) => {
      const stat = this.stats.get(key) ?? { load: 0, retries: 0, errors: 0, latency: null, lastAt: this.clock };
      stat.load += count;
      stat.errors += errors;
      stat.retries += retries;
      if (Number.isFinite(latency)) stat.latency = stat.latency === null ? latency : stat.latency * 0.7 + latency * 0.3;
      stat.lastAt = this.clock;
      this.stats.set(key, stat);
    };
    apply(nodeId);
    if (workloadId) apply(`${nodeId}|${workloadId}`);
  }

  private recordCable(cableId: string, count: number, latency: number, errors: number, retries: number): void {
    const stat = this.stats.get(cableId) ?? { load: 0, retries: 0, errors: 0, latency: null, lastAt: this.clock };
    stat.load += count;
    stat.errors += errors;
    stat.retries += retries;
    if (Number.isFinite(latency)) stat.latency = stat.latency === null ? latency : stat.latency * 0.7 + latency * 0.3;
    stat.lastAt = this.clock;
    this.stats.set(cableId, stat);
  }

  private decayStats(dt: number): void {
    const rate = Math.exp(-dt / RATE_TAU);
    const retry = Math.exp(-dt / RETRY_TAU);
    this.stats.forEach((stat, key) => {
      stat.load *= rate;
      stat.errors *= retry;
      stat.retries *= retry;
      if (stat.load < 0.01 && stat.errors < 0.01 && stat.retries < 0.01 && this.clock - stat.lastAt > STALE_LATENCY_S) {
        this.stats.delete(key);
      }
    });
  }

  private infoFor(cableId: string): TwinCableInfo | null {
    const cable = this.cables.get(cableId);
    if (!cable) return null;
    const node = this.nodes.get(cable.nodeId);
    const target = cable.targetNodeId ? this.nodes.get(cable.targetNodeId) : undefined;
    const counts = this.getCableCountsByNode()[cable.nodeId] ?? { total: 0, control: 0, data: 0, peer: 0 };
    const stat = cable.kind === 'peer'
      ? this.stats.get(cable.id)
      : (cable.workloadId ? this.stats.get(`${cable.nodeId}|${cable.workloadId}`) : undefined)
        ?? this.stats.get(cable.nodeId);
    const route = cable.kind === 'peer' ? undefined : this.routeFor(cable);

    const names: string[] = [];
    if (cable.kind === 'data') {
      names.push(cable.workloadName ?? 'Visual flow');
    } else if (cable.kind === 'control') {
      node?.activeInstances.forEach((instance) => {
        if (!names.includes(instance.workloadName)) names.push(instance.workloadName);
      });
    }

    const fresh = stat && this.clock - stat.lastAt <= STALE_LATENCY_S ? stat.latency : null;
    const rps = stat ? stat.load / RATE_TAU : 0;
    return {
      cableId: cable.id,
      nodeId: cable.nodeId,
      nodeName: node?.displayName ?? cable.nodeId,
      targetNodeId: cable.targetNodeId,
      targetNodeName: cable.targetNodeId ? (target?.displayName ?? cable.targetNodeId) : undefined,
      kind: cable.kind,
      status: node?.status ?? 'Unknown',
      connectedCableCount: counts.total,
      controlCount: counts.control,
      dataCount: counts.data,
      peerCount: counts.peer,
      rttMs: node?.liveRttMs ?? null,
      rps: rps < 0.05 ? 0 : Math.round(rps * 10) / 10,
      avgLatencyMs: fresh ?? route?.ewma ?? null,
      errorCount: Math.max(route?.errors ?? 0, Math.round(stat?.errors ?? 0)),
      retryCount: Math.round(stat?.retries ?? 0),
      circuitState: route?.circuit ?? 'N/A',
      workloadNames: names,
    };
  }

  // ---------------------------------------------------------------- packets

  private spawnPackets(nodeId: string, workloadId: string | null, count: number, latencyMs: number, isError: boolean): void {
    const forNode: CableEntry[] = [];
    this.cables.forEach((cable) => {
      if (cable.nodeId === nodeId && cable.mesh.visible) forNode.push(cable);
    });
    if (forNode.length === 0) return;
    const dataCables = forNode.filter((cable) => cable.kind === 'data');
    const cable = (workloadId ? dataCables.find((item) => item.workloadId === workloadId) : undefined)
      ?? dataCables[0]
      ?? forNode.find((item) => item.kind === 'control');
    if (!cable) return;
    this.spawnOnCable(cable, count, latencyMs, isError, false);
  }

  private spawnOnCable(cable: CableEntry, count: number, latencyMs: number, isError: boolean, reverse: boolean): void {
    const tone: PacketTone = isError ? 'error' : latencyMs < 40 ? 'fast' : 'slow';
    const duration = clamp(0.8 + (Number.isFinite(latencyMs) ? latencyMs : 0) / 400, 0.8, 1.8);
    cable.pulse = 1;

    for (let i = 0; i < count; i += 1) {
      if (this.packets.length >= MAX_PACKETS) break;
      const mesh = new THREE.Mesh(this.packetGeometry, this.packetMaterials[tone]);
      mesh.scale.set(1, 1, 2.4);
      mesh.renderOrder = 3;
      mesh.visible = false;
      mesh.frustumCulled = false;
      const halo = new THREE.Mesh(this.haloGeometry, this.haloMaterials[tone]);
      halo.renderOrder = 3;
      mesh.add(halo);
      this.group.add(mesh);
      this.packets.push({ cableId: cable.id, reverse, t: -i * 0.09 - Math.random() * 0.04, duration: duration * (0.9 + Math.random() * 0.25), mesh });
    }
  }

  private updatePackets(dt: number): void {
    for (let i = this.packets.length - 1; i >= 0; i -= 1) {
      const packet = this.packets[i];
      const cable = this.cables.get(packet.cableId);
      packet.t += dt / packet.duration;
      if (!cable || !cable.curve || packet.t >= 1) {
        this.group.remove(packet.mesh);
        this.packets.splice(i, 1);
        continue;
      }
      if (packet.t < 0) {
        packet.mesh.visible = false;
        continue;
      }
      cable.curve.getPointAt(packet.reverse ? 1 - packet.t : packet.t, this.tmpPoint);
      cable.curve.getTangentAt(packet.reverse ? 1 - packet.t : packet.t, this.tmpTangent);
      if (packet.reverse) this.tmpTangent.negate();
      packet.mesh.position.copy(this.tmpPoint);
      packet.mesh.quaternion.setFromUnitVectors(UNIT_Z, this.tmpTangent);
      packet.mesh.visible = cable.mesh.visible;
    }
  }

  // ---------------------------------------------------------------- picking

  private updatePointer(event: PointerEvent): void {
    const rect = this.twin.getDomElement().getBoundingClientRect();
    if (rect.width <= 0 || rect.height <= 0) return;
    this.ndc.set(
      ((event.clientX - rect.left) / rect.width) * 2 - 1,
      -((event.clientY - rect.top) / rect.height) * 2 + 1,
    );
  }

  private pickCable(): string | null {
    if (this.highlightedNode) return null;
    const pickables: THREE.Object3D[] = [];
    this.cables.forEach((cable) => {
      if (cable.pick.visible && cable.built) pickables.push(cable.pick);
    });
    if (pickables.length === 0) return null;
    this.raycaster.setFromCamera(this.ndc, this.twin.getCamera());
    const hits = this.raycaster.intersectObjects(pickables, false);
    return hits.length > 0 ? (hits[0].object.userData.cableId as string) : null;
  }

  private processHover(): void {
    if (!this.hoverDirty || this.pointerDown) return;
    this.hoverDirty = false;
    this.setHovered(this.pointerInside ? this.pickCable() : null);
  }

  private setHovered(id: string | null): void {
    if (id === this.hoveredCableId) return;
    this.hoveredCableId = id;
    const canvas = this.twin.getDomElement();
    if (id) {
      canvas.style.cursor = 'pointer';
      this.cursorOwned = true;
    } else if (this.cursorOwned) {
      canvas.style.cursor = '';
      this.cursorOwned = false;
    }
    this.callbacks.onHoverCable(id ? this.infoFor(id) : null);
  }

  private readonly handlePointerMove = (event: PointerEvent): void => {
    this.pointerInside = true;
    this.updatePointer(event);
    if (!this.pointerDown) this.hoverDirty = true;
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
      const id = this.pickCable();
      this.selectedCableId = id;
      this.callbacks.onSelectCable(id ? this.infoFor(id) : null);
    }
    this.hoverDirty = true;
  };

  private readonly handlePointerLeave = (): void => {
    this.pointerInside = false;
    if (!this.pointerDown) this.hoverDirty = true;
  };
}
