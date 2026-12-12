import { useCallback, useEffect, useState } from 'react';
import {
  createWorkload, deleteWorkload, deployWorkload, fetchDeployments, fetchWorkloadDecisions, fetchWorkloads,
  stopDeployment, utcMs,
} from '../../shared/api';
import { emitTutorialAction } from '../../shared/tutorialBus';
import type { OrbitCluster } from '../../shared/useOrbitCluster';
import type {
  CreateWorkloadRequest, DeploymentInstanceDto, PlacementDecisionDto, SchedulingStrategyName, WorkloadSummaryDto,
} from '../../shared/types';
import { CreateWorkloadForm } from './CreateWorkloadForm';
import { DecisionTracePanel } from './DecisionTracePanel';
import { DeploymentsTable } from './DeploymentsTable';
import { ProjectProfilerPanel } from './ProjectProfilerPanel';

type Override = '' | SchedulingStrategyName;
interface Banner { tone: 'good' | 'bad' | 'warn'; text: string }
interface Trace { workloadId: string; workloadName: string; decisions: PlacementDecisionDto[]; version: number }

const message = (error: unknown) => (error instanceof Error ? error.message : String(error));

const sortDeployments = (list: DeploymentInstanceDto[]) =>
  [...list].sort((a, b) => utcMs(b.createdAtUtc) - utcMs(a.createdAtUtc));

// Insert or replace by id, ignoring an update that is older than what is already shown.
function upsertDeployment(list: DeploymentInstanceDto[], next: DeploymentInstanceDto) {
  const existing = list.find((d) => d.instanceId === next.instanceId);
  if (existing && utcMs(existing.updatedAtUtc) > utcMs(next.updatedAtUtc)) return list;
  return sortDeployments([...list.filter((d) => d.instanceId !== next.instanceId), next]);
}

const requirements = (w: WorkloadSummaryDto) =>
  `${w.minCpuCores} CPU · ${w.minRamMb} MB${w.exclusiveGpu ? ' · Exclusive GPU' : ''}`;

