import { Suspense, lazy, useState } from 'react';
import { InfrastructurePage } from '../features/infrastructure/InfrastructurePage';
import { LoadoutPage } from '../features/loadout/LoadoutPage';
import { RoutingPage } from '../features/routing/RoutingPage';
import { WorkloadsPage } from '../features/workloads/WorkloadsPage';
import { useOrbitCluster } from '../shared/useOrbitCluster';

const DigitalTwinPage = lazy(() => import('../features/twin3d/DigitalTwinPage'));

const TABS = [
  { key: 'infrastructure', label: 'Infrastructure' },
  { key: 'workloads', label: 'Workloads' },
  { key: 'routing', label: 'Routing' },
  { key: 'loadout', label: 'LOADOUT' },
  { key: 'digitalTwin', label: '3D Twin' },
];

export default function App() {
  // Lifted here so switching tabs never drops the SignalR connection.
  const cluster = useOrbitCluster();
  const { health, capabilities, connectionState, nodes } = cluster;
  const [activeTab, setActiveTab] = useState('infrastructure');
  const online = nodes.filter((n) => n.status === 'Online').length;
  const healthTone = health?.status === 'Healthy' ? 'good' : 'bad';
  const liveTone = connectionState === 'Connected' ? 'good' : connectionState === 'Disconnected' ? 'bad' : 'warn';

  const visibleTabs = TABS.filter((tab) =>
    capabilities ? capabilities.features[tab.key] : tab.key === 'infrastructure');
  const current = visibleTabs.some((tab) => tab.key === activeTab) ? activeTab : 'infrastructure';

  return (
    <div className="shell">
      <aside className="sidebar">
        <strong className="brand">Orbit</strong>
        <nav>
          {visibleTabs.map((tab) => (
            <button
              key={tab.key}
              type="button"
              className="tab"
              aria-current={tab.key === current ? 'page' : undefined}
              onClick={() => setActiveTab(tab.key)}
            >
              {tab.label}
            </button>
          ))}
        </nav>
        <span className="version">{`ORBIT ${capabilities?.stage ?? 'v0.5-twin3d'}`}</span>
      </aside>
      <div className="main">
        <header className="topbar">
          <span className={`pill ${healthTone}`} title={health ? `Database ${health.database}` : undefined}>
            Control Plane: {health?.status ?? 'Unreachable'}
          </span>
          <span className={`pill ${liveTone}`}>SignalR: {connectionState}</span>
          <span className="count num">{online} / {nodes.length} Online</span>
        </header>
        {current === 'workloads' && <WorkloadsPage cluster={cluster} />}
        {current === 'routing' && <RoutingPage cluster={cluster} />}
        {current === 'loadout' && <LoadoutPage cluster={cluster} />}
        {current === 'digitalTwin' && (
          <Suspense fallback={<div className="panel muted" style={{ margin: 20 }}>Loading 3D Digital Twin…</div>}>
            <DigitalTwinPage cluster={cluster} />
          </Suspense>
        )}
        {current === 'infrastructure' && <InfrastructurePage cluster={cluster} />}
      </div>
    </div>
  );
}
