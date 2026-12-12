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
  eventType: 'Registered' | 'Reconnected' | 'Degraded' | 'Offline' | 'Disconnected' | 'CapabilitiesUpdated';
  message: string;
  occurredAtUtc: string;
}
export interface ClusterSnapshotDto {
  nodes: NodeSummaryDto[];
  recentEvents: NodeEventDto[];
}

// ---------- Stage 2: workloads & scheduling ----------
export type WorkloadRuntime = 'process' | 'docker';
export type SchedulingStrategyName = 'FirstFit' | 'ResourceAware' | 'Predictive';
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

// ---------- Stage 3: traffic routing ----------
export type RoutingStrategyName = 'RoundRobin' | 'LeastConnections' | 'InfrastructureAware';
export type CircuitState = 'Closed' | 'Open' | 'HalfOpen';

export interface RoutingPolicyDto {
  workloadId: string;
  workloadName: string;
  strategy: RoutingStrategyName;
  updatedAtUtc: string;
}
export interface InstanceRoutingStatsDto {
  instanceId: string;
  workloadId: string;
  nodeId: string;
  endpoint: string;
  circuitState: CircuitState;
  healthy: boolean;
  activeConnections: number;
  totalRequests: number;
  totalErrors: number;
  ewmaLatencyMs: number | null;
  p50LatencyMs: number | null;
  p95LatencyMs: number | null;
  lastProbedUtc: string | null;
}
export interface RoutingSnapshotDto {
  workloadId: string;
  workloadName: string;
  strategy: RoutingStrategyName;
  instances: InstanceRoutingStatsDto[];
}

/** Client-side result of one request sent through /route (never an exception, even for 5xx or network errors). */
export interface RouteProbeResult {
  id: number;
  sentAtMs: number;
  status: number; // 0 = network failure
  targetNode: string | null;
  instanceId: string | null;
  strategy: string | null;
  upstreamMs: string | null;
  retries: number | null;
  clientMs: number;
  error: string | null;
}

// ---------- Stage 4: LOADOUT experiments ----------
export type ExperimentStatus = 'Pending' | 'Running' | 'Completed' | 'Cancelled' | 'Failed';

export interface StartExperimentRequest {
  name: string;
  workloadId: string;
  routingStrategy: RoutingStrategyName | null;
  targetRps: number;
  concurrency: number;
  durationSeconds: number;
  rampUpSeconds: number;
  requestPath: string;
  injectFaultAtSecond: number | null;
}
export interface NodeShareDto {
  nodeId: string;
  requests: number;
  errors: number;
  avgLatencyMs: number | null;
}
export interface ExperimentSummaryMetricsDto {
  totalRequests: number;
  succeededRequests: number;
  failedRequests: number;
  errorRatePercent: number;
  achievedRps: number;
  avgLatencyMs: number | null;
  p50LatencyMs: number | null;
  p95LatencyMs: number | null;
  p99LatencyMs: number | null;
  nodeImbalanceStdDev: number | null;
  nodeBreakdown: NodeShareDto[];
}
export interface ExperimentRunDto {
  experimentId: string;
  name: string;
  workloadId: string;
  workloadName: string;
  schedulingStrategy: string;
  routingStrategy: string;
  targetRps: number;
  concurrency: number;
  durationSeconds: number;
  rampUpSeconds: number;
  requestPath: string;
  injectFaultAtSecond: number | null;
  faultInjected: boolean;
  status: ExperimentStatus;
  message: string;
  startedAtUtc: string;
  completedAtUtc: string | null;
  metrics: ExperimentSummaryMetricsDto;
}
export interface ExperimentProgressDto {
  experimentId: string;
  status: ExperimentStatus;
  elapsedSeconds: number;
  durationSeconds: number;
  completedRequests: number;
  failedRequests: number;
  currentRps: number;
  liveP95LatencyMs: number | null;
  faultInjected: boolean;
}
export interface ExperimentComparisonDto {
  runs: ExperimentRunDto[];
}

export interface TrafficPulseDto {
  workloadId: string;
  workloadName: string;
  nodeId: string;
  instanceId: string;
  strategy: string;
  requestCount: number;
  errorCount: number;
  retryCount: number;
  avgLatencyMs: number;
  capturedAtUtc: string;
}
export interface PreviewPlacementRequest {
  workloadId?: string | null;
  runtime?: string | null;
  minCpuCores?: number | null;
  minRamMb?: number | null;
  requiredCapabilities?: string[] | null;
  exclusiveGpu?: boolean | null;
  preferLowLoad?: boolean | null;
  preferLowRtt?: boolean | null;
  strategyOverride?: SchedulingStrategyName | null;
}

