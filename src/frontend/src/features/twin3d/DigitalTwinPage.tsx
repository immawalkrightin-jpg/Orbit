import { useCallback, useEffect, useLayoutEffect, useMemo, useRef, useState } from 'react';
import type { PointerEvent as ReactPointerEvent } from 'react';
import {
  fetchDeployments,
  fetchRoutingStats,
  fetchWorkloads,
  previewPlacement,
  sendRoutedTestRequest,
  stopDeployment,
  updateNodeCapabilities,
  utcMs,
} from '../../shared/api';
import type {
  CapabilityDto,
  DeploymentInstanceDto,
  ExperimentProgressDto,
  NodeSummaryDto,
  PlacementDecisionDto,
  PreviewPlacementRequest,
  RoutingSnapshotDto,
  SchedulingStrategyName,
  TelemetrySampleDto,
  WorkloadSummaryDto,
} from '../../shared/types';
import { useNow } from '../../shared/useOrbitCluster';
import { useOrbitAudio } from '../../shared/orbitAudioContext';
import { emitTutorialAction } from '../../shared/tutorialBus';
import type { OrbitCluster } from '../../shared/useOrbitCluster';
import { computeTargetRadius } from './arenaGrid';
import { OrbitCableSystem } from './cableSystem';
import OrbitTerminal from './OrbitTerminal';
import { OrbitTwinScene } from './OrbitTwinScene';
import PreviewNodePopover from './PreviewNodePopover';
import type {
  CableKind,
  CustomPreviewConfig,
  NodeCableCounts,
  PeerLinkSpec,
  PlacementNodeState,
  ServerArchetype,
  TwinAudioMode,
  TwinCableInfo,
  TwinNodeModel,
} from './twinTypes';
import './twin3d.css';
import './twin3d-extras.css';
import './twin3d-peer.css';

const ACTIVE_STATUSES = new Set(['Pending', 'Starting', 'Running', 'Stopping']);
const ARCHETYPE_CYCLE: ServerArchetype[] = ['general', 'gpu', 'highmem'];
const MAX_PREVIEWS = 12;

const FLOW_PROBE_PATH = '/work?cpuMs=10&memMb=2&delayMs=5';
const FLOW_MAX_IN_FLIGHT = 6;
const VISUAL_BURST_MS = 240;
const DEFAULT_FLOW_RPS = 5;
const clampRps = (value: number) => Math.min(15, Math.max(1, Math.round(value)));

const ARCHETYPE_LABEL: Record<ServerArchetype, string> = {
  general: 'General compute',
  gpu: 'GPU accelerated',
  highmem: 'High memory',
};

const AUDIO_LABEL: Record<TwinAudioMode, string> = {
  shallows: 'Shallows',
  simulation: 'Simulation',
  'ai-chat': 'AI Chat',
};

const WHATIF_PRESETS: Record<ServerArchetype, { label: string; request: PreviewPlacementRequest }> = {
  gpu: {
    label: 'GPU Inference',
    request: { minCpuCores: 4, minRamMb: 8192, requiredCapabilities: ['gpu.cuda'], exclusiveGpu: true, preferLowLoad: true },
  },
  general: {
    label: 'General API',
    request: { minCpuCores: 2, minRamMb: 2048, requiredCapabilities: [], preferLowRtt: true },
  },
  highmem: {
    label: 'High-Mem Batch',
    request: { minCpuCores: 8, minRamMb: 65536, requiredCapabilities: [], preferLowLoad: true },
  },
};

type CableCounts = Record<string, NodeCableCounts>;

interface PreviewSeed {
  id: string;
  seq: number;
  archetype: ServerArchetype;
  cores: number;
  ramGb: number;
  capabilities: string[];
}

interface ResizeNote {
  direction: 'expand' | 'shrink';
  radius: number;
  nodeCount: number;
}

interface WhatIfState {
  key: string;
  label: string;
  busy: boolean;
  decision: PlacementDecisionDto | null;
  error: string | null;
}

const simCapability = (key: string): CapabilityDto => ({ key, value: 'simulated', isSimulated: true });

const PREVIEW_DEFAULTS: Record<ServerArchetype, CustomPreviewConfig> = {
  general: { archetype: 'general', cores: 8, ramGb: 16, capabilities: [] },
  gpu: { archetype: 'gpu', cores: 16, ramGb: 32, capabilities: ['gpu.cuda'] },
  highmem: {
    archetype: 'highmem', cores: 32, ramGb: 128, capabilities: ['memory.tier', 'storage.high_throughput'],
  },
};

const QUICK_CAPABILITIES = ['gpu.cuda', 'memory.tier', 'video.hw_encode'];

const capSignature = (capabilities: CapabilityDto[]) =>
  capabilities.map((capability) => capability.key).sort().join('|');

const samePair = (link: PeerLinkSpec, a: string, b: string) =>
  (link.fromNodeId === a && link.toNodeId === b) || (link.fromNodeId === b && link.toNodeId === a);

function resolveNodeQuery(list: TwinNodeModel[], raw: string): { node?: TwinNodeModel; error?: string } {
  const q = raw.trim().toLowerCase();
  let matches = list.filter((n) => n.nodeId.toLowerCase() === q || n.displayName.toLowerCase() === q);
  if (matches.length === 0) {
    matches = list.filter((n) => n.nodeId.toLowerCase().startsWith(q) || n.displayName.toLowerCase().startsWith(q));
  }
  if (matches.length === 1) return { node: matches[0] };
  if (matches.length === 0) return { error: `no node matches "${raw}"` };
  return { error: `"${raw}" is ambiguous (${matches.map((m) => m.nodeId).join(', ')})` };
}

function deriveArchetype(node: NodeSummaryDto): ServerArchetype {
  const keys = node.capabilities.map((capability) => capability.key.toLowerCase());
  if (keys.some((key) => key.startsWith('gpu'))) return 'gpu';
  if (node.totalRamMb >= 32768 || keys.includes('storage.high_throughput')) return 'highmem';
  return 'general';
}

const isArchetype = (value: string): value is ServerArchetype => (ARCHETYPE_CYCLE as string[]).includes(value);

function findWorkload(workloads: WorkloadSummaryDto[], query: string): WorkloadSummaryDto | null {
  const q = query.trim().toLowerCase();
  if (!q) return null;
  const exact = workloads.find((w) => w.workloadId.toLowerCase() === q || w.name.toLowerCase() === q);
  if (exact) return exact;
  const prefix = workloads.filter((w) => w.name.toLowerCase().startsWith(q) || w.workloadId.toLowerCase().startsWith(q));
  return prefix.length === 1 ? prefix[0] : null;
}

function toTwinNode(
  node: NodeSummaryDto, sample: TelemetrySampleDto | undefined, instances: DeploymentInstanceDto[],
): TwinNodeModel {
  return {
    ...node,
    isPreview: false,
    archetype: deriveArchetype(node),
    liveCpuPercent: sample?.cpuUsagePercent ?? node.latestCpuPercent ?? 0,
    liveUsedRamMb: sample?.usedRamMb ?? node.latestUsedRamMb ?? 0,
    liveRttMs: sample?.rttMs ?? node.lastRttMs,
    activeInstances: instances,
    hasExclusiveGpuLease: instances.some((instance) => instance.lease?.isActive && instance.lease.exclusiveGpu),
  };
}

