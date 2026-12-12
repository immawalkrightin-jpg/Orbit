import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { deleteExperiment, deleteWorkload, fetchExperiments, fetchWorkloads } from './api';
import { useOrbitAudio } from './orbitAudioContext';
import { subscribeTutorialAction, type TutorialActionId } from './tutorialBus';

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
  /** The tutorial bus action that auto-checks this row. */
  id: TutorialActionId;
  /** `data-tour` attribute of the element to spotlight, or null when there is nothing to point at. */
  target: string | null;
  button: string;
  detail: string;
}

interface Mission {
  tabKey: string;
  tag: string;
  title: string;
  goal: string;
  controls: MissionControl[];
  helper?: 'reset' | 'teardown';
  candidatePath?: string;
  terminalHint?: { commands: string[]; note: string };
}

const ALL_STEPS: Mission[] = [
  {
    tabKey: 'workloads',
    tag: 'Workloads',
    title: 'Mission 1: Clean Start & Profile Candidate Repo',
    goal: 'Start from a clean slate, scan the built-in Candidate Repository (samples/orbit-showcase-app), discover its #1 scaling bottleneck, and register it.',
    helper: 'reset',
    candidatePath: 'samples/orbit-showcase-app',
    controls: [
      {
        id: 'clean-slate-ready',
        target: null,
        button: 'Clean Workspace',
        detail: 'Starts the pipeline with 0 leftover workloads or experiments (auto-checks if already clean, or click Reset Sandbox below).',
      },
      {
        id: 'profiler-local-tab',
        target: 'profiler-local-tab',
        button: 'Local Folder',
        detail: 'Switches the Project Profiler to scan real files on disk safely without running heavy code locally.',
      },
      {
        // The bus emits 'profiler-candidate-analyzed' once the scan succeeds; the spotlight targets the load button.
        id: 'profiler-candidate-analyzed',
        target: 'profiler-load-candidate',
        button: 'Load Tutorial Candidate',
        detail: 'Scans samples/orbit-showcase-app (showroom_hero.glb, Three.js, ONNX, FastAPI) and ranks Optimization Factors.',
      },
      {
        id: 'profiler-whatif-3d',
        target: 'profiler-whatif-3d',
        button: 'Compress 3D',
        detail: 'Simulates Draco/KTX2 3D compression (-65% payload / -45% GPU) and overlays the green optimized P95 curve.',
      },
      {
        id: 'profiler-registered',
        target: 'profiler-register',
        button: 'Register Workload in ORBIT',
        detail: 'Persists the calculated CPU, RAM, and GPU capability spec into SQLite.',
      },
    ],
  },
  {
    tabKey: 'digitalTwin',
    tag: '3D Twin',
    title: 'Mission 2: Expand 3D Servers, Link Cables & Terminal',
    goal: 'Add custom virtual hardware to watch the 3D arena expand, wire an East-West peer cable, stream traffic packets, and try Orbit Terminal.',
    controls: [
      {
        id: 'twin-preview-added',
        target: 'twin-add-preview',
        button: '+ Preview Node',
        detail: 'Opens the server configurator to add a custom General, GPU, or High-Mem preview node and expand the arena.',
      },
      {
        id: 'twin-peer-linked',
        target: 'twin-link-servers',
        button: 'Link Servers',
        detail: 'Enters Link Mode — click any two servers in the 3D scene to connect an amber East-West peer cable.',
      },
      {
        id: 'twin-data-flow-on',
        target: 'twin-data-flow',
        button: 'Data Flow: Active',
        detail: 'Streams glowing traffic packets across cables (and crossfades global audio into the Simulation theme).',
      },
      {
        id: 'twin-terminal-command',
        target: 'twin-terminal-btn',
        button: 'Terminal (~)',
        detail: 'Open Orbit Terminal and execute a command like nodes (type help to explore all commands).',
      },
    ],
    terminalHint: {
      commands: ['nodes', 'link worker-a worker-b'],
      note: 'Press ` (or click Terminal) to open Orbit Terminal. Run one of those starter commands, then type help anytime to see every command.',
    },
  },
  {
    tabKey: 'workloads',
    tag: 'Workloads',
    title: 'Mission 3: Deploy & Inspect Decision Trace',
    goal: 'Schedule your candidate workload onto the best-fitting server and verify why the scheduler picked it.',
    controls: [
      {
        id: 'workload-deployed',
        target: 'workload-deploy',
        button: 'Deploy',
        detail: 'Evaluates HardConstraintFilter + scoring strategy (try ResourceAware or Predictive), acquires an atomic SQLite lease, and launches over TCP :7100.',
      },
      {
        id: 'workload-trace-viewed',
        target: 'workload-trace',
        button: 'Trace',
        detail: 'Shows per-node eligibility, rejection reasons, and exact score breakdown for the placement.',
      },
    ],
  },
  {
    tabKey: 'routing',
    tag: 'Routing',
    title: 'Mission 4: Switch L7 Routing & Send Live Traffic',
    goal: 'Hot-swap the reverse-proxy routing strategy and inspect real X-Orbit-* response headers.',
    controls: [
      {
        id: 'routing-policy-changed',
        target: 'routing-strategy',
        button: 'Routing strategy',
        detail: 'Switches live between RoundRobin, LeastConnections, and InfrastructureAware (EWMA) with zero redeploy.',
      },
      {
        id: 'routing-burst-sent',
        target: 'routing-burst',
        button: 'Send Burst (10×)',
        detail: 'Fires proxied HTTP traffic through /route and logs target node, upstream ms, retries, and circuit state.',
      },
    ],
  },
  {
    tabKey: 'loadout',
    tag: 'LOADOUT',
    title: 'Mission 5: Benchmark with LOADOUT',
    goal: 'Run a controlled HTTP load experiment to record labeled latency samples for Stage 6 ML.',
    controls: [
      {
        id: 'loadout-preset-selected',
        target: 'loadout-preset',
        button: 'Pick a Preset',
        detail: 'Fills target RPS, concurrency, duration, and ramp-up settings for a structured benchmark.',
      },
      {
        id: 'loadout-started',
        target: 'loadout-start',
        button: 'Start experiment',
        detail: 'Launches paced traffic, streams 1 Hz progress, and persists ML-ready samples to SQLite.',
      },
    ],
  },
  {
    tabKey: 'mlops',
    tag: 'MLOps',
    title: 'Mission 6: MLOps Attribution & AI Advisor',
    goal: 'Review MLflow model benchmarks & feature importances, ask the AI Advisor about your bottleneck, and simulate the fix inline.',
    controls: [
      {
        id: 'mlops-advisor-replied',
        target: 'mlops-prompt-3d',
        button: 'Ask AI Advisor',
        detail: 'Notice the Undertale theme crossfade to AI Chat! Click the 3D quick prompt (or type a question) for Project + Infrastructure fixes.',
      },
      {
        id: 'mlops-whatif-simulated',
        target: 'mlops-whatif',
        button: 'Simulate What-If',
        detail: 'Runs an inline Before-vs-After escalation check directly inside the Advisor recommendation card.',
      },
    ],
  },
  {
    tabKey: 'workloads',
    tag: 'Workloads',
    title: 'Mission 7: Clean Teardown & Fresh Start',
    goal: 'Tear down all tutorial preview servers, workloads, and experiments so ORBIT returns to a spotless empty workspace.',
    helper: 'teardown',
    controls: [
      {
        id: 'twin-previews-cleared',
        target: null,
        button: 'Clear 3D Previews & Links',
        detail: 'Removes preview servers and peer cables so the 3D arena shrinks back to your real cluster.',
      },
      {
        id: 'sandbox-cleaned',
        target: 'workload-delete',
        button: 'Delete Tutorial Workloads',
        detail: 'Stops running instances, releases leases, and deletes tutorial workloads & experiments (click Delete or use Clean Up Everything below).',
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

const findTarget = (target: string) => document.querySelector<HTMLElement>(`[data-tour="${target}"]`);

interface SpotRect { top: number; left: number; width: number; height: number }

/** Non-blocking highlight ring around the live element of the next unchecked action. */
function TutorialSpotlight({ target, label }: { target: string; label: string }) {
  const [rect, setRect] = useState<SpotRect | null>(null);

  useEffect(() => {
    let scrolled = false;
    const measure = () => {
      const el = findTarget(target);
      if (!el) {
        setRect((prev) => (prev === null ? prev : null));
        return;
      }
      const box = el.getBoundingClientRect();
      if (box.width <= 0 || box.height <= 0) {
        setRect((prev) => (prev === null ? prev : null));
        return;
      }
      if (!scrolled) {
        scrolled = true;
        if (box.top < 0 || box.bottom > window.innerHeight) {
          el.scrollIntoView({ block: 'center', behavior: 'smooth' });
        }
      }
      const next = { top: box.top, left: box.left, width: box.width, height: box.height };
      setRect((prev) => (
        prev && prev.top === next.top && prev.left === next.left
          && prev.width === next.width && prev.height === next.height ? prev : next
      ));
    };

    measure();
    const timer = window.setInterval(measure, 220);
    window.addEventListener('scroll', measure, true);
    window.addEventListener('resize', measure);
    return () => {
      window.clearInterval(timer);
      window.removeEventListener('scroll', measure, true);
      window.removeEventListener('resize', measure);
      setRect(null);
    };
  }, [target]);

  if (!rect) return null;
  return (
    <div
      className={`tour-spotlight${rect.top < 36 ? ' is-below' : ''}`}
      style={{ top: rect.top - 5, left: rect.left - 5, width: rect.width + 10, height: rect.height + 10 }}
      aria-hidden="true"
    >
      <span className="tour-spotlight-tag">{`NEXT: ${label}`}</span>
    </div>
  );
}

export function GuidedTour({ open, visibleTabs, onSelectTab, onClose }: GuidedTourProps) {
  const steps = useMemo(() => {
    const filtered = ALL_STEPS.filter((s) => visibleTabs.includes(s.tabKey));
    return filtered.length > 0 ? filtered : ALL_STEPS;
  }, [visibleTabs]);

  const audio = useOrbitAudio();
  const [stepIndex, setStepIndex] = useState(0);
  const [minimized, setMinimized] = useState(false);
  const [completed, setCompleted] = useState<ReadonlySet<TutorialActionId>>(() => new Set());
  const [copied, setCopied] = useState<string | null>(null);
  const [existingCount, setExistingCount] = useState<number | null>(null);
  const [cleaning, setCleaning] = useState(false);
  const [cleanStatus, setCleanStatus] = useState<{ ok: boolean; text: string } | null>(null);

  // Keep latest values in refs so effects only react to the `open` transition.
  const stepsRef = useRef(steps);
  const selectRef = useRef(onSelectTab);
  const closeRef = useRef(onClose);
  const audioRef = useRef(audio);
  const stepIndexRef = useRef(stepIndex);
  stepIndexRef.current = stepIndex;
  const completedRef = useRef<ReadonlySet<TutorialActionId>>(completed);
  stepsRef.current = steps;
  selectRef.current = onSelectTab;
  closeRef.current = onClose;
  audioRef.current = audio;

  const markDone = useCallback((action: TutorialActionId) => {
    const current = completedRef.current;
    if (current.has(action)) return;
    const next = new Set(current);
    next.add(action);
    completedRef.current = next;
    setCompleted(next);
    try {
      audioRef.current.playServerHover(current.size % 5);
    } catch {
      // A failing chime must never break the tutorial.
    }
  }, []);

  // On open (false -> true): reset to the first mission, clear progress, and check for an empty slate.
  useEffect(() => {
    if (!open) return undefined;
    let cancelled = false;
    setStepIndex(0);
    setMinimized(false);
    completedRef.current = new Set();
    setCompleted(completedRef.current);
    setExistingCount(null);
    setCleanStatus(null);
    const first = stepsRef.current[0];
    if (first) selectRef.current(first.tabKey);

    void Promise.allSettled([fetchWorkloads(), fetchExperiments()]).then((results) => {
      if (cancelled) return;
      const [workloads, experiments] = results;
      if (workloads.status === 'rejected' && experiments.status === 'rejected') return;
      const count = (workloads.status === 'fulfilled' ? workloads.value.length : 0)
        + (experiments.status === 'fulfilled' ? experiments.value.length : 0);
      setExistingCount(count);
      if (count === 0) markDone('clean-slate-ready');
    });
    return () => { cancelled = true; };
  }, [open, markDone]);

  // Real actions from the app auto-check rows.
  useEffect(() => {
    if (!open) return undefined;
    return subscribeTutorialAction(markDone);
  }, [open, markDone]);

  const finish = () => {
    markTourSeen();
    closeRef.current();
  };

  const finishAndGoHome = () => {
    markTourSeen();
    selectRef.current('infrastructure');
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

  const runFullCleanup = async (markTeardown: boolean) => {
    if (cleaning) return;
    setCleaning(true);
    setCleanStatus(null);
    let failures = 0;
    try {
      window.dispatchEvent(new Event('orbit:tutorial-clear-previews'));

      const experiments = await fetchExperiments();
      const expResults = await Promise.allSettled(experiments.map((e) => deleteExperiment(e.experimentId)));
      failures += expResults.filter((r) => r.status === 'rejected').length;

      const workloads = await fetchWorkloads();
      const wlResults = await Promise.allSettled(workloads.map((w) => deleteWorkload(w.workloadId)));
      failures += wlResults.filter((r) => r.status === 'rejected').length;

      if (failures > 0) {
        setCleanStatus({ ok: false, text: `${failures} item(s) could not be deleted — try again.` });
      } else {
        setExistingCount(0);
        markDone('clean-slate-ready');
        if (markTeardown) {
          markDone('twin-previews-cleared');
          markDone('sandbox-cleaned');
        }
        setCleanStatus({ ok: true, text: 'Workspace wiped clean — ready to start fresh!' });
        // Bounce the tab so the page behind the card reloads its now-empty lists.
        const tabKey = stepsRef.current[Math.min(stepIndexRef.current, stepsRef.current.length - 1)]?.tabKey;
        if (tabKey) {
          selectRef.current('infrastructure');
          window.setTimeout(() => selectRef.current(tabKey), 80);
        }
      }
    } catch (error) {
      setCleanStatus({ ok: false, text: error instanceof Error ? error.message : 'Cleanup failed.' });
    } finally {
      setCleaning(false);
    }
  };

  const lastIndex = steps.length - 1;
  const safeIndex = Math.min(stepIndex, lastIndex);
  const step = steps[safeIndex];

  const activeStep = step.controls.find((c) => !completed.has(c.id)) ?? null;
  const activeTarget = !minimized && activeStep?.target ? activeStep.target : null;

  if (!open) return null;

  const isLast = safeIndex === lastIndex;
  const doneCount = step.controls.filter((c) => completed.has(c.id)).length;
  const missionComplete = doneCount === step.controls.length;

  const goTo = (next: number) => {
    const clamped = Math.max(0, Math.min(lastIndex, next));
    setStepIndex(clamped);
    setCleanStatus(null);
    onSelectTab(steps[clamped].tabKey);
  };

  const pad = (n: number) => String(n).padStart(2, '0');

  const copy = async (text: string) => {
    if (await copyText(text)) setCopied(text);
  };

  // Rows are indicators of real actions; clicking one only points at its target, never fake-checks it.
  const focusTarget = (control: MissionControl) => {
    if (!control.target) return;
    const el = findTarget(control.target);
    if (!el) return;
    el.scrollIntoView({ block: 'center', behavior: 'smooth' });
    el.focus({ preventScroll: true });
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
    <>
      {activeTarget && activeStep && <TutorialSpotlight target={activeTarget} label={activeStep.button} />}
      <div className="tour-card" role="dialog" aria-label="ORBIT mission tutorial">
        <div className="tour-head">
          <span className="tour-step-num">{`${pad(safeIndex + 1)} / ${pad(steps.length)}`}</span>
          <span className="tour-tab-tag">{step.tag}</span>
          {missionComplete
            ? <span className="tour-done-pill">MISSION COMPLETE</span>
            : <span className="tour-progress">{`${doneCount}/${step.controls.length} done`}</span>}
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

        <ul className="tour-checklist" aria-label="Actions to complete">
          {step.controls.map((control) => {
            const isChecked = completed.has(control.id);
            const isActive = activeStep?.id === control.id;
            return (
              <li key={control.id}>
                <button
                  type="button"
                  className={`tour-check-item${isChecked ? ' is-checked' : ''}${isActive ? ' is-active-step' : ''}`}
                  aria-label={`${control.button}${isChecked ? ' (completed)' : ''}`}
                  title={control.target ? 'Click to locate this control' : undefined}
                  onClick={() => focusTarget(control)}
                >
                  <span className="tour-check-box" aria-hidden="true">{isChecked ? '✓' : ''}</span>
                  <span className="tour-check-text">
                    <code className="tour-btn-name">{control.button}</code>
                    <span className="tour-check-detail">{control.detail}</span>
                  </span>
                </button>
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

        {step.helper === 'reset' && existingCount !== null && existingCount > 0 && (
          <div className="tour-action-bar">
            <button type="button" className="btn danger" disabled={cleaning} onClick={() => void runFullCleanup(false)}>
              {cleaning ? 'Resetting…' : `Reset Sandbox to Empty (${existingCount} item(s))`}
            </button>
          </div>
        )}

        {step.helper === 'teardown' && (
          <div className="tour-action-bar">
            <button type="button" className="btn primary" disabled={cleaning} onClick={() => void runFullCleanup(true)}>
              {cleaning ? 'Cleaning…' : 'Clean Up Everything & Start Fresh'}
            </button>
          </div>
        )}

        {cleanStatus && (
          <p className={`tour-clean-status ${cleanStatus.ok ? 'good' : 'bad'}`} role="status">
            {cleanStatus.text}
          </p>
        )}

        <div className="tour-steps" role="group" aria-label="Tutorial progress">
          {steps.map((s, i) => (
            <button
              key={s.title}
              type="button"
              className={`tour-seg${i === safeIndex ? ' is-current' : ''}${i < safeIndex ? ' is-done' : ''}`}
              aria-label={s.title}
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
              <button
                type="button"
                className={`btn primary${missionComplete ? ' is-ready' : ''}`}
                onClick={finishAndGoHome}
              >
                Finish
              </button>
            ) : (
              <button
                type="button"
                className={`btn primary${missionComplete ? ' is-ready' : ''}`}
                onClick={() => goTo(safeIndex + 1)}
              >
                Next
              </button>
            )}
          </div>
        </div>
      </div>
    </>
  );
}

export default GuidedTour;