// ---------- Stage 5.5: computational profiler & escalation simulator ----------
export type ProfilerSourceType = 'preset' | 'github' | 'local';
export type OptimizationCategory = 'gpu_graphics' | 'ai_ml' | 'media_bandwidth' | 'memory_data' | 'compute_runtime';
export type OptimizationSimulationKind = 'none' | 'compress-3d' | 'quantize-model' | 'optimize-media' | 'add-gpu-node';

export interface ProfilerPresetSummaryDto {
  id: string;
  name: string;
  description: string;
  highlights: string[];
}
export interface AnalyzeProjectRequest {
  sourceType: ProfilerSourceType;
  target: string;
  customName?: string | null;
}
export interface OptimizationFactorDto {
  factor: string;
  category: OptimizationCategory;
  impactPercent: number;
  severity: 'Critical' | 'High' | 'Medium' | 'Low';
  evidence: string;
  recommendedPipelineFix: string;
  estimatedLatencyReductionPercent: number;
}
export interface ComputationalProfileDto {
  profileId: string;
  projectName: string;
  sourceType: string;
  sourceTarget: string;
  filesScanned: number;
  totalAssetMb: number;
  detectedStack: string[];
  recommendedMinCpuCores: number;
  recommendedMinRamMb: number;
  recommendedMinVramMb: number;
  requiresGpu: boolean;
  exclusiveGpu: boolean;
  requiredCapabilities: string[];
  baseLatencyMs: number;
  cpuCostMsPerRequest: number;
  payloadKbPerRequest: number;
  ramPerConcurrentUserMb: number;
  scalingExponent: number;
  scalingClass: 'Linear' | 'Superlinear' | 'Exponential';
  estimatedMaxRpsSingleNode: number;
  optimizationFactors: OptimizationFactorDto[];
  suggestedWorkload: CreateWorkloadRequest;
}
export interface EscalationTierDto {
  scaleMultiplier: number;
  targetRps: number;
  concurrentUsers: number;
  predictedCpuPercent: number;
  predictedRamPercent: number;
  predictedGpuPercent: number;
  predictedBandwidthPercent: number;
  predictedP50Ms: number;
  predictedP95Ms: number;
  predictedP99Ms: number;
  predictedErrorRatePercent: number;
  primaryBottleneck: string;
  status: 'Healthy' | 'Degraded' | 'Saturated';
}
export interface EscalateSimulationRequest {
  profile: ComputationalProfileDto;
  rpsTiers?: number[] | null;
  optimizationSimulation?: OptimizationSimulationKind | null;
}
export interface EscalationReportDto {
  projectName: string;
  optimizationApplied: string;
  eligibleNodeCount: number;
  eligibleNodeIds: string[];
  breakingPointRps: number | null;
  dominantBottleneck: string;
  summary: string;
  tiers: EscalationTierDto[];
}

// ---------- Stage 6: MLOps & AI Optimization Advisor ----------
export interface MlopsStatusDto {
  online: boolean;
  serviceUrl: string;
  status: string;
  modelLoaded: boolean;
  championModel: string | null;
  trainedAtUtc: string | null;
  dataSource: string | null;
  sampleCount: number;
  error: string | null;
}
export interface MlModelMetricDto {
  name: string;
  mae: number;
  rmse: number;
  r2: number;
  isChampion: boolean;
}
export interface MlFeatureImportanceDto {
  feature: string;
  label: string;
  category: string;
  importancePercent: number;
}
export interface MlModelInfoDto {
  online: boolean;
  trainedAtUtc: string | null;
  dataSource: string | null;
  sampleCount: number;
  trainRows: number;
  testRows: number;
  experimentCount: number;
  splitStrategy: string | null;
  mlflowExperiment: string | null;
  mlflowLogged: boolean;
  championModel: string | null;
  models: MlModelMetricDto[];
  featureImportances: MlFeatureImportanceDto[];
  message: string | null;
}
export interface AdvisorChatRequest {
  question: string;
  profile?: ComputationalProfileDto | null;
}
export interface AdvisorNodePredictionDto {
  nodeId: string;
  predictedLatencyMs: number;
}
export interface AdvisorOptimizationItemDto {
  title: string;
  category: string;
  impactPercent: number;
  action: string;
  whatIfKey: string | null;
}
export interface AdvisorChatResponse {
  source: 'mlops-service' | 'analytical-fallback' | string;
  championModel: string;
  answer: string;
  predictedGainSummary: string;
  suggestedWhatIf: string | null;
  topMlDrivers: MlFeatureImportanceDto[];
  nodePredictions: AdvisorNodePredictionDto[];
  projectOptimizations: AdvisorOptimizationItemDto[];
  infraOptimizations: AdvisorOptimizationItemDto[];
}
