import { useCallback, useEffect, useMemo, useRef, useState } from "react";
import "./loadout.css";
import type {
  ExperimentComparisonDto,
  ExperimentProgressDto,
  ExperimentRunDto,
  StartExperimentRequest,
  WorkloadSummaryDto,
} from "../../shared/types";
import {
  cancelExperiment,
  compareExperiments,
  deleteExperiment,
  experimentCsvUrl,
  fetchExperiments,
  fetchWorkloads,
  startExperiment,
} from "../../shared/api";
import type { OrbitCluster } from "../../shared/useOrbitCluster";
import { ExperimentBuilderForm } from "./ExperimentBuilderForm";
import { ComparisonCharts, readProgress, readRun } from "./ComparisonCharts";

const TERMINAL = new Set(["completed", "cancelled", "canceled", "failed"]);
const isRunning = (s: string) => s.toLowerCase() === "running";
const isTerminal = (s: string) => TERMINAL.has(s.toLowerCase());

function statusColor(status: string): string {
  switch (status.toLowerCase()) {
    case "completed": return "var(--good)";
    case "running": return "var(--info)";
    case "failed": return "var(--bad)";
    case "cancelled":
    case "canceled": return "var(--warn)";
    default: return "var(--text-muted)";
  }
}

function errMsg(e: unknown): string {
  return e instanceof Error ? e.message : String(e);
}

function fmt(n: number, d = 1): string {
  return Number.isFinite(n) ? n.toFixed(d) : "—";
}

