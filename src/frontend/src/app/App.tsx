import { InfrastructurePage } from '../features/infrastructure/InfrastructurePage';
import { useOrbitCluster } from '../shared/useOrbitCluster';

const TABS = [{ key: 'infrastructure', label: 'Infrastructure' }];

export default function App() {
  const cluster = useOrbitCluster();
  const { health, capabilities, connectionState, nodes } = cluster;
  const online = nodes.filter((n) => n.status === 'Online').length;
  const healthTone = health?.status === 'Healthy' ? 'good' : 'bad';
  const liveTone = connectionState === 'Connected' ? 'good' : connectionState === 'Disconnected' ? 'bad' : 'warn';

  return (
    <div className="shell">
      <aside className="sidebar">
        <strong className="brand">Orbit</strong>
        <nav>
          {TABS.filter((tab) => !capabilities || capabilities.features[tab.key]).map((tab) => (
            <span key={tab.key} className="tab" aria-current="page">{tab.label}</span>
          ))}
        </nav>
        <span className="version">ORBIT v0.1-discovery</span>
      </aside>
      <div className="main">
        <header className="topbar">
          <span className={`pill ${healthTone}`} title={health ? `Database ${health.database}` : undefined}>
            Control Plane: {health?.status ?? 'Unreachable'}
          </span>
          <span className={`pill ${liveTone}`}>SignalR: {connectionState}</span>
          <span className="count num">{online} / {nodes.length} Online</span>
        </header>
        <InfrastructurePage cluster={cluster} />
      </div>
    </div>
  );
}