function buildPreviewNode(seed: PreviewSeed, now: number): TwinNodeModel {
  const spec = {
    cores: seed.cores,
    ramMb: seed.ramGb * 1024,
    capabilities: [simCapability('cpu.x64'), ...seed.capabilities.map((key) => simCapability(key))],
  };
  const wave = (period: number, phase: number) => 0.5 + 0.5 * Math.sin(now / period + phase + seed.seq * 1.7);
  const cpu = 18 + 42 * wave(7000, 0);
  const usedRam = spec.ramMb * (0.25 + 0.4 * wave(11000, 1.3));
  const rtt = 1.5 + 2.5 * wave(5000, 2.1);
  return {
    nodeId: seed.id,
    displayName: `Preview Node ${seed.seq}`,
    hostname: `preview-${seed.seq}.sim`,
    region: 'sim',
    status: 'Online',
    totalCpuCores: spec.cores,
    totalRamMb: spec.ramMb,
    lastSeenUtc: new Date(now).toISOString(),
    lastRttMs: rtt,
    latestCpuPercent: cpu,
    latestUsedRamMb: usedRam,
    capabilities: spec.capabilities,
    isPreview: true,
    archetype: seed.archetype,
    liveCpuPercent: cpu,
    liveUsedRamMb: usedRam,
    liveRttMs: rtt,
    activeInstances: [],
    hasExclusiveGpuLease: seed.archetype === 'gpu' && Math.floor(now / 6000) % 2 === 0,
  };
}

function formatMb(mb: number): string {
  if (mb >= 1024) return `${(mb / 1024).toFixed(mb >= 10240 ? 0 : 1)} GB`;
  return `${Math.round(mb)} MB`;
}

const formatPercent = (value: number) => `${value.toFixed(0)}%`;
const formatRtt = (value: number | null) => (value === null ? '\u2014' : `${value.toFixed(1)} ms`);
const formatMs = (value: number | null | undefined) =>
  value === null || value === undefined || !Number.isFinite(value) ? '\u2014' : `${value.toFixed(1)} ms`;
const formatRps = (value: number | null | undefined) =>
  value === null || value === undefined || !Number.isFinite(value) ? '\u2014' : `${value.toFixed(1)} /s`;
const meterColor = (percent: number) => (percent > 85 ? '#ff5468' : percent > 65 ? '#ffb454' : '#2de2c0');
const cableKindLabel = (kind: CableKind) =>
  (kind === 'control' ? 'Control TCP :7100' : kind === 'peer' ? 'East-West Peer' : 'Data Flow');
const cableTitle = (cable: TwinCableInfo) =>
  (cable.kind === 'peer'
    ? `${cable.nodeName} \u2194 ${cable.targetNodeName ?? cable.targetNodeId ?? '?'}`
    : `Control Hub \u2194 ${cable.nodeName}`);
const cablesText = (counts: NodeCableCounts | undefined) =>
  `${counts?.total ?? 0} (${counts?.control ?? 0} ctrl \u00b7 ${counts?.data ?? 0} data`
  + `${(counts?.peer ?? 0) > 0 ? ` \u00b7 ${counts?.peer} peer` : ''})`;

function ramPercent(node: TwinNodeModel): number {
  return node.totalRamMb > 0 ? (node.liveUsedRamMb / node.totalRamMb) * 100 : 0;
}

function gpuSummary(node: TwinNodeModel): string {
  const capability = node.capabilities.find((item) => item.key.toLowerCase().startsWith('gpu'));
  if (!capability) return 'None';
  const state = node.hasExclusiveGpuLease ? 'Exclusive lease' : 'Idle';
  return capability.isSimulated ? `${state} \u00b7 SIM` : state;
}

function summarizeDecision(label: string, decision: PlacementDecisionDto, nameOf: (id: string) => string): string {
  const eligible = decision.evaluations.filter((evaluation) => evaluation.eligible).length;
  const total = decision.evaluations.length;
  if (decision.succeeded && decision.selectedNodeId) {
    const winner = decision.evaluations.find((evaluation) => evaluation.nodeId === decision.selectedNodeId);
    const score = winner && winner.score !== null && winner.score !== undefined ? ` (score ${winner.score.toFixed(2)})` : '';
    return `${label}: ${nameOf(decision.selectedNodeId)} wins${score} \u00b7 ${eligible}/${total} eligible \u00b7 ${decision.strategyName}`;
  }
  const firstReason = decision.evaluations.find((evaluation) => evaluation.rejectionReasons.length > 0)?.rejectionReasons[0];
  return `${label}: no placement \u2014 ${decision.summary || firstReason || 'no eligible node'}`;
}

function StatusBadge({ status }: { status: string }) {
  return <span className={`twin-badge status-${status.toLowerCase()}`}>{status}</span>;
}

function Meter({ label, percent, detail }: { label: string; percent: number; detail: string }) {
  const clamped = Math.min(100, Math.max(0, percent));
  return (
    <div className="twin-meter">
      <div className="twin-meter-label"><span>{label}</span><span>{detail}</span></div>
      <div className="twin-meter-track">
        <div
          className="twin-meter-fill"
          style={{ width: `${clamped}%`, ['--meter' as string]: meterColor(clamped) }}
        />
      </div>
    </div>
  );
}

interface CableTelemetryProps {
  cable: TwinCableInfo;
  counts: NodeCableCounts | undefined;
  detailed?: boolean;
}

function CableTelemetry({ cable, counts, detailed = false }: CableTelemetryProps) {
  const total = counts?.total ?? cable.connectedCableCount;
  const control = counts?.control ?? cable.controlCount;
  const data = counts?.data ?? cable.dataCount;
  const peer = counts?.peer ?? cable.peerCount;
  const circuit = cable.circuitState ? String(cable.circuitState) : '\u2014';
  return (
    <>
      <div className="twin-cable-count">
        <b>{total}</b> cables connected <span>({control} ctrl {'\u00b7'} {data} data{peer > 0 ? ` \u00b7 ${peer} peer` : ''})</span>
      </div>
      <dl className="twin-kv">
        <dt>Status</dt><dd>{cable.status}</dd>
        <dt>RTT</dt><dd>{formatMs(cable.rttMs)}</dd>
        <dt>Live RPS</dt><dd>{formatRps(cable.rps)}</dd>
        <dt>Avg latency</dt><dd>{formatMs(cable.avgLatencyMs)}</dd>
        <dt>Circuit</dt>
        <dd className={`twin-circuit circuit-${circuit.toLowerCase().replace(/[^a-z]/g, '')}`}>{circuit}</dd>
        {detailed ? (
          <>
            <dt>Errors</dt><dd className={cable.errorCount > 0 ? 'twin-num-bad' : undefined}>{cable.errorCount}</dd>
            <dt>Retries</dt><dd className={cable.retryCount > 0 ? 'twin-num-warn' : undefined}>{cable.retryCount}</dd>
          </>
        ) : (
          <>
            <dt>Workloads</dt><dd>{cable.workloadNames.length > 0 ? cable.workloadNames.join(', ') : '\u2014'}</dd>
          </>
        )}
      </dl>
    </>
  );
}

interface CableInspectorProps {
  cable: TwinCableInfo;
  counts: NodeCableCounts | undefined;
  onInspectServer: (nodeId: string) => void;
  onDisconnect: () => void;
  onClose: () => void;
}

function CableInspector({ cable, counts, onInspectServer, onDisconnect, onClose }: CableInspectorProps) {
  return (
    <aside className="twin-inspector twin-cable-inspector" aria-label="Cable inspector">
      <div className="twin-inspector-head">
        <div className="twin-inspector-title">
          <strong>{cableTitle(cable)}</strong>
          <div className="twin-badge-row">
            <span className={`twin-badge cable-${cable.kind}`}>{cableKindLabel(cable.kind)}</span>
            <StatusBadge status={cable.status} />
          </div>
        </div>
        <button type="button" className="twin-close" onClick={onClose} aria-label="Close cable inspector">{'\u00d7'}</button>
      </div>
      <div className="twin-inspector-body">
        <section>
          <h4 className="twin-section-title">Live telemetry</h4>
          <CableTelemetry cable={cable} counts={counts} detailed />
        </section>
        <section>
          <h4 className="twin-section-title">Workloads ({cable.workloadNames.length})</h4>
          {cable.workloadNames.length === 0 ? (
            <div className="twin-empty">No workloads routed over this cable.</div>
          ) : (
            <div className="twin-chips">
              {cable.workloadNames.map((name) => <span key={name} className="twin-chip">{name}</span>)}
            </div>
          )}
        </section>
        {cable.kind === 'peer' ? (
          <>
            <button type="button" className="twin-btn primary twin-block-btn" onClick={() => onInspectServer(cable.nodeId)}>
              Inspect {cable.nodeName}
            </button>
            {cable.targetNodeId && (
              <button
                type="button"
                className="twin-btn primary twin-block-btn"
                onClick={() => onInspectServer(cable.targetNodeId as string)}
              >
                Inspect {cable.targetNodeName ?? cable.targetNodeId}
              </button>
            )}
            <button type="button" className="twin-btn danger twin-block-btn" onClick={onDisconnect}>
              Disconnect Link
            </button>
          </>
        ) : (
          <button type="button" className="twin-btn primary twin-block-btn" onClick={() => onInspectServer(cable.nodeId)}>
            Inspect Server
          </button>
        )}
      </div>
    </aside>
  );
}