export function LoadoutPage({ cluster }: { cluster: OrbitCluster }) {
  const [workloads, setWorkloads] = useState<WorkloadSummaryDto[]>([]);
  const [runs, setRuns] = useState<ExperimentRunDto[]>([]);
  const [progress, setProgress] = useState<Record<string, ExperimentProgressDto>>({});
  const [selected, setSelected] = useState<string[]>([]);
  const [comparison, setComparison] = useState<ExperimentComparisonDto | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [loading, setLoading] = useState(true);

  const refreshRuns = useCallback(async () => {
    try {
      setRuns(await fetchExperiments(undefined, 50));
      setError(null);
    } catch (e) {
      setError(errMsg(e));
    }
  }, []);

  const refreshAll = useCallback(async () => {
    try {
      const [w, r] = await Promise.all([fetchWorkloads(), fetchExperiments(undefined, 50)]);
      setWorkloads(w);
      setRuns(r);
      setError(null);
    } catch (e) {
      setError(errMsg(e));
    } finally {
      setLoading(false);
    }
  }, []);

  // Mount + whenever the cluster reports a sync.
  useEffect(() => {
    void refreshAll();
  }, [refreshAll, cluster.syncCount]);

  // Live progress subscription.
  const refreshRef = useRef(refreshRuns);
  refreshRef.current = refreshRuns;
  const subscribe = cluster.subscribeExperimentProgress;
  useEffect(() => {
    return subscribe((p: ExperimentProgressDto) => {
      const v = readProgress(p);
      if (!v.id) return;
      if (isTerminal(v.status)) {
        setProgress((prev) => {
          const next = { ...prev };
          delete next[v.id];
          return next;
        });
        void refreshRef.current();
      } else {
        setProgress((prev) => ({ ...prev, [v.id]: p }));
      }
    });
  }, [subscribe]);

  // Auto-compare when 2+ runs are selected.
  useEffect(() => {
    if (selected.length < 2) {
      setComparison(null);
      return;
    }
    let cancelled = false;
    compareExperiments(selected)
      .then((c) => { if (!cancelled) setComparison(c); })
      .catch((e) => { if (!cancelled) setError(errMsg(e)); });
    return () => { cancelled = true; };
  }, [selected]);

  const comparedRuns = useMemo<ExperimentRunDto[]>(() => {
    const fromApi = (comparison as unknown as { runs?: ExperimentRunDto[] } | null)?.runs;
    if (Array.isArray(fromApi) && fromApi.length) return fromApi;
    return selected.map((id) => runs.find((r) => readRun(r).id === id)).filter((r): r is ExperimentRunDto => !!r);
  }, [comparison, runs, selected]);

  const views = useMemo(() => runs.map((r) => ({ run: r, v: readRun(r) })), [runs]);

  const activeCards = useMemo(() => {
    return views
      .filter(({ v }) => isRunning(v.status) || (progress[v.id] && !isTerminal(v.status)))
      .map(({ v }) => ({ v, p: progress[v.id] ? readProgress(progress[v.id], v.durationSeconds) : null }));
  }, [views, progress]);

  async function handleStart(req: StartExperimentRequest) {
    await startExperiment(req); // errors bubble to the form for inline display
    await refreshRuns();
  }

  async function handleCancel(id: string) {
    try {
      await cancelExperiment(id);
    } catch (e) {
      setError(errMsg(e));
    }
    await refreshRuns();
  }

  async function handleDelete(id: string, name: string) {
    if (!window.confirm(`Delete experiment "${name}"?`)) return;
    try {
      await deleteExperiment(id);
      setSelected((s) => s.filter((x) => x !== id));
    } catch (e) {
      setError(errMsg(e));
    }
    await refreshRuns();
  }

  const toggle = (id: string) =>
    setSelected((s) => (s.includes(id) ? s.filter((x) => x !== id) : [...s, id]));

  return (
    <div className="page lo-grid">
      {error && <div className="banner error">{error}</div>}

      <div className={`lo-top${activeCards.length ? " has-active" : ""}`}>
        <ExperimentBuilderForm workloads={workloads} onStart={handleStart} />

        {activeCards.length > 0 && (
          <div className="lo-active">
            {activeCards.map(({ v, p }) => (
              <div key={v.id} className="lo-active-card">
                <div className="lo-active-head">
                  <strong>{v.name}</strong>
                  <span className="lo-badges">
                    {(p?.fault || v.fault) && p?.fault && <span className="badge lo-fault-badge">Fault Injected</span>}
                    <button className="btn danger" onClick={() => void handleCancel(v.id)}>Cancel</button>
                  </span>
                </div>
                <div className="muted">{v.workload} · {v.strategy} · target {v.targetRps} RPS</div>
                <div className="lo-bar" role="progressbar" aria-valuemin={0} aria-valuemax={100} aria-valuenow={Math.round(p?.percent ?? 0)}>
                  <span style={{ width: `${p?.percent ?? 0}%` }} />
                </div>
                <div className="lo-stats">
                  <div className="lo-stat"><span>Completed</span><b className="num">{p?.completed ?? 0}</b></div>
                  <div className={`lo-stat${p && p.failed > 0 ? " bad" : ""}`}><span>Failed</span><b className="num">{p?.failed ?? 0}</b></div>
                  <div className="lo-stat"><span>Current RPS</span><b className="num">{fmt(p?.rps ?? 0)}</b></div>
                  <div className="lo-stat"><span>Live P95 ms</span><b className="num">{fmt(p?.p95 ?? 0)}</b></div>
                </div>
              </div>
            ))}
          </div>
        )}
      </div>

      <div className="panel">
        <h3 className="lo-section-title">Experiment history</h3>
        {loading ? (
          <div className="muted">Loading…</div>
        ) : views.length === 0 ? (
          <div className="muted">No experiments yet. Pick a preset above and start one.</div>
        ) : (
          <div className="lo-table-wrap">
            <table className="lo-table">
              <thead>
                <tr>
                  <th />
                  <th>Name / Workload</th>
                  <th>Strategy</th>
                  <th>Status</th>
                  <th className="r">Target RPS</th>
                  <th className="r">Achieved</th>
                  <th className="r">Error %</th>
                  <th className="r">Avg</th>
                  <th className="r">P50</th>
                  <th className="r">P95</th>
                  <th className="r">P99</th>
                  <th className="r">Imbalance</th>
                  <th className="r">Actions</th>
                </tr>
              </thead>
              <tbody>
                {views.map(({ v }) => {
                  const done = v.hasMetrics;
                  const dash = (n: number, d = 1) => (done ? fmt(n, d) : "—");
                  return (
                    <tr key={v.id} className={selected.includes(v.id) ? "selected" : ""}>
                      <td>
                        <input
                          type="checkbox"
                          checked={selected.includes(v.id)}
                          onChange={() => toggle(v.id)}
                          aria-label={`Select ${v.name}`}
                        />
                      </td>
                      <td>
                        <div className="lo-name"><b>{v.name}</b><small>{v.workload}</small></div>
                      </td>
                      <td><span className="badge">{v.strategy}</span></td>
                      <td>
                        <span className="lo-badges">
                          <span className="pill" style={{ color: statusColor(v.status), borderColor: statusColor(v.status) }}>{v.status}</span>
                          {v.fault && <span className="badge lo-fault-badge">Fault</span>}
                        </span>
                      </td>
                      <td className="r num">{v.targetRps}</td>
                      <td className="r num">{dash(v.rps)}</td>
                      <td className="r num">{dash(v.errPct, 2)}</td>
                      <td className="r num">{dash(v.avg)}</td>
                      <td className="r num">{dash(v.p50)}</td>
                      <td className="r num">{dash(v.p95)}</td>
                      <td className="r num">{dash(v.p99)}</td>
                      <td className="r num">{dash(v.imbalance, 2)}</td>
                      <td>
                        <div className="lo-row-actions">
                          <a className="btn" href={experimentCsvUrl(v.id)} download>CSV</a>
                          {isRunning(v.status) && (
                            <button className="btn" onClick={() => void handleCancel(v.id)}>Cancel</button>
                          )}
                          <button className="btn danger" onClick={() => void handleDelete(v.id, v.name)}>Delete</button>
                        </div>
                      </td>
                    </tr>
                  );
                })}
              </tbody>
            </table>
          </div>
        )}
        <div className="lo-hint">
          {selected.length < 2 ? "Select 2 or more runs to compare them." : `Comparing ${selected.length} runs — first selected is the baseline.`}
        </div>
      </div>

      {selected.length >= 2 && <ComparisonCharts runs={comparedRuns} />}
    </div>
  );
}
