import { useState } from 'react';
import { utcMs } from '../../shared/api';
import { useNow } from '../../shared/useOrbitCluster';
import type { DeploymentInstanceDto, DeploymentStatus } from '../../shared/types';

const ACTIVE: DeploymentStatus[] = ['Pending', 'Starting', 'Running', 'Stopping'];
const STOPPABLE: DeploymentStatus[] = ['Pending', 'Starting', 'Running'];

const statusTone = (status: DeploymentStatus) => {
  switch (status) {
    case 'Running': return 'good';
    case 'Failed': return 'bad';
    case 'Stopped': return 'neutral';
    default: return 'warn';
  }
};

interface Props {
  deployments: DeploymentInstanceDto[];
  stoppingIds: ReadonlySet<string>;
  onStop: (instanceId: string) => void;
}

export function DeploymentsTable({ deployments, stoppingIds, onStop }: Props) {
  const [activeOnly, setActiveOnly] = useState(true);
  const now = useNow();
  const rows = activeOnly ? deployments.filter((d) => ACTIVE.includes(d.status)) : deployments;

  return (
    <section className="panel">
      <div className="panel-head">
        <div>
          <h2>Live deployments</h2>
          <p className="muted">{rows.length} shown · updates in real time</p>
        </div>
        <div className="seg" role="group" aria-label="Deployment filter">
          <button type="button" className={activeOnly ? 'on' : ''} aria-pressed={activeOnly} onClick={() => setActiveOnly(true)}>
            Active only
          </button>
          <button type="button" className={activeOnly ? '' : 'on'} aria-pressed={!activeOnly} onClick={() => setActiveOnly(false)}>
            All
          </button>
        </div>
      </div>

      {rows.length === 0 ? (
        <p className="muted empty">No deployments to show.</p>
      ) : (
        <div className="table-wrap">
          <table className="data-table">
            <thead>
              <tr>
                <th>Workload</th>
                <th>Status</th>
                <th>Node</th>
                <th>Endpoint</th>
                <th>Lease</th>
                <th>Message</th>
                <th><span className="sr-only">Actions</span></th>
              </tr>
            </thead>
            <tbody>
              {rows.map((d) => {
                const base = d.host && d.port ? `http://${d.host}:${d.port}` : null;
                const lease = d.lease;
                const remaining = lease?.isActive
                  ? Math.max(0, Math.round((utcMs(lease.expiresAtUtc) - now) / 1000))
                  : null;
                return (
                  <tr key={d.instanceId}>
                    <td>
                      <span className="strong">{d.workloadName}</span>
                      <div className="muted num small">{d.instanceId.slice(0, 8)}</div>
                    </td>
                    <td><span className={`pill ${statusTone(d.status)}`}>{d.status}</span></td>
                    <td className="num">{d.nodeId}</td>
                    <td>
                      {base ? (
                        <div className="endpoint">
                          <a href={`${base}/health`} target="_blank" rel="noreferrer">/health</a>
                          <a href={`${base}/work`} target="_blank" rel="noreferrer">/work</a>
                          <span className="muted num small">{d.host}:{d.port}{d.processId ? ` · PID ${d.processId}` : ''}</span>
                        </div>
                      ) : <span className="muted">—</span>}
                    </td>
                    <td>
                      {lease ? (
                        <div className="lease">
                          <span className="num">{lease.reservedCpuCores} CPU · {lease.reservedRamMb} MB</span>
                          {lease.exclusiveGpu && <span className="badge info">GPU</span>}
                          {remaining !== null
                            ? <span className="muted num small">{remaining}s left</span>
                            : <span className="muted small">released</span>}
                        </div>
                      ) : <span className="muted">—</span>}
                    </td>
                    <td className="msg">{d.message}</td>
                    <td>
                      {STOPPABLE.includes(d.status) && (
                        <button
                          type="button"
                          className="btn danger"
                          disabled={stoppingIds.has(d.instanceId)}
                          onClick={() => onStop(d.instanceId)}
                        >
                          Stop
                        </button>
                      )}
                    </td>
                  </tr>
                );
              })}
            </tbody>
          </table>
        </div>
      )}
    </section>
  );
}
