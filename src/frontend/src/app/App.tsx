import { Suspense, lazy, useEffect, useState } from 'react';
import { InfrastructurePage } from '../features/infrastructure/InfrastructurePage';
import { LoadoutPage } from '../features/loadout/LoadoutPage';
import { MlopsPage } from '../features/mlops/MlopsPage';
import { RoutingPage } from '../features/routing/RoutingPage';
import { WorkloadsPage } from '../features/workloads/WorkloadsPage';
import { GuidedTour, hasSeenTour, markTourSeen } from '../shared/GuidedTour';
import { IntroLoginGate, clearStoredOperator, getStoredOperator } from '../shared/IntroLoginGate';
import { OrbitAudioProvider, useOrbitAudio, type GlobalAudioMode } from '../shared/orbitAudioContext';
import { useOrbitCluster } from '../shared/useOrbitCluster';

const DigitalTwinPage = lazy(() => import('../features/twin3d/DigitalTwinPage'));

const TABS = [
  { key: 'infrastructure', label: 'Infrastructure' },
  { key: 'workloads', label: 'Workloads' },
  { key: 'routing', label: 'Routing' },
  { key: 'loadout', label: 'LOADOUT' },
  { key: 'digitalTwin', label: '3D Twin' },
  { key: 'mlops', label: 'MLOps' },
];

const MODE_LABEL: Record<GlobalAudioMode, string> = {
  shallows: 'Shallows',
  simulation: 'Simulation',
  'ai-chat': 'AI Chat',
};

export default function App() {
  // Lifted here so switching tabs never drops the SignalR connection.
  const cluster = useOrbitCluster();
  const [operator, setOperator] = useState<string | null>(() => getStoredOperator());
  const [forceTutorialNonce, setForceTutorialNonce] = useState(0);
  return (
    <OrbitAudioProvider cluster={cluster} autoArmEnabled={operator !== null}>
      {operator === null ? (
        <IntroLoginGate
          onAuthenticated={(op, startTutorial) => {
            setOperator(op);
            if (startTutorial) setForceTutorialNonce((n) => n + 1);
          }}
        />
      ) : (
        <AppShell
          cluster={cluster}
          operator={operator}
          forceTutorialNonce={forceTutorialNonce}
          onSignOut={() => {
            clearStoredOperator();
            setOperator(null);
          }}
        />
      )}
    </OrbitAudioProvider>
  );
}