interface InspectorProps {
  node: TwinNodeModel;
  cables: NodeCableCounts | undefined;
  stopping: Set<string>;
  error: string | null;
  onStop: (instanceId: string) => void;
  onCapabilitiesSaved: (nodeId: string, capabilities: CapabilityDto[]) => void;
  onClose: () => void;
}

function ServerInspector({ node, cables, stopping, error, onStop, onCapabilitiesSaved, onClose }: InspectorProps) {
  const cpu = node.liveCpuPercent;
  const ram = ramPercent(node);
  const [capBusy, setCapBusy] = useState(false);
  const [capError, setCapError] = useState<string | null>(null);
  const editable = !node.isPreview;

  const saveCapabilities = async (next: CapabilityDto[]) => {
    setCapBusy(true);
    setCapError(null);
    try {
      const updated = await updateNodeCapabilities(node.nodeId, next);
      onCapabilitiesSaved(node.nodeId, updated.capabilities);
    } catch (caught) {
      setCapError(caught instanceof Error ? caught.message : 'Failed to update capabilities');
    } finally {
      setCapBusy(false);
    }
  };

  const removeCapability = (key: string) => {
    if (
      key.toLowerCase() === 'runtime.process'
      && !window.confirm('Removing runtime.process may stop this node from hosting workloads. Remove it anyway?')
    ) {
      return;
    }
    void saveCapabilities(node.capabilities.filter((capability) => capability.key !== key));
  };

  const addCapability = (key: string) => {
    if (node.capabilities.some((capability) => capability.key === key)) return;
    void saveCapabilities([...node.capabilities, simCapability(key)]);
  };

  const missingQuickCaps = QUICK_CAPABILITIES.filter(
    (key) => !node.capabilities.some((capability) => capability.key === key),
  );
  return (
    <aside className="twin-inspector" aria-label="Server inspector">
      <div className="twin-inspector-head">
        <div className="twin-inspector-title">
          <strong>{node.displayName}</strong>
          <div className="twin-badge-row">
            <StatusBadge status={node.status} />
            {node.isPreview ? <span className="twin-badge preview">Preview</span> : <span className="twin-badge real">Real</span>}
            <span className="twin-badge sim" hidden={!node.capabilities.some((c) => c.isSimulated)}>SIM caps</span>
          </div>
        </div>
        <button type="button" className="twin-close" onClick={onClose} aria-label="Close inspector">{'\u00d7'}</button>
      </div>
      <div className="twin-inspector-body">
        <section>
          <h4 className="twin-section-title">Live load</h4>
          <Meter label="CPU" percent={cpu} detail={`${formatPercent(cpu)} \u00b7 ${node.totalCpuCores} cores`} />
          <Meter label="RAM" percent={ram} detail={`${formatMb(node.liveUsedRamMb)} / ${formatMb(node.totalRamMb)}`} />
          <div className="twin-cable-count">Connected cables: <b>{cablesText(cables)}</b></div>
        </section>
        <section>
          <h4 className="twin-section-title">Specs</h4>
          <dl className="twin-kv">
            <dt>Node ID</dt><dd>{node.nodeId}</dd>
            <dt>Hostname</dt><dd>{node.hostname}</dd>
            <dt>Region</dt><dd>{node.region}</dd>
            <dt>Archetype</dt><dd>{ARCHETYPE_LABEL[node.archetype]}</dd>
            <dt>RTT</dt><dd>{formatRtt(node.liveRttMs)}</dd>
            <dt>GPU</dt><dd>{gpuSummary(node)}</dd>
            <dt>Last seen</dt>
            <dd>{node.isPreview ? 'simulated' : new Date(utcMs(node.lastSeenUtc)).toLocaleTimeString()}</dd>
          </dl>
        </section>
        <section>
          <h4 className="twin-section-title">Capabilities</h4>
          {node.capabilities.length === 0 ? (
            <div className="twin-empty">No capabilities advertised.</div>
          ) : (
            <div className="twin-chips">
              {node.capabilities.map((capability) => (
                <span key={capability.key} className={`twin-chip${capability.isSimulated ? ' sim' : ''}`}>
                  {capability.key}
                  <em>{capability.value}</em>
                  <span className={`twin-badge ${capability.isSimulated ? 'sim' : 'real'}`}>
                    {capability.isSimulated ? 'SIM' : 'Real'}
                  </span>
                  {editable && (
                    <button
                      type="button"
                      className="twin-chip-remove"
                      disabled={capBusy}
                      onClick={() => removeCapability(capability.key)}
                      aria-label={`Remove ${capability.key}`}
                      title={`Remove ${capability.key}`}
                    >
                      {'\u00d7'}
                    </button>
                  )}
                </span>
              ))}
            </div>
          )}
          {editable && missingQuickCaps.length > 0 && (
            <div className="twin-chips twin-chips-quick">
              {missingQuickCaps.map((key) => (
                <button
                  key={key}
                  type="button"
                  className="twin-chip twin-chip-add"
                  disabled={capBusy}
                  onClick={() => addCapability(key)}
                >
                  + {key}
                </button>
              ))}
            </div>
          )}
          {capBusy && <div className="twin-empty">Updating capabilities{'\u2026'}</div>}
          {capError && <div className="twin-error">{capError}</div>}
        </section>
        <section>
          <h4 className="twin-section-title">Running deployments ({node.activeInstances.length})</h4>
          {node.isPreview ? (
            <div className="twin-empty">Preview nodes are simulated and host no workloads.</div>
          ) : node.activeInstances.length === 0 ? (
            <div className="twin-empty">Nothing is running on this node.</div>
          ) : (
            <ul className="twin-deploy-list">
              {node.activeInstances.map((instance) => (
                <li key={instance.instanceId} className="twin-deploy">
                  <div className="twin-deploy-info">
                    <strong>{instance.workloadName}</strong>
                    <span>
                      {instance.status}
                      {instance.host ? ` \u00b7 ${instance.host}${instance.port ? `:${instance.port}` : ''}` : ''}
                    </span>
                  </div>
                  <button
                    type="button"
                    className="twin-btn danger"
                    disabled={stopping.has(instance.instanceId) || instance.status === 'Stopping'}
                    onClick={() => onStop(instance.instanceId)}
                  >
                    {stopping.has(instance.instanceId) ? 'Stopping\u2026' : 'Stop'}
                  </button>
                </li>
              ))}
            </ul>
          )}
          {error && <div className="twin-error">{error}</div>}
        </section>
      </div>
    </aside>
  );
}

