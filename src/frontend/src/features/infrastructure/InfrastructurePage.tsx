import { useState } from 'react';
import { useNow, type OrbitCluster } from '../../shared/useOrbitCluster';
import { EventTimeline } from './EventTimeline';
import { NodeCard } from './NodeCard';
import { NodeInspectorDrawer } from './NodeInspectorDrawer';

const WORKER_COMMAND = 'dotnet run --project src/backend/Orbit.WorkerAgent -- --profile deploy/worker-profiles/worker-a-general.json';

const gb = (mb: number) => (mb / 1024).toFixed(1);

export function InfrastructurePage({ cluster }: { cluster: OrbitCluster }) {
  const { nodes, events, latestSampleByNode: samples } = cluster;
  const [selectedId, setSelectedId] = useState<string | null>(null);
  const now = useNow();

  const count = (status: string) => nodes.filter((n) => n.status === status).length;
  const reachable = nodes.filter((n) => n.status !== 'Offline');
  const usedMb = reachable.reduce((sum, n) => sum + (samples[n.nodeId]?.usedRamMb ?? n.latestUsedRamMb ?? 0), 0);
  const totalMb = reachable.reduce((sum, n) => sum + n.totalRamMb, 0);
  const rtts = nodes
    .filter((n) => n.status === 'Online')
    .map((n) => samples[n.nodeId]?.rttMs ?? n.lastRttMs)
    .filter((v): v is number => v !== null);

  const stats: [string, string | number, string?][] = [
    ['Total nodes', nodes.length],
    ['Online', count('Online'), 'good'],
    ['Degraded', count('Degraded'), 'warn'],
    ['Offline', count('Offline'), 'bad'],
    ['CPU cores', nodes.reduce((sum, n) => sum + n.totalCpuCores, 0)],
    ['RAM used / total, reachable', `${gb(usedMb)} / ${gb(totalMb)} GB`],
    ['Average RTT', rtts.length ? `${(rtts.reduce((a, b) => a + b, 0) / rtts.length).toFixed(1)} ms` : '–'],
  ];

  return (
    <main className="page">
      <h1>Infrastructure</h1>
      <dl className="summary">
        {stats.map(([label, value, tone]) => (
          <div key={label}>
            <dt>{label}</dt>
            <dd className={`num ${tone ?? ''}`}>{value}</dd>
          </div>
        ))}
      </dl>
      <div className="columns">
        <section aria-label="Nodes">
          {nodes.length === 0 ? (
            <div className="panel">
              <h2>No workers registered</h2>
              <p>Start a worker from the repository root. It appears here as soon as it registers.</p>
              <pre>{WORKER_COMMAND}</pre>
            </div>
          ) : (
            <div className="grid">
              {nodes.map((node) => (
                <NodeCard key={node.nodeId} node={node} sample={samples[node.nodeId]} now={now}
                  onOpen={() => setSelectedId(node.nodeId)} />
              ))}
            </div>
          )}
        </section>
        <EventTimeline events={events} nodeIds={nodes.map((n) => n.nodeId)} />
      </div>
      {selectedId && (
        <NodeInspectorDrawer key={selectedId} nodeId={selectedId} cluster={cluster}
          onClose={() => setSelectedId(null)} />
      )}
    </main>
  );
}