export function WorkloadsPage({ cluster }: { cluster: OrbitCluster }) {
  const { syncCount, subscribeDeployments } = cluster;
  const [workloads, setWorkloads] = useState<WorkloadSummaryDto[]>([]);
  const [deployments, setDeployments] = useState<DeploymentInstanceDto[]>([]);
  const [loadError, setLoadError] = useState<string | null>(null);
  const [banner, setBanner] = useState<Banner | null>(null);
  const [trace, setTrace] = useState<Trace | null>(null);
  const [overrides, setOverrides] = useState<Record<string, Override>>({});
  const [busy, setBusy] = useState<ReadonlySet<string>>(new Set());
  const [stopping, setStopping] = useState<ReadonlySet<string>>(new Set());

  const markBusy = (id: string, on: boolean) =>
    setBusy((prev) => {
      const next = new Set(prev);
      if (on) next.add(id); else next.delete(id);
      return next;
    });

  const refreshWorkloads = useCallback(async () => {
    try {
      setWorkloads(await fetchWorkloads());
    } catch (e) {
      setLoadError(message(e));
    }
  }, []);

  const load = useCallback(async () => {
    try {
      const [w, d] = await Promise.all([fetchWorkloads(), fetchDeployments()]);
      setWorkloads(w);
      setDeployments(sortDeployments(d));
      setLoadError(null);
    } catch (e) {
      setLoadError(message(e));
    }
  }, []);

  // Reload on mount and whenever the cluster re-syncs (e.g. after a Control Plane restart).
  useEffect(() => {
    void load();
  }, [load, syncCount]);

  useEffect(() => subscribeDeployments((deployment) => {
    setDeployments((prev) => upsertDeployment(prev, deployment));
    void refreshWorkloads(); // Keeps activeInstances counts current.
  }), [subscribeDeployments, refreshWorkloads]);

  const handleCreate = async (request: CreateWorkloadRequest) => {
    const created = await createWorkload(request);
    setBanner({ tone: 'good', text: `Workload '${created.name}' created.` });
    await refreshWorkloads();
  };

  const handleDeploy = async (workload: WorkloadSummaryDto) => {
    markBusy(workload.workloadId, true);
    try {
      const override = overrides[workload.workloadId] || null;
      const response = await deployWorkload(workload.workloadId, override);
      setBanner({ tone: response.succeeded ? 'good' : 'bad', text: `${workload.name}: ${response.message}` });
      // Shown on success and on a 409 alike, so the trace explains a failed placement.
      setTrace((prev) => ({
        workloadId: workload.workloadId,
        workloadName: workload.name,
        decisions: [
          response.decision,
          ...(prev?.workloadId === workload.workloadId
            ? prev.decisions.filter((d) => d.decisionId !== response.decision.decisionId)
            : []),
        ],
        version: (prev?.version ?? 0) + 1,
      }));
      const instance = response.instance;
      emitTutorialAction('workload-deployed');
      emitTutorialAction('workload-trace-viewed');
      if (instance) setDeployments((prev) => upsertDeployment(prev, instance));
      await refreshWorkloads();
    } catch (e) {
      setBanner({ tone: 'bad', text: `${workload.name}: ${message(e)}` });
    } finally {
      markBusy(workload.workloadId, false);
    }
  };

  const handleTrace = async (workload: WorkloadSummaryDto) => {
    markBusy(workload.workloadId, true);
    try {
      const decisions = await fetchWorkloadDecisions(workload.workloadId);
      if (decisions.length === 0) {
        setBanner({ tone: 'warn', text: `${workload.name}: no scheduling decisions recorded yet.` });
        return;
      }
      setTrace((prev) => ({
        workloadId: workload.workloadId, workloadName: workload.name, decisions, version: (prev?.version ?? 0) + 1,
      }));
      emitTutorialAction('workload-trace-viewed');
    } catch (e) {
      setBanner({ tone: 'bad', text: `${workload.name}: ${message(e)}` });
    } finally {
      markBusy(workload.workloadId, false);
    }
  };

  const handleDelete = async (workload: WorkloadSummaryDto) => {
    const note = workload.activeInstances > 0 ? ` Its ${workload.activeInstances} active instance(s) will be stopped.` : '';
    if (!window.confirm(`Delete workload '${workload.name}'?${note}`)) return;
    markBusy(workload.workloadId, true);
    try {
      await deleteWorkload(workload.workloadId);
      if (workloads.length <= 1) emitTutorialAction('sandbox-cleaned');
      setBanner({ tone: 'good', text: `Workload '${workload.name}' deleted.` });
      setTrace((prev) => (prev?.workloadId === workload.workloadId ? null : prev));
      await load();
    } catch (e) {
      setBanner({ tone: 'bad', text: `${workload.name}: ${message(e)}` });
    } finally {
      markBusy(workload.workloadId, false);
    }
  };

  const handleStop = async (instanceId: string) => {
    setStopping((prev) => new Set(prev).add(instanceId));
    try {
      const updated = await stopDeployment(instanceId);
      setDeployments((prev) => upsertDeployment(prev, updated));
      await refreshWorkloads();
    } catch (e) {
      setBanner({ tone: 'bad', text: `Stop failed: ${message(e)}` });
    } finally {
      setStopping((prev) => {
        const next = new Set(prev);
        next.delete(instanceId);
        return next;
      });
    }
  };

  return (
    <main className="page">
      <h1>Workloads</h1>

      {loadError && <p className="error" role="alert">Could not load workloads: {loadError}</p>}
      {banner && (
        <div className={`banner ${banner.tone}`} role="status">
          <span>{banner.text}</span>
          <button type="button" className="icon-btn" aria-label="Dismiss" onClick={() => setBanner(null)}>×</button>
        </div>
      )}

      <ProjectProfilerPanel onRegisterWorkload={handleCreate} />

      <CreateWorkloadForm onCreate={handleCreate} />

      <section className="panel">
        <div className="panel-head">
          <div>
            <h2>Registered workloads</h2>
            <p className="muted">{workloads.length} defined</p>
          </div>
        </div>

        {workloads.length === 0 ? (
          <p className="muted empty">No workloads yet. Create one with a preset above.</p>
        ) : (
          <div className="grid workload-grid">
            {workloads.map((w, index) => {
              const isBusy = busy.has(w.workloadId);
              return (
                <article key={w.workloadId} className="card workload-card">
                  <div className="node-head">
                    <div className="node-title">
                      <h3>{w.name}</h3>
                      <span className="muted num small">{w.runtime} · {w.artifact}</span>
                    </div>
                    <span className={`pill ${w.activeInstances > 0 ? 'good' : 'neutral'}`}>
                      {w.activeInstances} active
                    </span>
                  </div>

                  <div className="num">{requirements(w)}</div>
                  <div className="chips">
                    {w.requiredCapabilities.length === 0
                      ? <span className="muted small">No required capabilities</span>
                      : w.requiredCapabilities.map((c) => <span key={c} className="chip real">{c}</span>)}
                    <span className="badge neutral">{w.schedulingStrategy}</span>
                  </div>

                  <div className="workload-actions">
                    <select
                      aria-label={`Strategy override for ${w.name}`}
                      value={overrides[w.workloadId] ?? ''}
                      onChange={(e) => setOverrides((prev) => ({ ...prev, [w.workloadId]: e.target.value as Override }))}
                    >
                      <option value="">Default</option>
                      <option value="ResourceAware">ResourceAware</option>
                      <option value="FirstFit">FirstFit</option>
                      <option value="Predictive">Predictive (ML)</option>
                    </select>
                    <button type="button" className="btn primary" data-tour={index === 0 ? 'workload-deploy' : undefined} disabled={isBusy} onClick={() => void handleDeploy(w)}>
                      Deploy
                    </button>
                    <button type="button" className="btn" data-tour={index === 0 ? 'workload-trace' : undefined} disabled={isBusy} onClick={() => void handleTrace(w)}>
                      Trace
                    </button>
                    <button type="button" className="btn danger" data-tour={index === 0 ? 'workload-delete' : undefined} disabled={isBusy} onClick={() => void handleDelete(w)}>
                      Delete
                    </button>
                  </div>
                </article>
              );
            })}
          </div>
        )}
      </section>

      {trace && (
        <DecisionTracePanel
          key={trace.version}
          workloadName={trace.workloadName}
          decisions={trace.decisions}
          onClose={() => setTrace(null)}
        />
      )}

      <DeploymentsTable deployments={deployments} stoppingIds={stopping} onStop={(id) => void handleStop(id)} />
    </main>
  );
}
