import type { KeyboardEvent } from 'react';
import { utcMs } from '../../shared/api';
import type { CapabilityDto, NodeStatus, NodeSummaryDto, TelemetrySampleDto } from '../../shared/types';

const STATUS_TONE: Record<NodeStatus, string> = { Online: 'good', Degraded: 'warn', Offline: 'bad' };

export function StatusBadge({ status }: { status: NodeStatus }) {
  return <span className={`pill ${STATUS_TONE[status]}`}>{status}</span>;
}

export function CapabilityChip({ capability }: { capability: CapabilityDto }) {
  const { key, value, isSimulated } = capability;
  return (
    <span className={`chip ${isSimulated ? 'sim' : 'real'}`}
      title={isSimulated ? 'Simulated capability' : 'Real capability'}>
      <span className="chip-key">{key}</span>
      <span className="chip-value">{value}</span>
      {isSimulated && <span className="chip-tag">SIM</span>}
    </span>
  );
}

export function formatAgo(sinceMs: number, now: number) {
  if (!Number.isFinite(sinceMs)) return '–';
  const s = Math.max(0, Math.floor((now - sinceMs) / 1000));
  if (s < 60) return `${s}s ago`;
  if (s < 3600) return `${Math.floor(s / 60)}m ${s % 60}s ago`;
  if (s < 86400) return `${Math.floor(s / 3600)}h ${Math.floor((s % 3600) / 60)}m ago`;
  return `${Math.floor(s / 86400)}d ago`;
}

/** Most recent of the node's lastSeenUtc and its newest live sample. */
export function lastSeenMs(node: NodeSummaryDto, sample?: TelemetrySampleDto) {
  const seen = utcMs(node.lastSeenUtc);
  const sampled = sample ? utcMs(sample.capturedAtUtc) : NaN;
  return Number.isFinite(sampled) && !(sampled <= seen) ? sampled : seen;
}

const toneFor = (pct: number) => (pct >= 85 ? 'bad' : pct >= 65 ? 'warn' : 'good');

function Meter({ label, pct, text }: { label: string; pct: number | null; text: string }) {
  const clamped = pct === null ? 0 : Math.min(100, Math.max(0, pct));
  return (
    <div className="meter">
      <div className="meter-head">
        <span>{label}</span>
        <span className="num">{text}</span>
      </div>
      <div className="bar" role="progressbar" aria-label={label} aria-valuemin={0} aria-valuemax={100}
        aria-valuenow={pct === null ? undefined : Math.round(clamped)}>
        <div className={`bar-fill ${pct === null ? '' : toneFor(clamped)}`} style={{ width: `${clamped}%` }} />
      </div>
    </div>
  );
}

interface NodeCardProps {
  node: NodeSummaryDto;
  sample?: TelemetrySampleDto;
  now: number;
  onOpen: () => void;
}

export function NodeCard({ node, sample, now, onOpen }: NodeCardProps) {
  const cpu = sample?.cpuUsagePercent ?? node.latestCpuPercent;
  const usedMb = sample?.usedRamMb ?? node.latestUsedRamMb;
  const rtt = sample?.rttMs ?? node.lastRttMs;
  const ramPct = usedMb !== null && node.totalRamMb > 0 ? (usedMb / node.totalRamMb) * 100 : null;

  const onKeyDown = (e: KeyboardEvent) => {
    if (e.key === 'Enter' || e.key === ' ') {
      e.preventDefault();
      onOpen();
    }
  };

  return (
    <article className={`card node-card ${node.status === 'Offline' ? 'is-offline' : ''}`} role="button"
      tabIndex={0} onClick={onOpen} onKeyDown={onKeyDown} aria-label={`Inspect ${node.displayName}`}>
      <header className="node-head">
        <div className="node-title">
          <h3>{node.displayName}</h3>
          <code className="muted">{node.nodeId}</code>
        </div>
        <StatusBadge status={node.status} />
      </header>

      <div className="node-meta muted">
        <span>{node.region}</span>
        <span aria-hidden="true">·</span>
        <span>{node.hostname}</span>
      </div>

      <Meter label="CPU" pct={cpu} text={cpu === null ? '–' : `${cpu.toFixed(1)}% · ${node.totalCpuCores} cores`} />
      <Meter label="RAM" pct={ramPct}
        text={usedMb === null ? '–' : `${(usedMb / 1024).toFixed(1)} / ${(node.totalRamMb / 1024).toFixed(1)} GB`} />

      <div className="node-foot">
        <span>RTT <span className="num strong">{rtt === null ? '–' : `${rtt.toFixed(1)} ms`}</span></span>
        <span className="muted num">Last seen {formatAgo(lastSeenMs(node, sample), now)}</span>
      </div>

      {node.capabilities.length > 0 && (
        <div className="chips">
          {node.capabilities.map((c) => <CapabilityChip key={c.key} capability={c} />)}
        </div>
      )}
    </article>
  );
}