function AppShell({ cluster, operator, forceTutorialNonce, onSignOut }: {
  cluster: ReturnType<typeof useOrbitCluster>;
  operator: string;
  forceTutorialNonce: number;
  onSignOut: () => void;
}) {
  const audio = useOrbitAudio();
  const { health, capabilities, connectionState, nodes } = cluster;
  const [activeTab, setActiveTab] = useState('infrastructure');
  const [tourOpen, setTourOpen] = useState(() => !hasSeenTour());
  // Login can force the tutorial open even if it was seen before.
  useEffect(() => {
    if (forceTutorialNonce > 0) setTourOpen(true);
  }, [forceTutorialNonce]);
  const online = nodes.filter((n) => n.status === 'Online').length;
  const healthTone = health?.status === 'Healthy' ? 'good' : 'bad';
  const liveTone = connectionState === 'Connected' ? 'good' : connectionState === 'Disconnected' ? 'bad' : 'warn';

  const visibleTabs = TABS.filter((tab) =>
    capabilities ? capabilities.features[tab.key] : tab.key === 'infrastructure');
  const current = visibleTabs.some((tab) => tab.key === activeTab) ? activeTab : 'infrastructure';

  return (
    <div className="shell">
      <aside className="sidebar">
        <div className="brand">
          <svg className="brand-mark" viewBox="0 0 24 24" width="20" height="20" aria-hidden="true">
            <circle cx="12" cy="12" r="9.25" fill="none" stroke="currentColor" strokeWidth="1.2" opacity="0.32" />
            <ellipse cx="12" cy="12" rx="9.5" ry="4.1" transform="rotate(-28 12 12)" fill="none" stroke="var(--accent)" strokeWidth="1.5" />
            <rect x="9.6" y="9.6" width="4.8" height="4.8" rx="1" fill="currentColor" />
            <rect x="17.8" y="6.2" width="2.8" height="2.8" rx="0.5" fill="var(--accent)" />
          </svg>
          <span className="brand-word">ORBIT</span>
        </div>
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
        <div className="sidebar-operator">
          <span className="sidebar-operator-name" title={operator}>{operator}</span>
          <button type="button" className="sidebar-signout" title="Sign out and replay intro" onClick={onSignOut}>
            Sign out
          </button>
        </div>
        <span className="version">{`ORBIT ${capabilities?.stage ?? 'v1.0-polish'}`}</span>
      </aside>
      <div className="main">
        <header className="topbar">
          <div className="topbar-telemetry">
            <span className="topbar-metric" title={health ? `Database ${health.database}` : undefined}>
              <span className="topbar-k">CONTROL PLANE</span>
              <b className={healthTone}>{health?.status ?? 'Unreachable'}</b>
            </span>
            <span className="topbar-sep" aria-hidden="true" />
            <span className="topbar-metric">
              <span className="topbar-k">SIGNALR</span>
              <b className={liveTone}>{connectionState}</b>
            </span>
            <span className="topbar-sep" aria-hidden="true" />
            <span className="topbar-metric">
              <span className="topbar-k">NODES</span>
              <b className="num">{online}/{nodes.length}</b>
            </span>
          </div>
          <div className="topbar-controls">
          <div className="topbar-audio" role="group" aria-label="Global sound controls" data-audio-control>
            <button
              type="button"
              className="topbar-audio-btn"
              aria-pressed={audio.enabled}
              title={audio.enabled ? 'Mute sound' : 'Turn sound on'}
              onClick={() => void audio.toggleEnabled()}
            >
              {audio.enabled ? 'Sound: On' : 'Muted'}
            </button>
            <select
              className="topbar-audio-select"
              aria-label="Music theme"
              value={audio.override}
              onChange={(e) => audio.setOverride(e.target.value as GlobalAudioMode | 'auto')}
            >
              <option value="auto">{`Auto (${MODE_LABEL[audio.effectiveMode]})`}</option>
              <option value="shallows">Shallows</option>
              <option value="simulation">Simulation</option>
              <option value="ai-chat">AI Chat</option>
            </select>
            <input
              type="range"
              className="topbar-audio-vol"
              aria-label="Volume"
              min={0}
              max={100}
              step={1}
              value={Math.round(audio.volume * 100)}
              title={`Volume ${Math.round(audio.volume * 100)}%`}
              onChange={(e) => audio.setVolume(Number(e.target.value) / 100)}
            />
          </div>
          <button
            type="button"
            className="topbar-tour-btn"
            title="Open interactive mission tutorial"
            onClick={() => setTourOpen(true)}
          >
            ? Tutorial
          </button>
          </div>
        </header>
        {current === 'workloads' && <WorkloadsPage cluster={cluster} />}
        {current === 'routing' && <RoutingPage cluster={cluster} />}
        {current === 'loadout' && <LoadoutPage cluster={cluster} />}
        {current === 'mlops' && <MlopsPage cluster={cluster} />}
        {current === 'digitalTwin' && (
          <Suspense fallback={<div className="panel muted" style={{ margin: 20 }}>Loading 3D Digital Twin…</div>}>
            <DigitalTwinPage cluster={cluster} />
          </Suspense>
        )}
        {current === 'infrastructure' && <InfrastructurePage cluster={cluster} />}
        <GuidedTour
          open={tourOpen}
          visibleTabs={visibleTabs.map((t) => t.key)}
          onSelectTab={setActiveTab}
          onClose={() => {
            markTourSeen();
            setTourOpen(false);
          }}
        />
      </div>
    </div>
  );
}
