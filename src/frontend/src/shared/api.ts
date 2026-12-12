import type {
  AnalyzeProjectRequest, CapabilityDto, ComputationalProfileDto, EscalateSimulationRequest, EscalationReportDto,
  ProfilerPresetSummaryDto,
  CreateWorkloadRequest, DeployWorkloadResponse, DeploymentInstanceDto, ExperimentComparisonDto, ExperimentRunDto,
  HealthDto, NodeDetailDto, NodeEventDto,
  NodeSummaryDto, PlacementDecisionDto, PreviewPlacementRequest, RouteProbeResult, RoutingPolicyDto, RoutingSnapshotDto, RoutingStrategyName,
  SchedulingStrategyName, StartExperimentRequest, SystemCapabilitiesDto, TelemetrySampleDto, WorkloadSummaryDto,
  AdvisorChatRequest, AdvisorChatResponse, MlModelInfoDto, MlopsStatusDto,
} from './types';

async function get<T>(url: string): Promise<T> {
  const response = await fetch(url);
  if (!response.ok) throw new Error(`${url} returned ${response.status}`);
  return (await response.json()) as T;
}

const nodeUrl = (id: string) => `/api/nodes/${encodeURIComponent(id)}`;

// An unhealthy server may answer with a non-2xx status and still send a health body.
export const fetchHealth = async (): Promise<HealthDto> => {
  const body = (await (await fetch('/api/health')).json()) as HealthDto;
  if (!body.status) throw new Error('Invalid health response');
  return body;
};
export const fetchSystemCapabilities = () => get<SystemCapabilitiesDto>('/api/system/capabilities');
export const fetchNodes = () => get<NodeSummaryDto[]>('/api/nodes');
export const fetchNodeDetail = (id: string) => get<NodeDetailDto>(nodeUrl(id));
export const fetchNodeTelemetry = (id: string, limit = 60) =>
  get<TelemetrySampleDto[]>(`${nodeUrl(id)}/telemetry?limit=${limit}`);
export const fetchNodeEvents = (limit = 50) => get<NodeEventDto[]>(`/api/nodes/events?limit=${limit}`);

// ---------- Stage 2: workloads ----------
async function errorMessage(response: Response): Promise<string> {
  try {
    const body = (await response.json()) as { error?: string };
    if (body?.error) return body.error;
  } catch {
    // Not a JSON error body.
  }
  return `Request failed (${response.status})`;
}

const jsonBody = (body: unknown): RequestInit => ({
  headers: { 'Content-Type': 'application/json' },
  body: JSON.stringify(body),
});

const workloadUrl = (id: string) => `/api/workloads/${encodeURIComponent(id)}`;

export const fetchWorkloads = () => get<WorkloadSummaryDto[]>('/api/workloads');

export async function createWorkload(req: CreateWorkloadRequest): Promise<WorkloadSummaryDto> {
  const response = await fetch('/api/workloads', { method: 'POST', ...jsonBody(req) });
  if (!response.ok) throw new Error(await errorMessage(response));
  return (await response.json()) as WorkloadSummaryDto;
}

export async function deleteWorkload(id: string): Promise<void> {
  const response = await fetch(workloadUrl(id), { method: 'DELETE' });
  if (!response.ok && response.status !== 404) throw new Error(await errorMessage(response));
}

/** HTTP 200 and 409 both carry a DeployWorkloadResponse (409 = scheduling or lease failure with its trace). */
export async function deployWorkload(
  id: string, strategyOverride: SchedulingStrategyName | null = null,
): Promise<DeployWorkloadResponse> {
  const response = await fetch(`${workloadUrl(id)}/deploy`, { method: 'POST', ...jsonBody({ strategyOverride }) });
  if (response.status === 200 || response.status === 409) return (await response.json()) as DeployWorkloadResponse;
  throw new Error(await errorMessage(response));
}

export const fetchWorkloadDecisions = (id: string, limit = 20) =>
  get<PlacementDecisionDto[]>(`${workloadUrl(id)}/decisions?limit=${limit}`);

export const fetchDeployments = (workloadId?: string) =>
  get<DeploymentInstanceDto[]>(
    workloadId ? `/api/deployments?workloadId=${encodeURIComponent(workloadId)}` : '/api/deployments',
  );

export async function stopDeployment(instanceId: string): Promise<DeploymentInstanceDto> {
  const response = await fetch(`/api/deployments/${encodeURIComponent(instanceId)}/stop`, { method: 'POST' });
  if (!response.ok) throw new Error(await errorMessage(response));
  return (await response.json()) as DeploymentInstanceDto;
}

/** Timestamps without a zone suffix are UTC, not browser-local time. */
export const utcMs = (value: string) =>
  Date.parse(/(Z|[+-]\d\d:?\d\d)$/i.test(value) ? value : `${value}Z`);

// ---------- Stage 3: traffic routing ----------
export const fetchRoutingPolicies = () => get<RoutingPolicyDto[]>('/api/routing/policies');

export const fetchRoutingStats = (workloadId?: string) =>
  get<RoutingSnapshotDto[]>(
    workloadId ? `/api/routing/stats?workloadId=${encodeURIComponent(workloadId)}` : '/api/routing/stats',
  );

export async function updateRoutingPolicy(
  workloadId: string, strategy: RoutingStrategyName,
): Promise<RoutingPolicyDto> {
  const response = await fetch(`${workloadUrl(workloadId)}/routing-policy`, { method: 'PUT', ...jsonBody({ strategy }) });
  if (!response.ok) throw new Error(await errorMessage(response));
  return (await response.json()) as RoutingPolicyDto;
}

let probeSeq = 0;

