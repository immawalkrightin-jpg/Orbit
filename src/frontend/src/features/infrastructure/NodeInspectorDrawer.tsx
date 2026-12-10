import { useEffect, useRef, useState } from 'react';
import { fetchNodeDetail, fetchNodeTelemetry, utcMs } from '../../shared/api';
import type { NodeDetailDto, TelemetrySampleDto } from '../../shared/types';
import { useNow, type OrbitCluster } from '../../shared/useOrbitCluster';
import { formatLocal } from './EventTimeline';
import { formatAgo, lastSeenMs, StatusBadge } from './NodeCard';
import { TelemetryCharts } from './TelemetryCharts';

const MAX_POINTS = 60;

/** Merge samples, dropping duplicates by timestamp, oldest first, capped at MAX_POINTS. */
function mergeSamples(a: TelemetrySampleDto[], b: TelemetrySampleDto[]) {
  const byTime = new Map<number, TelemetrySampleDto>();
  for (const s of [...a, ...b]) byTime.set(utcMs(s.capturedAtUtc), s);
  return [...byTime.entries()].sort(([x], [y]) => x - y).map(([, s]) => s).slice(-MAX_POINTS);
}

interface DrawerProps {
  nodeId: string;
  cluster: OrbitCluster;
  onClose: () => void;
}

export function NodeInspectorDrawer({ nodeId, cluster, onClose }: DrawerProps) {
  const { subscribeTelemetry, syncCount, nodes, latestSampleByNode } = cluster;
  const [detail, setDetail] = useState<NodeDetailDto | null>(null);
  const [samples, setSamples] = useState<TelemetrySampleDto[]>([]);
  const [error, setError] = useState<string | null>(null);
  const closeButton = useRef<HTMLButtonElement>(null);
  // The parent passes a new onClose every render; keep the latest without re-running effects.
  const onCloseRef = useRef(onClose);
  onCloseRef.current = onClose;
  const now = useNow();

  // Live samples, subscribed before the REST load so nothing arriving mid-fetch is lost.
  useEffect(
    () => subscribeTelemetry((sample) => {
      if (sample.nodeId === nodeId) setSamples((prev) => mergeSamples(prev, [sample]));
    }),
    [nodeId, subscribeTelemetry],
  );

  // Reload on open and after every hub resync (e.g. Control Plane restart).
  useEffect(() => {
    let cancelled = false;
    setError(null);
    Promise.all([fetchNodeDetail(nodeId), fetchNodeTelemetry(nodeId, MAX_POINTS)]).then(
      ([d, history]) => {
        if (cancelled) return;
        setDetail(d);
        setSamples((prev) => mergeSamples(history, prev));
      },
      (e: unknown) => {
        if (!cancelled) setError(e instanceof Error ? e.message : 'Failed to load node');
      },
    );
    return () => {
      cancelled = true;
    };
  }, [nodeId, syncCount]);

  useEffect(() => {
    const previous = document.activeElement as HTMLElement | null;
    closeButton.current?.focus();
    const onKey = (e: KeyboardEvent) => {
      if (e.key === 'Escape') onCloseRef.current();
    };
    window.addEventListener('keydown', onKey);
    return () => {
      window.removeEventListener('keydown', onKey);
      previous?.focus?.();
    };
  }, []);

  const node = nodes.find((n) => n.nodeId === nodeId) ?? detail?.summary ?? null;
  const latest = latestSampleByNode[nodeId] ?? detail?.latestTelemetry ?? undefined;

  return (
    <div className="drawer-backdrop" onClick={() => onCloseRef.current()}>
      <aside className="drawer" role="dialog" aria-modal="true" aria-label={`Node ${nodeId}`}
        onClick={(e) => e.stopPropagation()}>
        <header className="drawer-head">
          <div className="node-title">
            <h2>{node?.displayName ?? nodeId}</h2>
            <code className="muted">{nodeId}</code>
          </div>
          {node && <StatusBadge status={node.status} />}
          <button ref={closeButton} type="button" className="icon-btn" onClick={() => onCloseRef.current()}
            aria-label="Close inspector">
            ×
          </button>
        </header>

        {error && <p className="error">Could not load node details: {error}</p>}
        {!node && !error && <p className="muted">Loading…</p>}

        {node && (
          <>
            <dl className="meta">
              <div><dt>Hostname</dt><dd>{node.hostname}</dd></div>
              <div><dt>Region</dt><dd>{node.region}</dd></div>
              <div>
                <dt>Registered</dt>
                <dd title={detail?.registeredAtUtc}>{detail ? formatLocal(detail.registeredAtUtc) : '…'}</dd>
              </div>
              <div><dt>Last seen</dt><dd className="num">{formatAgo(lastSeenMs(node, latest), now)}</dd></div>
              <div><dt>CPU cores</dt><dd className="num">{node.totalCpuCores}</dd></div>
              <div><dt>Total RAM</dt><dd className="num">{(node.totalRamMb / 1024).toFixed(1)} GB</dd></div>
            </dl>

            <TelemetryCharts samples={samples} />

            <h3>Capabilities</h3>
            {node.capabilities.length === 0 ? (
              <p className="muted">No capabilities reported.</p>
            ) : (
              <table className="cap-table">
                <thead>
                  <tr><th>Key</th><th>Value</th><th>Source</th></tr>
                </thead>
                <tbody>
                  {node.capabilities.map((c) => (
                    <tr key={c.key}>
                      <td><code>{c.key}</code></td>
                      <td>{c.value}</td>
                      <td>
                        <span className={`chip ${c.isSimulated ? 'sim' : 'real'}`}>
                          {c.isSimulated ? 'Simulated' : 'Real'}
                        </span>
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
            )}
          </>
        )}
      </aside>
    </div>
  );
}
