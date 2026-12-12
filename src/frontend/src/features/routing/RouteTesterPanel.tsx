import { useRef, useState } from 'react';
import { sendRoutedTestRequest } from '../../shared/api';
import { emitTutorialAction } from '../../shared/tutorialBus';
import type { RouteProbeResult } from '../../shared/types';
import { shortInstanceId } from './RoutingCharts';

const DEFAULT_PATH = '/work?cpuMs=20&memMb=4&delayMs=10';
const MAX_LOG = 20;
const BURST_SIZE = 10;
const BURST_CONCURRENCY = 5;

export function RouteTesterPanel({ workloadName }: { workloadName: string | null }) {
  const [path, setPath] = useState(DEFAULT_PATH);
  const [log, setLog] = useState<RouteProbeResult[]>([]);
  const [busy, setBusy] = useState(false);
  const mounted = useRef(true);

  const push = (results: RouteProbeResult[]) => {
    if (!mounted.current) return;
    setLog((prev) => [...results.slice().reverse(), ...prev].slice(0, MAX_LOG));
  };

  const run = async (count: number) => {
    if (!workloadName || busy) return;
    setBusy(true);
    try {
      for (let sent = 0; sent < count; sent += BURST_CONCURRENCY) {
        const batch = Math.min(BURST_CONCURRENCY, count - sent);
        const results = await Promise.all(
          Array.from({ length: batch }, () => sendRoutedTestRequest(workloadName, path)),
        );
        push(results);
      }
      emitTutorialAction('routing-burst-sent');
    } finally {
      if (mounted.current) setBusy(false);
    }
  };

  return (
    <section className="panel tester">
      <div className="panel-head">
        <div>
          <h2>Test request inspector</h2>
          <p className="muted small">Sends GET requests through the reverse proxy and shows the routing headers.</p>
        </div>
        <div className="head-actions">
          <button type="button" className="btn primary" disabled={!workloadName || busy} onClick={() => void run(1)}>
            Send 1 Request
          </button>
          <button type="button" className="btn" data-tour="routing-burst" disabled={!workloadName || busy} onClick={() => void run(BURST_SIZE)}>
            Send Burst ({BURST_SIZE}×)
          </button>
          <button type="button" className="btn" disabled={log.length === 0} onClick={() => setLog([])}>Clear</button>
        </div>
      </div>
      <label className="field tester-path">
        <span>Path</span>
        <input type="text" value={path} spellCheck={false} onChange={(e) => setPath(e.target.value)} />
      </label>
      {log.length === 0 ? (
        <p className="muted empty">No requests sent yet.</p>
      ) : (
        <div className="probe-log" role="log" aria-label="Routed request log">
          <div className="probe-row probe-head">
            <span>Status</span><span>Node</span><span>Instance</span><span>Strategy</span>
            <span>Upstream</span><span>Retries</span><span>Total</span>
          </div>
          {log.map((r) => (
            <div key={r.id} className="probe-row" title={r.error ?? undefined}>
              <span><span className={`badge ${r.status >= 200 && r.status < 400 ? 'ok' : 'no'}`}>
                {r.status === 0 ? 'ERR' : r.status}
              </span></span>
              <span className="num">{r.targetNode ?? '—'}</span>
              <span className="num">{r.instanceId ? `inst-${shortInstanceId(r.instanceId)}` : '—'}</span>
              <span>{r.strategy ?? '—'}</span>
              <span className="num">{r.upstreamMs ? `${r.upstreamMs} ms` : '—'}</span>
              <span className={`num ${r.retries && r.retries > 0 ? 'retry-hot' : ''}`}>{r.retries ?? '—'}</span>
              <span className="num">{r.clientMs.toFixed(1)} ms</span>
            </div>
          ))}
        </div>
      )}
    </section>
  );
}