/** Sends GET /route/{workload}/{path}. Never throws: 4xx/5xx and network failures become a result row. */
export async function sendRoutedTestRequest(workloadName: string, path: string): Promise<RouteProbeResult> {
  const rel = path.trim().replace(/^\/+/, '');
  const base = `/route/${encodeURIComponent(workloadName)}`;
  const url = !rel ? base : rel.startsWith('?') ? `${base}${rel}` : `${base}/${rel}`;
  const started = performance.now();
  const sentAtMs = Date.now();
  const id = ++probeSeq;
  try {
    const response = await fetch(url, { cache: 'no-store' });
    await response.arrayBuffer().catch(() => undefined);
    const clientMs = Math.round((performance.now() - started) * 100) / 100;
    const retries = response.headers.get('X-Orbit-Retries');
    return {
      id, sentAtMs, status: response.status, clientMs, error: null,
      targetNode: response.headers.get('X-Orbit-Target-Node'),
      instanceId: response.headers.get('X-Orbit-Instance-Id'),
      strategy: response.headers.get('X-Orbit-Strategy'),
      upstreamMs: response.headers.get('X-Orbit-Upstream-Ms'),
      retries: retries === null ? null : Number(retries),
    };
  } catch (error) {
    return {
      id, sentAtMs, status: 0, targetNode: null, instanceId: null, strategy: null, upstreamMs: null, retries: null,
      clientMs: Math.round((performance.now() - started) * 100) / 100,
      error: error instanceof Error ? error.message : 'Network error',
    };
  }
}

// ---------- Stage 4: LOADOUT experiments ----------
const experimentUrl = (id: string) => `/api/loadout/experiments/${encodeURIComponent(id)}`;

/** 202 Accepted carries the freshly created (Pending/Running) run. */
export async function startExperiment(req: StartExperimentRequest): Promise<ExperimentRunDto> {
  const response = await fetch('/api/loadout/experiments', { method: 'POST', ...jsonBody(req) });
  if (!response.ok) throw new Error(await errorMessage(response));
  return (await response.json()) as ExperimentRunDto;
}

export const fetchExperiments = (workloadId?: string, limit = 50) => {
  const query = new URLSearchParams();
  if (workloadId) query.set('workloadId', workloadId);
  query.set('limit', String(limit));
  return get<ExperimentRunDto[]>(`/api/loadout/experiments?${query.toString()}`);
};

export const fetchExperiment = (id: string) => get<ExperimentRunDto>(experimentUrl(id));

export async function cancelExperiment(id: string): Promise<void> {
  const response = await fetch(`${experimentUrl(id)}/cancel`, { method: 'POST' });
  if (!response.ok) throw new Error(await errorMessage(response));
}

export async function deleteExperiment(id: string): Promise<void> {
  const response = await fetch(experimentUrl(id), { method: 'DELETE' });
  if (!response.ok && response.status !== 404) throw new Error(await errorMessage(response));
}

export const compareExperiments = (ids: string[]) =>
  get<ExperimentComparisonDto>(`/api/loadout/compare?ids=${ids.map(encodeURIComponent).join(',')}`);

export const experimentCsvUrl = (id: string) => `/api/loadout/experiments/${encodeURIComponent(id)}/export.csv`;

export async function previewPlacement(req: PreviewPlacementRequest): Promise<PlacementDecisionDto> {
  const response = await fetch('/api/workloads/preview-placement', { method: 'POST', ...jsonBody(req) });
  if (!response.ok) throw new Error(await errorMessage(response));
  return (await response.json()) as PlacementDecisionDto;
}

// ---------- Stage 5.5: live capabilities & computational profiler ----------
export async function updateNodeCapabilities(
  nodeId: string, capabilities: CapabilityDto[],
): Promise<NodeSummaryDto> {
  const response = await fetch(`${nodeUrl(nodeId)}/capabilities`, {
    method: 'PUT',
    ...jsonBody({ capabilities }),
  });
  if (!response.ok) throw new Error(await errorMessage(response));
  return (await response.json()) as NodeSummaryDto;
}

export const fetchProfilerPresets = () => get<ProfilerPresetSummaryDto[]>('/api/profiler/presets');

export async function analyzeProject(req: AnalyzeProjectRequest): Promise<ComputationalProfileDto> {
  const response = await fetch('/api/profiler/analyze', { method: 'POST', ...jsonBody(req) });
  if (!response.ok) throw new Error(await errorMessage(response));
  return (await response.json()) as ComputationalProfileDto;
}

export async function runEscalationSimulation(req: EscalateSimulationRequest): Promise<EscalationReportDto> {
  const response = await fetch('/api/profiler/escalate', { method: 'POST', ...jsonBody(req) });
  if (!response.ok) throw new Error(await errorMessage(response));
  return (await response.json()) as EscalationReportDto;
}

// ---------- Stage 6: MLOps & AI Optimization Advisor ----------
export const fetchMlopsStatus = () => get<MlopsStatusDto>('/api/mlops/status');
export const fetchMlopsModels = () => get<MlModelInfoDto>('/api/mlops/models');

/** 503 means the Python MLOps service is offline; the server's error message is surfaced as-is. */
export async function retrainMlops(): Promise<MlModelInfoDto> {
  const response = await fetch('/api/mlops/retrain', { method: 'POST' });
  if (!response.ok) throw new Error(await errorMessage(response));
  return (await response.json()) as MlModelInfoDto;
}

/** Answered by the ML service when online, otherwise by the analytical fallback (see `source`). */
export async function askMlopsAdvisor(req: AdvisorChatRequest): Promise<AdvisorChatResponse> {
  const response = await fetch('/api/mlops/advisor/chat', { method: 'POST', ...jsonBody(req) });
  if (!response.ok) throw new Error(await errorMessage(response));
  return (await response.json()) as AdvisorChatResponse;
}
