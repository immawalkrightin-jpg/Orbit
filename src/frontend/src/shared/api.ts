import type {
  HealthDto, NodeDetailDto, NodeEventDto, NodeSummaryDto, SystemCapabilitiesDto, TelemetrySampleDto,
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

/** Timestamps without a zone suffix are UTC, not browser-local time. */
export const utcMs = (value: string) =>
  Date.parse(/(Z|[+-]\d\d:?\d\d)$/i.test(value) ? value : `${value}Z`);
