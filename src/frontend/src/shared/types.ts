export type NodeStatus = 'Online' | 'Degraded' | 'Offline';
export type ConnectionState = 'Connecting' | 'Connected' | 'Reconnecting' | 'Disconnected';

export interface HealthDto {
  status: 'Healthy' | 'Unhealthy';
  database: 'Connected' | 'Disconnected';
  utcTime: string;
  stage: string;
}
export interface SystemCapabilitiesDto {
  stage: string;
  features: Record<string, boolean>;
}
export interface CapabilityDto {
  key: string;
  value: string;
  isSimulated: boolean;
}
export interface NodeSummaryDto {
  nodeId: string;
  displayName: string;
  hostname: string;
  region: string;
  status: NodeStatus;
  totalCpuCores: number;
  totalRamMb: number;
  lastSeenUtc: string;
  lastRttMs: number | null;
  latestCpuPercent: number | null;
  latestUsedRamMb: number | null;
  capabilities: CapabilityDto[];
}
export interface TelemetrySampleDto {
  nodeId: string;
  capturedAtUtc: string;
  cpuUsagePercent: number;
  usedRamMb: number;
  availableRamMb: number;
  rttMs: number | null;
}
export interface NodeDetailDto {
  summary: NodeSummaryDto;
  registeredAtUtc: string;
  latestTelemetry: TelemetrySampleDto | null;
}
export interface NodeEventDto {
  id: number;
  nodeId: string;
  eventType: 'Registered' | 'Reconnected' | 'Degraded' | 'Offline' | 'Disconnected';
  message: string;
  occurredAtUtc: string;
}
export interface ClusterSnapshotDto {
  nodes: NodeSummaryDto[];
  recentEvents: NodeEventDto[];
}

// ---------- Stage 2: workloads & scheduling ----------
export type WorkloadRuntime = 'process' | 'docker';
export type SchedulingStrategyName = 'FirstFit' | 'ResourceAware';
export type DeploymentStatus = 'Pending' | 'Starting' | 'Running' | 'Stopping' | 'Stopped' | 'Failed';

export interface CreateWorkloadRequest {
  name: string;
  runtime: WorkloadRuntime;
  artifact: string;
  arguments: string | null;
  healthPath: string;
  replicas: number;
  minCpuCores: number;
  minRamMb: number;
  requiredCapabilities: string[];
  exclusiveGpu: boolean;
  preferLowLoad: boolean;
  preferLowRtt: boolean;
  schedulingStrategy: SchedulingStrategyName;
}
export interface WorkloadSummaryDto {
  workloadId: string;
  name: string;
  runtime: WorkloadRuntime;
  artifact: string;
  arguments: string | null;
  healthPath: string;
  replicas: number;
  minCpuCores: number;
  minRamMb: number;
  requiredCapabilities: string[];
  exclusiveGpu: boolean;
  preferLowLoad: boolean;
  preferLowRtt: boolean;
  schedulingStrategy: string;
  createdAtUtc: string;
  activeInstances: number;
}
export interface ResourceLeaseDto {
  leaseId: string;
  instanceId: string;
  nodeId: string;
  reservedCpuCores: number;
  reservedRamMb: number;
  exclusiveGpu: boolean;
  expiresAtUtc: string;
  isActive: boolean;
}
export interface DeploymentInstanceDto {
  instanceId: string;
  workloadId: string;
  workloadName: string;
  nodeId: string;
  status: DeploymentStatus;
  host: string | null;
  port: number | null;
  processId: number | null;
  message: string;
  createdAtUtc: string;
  updatedAtUtc: string;
  lease: ResourceLeaseDto | null;
}
export interface NodeEvaluationDto {
  nodeId: string;
  eligible: boolean;
  score: number | null;
  rejectionReasons: string[];
  scoreBreakdown: Record<string, number>;
}
export interface PlacementDecisionDto {
  decisionId: string;
  workloadId: string;
  strategyName: string;
  selectedNodeId: string | null;
  succeeded: boolean;
  summary: string;
  decidedAtUtc: string;
  evaluations: NodeEvaluationDto[];
}
export interface DeployWorkloadResponse {
  succeeded: boolean;
  message: string;
  decision: PlacementDecisionDto;
  instance: DeploymentInstanceDto | null;
}
