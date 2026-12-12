import { useEffect, useMemo, useRef, useState } from 'react';

export const TOUR_STORAGE_KEY = 'orbit.tour.seen.v1';

export function hasSeenTour(): boolean {
  try {
    return window.localStorage.getItem(TOUR_STORAGE_KEY) === '1';
  } catch {
    return false;
  }
}

export function markTourSeen(): void {
  try {
    window.localStorage.setItem(TOUR_STORAGE_KEY, '1');
  } catch {
    // Storage unavailable (private mode, blocked) — the tour simply replays next load.
  }
}

export interface GuidedTourProps {
  open: boolean;
  visibleTabs: string[];
  onSelectTab: (tabKey: string) => void;
  onClose: () => void;
}

interface MissionControl {
  id: string;
  button: string;
  detail: string;
}

interface Mission {
  tabKey: string;
  tag: string;
  title: string;
  goal: string;
  controls: MissionControl[];
  candidatePath?: string;
  terminalHint?: { commands: string[]; note: string };
}

const ALL_STEPS: Mission[] = [
  {
    tabKey: 'infrastructure',
    tag: 'Infrastructure',
    title: 'Mission 1: Inspect & Tune Virtual Servers',
    goal: "Understand how ORBIT monitors isolated virtual workers over raw TCP (:7100) without cloning your laptop's Task Manager.",
    controls: [
      {
        id: 'node-card',
        button: 'Click any Node Card',
        detail: 'Opens the live inspector drawer with real-time CPU, RAM, and TCP RTT charts.',
      },
      {
        id: 'capabilities',
        button: 'Real / SIM toggle & + Quick-Add',
        detail: "Edit a server's capabilities live (saved to SQLite and broadcast over SignalR).",
      },
      {
        id: 'audio',
        button: 'Topbar Sound / Theme / Volume',
        detail: 'Controls global Undertale-style adaptive music across every tab.',
      },
    ],
  },
  {
    tabKey: 'workloads',
    tag: 'Workloads',
    title: 'Mission 2: Profile the Candidate Repo & Spot Weaknesses',
    goal: 'Analyze the built-in Candidate Repository to find which internal assets and dependencies bottleneck scaling, then deploy it.',
    candidatePath: 'samples/orbit-showcase-app',
    controls: [
      {
        id: 'load-candidate',
        button: 'Local Folder → Load Tutorial Candidate',
        detail: 'Scans real files in samples/orbit-showcase-app (showroom_hero.glb, Three.js, ONNX, FastAPI) without stressing your PC.',
      },
      {
        id: 'factors',
        button: 'Optimization Factors',
        detail: 'Shows ranked weaknesses inside the project with exact % impact and concrete pipeline fixes.',
      },
      {
        id: 'simulate',
        button: 'Compress 3D / Quantize Model',
        detail: 'Overlays Before-vs-After P95 latency curves on the Escalation Chart to prove how much a pipeline fix saves.',
      },
      {
        id: 'register-deploy',
        button: 'Register Workload → Deploy → Trace',
        detail: 'Registers the profiled spec, places it on the best node (try Predictive (ML) or ResourceAware), and reveals the full scoring breakdown.',
      },
    ],
  },
  {
    tabKey: 'routing',
    tag: 'Routing',
    title: 'Mission 3: Switch Live L7 Routing & Test Failover',
    goal: "Route real HTTP traffic through ORBIT's L7 reverse proxy and see how policies react under load.",
    controls: [
      {
        id: 'strategy',
        button: 'Workload & Strategy Selector',
        detail: 'Switch live between RoundRobin, LeastConnections, and InfrastructureAware (EWMA) without redeploying.',
      },
      {
        id: 'send',
        button: 'Send 1 Request / Send Burst (10×)',
        detail: 'Fires real requests through /route and logs X-Orbit-Target-Node, Upstream-Ms, and Retries headers.',
      },
      {
        id: 'instances',
        button: 'Instances Table',
        detail: 'Monitors active 3s /health probes and Closed / Open / HalfOpen circuit breakers.',
      },
    ],
  },
  {
    tabKey: 'loadout',
    tag: 'LOADOUT',
    title: 'Mission 4: Benchmark A/B Runs & Export ML Data',
    goal: 'Run controlled HTTP experiments to compare routing strategies quantitatively and feed Stage 6 ML training.',
    controls: [
      {
        id: 'experiment',
        button: 'Presets & Start Experiment',
        detail: 'Launches paced traffic with ramp-up and optional mid-run fault injection while streaming 1 Hz progress.',
      },
      {
        id: 'compare',
        button: 'Checkbox Select (2+ runs)',
        detail: 'Unlocks side-by-side latency/balance ECharts and a baseline delta comparison table.',
      },
      {
        id: 'csv',
        button: 'CSV',
        detail: 'Exports labeled request samples with node telemetry and load features for ML retraining.',
      },
    ],
  },
  {
    tabKey: 'digitalTwin',
    tag: '3D Twin',
    title: 'Mission 5: Expand the 3D Space, Link Servers & Use Terminal',
    goal: 'Visualize live hardware load, expand the arena, wire East-West peer links, and drive the cluster interactively.',
    controls: [
      {
        id: 'preview-node',
        button: '+ Preview Node / - Remove Preview',
        detail: 'Configure custom virtual hardware (General, GPU, High-Mem) and watch the 3D arena expand or shrink.',
      },
      {
        id: 'link',
        button: 'Link Servers',
        detail: 'Click any two servers to connect or disconnect an amber East-West peer cable.',
      },
      {
        id: 'data-flow',
        button: 'Data Flow: Active & What-If',
        detail: 'Streams live traffic packets across cables (including peer links) or previews dry-run placement glow without deploying.',
      },
      {
        id: 'hover',
        button: 'Hover Server / Cable & Click',
        detail: 'Reveals silhouette highlight, connected cable counts, live RTT/RPS, and an inspector (click × to close).',
      },
    ],
    terminalHint: {
      commands: ['nodes', 'link worker-a worker-b'],
      note: 'Press ` (or click Terminal) to open Orbit Terminal. Try those two commands, then type help anytime to see every available command.',
    },
  },
  {
    tabKey: 'mlops',
    tag: 'MLOps',
    title: 'Mission 6: Inspect MLflow Attribution & Ask the AI Advisor',
    goal: 'See which project and infrastructure factors drive latency in MLflow, and get tailored optimization advice.',
    controls: [
      {
        id: 'models',
        button: 'Model Comparison & Retrain',
        detail: 'Compares BaselineMean, Ridge, RandomForest, and GradientBoosting (logged in MLflow); Retrain updates on your live LOADOUT runs.',
      },
      {
        id: 'advisor',
        button: 'Project Context & Quick Prompts',
        detail: 'Attach a project profile and ask why scaling cliffs happen or how to cut P95 without buying more servers.',
      },
      {
        id: 'what-if',
        button: 'Simulate What-If (in chat)',
        detail: "Runs an inline Before-vs-After escalation check right inside the Advisor's recommendation card.",
      },
    ],
  },
];

