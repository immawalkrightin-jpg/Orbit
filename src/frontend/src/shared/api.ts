import type {
  CreateWorkloadRequest, DeployWorkloadResponse, DeploymentInstanceDto, HealthDto, NodeDetailDto, NodeEventDto,
  NodeSummaryDto, PlacementDecisionDto, SchedulingStrategyName, SystemCapabilitiesDto, TelemetrySampleDto,
  WorkloadSummaryDto,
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