export default function DigitalTwinPage({ cluster }: { cluster: OrbitCluster }) {
  const {
    nodes,
    latestSampleByNode,
    syncCount,
    subscribeDeployments,
    subscribeRouting,
    subscribeTrafficPulse,
    subscribeExperimentProgress,
  } = cluster;
  const now = useNow(2500);

  const shellRef = useRef<HTMLDivElement>(null);
  const containerRef = useRef<HTMLDivElement>(null);
  const hoverCardRef = useRef<HTMLDivElement>(null);
  const sceneRef = useRef<OrbitTwinScene | null>(null);
  const cablesRef = useRef<OrbitCableSystem | null>(null);
  const pointerRef = useRef({ x: 0, y: 0 });
  const noteTimer = useRef<number | undefined>(undefined);
  const previewCounter = useRef(0);
  const mountedRef = useRef(true);
  const runningExperiments = useRef(new Set<string>());
  const whatIfSeq = useRef(0);

  const [scene, setScene] = useState<OrbitTwinScene | null>(null);
  const [webglError, setWebglError] = useState<string | null>(null);
  const [deployments, setDeployments] = useState<Map<string, DeploymentInstanceDto>>(() => new Map());
  const [workloads, setWorkloads] = useState<WorkloadSummaryDto[]>([]);
  const [routingStats, setRoutingStats] = useState<RoutingSnapshotDto[]>([]);
  const [previewSeeds, setPreviewSeeds] = useState<PreviewSeed[]>([]);
  const [hoveredId, setHoveredId] = useState<string | null>(null);
  const [selectedId, setSelectedId] = useState<string | null>(null);
  const [hoveredCable, setHoveredCable] = useState<TwinCableInfo | null>(null);
  const [selectedCable, setSelectedCable] = useState<TwinCableInfo | null>(null);
  const [cableCounts, setCableCounts] = useState<CableCounts>({});
  const [resizeNote, setResizeNote] = useState<ResizeNote | null>(null);
  const [stopping, setStopping] = useState<Set<string>>(() => new Set());
  const [stopError, setStopError] = useState<string | null>(null);
  const [dataFlowActive, setDataFlowActive] = useState(false);
  const [flowWorkloadId, setFlowWorkloadId] = useState('');
  const [flowRps, setFlowRps] = useState(DEFAULT_FLOW_RPS);
  const [loadoutRunning, setLoadoutRunning] = useState(false);
  const [whatIf, setWhatIf] = useState<WhatIfState | null>(null);
  const [terminalOpen, setTerminalOpen] = useState(false);
  const [peerLinks, setPeerLinks] = useState<PeerLinkSpec[]>([]);
  const [linkMode, setLinkMode] = useState(false);
  const [linkSourceId, setLinkSourceId] = useState<string | null>(null);
  const [previewPopoverOpen, setPreviewPopoverOpen] = useState(false);
  const [capOverrides, setCapOverrides] = useState<Record<string, CapabilityDto[]>>({});

  const audio = useOrbitAudio();
  const audioRef = useRef(audio);
  const peerLinksRef = useRef<PeerLinkSpec[]>([]);
  const linkModeRef = useRef(false);
  const linkSourceRef = useRef<string | null>(null);
  const lastHoverNodeRef = useRef<string | null>(null);
  const lastHoverCableRef = useRef<string | null>(null);
  const lastSelectCableRef = useRef<string | null>(null);
  const prevFlowRef = useRef(dataFlowActive);
  const prevNodeStatusRef = useRef<Map<string, string>>(new Map());

  const isSimulationActive = dataFlowActive || loadoutRunning;
  const effectiveAudioMode: TwinAudioMode = audio.effectiveMode;

  // ---- Global audio (engine, theme and volume live in the app-level topbar) -----------------

  useEffect(() => {
    audioRef.current = audio;
  }, [audio]);

  useEffect(() => {
    audio.setSimulationActive(dataFlowActive);
    return () => audio.setSimulationActive(false);
  }, [audio, dataFlowActive]);

  useEffect(() => {
    if (prevFlowRef.current === dataFlowActive) return;
    prevFlowRef.current = dataFlowActive;
    audioRef.current.playFlowToggle(dataFlowActive);
    if (dataFlowActive) emitTutorialAction('twin-data-flow-on');
  }, [dataFlowActive]);

  useEffect(() => {
    peerLinksRef.current = peerLinks;
  }, [peerLinks]);

  // The tutorial's Clean Teardown resets the whole 3D arena through this window event.
  useEffect(() => {
    const onClear = () => {
      setPreviewSeeds([]);
      peerLinksRef.current = [];
      setPeerLinks([]);
      setDataFlowActive(false);
      emitTutorialAction('twin-previews-cleared');
    };
    window.addEventListener('orbit:tutorial-clear-previews', onClear);
    return () => window.removeEventListener('orbit:tutorial-clear-previews', onClear);
  }, []);

  // ---- Server <-> Server link mode ---------------------------------------------------------

  const handleLinkPick = useCallback((nodeId: string) => {
    const source = linkSourceRef.current;
    if (!source) {
      linkSourceRef.current = nodeId;
      setLinkSourceId(nodeId);
      audioRef.current.playServerSelect();
      return;
    }
    if (source === nodeId) {
      linkSourceRef.current = null;
      setLinkSourceId(null);
      return;
    }
    const existing = peerLinksRef.current.some((link) => samePair(link, source, nodeId));
    const next = existing
      ? peerLinksRef.current.filter((link) => !samePair(link, source, nodeId))
      : [...peerLinksRef.current, { id: `${source}--${nodeId}`, fromNodeId: source, toNodeId: nodeId }];
    peerLinksRef.current = next;
    setPeerLinks(next);
    linkSourceRef.current = null;
    setLinkSourceId(null);
    audioRef.current.playCableSelect();
    if (!existing) emitTutorialAction('twin-peer-linked');
  }, []);

  const toggleLinkMode = useCallback(() => {
    const next = !linkModeRef.current;
    linkModeRef.current = next;
    setLinkMode(next);
    linkSourceRef.current = null;
    setLinkSourceId(null);
    if (next) {
      cablesRef.current?.setSelectedCable(null);
      setSelectedCable(null);
      setSelectedId(null);
    }
  }, []);

  useEffect(() => {
    mountedRef.current = true;
    return () => {
      mountedRef.current = false;
    };
  }, []);

  // ---- Data: REST snapshots + live subscriptions -------------------------------------------

  const refreshData = useCallback(async () => {
    const [deploymentList, workloadList, stats] = await Promise.allSettled([
      fetchDeployments(),
      fetchWorkloads(),
      fetchRoutingStats(),
    ]);
    if (!mountedRef.current) return;
    if (deploymentList.status === 'fulfilled') {
      setDeployments(new Map(deploymentList.value.map((item) => [item.instanceId, item])));
    }
    if (workloadList.status === 'fulfilled') setWorkloads(workloadList.value);
    if (stats.status === 'fulfilled') setRoutingStats(stats.value);
  }, []);

  useEffect(() => {
    void refreshData();
  }, [syncCount, refreshData]);

  useEffect(
    () =>
      subscribeDeployments((deployment) =>
        setDeployments((previous) => {
          const next = new Map(previous);
          next.set(deployment.instanceId, deployment);
          return next;
        })),
    [subscribeDeployments],
  );

  useEffect(
    () =>
      subscribeRouting((payload: RoutingSnapshotDto | RoutingSnapshotDto[]) => {
        const incoming = Array.isArray(payload) ? payload : [payload];
        setRoutingStats((previous) => {
          const next = [...previous];
          incoming.forEach((snapshot) => {
            const index = next.findIndex((item) => item.workloadId === snapshot.workloadId);
            if (index >= 0) next[index] = snapshot;
            else next.push(snapshot);
          });
          return next;
        });
      }),
    [subscribeRouting],
  );

  useEffect(
    () => subscribeTrafficPulse((pulse) => cablesRef.current?.emitPulse(pulse)),
    [subscribeTrafficPulse],
  );

  useEffect(
    () =>
      subscribeExperimentProgress((progress: ExperimentProgressDto) => {
        const running = runningExperiments.current;
        if (progress.status === 'Running') running.add(progress.experimentId);
        else running.delete(progress.experimentId);
        setLoadoutRunning(running.size > 0);
      }),
    [subscribeExperimentProgress],
  );

  // ---- Scene + cable system ----------------------------------------------------------------

  useEffect(() => {
    const container = containerRef.current;
    if (!container) return undefined;
    let instance: OrbitTwinScene;
    try {
      instance = new OrbitTwinScene(container, {
        onHoverNode: (nodeId: string | null) => {
          if (nodeId !== null && nodeId !== lastHoverNodeRef.current) {
            const index = twinNodesRef.current.findIndex((node) => node.nodeId === nodeId);
            audioRef.current?.playServerHover(index >= 0 ? index : 0);
          }
          lastHoverNodeRef.current = nodeId;
          setHoveredId(nodeId);
          cablesRef.current?.setHighlightedNode(nodeId);
        },
        onSelectNode: (nodeId: string | null) => {
          if (linkModeRef.current && nodeId !== null) {
            handleLinkPick(nodeId);
            return;
          }
          if (nodeId !== null) audioRef.current?.playServerSelect();
          if (nodeId) {
            cablesRef.current?.setSelectedCable(null);
            setSelectedCable(null);
          }
          setSelectedId(nodeId);
        },
        onArenaResize: (radius, nodeCount, direction) => {
          audioRef.current?.playArenaResize(direction);
          setResizeNote({ direction, radius, nodeCount });
          window.clearTimeout(noteTimer.current);
          noteTimer.current = window.setTimeout(() => setResizeNote(null), 1800);
        },
      });
    } catch (error) {
      setWebglError(error instanceof Error ? error.message : 'WebGL is unavailable');
      return undefined;
    }

    const cables = new OrbitCableSystem(instance, {
      onHoverCable: (cable) => {
        if (cable !== null && cable.cableId !== lastHoverCableRef.current) {
          audioRef.current?.playCableHover(cable.connectedCableCount);
        }
        lastHoverCableRef.current = cable?.cableId ?? null;
        setHoveredCable(cable);
      },
      onSelectCable: (cable) => {
        if (cable !== null && cable.cableId !== lastSelectCableRef.current) {
          audioRef.current?.playCableSelect();
        }
        lastSelectCableRef.current = cable?.cableId ?? null;
        setSelectedCable(cable);
        if (cable) setSelectedId(null);
      },
    });
    cablesRef.current = cables;
    instance.setFrameHook((dt, elapsed) => cables.update(dt, elapsed));

    sceneRef.current = instance;
    setScene(instance);
    return () => {
      window.clearTimeout(noteTimer.current);
      instance.setFrameHook(null);
      cables.dispose();
      cablesRef.current = null;
      instance.dispose();
      sceneRef.current = null;
      setScene(null);
    };
  }, [handleLinkPick]);

  const instancesByNode = useMemo(() => {
    const map = new Map<string, DeploymentInstanceDto[]>();
    deployments.forEach((deployment) => {
      if (!ACTIVE_STATUSES.has(deployment.status)) return;
      const list = map.get(deployment.nodeId);
      if (list) list.push(deployment);
      else map.set(deployment.nodeId, [deployment]);
    });
    return map;
  }, [deployments]);

  const realNodes = useMemo(
    () => nodes.map((node) => {
      const override = capOverrides[node.nodeId];
      const source = override ? { ...node, capabilities: override } : node;
      return toTwinNode(source, latestSampleByNode[node.nodeId], instancesByNode.get(node.nodeId) ?? []);
    }),
    [nodes, latestSampleByNode, instancesByNode, capOverrides],
  );

  // Drop a local capability override once the cluster snapshot has caught up with it.
  useEffect(() => {
    setCapOverrides((previous) => {
      const ids = Object.keys(previous);
      if (ids.length === 0) return previous;
      const next = { ...previous };
      let changed = false;
      ids.forEach((id) => {
        const live = nodes.find((node) => node.nodeId === id);
        if (!live || capSignature(live.capabilities) === capSignature(previous[id])) {
          delete next[id];
          changed = true;
        }
      });
      return changed ? next : previous;
    });
  }, [nodes]);

  useEffect(() => {
    const previous = prevNodeStatusRef.current;
    let faulted = false;
    const next = new Map<string, string>();
    realNodes.forEach((node) => {
      const before = previous.get(node.nodeId);
      if (before === 'Online' && (node.status === 'Degraded' || node.status === 'Offline')) faulted = true;
      next.set(node.nodeId, node.status);
    });
    prevNodeStatusRef.current = next;
    if (faulted) audioRef.current?.playFaultAlert();
  }, [realNodes]);

  const previewNodes = useMemo(() => previewSeeds.map((seed) => buildPreviewNode(seed, now)), [previewSeeds, now]);
  const twinNodes = useMemo(() => [...realNodes, ...previewNodes], [realNodes, previewNodes]);

  const twinNodesRef = useRef(twinNodes);
  const workloadsRef = useRef(workloads);
  useEffect(() => {
    twinNodesRef.current = twinNodes;
    workloadsRef.current = workloads;
  }, [twinNodes, workloads]);

  useEffect(() => {
    scene?.syncNodes(twinNodes);
  }, [scene, twinNodes]);

  useEffect(() => {
    const cables = cablesRef.current;
    if (!scene || !cables) return;
    cables.sync(twinNodes, routingStats, isSimulationActive, peerLinks);
    setCableCounts(cables.getCableCountsByNode());
  }, [scene, twinNodes, routingStats, isSimulationActive, peerLinks]);

  useEffect(() => {
    scene?.setHubSpinBoost(isSimulationActive ? 3.2 : 1.0);
  }, [scene, isSimulationActive]);

  useEffect(() => {
    scene?.setSelectedNode(linkMode && linkSourceId ? linkSourceId : selectedId);
  }, [scene, selectedId, linkMode, linkSourceId]);

  useEffect(() => {
    const exists = (nodeId: string) => twinNodes.some((node) => node.nodeId === nodeId);
    if (selectedId && !exists(selectedId)) setSelectedId(null);
    if (hoveredId && !exists(hoveredId)) setHoveredId(null);
    if (selectedCable && (!exists(selectedCable.nodeId) || (selectedCable.targetNodeId && !exists(selectedCable.targetNodeId)))) {
      setSelectedCable(null);
    }
    if (hoveredCable && (!exists(hoveredCable.nodeId) || (hoveredCable.targetNodeId && !exists(hoveredCable.targetNodeId)))) {
      setHoveredCable(null);
    }
  }, [twinNodes, selectedId, hoveredId, selectedCable, hoveredCable]);

  // Peer links to removed preview nodes are dropped; real nodes keep their links across reconnects.
  useEffect(() => {
    const exists = (nodeId: string) => twinNodes.some((node) => node.nodeId === nodeId);
    const alive = (nodeId: string) => !nodeId.startsWith('preview-') || exists(nodeId);
    setPeerLinks((previous) => {
      const next = previous.filter((link) => alive(link.fromNodeId) && alive(link.toNodeId));
      return next.length === previous.length ? previous : next;
    });
    if (linkSourceRef.current && !alive(linkSourceRef.current)) {
      linkSourceRef.current = null;
      setLinkSourceId(null);
    }
  }, [twinNodes]);

  // ---- Data flow simulation ----------------------------------------------------------------

  const flowWorkload = workloads.find((workload) => workload.workloadId === flowWorkloadId) ?? null;
  const flowTargetName = flowWorkload && flowWorkload.activeInstances > 0 ? flowWorkload.name : null;

  useEffect(() => {
    if (!dataFlowActive) return undefined;

    if (flowTargetName) {
      // Real routed traffic: the Control Plane's TrafficPulse events drive the glowing packets.
      let inFlight = 0;
      const interval = window.setInterval(() => {
        if (inFlight >= FLOW_MAX_IN_FLIGHT) return;
        inFlight += 1;
        sendRoutedTestRequest(flowTargetName, FLOW_PROBE_PATH)
          .catch(() => undefined)
          .finally(() => {
            inFlight -= 1;
          });
      }, Math.round(1000 / clampRps(flowRps)));
      return () => window.clearInterval(interval);
    }

    // Visual demo mode: synthetic bursts across every online node.
    const interval = window.setInterval(() => {
      const cables = cablesRef.current;
      if (!cables) return;
      twinNodesRef.current.forEach((node) => {
        if (node.status === 'Online') cables.emitVisualBurst(node.nodeId, 2, 18 + Math.random() * 20, false);
      });
    }, VISUAL_BURST_MS);
    return () => window.clearInterval(interval);
  }, [dataFlowActive, flowTargetName, flowRps]);

  // East-West peer traffic: glowing packets on every peer cable whose endpoints are both online,
  // alongside either flow mode (real routed requests or visual demo bursts).
  useEffect(() => {
    if (!dataFlowActive) return undefined;
    const interval = window.setInterval(() => {
      const cables = cablesRef.current;
      if (!cables) return;
      const current = twinNodesRef.current;
      peerLinksRef.current.forEach((link) => {
        const from = current.find((node) => node.nodeId === link.fromNodeId);
        const to = current.find((node) => node.nodeId === link.toNodeId);
        if (from?.status === 'Online' && to?.status === 'Online') {
          cables.emitPeerBurst(link.fromNodeId, link.toNodeId, 2, 16 + Math.random() * 14);
        }
      });
    }, VISUAL_BURST_MS);
    return () => window.clearInterval(interval);
  }, [dataFlowActive]);

  const startFlow = useCallback(async (workloadQuery?: string, rps?: number): Promise<string> => {
    let workload: WorkloadSummaryDto | null = null;
    if (workloadQuery) {
      workload = findWorkload(workloadsRef.current, workloadQuery);
      if (!workload) throw new Error(`No workload matches "${workloadQuery}". Try "workloads".`);
      setFlowWorkloadId(workload.workloadId);
    } else {
      workload = workloadsRef.current.find((item) => item.workloadId === flowWorkloadId) ?? null;
    }
    const nextRps = rps !== undefined && Number.isFinite(rps) ? clampRps(rps) : clampRps(flowRps);
    setFlowRps(nextRps);
    setDataFlowActive(true);
    if (workload && workload.activeInstances > 0) {
      return `Data flow active \u2192 ${workload.name} @ ${nextRps} rps (real routed requests).`;
    }
    if (workload) return `${workload.name} has 0 running instances \u2014 falling back to visual demo bursts.`;
    return 'Data flow active \u2014 visual demo bursts across all online nodes.';
  }, [flowWorkloadId, flowRps]);

  const stopFlow = useCallback((): string => {
    setDataFlowActive(false);
    return dataFlowActive ? 'Data flow stopped.' : 'Data flow was already off.';
  }, [dataFlowActive]);

  // ---- What-if dry-run placement -----------------------------------------------------------

  const clearWhatIf = useCallback(() => {
    whatIfSeq.current += 1;
    setWhatIf(null);
    sceneRef.current?.setPlacementOverlay(null);
  }, []);

  const runWhatIf = useCallback(async (target: string, strategy?: SchedulingStrategyName): Promise<string> => {
    const trimmed = target.trim();
    const lower = trimmed.toLowerCase();
    let key: string;
    let label: string;
    let request: PreviewPlacementRequest;
    if (isArchetype(lower)) {
      key = `preset:${lower}`;
      label = WHATIF_PRESETS[lower].label;
      request = { ...WHATIF_PRESETS[lower].request };
    } else {
      const workload = findWorkload(workloadsRef.current, trimmed);
      if (!workload) throw new Error(`No workload or preset matches "${target}".`);
      key = `wl:${workload.workloadId}`;
      label = workload.name;
      request = { workloadId: workload.workloadId };
    }
    if (strategy) request = { ...request, strategyOverride: strategy };

    const seq = whatIfSeq.current + 1;
    whatIfSeq.current = seq;
    setWhatIf({ key, label, busy: true, decision: null, error: null });
    try {
      const decision = await previewPlacement(request);
      if (seq !== whatIfSeq.current) return `${label}: superseded by a newer what-if.`;
      const overlay: Record<string, PlacementNodeState> = {};
      decision.evaluations.forEach((evaluation) => {
        overlay[evaluation.nodeId] = {
          eligible: evaluation.eligible,
          selected: evaluation.nodeId === decision.selectedNodeId,
          score: evaluation.score,
          reasons: evaluation.rejectionReasons,
        };
      });
      sceneRef.current?.setPlacementOverlay(overlay);
      setWhatIf({ key, label, busy: false, decision, error: null });
      const nameOf = (id: string) => twinNodesRef.current.find((node) => node.nodeId === id)?.displayName ?? id;
      return summarizeDecision(label, decision, nameOf);
    } catch (error) {
      if (seq === whatIfSeq.current) {
        sceneRef.current?.setPlacementOverlay(null);
        setWhatIf({
          key, label, busy: false, decision: null,
          error: error instanceof Error ? error.message : 'Preview placement failed',
        });
      }
      throw error;
    }
  }, []);

  const handleWhatIfSelect = (value: string) => {
    if (!value) {
      clearWhatIf();
      return;
    }
    const target = value.startsWith('preset:') ? value.slice(7) : value.startsWith('wl:') ? value.slice(3) : value;
    runWhatIf(target).catch(() => undefined);
  };

  // ---- Previews, audio, terminal -----------------------------------------------------------

  const createPreview = useCallback((config: CustomPreviewConfig): string => {
    if (previewSeeds.length >= MAX_PREVIEWS) return `Cannot add preview: limit of ${MAX_PREVIEWS} reached.`;
    previewCounter.current += 1;
    const seq = previewCounter.current;
    const id = `preview-${seq}`;
    setPreviewSeeds((previous) => [...previous, {
      id,
      seq,
      archetype: config.archetype,
      cores: config.cores,
      ramGb: config.ramGb,
      capabilities: [...config.capabilities],
    }]);
    emitTutorialAction('twin-preview-added');
    return `Added Preview Node ${seq} (${ARCHETYPE_LABEL[config.archetype]} \u00b7 ${config.cores}c / ${config.ramGb} GB) as ${id}.`;
  }, [previewSeeds.length]);

  const addPreview = useCallback((archetype?: ServerArchetype): string => {
    const kind = archetype ?? ARCHETYPE_CYCLE[previewCounter.current % ARCHETYPE_CYCLE.length];
    return createPreview(PREVIEW_DEFAULTS[kind]);
  }, [createPreview]);

  const removePreview = useCallback((): string => {
    const last = previewSeeds[previewSeeds.length - 1];
    if (!last) return 'No preview nodes to remove.';
    setPreviewSeeds((previous) => previous.filter((seed) => seed.id !== last.id));
    if (previewSeeds.length <= 1) emitTutorialAction('twin-previews-cleared');
    return `Removed Preview Node ${last.seq} (${last.id}).`;
  }, [previewSeeds]);

  const clearPreviews = useCallback((): string => {
    const count = previewSeeds.length;
    if (count === 0) return 'No preview nodes to clear.';
    setPreviewSeeds([]);
    emitTutorialAction('twin-previews-cleared');
    return `Cleared ${count} preview node${count === 1 ? '' : 's'}.`;
  }, [previewSeeds.length]);

  const setAudioMode = useCallback((mode: TwinAudioMode | 'auto'): string => {
    audioRef.current.setOverride(mode);
    return mode === 'auto'
      ? 'Theme set to auto (follows simulation state).'
      : `Theme locked to ${AUDIO_LABEL[mode]}.`;
  }, []);

  const linkNodes = useCallback((fromQuery: string, toQuery: string): string => {
    const a = resolveNodeQuery(twinNodesRef.current, fromQuery);
    if (!a.node) return `Cannot link: ${a.error}.`;
    const b = resolveNodeQuery(twinNodesRef.current, toQuery);
    if (!b.node) return `Cannot link: ${b.error}.`;
    const from = a.node;
    const to = b.node;
    if (from.nodeId === to.nodeId) return 'Cannot link a node to itself.';
    if (peerLinksRef.current.some((link) => samePair(link, from.nodeId, to.nodeId))) {
      return `Cannot link: ${from.displayName} and ${to.displayName} are already linked.`;
    }
    const link: PeerLinkSpec = { id: `${from.nodeId}--${to.nodeId}`, fromNodeId: from.nodeId, toNodeId: to.nodeId };
    peerLinksRef.current = [...peerLinksRef.current, link];
    setPeerLinks(peerLinksRef.current);
    audioRef.current.playCableSelect();
    emitTutorialAction('twin-peer-linked');
    return `Linked ${from.displayName} \u2194 ${to.displayName} (East-West peer cable).`;
  }, []);

  const unlinkNodes = useCallback((fromQuery: string, toQuery: string): string => {
    const a = resolveNodeQuery(twinNodesRef.current, fromQuery);
    if (!a.node) return `Cannot unlink: ${a.error}.`;
    const b = resolveNodeQuery(twinNodesRef.current, toQuery);
    if (!b.node) return `Cannot unlink: ${b.error}.`;
    const from = a.node;
    const to = b.node;
    if (!peerLinksRef.current.some((link) => samePair(link, from.nodeId, to.nodeId))) {
      return `No peer link between ${from.displayName} and ${to.displayName}.`;
    }
    peerLinksRef.current = peerLinksRef.current.filter((link) => !samePair(link, from.nodeId, to.nodeId));
    setPeerLinks(peerLinksRef.current);
    return `Unlinked ${from.displayName} \u2194 ${to.displayName}.`;
  }, []);

  const toggleTerminal = useCallback(() => setTerminalOpen((open) => !open), []);

  useEffect(() => {
    const onKey = (event: KeyboardEvent) => {
      if (event.key !== '`' || event.ctrlKey || event.metaKey || event.altKey) return;
      const target = event.target as HTMLElement | null;
      const tag = target?.tagName;
      if (tag === 'INPUT' || tag === 'TEXTAREA' || tag === 'SELECT' || target?.isContentEditable) return;
      event.preventDefault();
      setTerminalOpen((open) => !open);
    };
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, []);

  const selectNode = useCallback((nodeId: string | null) => {
    cablesRef.current?.setSelectedCable(null);
    setSelectedCable(null);
    setSelectedId(nodeId);
  }, []);

  // ---- Hover card positioning --------------------------------------------------------------

  const positionHoverCard = useCallback(() => {
    const card = hoverCardRef.current;
    const shell = shellRef.current;
    if (!card || !shell) return;
    const maxX = shell.clientWidth - card.offsetWidth - 8;
    const maxY = shell.clientHeight - card.offsetHeight - 8;
    const x = Math.max(8, Math.min(pointerRef.current.x + 18, maxX));
    const y = Math.max(8, Math.min(pointerRef.current.y + 18, maxY));
    card.style.transform = `translate(${x}px, ${y}px)`;
  }, []);

  useLayoutEffect(() => {
    positionHoverCard();
  }, [hoveredId, hoveredCable, positionHoverCard]);

  const handleShellPointerMove = (event: ReactPointerEvent<HTMLDivElement>) => {
    const rect = shellRef.current?.getBoundingClientRect();
    if (!rect) return;
    pointerRef.current = { x: event.clientX - rect.left, y: event.clientY - rect.top };
    positionHoverCard();
  };

  const handleStop = useCallback(async (instanceId: string) => {
    setStopError(null);
    setStopping((previous) => new Set(previous).add(instanceId));
    try {
      const updated = await stopDeployment(instanceId);
      setDeployments((previous) => new Map(previous).set(updated.instanceId, updated));
    } catch (error) {
      setStopError(error instanceof Error ? error.message : 'Failed to stop deployment');
    } finally {
      setStopping((previous) => {
        const next = new Set(previous);
        next.delete(instanceId);
        return next;
      });
    }
  }, []);

  const closeInspector = useCallback(() => {
    setSelectedId(null);
    setStopError(null);
  }, []);

  const closeCableInspector = useCallback(() => {
    cablesRef.current?.setSelectedCable(null);
    setSelectedCable(null);
  }, []);

  const disconnectPeerCable = useCallback((cableId: string) => {
    const next = peerLinksRef.current.filter((link) => `peer:${link.id}` !== cableId);
    peerLinksRef.current = next;
    setPeerLinks(next);
    cablesRef.current?.setSelectedCable(null);
    setSelectedCable(null);
    setHoveredCable(null);
  }, []);

  const handleCapabilitiesSaved = useCallback((nodeId: string, capabilities: CapabilityDto[]) => {
    setCapOverrides((previous) => ({ ...previous, [nodeId]: capabilities }));
  }, []);

  const arenaRadius = computeTargetRadius(twinNodes.length);
  const hoveredNode = hoveredId ? twinNodes.find((node) => node.nodeId === hoveredId) ?? null : null;
  const selectedNode = selectedId ? twinNodes.find((node) => node.nodeId === selectedId) ?? null : null;
  const nodeLabel = (nodeId: string) => twinNodes.find((node) => node.nodeId === nodeId)?.displayName ?? nodeId;

  let whatIfTone = 'busy';
  let whatIfText = '';
  if (whatIf) {
    if (whatIf.busy) {
      whatIfText = `Evaluating ${whatIf.label}\u2026`;
    } else if (whatIf.error) {
      whatIfTone = 'fail';
      whatIfText = `${whatIf.label}: ${whatIf.error}`;
    } else if (whatIf.decision) {
      whatIfTone = whatIf.decision.succeeded ? 'ok' : 'fail';
      whatIfText = summarizeDecision(whatIf.label, whatIf.decision, nodeLabel);
    }
  }

  return (
    <div className="twin-shell" ref={shellRef} onPointerMove={handleShellPointerMove}>
      <div className="twin-canvas" ref={containerRef} />

      {webglError && (
        <div className="twin-center-note"><div>3D view unavailable: {webglError}</div></div>
      )}
      {!webglError && twinNodes.length === 0 && (
        <div className="twin-center-note">
          <div>No nodes registered yet. Add a preview node to watch the arena expand.</div>
        </div>
      )}

      <div className="twin-hud-top">
        <div className="twin-hud-group">
          <span className="twin-stat">Real <b>{realNodes.length}</b></span>
          <span className="twin-stat preview">Preview <b>{previewNodes.length}</b></span>
          <span className="twin-stat">Arena <b>R = {arenaRadius.toFixed(1)}m</b></span>
          {resizeNote && (
            <span className={`twin-resize-note ${resizeNote.direction}`}>
              {resizeNote.direction === 'expand' ? 'Expanding' : 'Shrinking'} {'\u00b7'} {resizeNote.nodeCount} nodes
            </span>
          )}
        </div>
        <div className="twin-hud-group">
          <button
            type="button"
            className="twin-btn primary"
            data-tour="twin-add-preview"
            onClick={() => setPreviewPopoverOpen((open) => !open)}
            disabled={previewNodes.length >= MAX_PREVIEWS}
            aria-expanded={previewPopoverOpen}
          >
            + Preview Node
          </button>
          <button
            type="button"
            className="twin-btn"
            data-tour="twin-remove-preview"
            onClick={() => removePreview()}
            disabled={previewNodes.length === 0}
          >
            - Remove Preview
          </button>
          <button type="button" className="twin-btn" onClick={() => scene?.resetCamera()} disabled={!scene}>
            Reset Camera
          </button>
          <button
            type="button"
            className={`twin-btn twin-link-btn${linkMode ? ' active' : ''}`}
            data-tour="twin-link-servers"
            onClick={toggleLinkMode}
            aria-pressed={linkMode}
          >
            Link Servers
          </button>
          <span className="twin-hint">Drag to orbit {'\u00b7'} Scroll to zoom</span>
        </div>
      </div>

      <div className="twin-hud-sub">
        <div className="twin-hud-group">
          <select
            className="twin-select"
            value={flowWorkloadId}
            onChange={(event) => setFlowWorkloadId(event.target.value)}
            aria-label="Data flow target"
          >
            <option value="">Visual Flow (All Nodes)</option>
            {workloads.map((workload) => (
              <option key={workload.workloadId} value={workload.workloadId}>
                {workload.name} ({workload.activeInstances} running)
              </option>
            ))}
          </select>
          <button
            type="button"
            className={`twin-btn twin-flow-btn${dataFlowActive ? ' active' : ''}`}
            data-tour="twin-data-flow"
            onClick={() => setDataFlowActive((active) => !active)}
            aria-pressed={dataFlowActive}
          >
            Data Flow: {dataFlowActive ? 'Active' : 'Off'}
          </button>
          {dataFlowActive && (
            <span className="twin-flow-mode">
              {flowTargetName
                ? `${flowTargetName} \u00b7 ${clampRps(flowRps)} rps`
                : flowWorkload ? 'visual demo \u00b7 0 running' : 'visual demo'}
            </span>
          )}
          {loadoutRunning && <span className="twin-loadout-pill">Loadout running</span>}
        </div>
        <div className="twin-hud-group">
          <select
            className={`twin-select${whatIf ? ' active' : ''}`}
            value={whatIf?.key ?? ''}
            onChange={(event) => handleWhatIfSelect(event.target.value)}
            aria-label="What-if placement"
          >
            <option value="">What-If: Off</option>
            <option value="preset:gpu">Preset: GPU Inference</option>
            <option value="preset:general">Preset: General API</option>
            <option value="preset:highmem">Preset: High-Mem Batch</option>
            {workloads.length > 0 && (
              <optgroup label="Workloads">
                {workloads.map((workload) => (
                  <option key={workload.workloadId} value={`wl:${workload.workloadId}`}>{workload.name}</option>
                ))}
              </optgroup>
            )}
          </select>
        </div>
        <div className="twin-hud-group">
          <button
            type="button"
            className={`twin-btn${terminalOpen ? ' active' : ''}`}
            data-tour="twin-terminal-btn"
            onClick={toggleTerminal}
            aria-pressed={terminalOpen}
          >
            Terminal (~)
          </button>
        </div>
      </div>

      {whatIf && (
        <div className={`twin-whatif-banner ${whatIfTone}`} role="status">
          <span className="twin-whatif-tag">What-If</span>
          <span className="twin-whatif-text">{whatIfText}</span>
          <button type="button" className="twin-btn tiny" onClick={clearWhatIf}>Clear</button>
        </div>
      )}

      {linkMode && (
        <div className="twin-link-banner" role="status">
          <span className="twin-link-tag">Link</span>
          <span className="twin-link-text">
            {linkSourceId
              ? `Linking from ${nodeLabel(linkSourceId)} \u2014 click target server to connect or disconnect`
              : 'Select source server to link...'}
          </span>
          <button type="button" className="twin-btn tiny" onClick={toggleLinkMode}>Done</button>
        </div>
      )}

      <PreviewNodePopover
        open={previewPopoverOpen}
        onClose={() => setPreviewPopoverOpen(false)}
        onAdd={(config) => {
          createPreview(config);
        }}
      />

      {hoveredNode && (
        <div className="twin-hover-card" ref={hoverCardRef}>
          <div className="twin-card-head">
            <span className="twin-card-title">{hoveredNode.displayName}</span>
            <StatusBadge status={hoveredNode.status} />
          </div>
          <dl className="twin-kv">
            <dt>Archetype</dt><dd>{ARCHETYPE_LABEL[hoveredNode.archetype]}</dd>
            <dt>CPU</dt><dd>{formatPercent(hoveredNode.liveCpuPercent)}</dd>
            <dt>RAM</dt><dd>{formatPercent(ramPercent(hoveredNode))}</dd>
            <dt>RTT</dt><dd>{formatRtt(hoveredNode.liveRttMs)}</dd>
            <dt>GPU</dt><dd>{gpuSummary(hoveredNode)}</dd>
            <dt>Workloads</dt><dd>{hoveredNode.activeInstances.length}</dd>
            <dt>Connected cables</dt><dd>{cablesText(cableCounts[hoveredNode.nodeId])}</dd>
          </dl>
        </div>
      )}

      {!hoveredNode && hoveredCable && (
        <div className="twin-hover-card twin-cable-card" ref={hoverCardRef}>
          <div className="twin-card-head">
            <span className="twin-card-title">{cableTitle(hoveredCable)}</span>
            <span className={`twin-badge cable-${hoveredCable.kind}`}>{cableKindLabel(hoveredCable.kind)}</span>
          </div>
          <CableTelemetry cable={hoveredCable} counts={cableCounts[hoveredCable.nodeId]} />
        </div>
      )}

      {selectedNode && (
        <ServerInspector
          key={selectedNode.nodeId}
          node={selectedNode}
          cables={cableCounts[selectedNode.nodeId]}
          stopping={stopping}
          error={stopError}
          onStop={handleStop}
          onCapabilitiesSaved={handleCapabilitiesSaved}
          onClose={closeInspector}
        />
      )}

      {!selectedNode && selectedCable && (
        <CableInspector
          cable={selectedCable}
          counts={cableCounts[selectedCable.nodeId]}
          onInspectServer={selectNode}
          onDisconnect={() => disconnectPeerCable(selectedCable.cableId)}
          onClose={closeCableInspector}
        />
      )}

      <OrbitTerminal
        open={terminalOpen}
        onToggle={toggleTerminal}
        nodes={twinNodes}
        workloads={workloads}
        cableCounts={cableCounts}
        peerLinks={peerLinks}
        dataFlowActive={dataFlowActive}
        audioMode={effectiveAudioMode}
        onSelectNode={selectNode}
        onAddPreview={addPreview}
        onRemovePreview={removePreview}
        onClearPreviews={clearPreviews}
        onLinkNodes={linkNodes}
        onUnlinkNodes={unlinkNodes}
        onStartFlow={startFlow}
        onStopFlow={stopFlow}
        onRunWhatIf={runWhatIf}
        onClearWhatIf={clearWhatIf}
        onSetAudioMode={setAudioMode}
        onRefreshData={refreshData}
      />

      <div className="twin-hud-bottom">
        <div className="twin-legend">
          <div className="twin-legend-group">
            <span className="twin-legend-item"><i className="twin-swatch" style={{ ['--swatch' as string]: '#2de2c0' }} />CPU Core</span>
            <span className="twin-legend-item"><i className="twin-swatch" style={{ ['--swatch' as string]: '#39a7ff' }} />RAM Bank</span>
            <span className="twin-legend-item"><i className="twin-swatch" style={{ ['--swatch' as string]: '#ffa631' }} />GPU Module</span>
          </div>
          <div className="twin-legend-group">
            <span className="twin-legend-item"><i className="twin-swatch dot" style={{ ['--swatch' as string]: '#2de2c0' }} />Online</span>
            <span className="twin-legend-item"><i className="twin-swatch dot" style={{ ['--swatch' as string]: '#ffb454' }} />Degraded</span>
            <span className="twin-legend-item"><i className="twin-swatch dot" style={{ ['--swatch' as string]: '#7a2030' }} />Offline</span>
          </div>
          <div className="twin-legend-group">
            <span className="twin-badge sim">SIM</span>
            <span className="twin-badge preview">Preview</span>
          </div>
        </div>
      </div>
    </div>
  );
}
