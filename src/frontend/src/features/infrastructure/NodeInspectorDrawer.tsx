import { useEffect, useRef, useState } from 'react';
import { fetchNodeDetail, fetchNodeTelemetry, updateNodeCapabilities, utcMs } from '../../shared/api';
import type { CapabilityDto, NodeDetailDto, TelemetrySampleDto } from '../../shared/types';
import { useNow, type OrbitCluster } from '../../shared/useOrbitCluster';
import { formatLocal } from './EventTimeline';
import { formatAgo, lastSeenMs, StatusBadge } from './NodeCard';
import { TelemetryCharts } from './TelemetryCharts';
import '../workloads/profiler.css';

const MAX_POINTS = 60;

/** Merge samples, dropping duplicates by timestamp, oldest first, capped at MAX_POINTS. */
function mergeSamples(a: TelemetrySampleDto[], b: TelemetrySampleDto[]) {
  const byTime = new Map<number, TelemetrySampleDto>();
  for (const s of [...a, ...b]) byTime.set(utcMs(s.capturedAtUtc), s);
  return [...byTime.entries()].sort(([x], [y]) => x - y).map(([, s]) => s).slice(-MAX_POINTS);
}

const QUICK_CAPABILITIES = ['gpu.cuda', 'memory.tier', 'video.hw_encode', 'storage.high_throughput'];

/** Live editor: every add / remove / toggle is saved immediately and broadcast to all dashboards. */
function CapabilityEditor({ nodeId, capabilities }: { nodeId: string; capabilities: CapabilityDto[] }) {
  const [override, setOverride] = useState<CapabilityDto[] | null>(null);
  const [saving, setSaving] = useState(false);
  const [saveError, setSaveError] = useState<string | null>(null);
  const [key, setKey] = useState('');
  const [value, setValue] = useState('true');
  const [simulated, setSimulated] = useState(true);

  // Whenever the server-side list changes (SignalR NodeUpdated or a reload), it wins over the local copy.
  useEffect(() => {
    setOverride(null);
  }, [capabilities]);

  const current = override ?? capabilities;

  const save = async (next: CapabilityDto[]): Promise<boolean> => {
    setSaving(true);
    setSaveError(null);
    try {
      const updated = await updateNodeCapabilities(nodeId, next);
      setOverride(updated.capabilities);
      return true;
    } catch (e) {
      setSaveError(e instanceof Error ? e.message : 'Could not save capabilities');
      return false;
    } finally {
      setSaving(false);
    }
  };

  const addCapability = async (rawKey: string, rawValue: string, isSimulated: boolean, fromForm: boolean) => {
    const trimmed = rawKey.trim();
    if (!trimmed) {
      setSaveError('Capability key is required.');
      return;
    }
    if (current.some((c) => c.key.toLowerCase() === trimmed.toLowerCase())) {
      setSaveError(`'${trimmed}' is already on this node.`);
      return;
    }
    const ok = await save([...current, { key: trimmed, value: rawValue.trim() || 'true', isSimulated }]);
    if (ok && fromForm) {
      setKey('');
      setValue('true');
    }
  };

  const remove = async (capability: CapabilityDto) => {
    if (capability.key === 'runtime.process' &&
      !window.confirm('runtime.process is advertised by the worker runtime. Removing it can make this node ineligible '
        + 'for process workloads. Remove anyway?')) return;
    await save(current.filter((c) => c.key !== capability.key));
  };

  const toggle = (capability: CapabilityDto) =>
    save(current.map((c) => (c.key === capability.key ? { ...c, isSimulated: !c.isSimulated } : c)));

  const missingQuick = QUICK_CAPABILITIES.filter((q) => !current.some((c) => c.key.toLowerCase() === q));

  return (
    <div className="cap-editor">
      {current.length === 0 ? (
        <p className="muted">No capabilities reported.</p>
      ) : (
        <table className="cap-table">
          <thead>
            <tr><th>Key</th><th>Value</th><th>Source</th><th aria-label="Actions" /></tr>
          </thead>
          <tbody>
            {current.map((c) => (
              <tr key={c.key}>
                <td><code>{c.key}</code></td>
                <td>{c.value}</td>
                <td>
                  <button type="button" className={`cap-toggle chip ${c.isSimulated ? 'sim' : 'real'}`} disabled={saving}
                    title="Click to switch between Simulated and Real" onClick={() => void toggle(c)}>
                    {c.isSimulated ? 'Simulated' : 'Real'}
                  </button>
                </td>
                <td className="actions">
                  <button type="button" className="cap-remove" disabled={saving} aria-label={`Remove ${c.key}`}
                    title={`Remove ${c.key}`} onClick={() => void remove(c)}>
                    ×
                  </button>
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      )}

      <form className="cap-add" onSubmit={(e) => { e.preventDefault(); void addCapability(key, value, simulated, true); }}>
        <input type="text" className="cap-key" value={key} placeholder="capability.key" aria-label="Capability key"
          disabled={saving} onChange={(e) => setKey(e.target.value)} />
        <input type="text" className="cap-value" value={value} placeholder="true" aria-label="Capability value"
          disabled={saving} onChange={(e) => setValue(e.target.value)} />
        <label>
          <input type="checkbox" checked={simulated} disabled={saving} onChange={(e) => setSimulated(e.target.checked)} />
          Simulated
        </label>
        <button type="submit" disabled={saving || !key.trim()}>Add</button>
      </form>

      {missingQuick.length > 0 && (
        <div className="cap-quick">
          {missingQuick.map((q) => (
            <button key={q} type="button" disabled={saving} onClick={() => void addCapability(q, 'true', simulated, false)}>
              + {q}
            </button>
          ))}
        </div>
      )}

      {saving && <p className="cap-status" role="status">Saving…</p>}
      {saveError && <p className="cap-error" role="alert">{saveError}</p>}
      <p className="cap-status">
        Changes apply immediately. A worker that re-registers restores the capabilities from its own profile.
      </p>
    </div>
  );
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
            <CapabilityEditor nodeId={nodeId} capabilities={node.capabilities} />
          </>
        )}
      </aside>
    </div>
  );
}