async function copyText(text: string): Promise<boolean> {
  try {
    if (navigator.clipboard?.writeText) {
      await navigator.clipboard.writeText(text);
      return true;
    }
  } catch {
    // Fall through to the legacy path.
  }
  try {
    const area = document.createElement('textarea');
    area.value = text;
    area.setAttribute('readonly', '');
    area.style.position = 'fixed';
    area.style.opacity = '0';
    document.body.appendChild(area);
    area.select();
    const ok = document.execCommand('copy');
    document.body.removeChild(area);
    return ok;
  } catch {
    return false;
  }
}

export function GuidedTour({ open, visibleTabs, onSelectTab, onClose }: GuidedTourProps) {
  const steps = useMemo(() => {
    const filtered = ALL_STEPS.filter((s) => visibleTabs.includes(s.tabKey));
    return filtered.length > 0 ? filtered : ALL_STEPS;
  }, [visibleTabs]);

  const [stepIndex, setStepIndex] = useState(0);
  const [minimized, setMinimized] = useState(false);
  const [checked, setChecked] = useState<Record<string, boolean>>({});
  const [copied, setCopied] = useState<string | null>(null);

  // Keep latest values in refs so effects only react to the `open` transition.
  const stepsRef = useRef(steps);
  const selectRef = useRef(onSelectTab);
  const closeRef = useRef(onClose);
  stepsRef.current = steps;
  selectRef.current = onSelectTab;
  closeRef.current = onClose;

  // On open (false -> true): reset to the first mission, expanded, and show its tab.
  useEffect(() => {
    if (!open) return;
    setStepIndex(0);
    setMinimized(false);
    const first = stepsRef.current[0];
    if (first) selectRef.current(first.tabKey);
  }, [open]);

  const finish = () => {
    markTourSeen();
    closeRef.current();
  };

  // Escape closes the tutorial (and marks it seen).
  useEffect(() => {
    if (!open) return;
    const onKey = (e: KeyboardEvent) => {
      if (e.key === 'Escape') {
        markTourSeen();
        closeRef.current();
      }
    };
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, [open]);

  // The "Copied!" confirmation clears itself.
  useEffect(() => {
    if (copied === null) return undefined;
    const timer = window.setTimeout(() => setCopied(null), 1500);
    return () => window.clearTimeout(timer);
  }, [copied]);

  if (!open) return null;

  const lastIndex = steps.length - 1;
  const safeIndex = Math.min(stepIndex, lastIndex);
  const step = steps[safeIndex];
  const isLast = safeIndex === lastIndex;

  const goTo = (next: number) => {
    const clamped = Math.max(0, Math.min(lastIndex, next));
    setStepIndex(clamped);
    onSelectTab(steps[clamped].tabKey);
  };

  const pad = (n: number) => String(n).padStart(2, '0');
  const checkKey = (controlId: string) => `${step.tabKey}:${controlId}`;
  const triedCount = step.controls.filter((c) => checked[checkKey(c.id)]).length;

  const copy = async (text: string) => {
    if (await copyText(text)) setCopied(text);
  };

  if (minimized) {
    return (
      <div className="tour-card is-minimized" role="dialog" aria-label="ORBIT tutorial (minimized)">
        <span className="tour-min-label">
          {`Mission ${pad(safeIndex + 1)}/${pad(steps.length)} · ${step.tag}`}
        </span>
        <div className="tour-head-actions">
          <button type="button" className="tour-min-btn" onClick={() => setMinimized(false)}>
            Expand
          </button>
          <button type="button" className="tour-close" aria-label="Close tutorial" onClick={finish}>
            ×
          </button>
        </div>
      </div>
    );
  }

  return (
    <div className="tour-card" role="dialog" aria-label="ORBIT mission tutorial">
      <div className="tour-head">
        <span className="tour-step-num">{`${pad(safeIndex + 1)} / ${pad(steps.length)}`}</span>
        <span className="tour-tab-tag">{step.tag}</span>
        <span className="tour-progress">{`${triedCount}/${step.controls.length} tried`}</span>
        <div className="tour-head-actions">
          <button
            type="button"
            className="tour-min-btn"
            aria-label="Minimize tutorial"
            onClick={() => setMinimized(true)}
          >
            Minimize
          </button>
          <button type="button" className="tour-close" aria-label="Close tutorial" onClick={finish}>
            ×
          </button>
        </div>
      </div>

      <h3 className="tour-title">{step.title}</h3>
      <p className="tour-goal">{step.goal}</p>

      <ul className="tour-checklist" aria-label="Controls to try">
        {step.controls.map((control) => {
          const key = checkKey(control.id);
          const isChecked = checked[key] === true;
          return (
            <li key={control.id}>
              <label className={`tour-check-item${isChecked ? ' is-checked' : ''}`}>
                <input
                  type="checkbox"
                  checked={isChecked}
                  onChange={(e) => setChecked((prev) => ({ ...prev, [key]: e.target.checked }))}
                />
                <span className="tour-check-text">
                  <code className="tour-btn-name">{control.button}</code>
                  <span className="tour-check-detail">{control.detail}</span>
                </span>
              </label>
            </li>
          );
        })}
      </ul>

      {step.candidatePath && (
        <div className="tour-callout">
          <span className="tour-callout-label">Candidate repo</span>
          <div className="tour-cmd-row">
            <code>{step.candidatePath}</code>
            <button
              type="button"
              className="tour-min-btn"
              onClick={() => void copy(step.candidatePath as string)}
            >
              {copied === step.candidatePath ? 'Copied!' : 'Copy path'}
            </button>
          </div>
        </div>
      )}

      {step.terminalHint && (
        <div className="tour-callout">
          <span className="tour-callout-label">Terminal starter</span>
          <div className="tour-cmd-row">
            {step.terminalHint.commands.map((command) => (
              <button
                key={command}
                type="button"
                className="tour-cmd-chip"
                title="Click to copy"
                onClick={() => void copy(command)}
              >
                <code>{copied === command ? 'Copied!' : command}</code>
              </button>
            ))}
          </div>
          <p className="tour-callout-note">{step.terminalHint.note}</p>
        </div>
      )}

      <div className="tour-steps" role="group" aria-label="Tutorial progress">
        {steps.map((s, i) => (
          <button
            key={s.tabKey}
            type="button"
            className={`tour-seg${i === safeIndex ? ' is-current' : ''}${i < safeIndex ? ' is-done' : ''}`}
            aria-label={`Mission ${i + 1}: ${s.title}`}
            aria-current={i === safeIndex ? 'step' : undefined}
            onClick={() => goTo(i)}
          />
        ))}
      </div>

      <div className="tour-foot">
        <button type="button" className="tour-skip" onClick={finish}>
          Skip
        </button>
        <div className="tour-nav">
          <button type="button" className="btn" disabled={safeIndex === 0} onClick={() => goTo(safeIndex - 1)}>
            Back
          </button>
          {isLast ? (
            <button type="button" className="btn primary" onClick={finish}>
              Finish
            </button>
          ) : (
            <button type="button" className="btn primary" onClick={() => goTo(safeIndex + 1)}>
              Next
            </button>
          )}
        </div>
      </div>
    </div>
  );
}

export default GuidedTour;
