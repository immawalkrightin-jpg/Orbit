import type { DeploymentInstanceDto, NodeSummaryDto } from '../../shared/types';

export type ServerArchetype = 'general' | 'gpu' | 'highmem';

export interface TwinNodeModel extends NodeSummaryDto {
  isPreview: boolean;
  archetype: ServerArchetype;
  liveCpuPercent: number;
  liveUsedRamMb: number;
  liveRttMs: number | null;
  activeInstances: DeploymentInstanceDto[];
  hasExclusiveGpuLease: boolean;
}

export interface PlacementNodeState {
  eligible: boolean;
  selected: boolean;
  score: number | null;
  reasons: string[];
}

export interface TwinSceneCallbacks {
  onHoverNode?: (nodeId: string | null) => void;
  onSelectNode?: (nodeId: string | null) => void;
  onArenaResize?: (radius: number, nodeCount: number, direction: 'expand' | 'shrink') => void;
}

export type CableKind = 'control' | 'data' | 'peer';

export interface TwinCableInfo {
  cableId: string;
  nodeId: string;
  nodeName: string;
  kind: CableKind;
  status: string;
  connectedCableCount: number;
  controlCount: number;
  dataCount: number;
  peerCount: number;
  targetNodeId?: string;
  targetNodeName?: string;
  rttMs: number | null;
  rps: number;
  avgLatencyMs: number | null;
  errorCount: number;
  retryCount: number;
  circuitState: string;
  workloadNames: string[];
}

export type TwinAudioMode = 'shallows' | 'simulation' | 'ai-chat';

export interface PeerLinkSpec {
  id: string;
  fromNodeId: string;
  toNodeId: string;
  label?: string;
}

export interface CustomPreviewConfig {
  archetype: ServerArchetype;
  cores: number;
  ramGb: number;
  capabilities: string[];
}

export interface NodeCableCounts {
  total: number;
  control: number;
  data: number;
  peer: number;
}
