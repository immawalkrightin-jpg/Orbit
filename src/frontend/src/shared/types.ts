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
