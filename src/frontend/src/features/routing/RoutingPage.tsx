import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { fetchRoutingStats, updateRoutingPolicy } from '../../shared/api';
import { emitTutorialAction } from '../../shared/tutorialBus';
import type { OrbitCluster } from '../../shared/useOrbitCluster';
import type { CircuitState, RoutingSnapshotDto, RoutingStrategyName } from '../../shared/types';
import { RouteTesterPanel } from './RouteTesterPanel';
import { RoutingCharts, shortInstanceId } from './RoutingCharts';
import './routing.css';

const STRATEGIES: Array<{ key: RoutingStrategyName; label: string }> = [
  { key: 'RoundRobin', label: 'Round Robin' },
  { key: 'LeastConnections', label: 'Least Connections' },
  { key: 'InfrastructureAware', label: 'Infrastructure Aware' },
];

const circuitTone: Record<CircuitState, string> = { Closed: 'ok', HalfOpen: 'warn', Open: 'no' };
const fmtMs = (v: number | null) => (v === null || v === undefined ? '—' : v.toFixed(1));

type Notice = { tone: 'good' | 'bad'; text: string } | null;

export function RoutingPage({ cluster }: { cluster: OrbitCluster }) {
  const { syncCount, subscribeRouting, subscribeDeployments } = cluster;
  const [snapshots, setSnapshots] = useState<Record<string, RoutingSnapshotDto>>({});
  const [loaded, setLoaded] = useState(false);
  const [loadError, setLoadError] = useState<string | null>(null);
  const [selectedId, setSelectedId] = useState<string | null>(null);
  const [saving, setSaving] = useState(false);
  const [notice, setNotice] = useState<Notice>(null);
  const refreshTimer = useRef<number | undefined>(undefined);

  const refresh = useCallback(async () => {
    try {
      const list = await fetchRoutingStats();
      setSnapshots(Object.fromEntries(list.map((s) => [s.workloadId, s])));
      setLoadError(null);
    } catch (error) {
      setLoadError(error instanceof Error ? error.message : 'Failed to load routing stats');
    } finally {
      setLoaded(true);
    }
  }, []);

  useEffect(() => {
    void refresh();
  }, [refresh, syncCount]);

  useEffect(() => subscribeRouting((snapshot) =>
    setSnapshots((prev) => ({ ...prev, [snapshot.workloadId]: snapshot }))), [subscribeRouting]);

  // Instances starting/stopping: debounce a re-fetch so new instances show up immediately.
  useEffect(() => {
    const off = subscribeDeployments(() => {
      window.clearTimeout(refreshTimer.current);
      refreshTimer.current = window.setTimeout(() => void refresh(), 400);
    });
    return () => {
      off();
      window.clearTimeout(refreshTimer.current);
    };
  }, [subscribeDeployments, refresh]);

  const list = useMemo(
    () => Object.values(snapshots).sort((a, b) => a.workloadName.localeCompare(b.workloadName)),
    [snapshots],
  );
  const selected = (selectedId && snapshots[selectedId])
    || list.find((s) => s.instances.length > 0) || list[0] || null;

  const changeStrategy = async (strategy: RoutingStrategyName) => {
    if (!selected || saving || strategy === selected.strategy) return;
    setSaving(true);
    setNotice(null);
    try {
      const policy = await updateRoutingPolicy(selected.workloadId, strategy);
      emitTutorialAction('routing-policy-changed');
      setSnapshots((prev) => {
        const current = prev[selected.workloadId];
        return current ? { ...prev, [selected.workloadId]: { ...current, strategy: policy.strategy } } : prev;
      });
      setNotice({ tone: 'good', text: `${selected.workloadName} now routes with ${policy.strategy}.` });
    } catch (error) {
      setNotice({ tone: 'bad', text: error instanceof Error ? error.message : 'Failed to update policy' });
    } finally {
      setSaving(false);
    }
  };

  if (loaded && list.length === 0 && !loadError) {
    return (
      <main className="page">
        <h1>Traffic Routing</h1>
        <section className="panel">
          <p className="muted empty">Register and deploy a workload on the Workloads tab to route traffic.</p>
        </section>
      </main>
    );
  }

  const instances = selected?.instances ?? [];

  return (
    <main className="page">
      <h1>Traffic Routing</h1>
      {loadError && <p className="error">{loadError}</p>}
      {notice && (
        <div className={`banner ${notice.tone}`} role="status">
          <span>{notice.text}</span>
          <button type="button" className="icon-btn" aria-label="Dismiss" onClick={() => setNotice(null)}>×</button>
        </div>
      )}

      <section className="panel policy-bar">
        <label className="field">
          <span>Workload</span>
          <select value={selected?.workloadId ?? ''} onChange={(e) => { setSelectedId(e.target.value); setNotice(null); }}>
            {list.map((s) => (
              <option key={s.workloadId} value={s.workloadId}>{s.workloadName}</option>
            ))}
          </select>
        </label>
        <div className="field">
          <span>Routing strategy</span>
          <div className="seg" role="group" aria-label="Routing strategy" data-tour="routing-strategy">
            {STRATEGIES.map((s) => (
              <button
                key={s.key}
                type="button"
                className={selected?.strategy === s.key ? 'on' : ''}
                aria-pressed={selected?.strategy === s.key}
                disabled={!selected || saving}
                onClick={() => void changeStrategy(s.key)}
              >
                {s.label}
              </button>
            ))}
          </div>
        </div>
        <div className="field proxy-url">
          <span>Reverse proxy URL</span>
          <code>{selected ? `/route/${selected.workloadName}/...` : '—'}</code>
        </div>
      </section>

      <RoutingCharts instances={instances} />

      <section className="panel">
        <h2>Live instances</h2>
        {instances.length === 0 ? (
          <p className="muted empty">No running instances for this workload.</p>
        ) : (
          <div className="table-wrap">
            <table className="data-table">
              <thead>
                <tr>
                  <th>Instance</th><th>Node</th><th>Endpoint</th><th>Health probe</th><th>Circuit</th>
                  <th>Active</th><th>Requests / Errors</th><th>EWMA</th><th>P50</th><th>P95</th>
                </tr>
              </thead>
              <tbody>
                {instances.map((i) => {
                  const errPct = i.totalRequests > 0 ? (i.totalErrors / i.totalRequests) * 100 : 0;
                  return (
                    <tr key={i.instanceId}>
                      <td className="num" title={i.instanceId}>inst-{shortInstanceId(i.instanceId)}</td>
                      <td className="num">{i.nodeId}</td>
                      <td className="num">{i.endpoint}</td>
                      <td><span className={`pill ${i.healthy ? 'good' : 'bad'}`}>{i.healthy ? 'Healthy' : 'Failing'}</span></td>
                      <td><span className={`badge ${circuitTone[i.circuitState]}`}>{i.circuitState}</span></td>
                      <td className="num">{i.activeConnections}</td>
                      <td className="num">
                        {i.totalRequests} / <span className={i.totalErrors > 0 ? 'bad' : ''}>{i.totalErrors}</span>
                        <span className="muted"> ({errPct.toFixed(1)}%)</span>
                      </td>
                      <td className="num">{fmtMs(i.ewmaLatencyMs)}</td>
                      <td className="num">{fmtMs(i.p50LatencyMs)}</td>
                      <td className="num">{fmtMs(i.p95LatencyMs)}</td>
                    </tr>
                  );
                })}
              </tbody>
            </table>
          </div>
        )}
      </section>

      <RouteTesterPanel workloadName={selected?.workloadName ?? null} />
    </main>
  );
}
