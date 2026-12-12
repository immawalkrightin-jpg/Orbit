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

interface TourStep {
  tabKey: string;
  tag: string;
  title: string;
  body: string;
}

const ALL_STEPS: TourStep[] = [
  {
    tabKey: 'infrastructure',
    tag: 'Infrastructure',
    title: 'Infrastructure & Virtual Nodes',
    body: 'Workers connect over raw TCP (:7100) with isolated per-node virtual telemetry rather than mirroring host Task Manager. Click any node to inspect live charts and edit capabilities.',
  },
  {
    tabKey: 'workloads',
    tag: 'Workloads',
    title: 'Project Profiler & Scaling Escalation',
    body: 'Analyze a GitHub repo, local folder, or preset to calculate its computational profile and ranked optimization factors, then simulate scaling cliffs and pipeline fixes without stressing your laptop.',
  },
  {
    tabKey: 'routing',
    tag: 'Routing',
    title: 'L7 Reverse Proxy & Circuit Breakers',
    body: 'Switch routing policies (RoundRobin, LeastConnections, InfrastructureAware EWMA), watch active /health probes and circuit states, and inspect live X-Orbit-* proxy headers.',
  },
  {
    tabKey: 'loadout',
    tag: 'LOADOUT',
    title: 'LOADOUT A/B Benchmarking',
    body: 'Run paced HTTP load experiments with optional mid-run fault injection, compare P50/P95/P99 latency deltas side by side, and export ML-ready CSV datasets.',
  },
  {
    tabKey: 'digitalTwin',
    tag: '3D Twin',
    title: '3D Digital Twin & Orbit Terminal',
    body: 'Inspect the expanding 3D topology, configure custom Preview Nodes, link servers with East-West peer cables, run Data Flow or What-If checks, and press ` to open the Orbit Terminal.',
  },
  {
    tabKey: 'mlops',
    tag: 'MLOps',
    title: 'MLOps Attribution & AI Advisor',
    body: 'Inspect MLflow-tracked latency models and feature importances, then chat with the AI Optimization Advisor (with automatic analytical fallback) to pinpoint project pipeline and infrastructure fixes.',
  },
];

export function GuidedTour({ open, visibleTabs, onSelectTab, onClose }: GuidedTourProps) {
  const steps = useMemo(() => {
    const filtered = ALL_STEPS.filter((s) => visibleTabs.includes(s.tabKey));
    return filtered.length > 0 ? filtered : ALL_STEPS;
  }, [visibleTabs]);

  const [stepIndex, setStepIndex] = useState(0);

  // Keep latest values in refs so effects only react to the `open` transition.
  const stepsRef = useRef(steps);
  const selectRef = useRef(onSelectTab);
  const closeRef = useRef(onClose);
  stepsRef.current = steps;
  selectRef.current = onSelectTab;
  closeRef.current = onClose;

  // On open (false -> true): reset to the first step and show its tab.
  useEffect(() => {
    if (!open) return;
    setStepIndex(0);
    const first = stepsRef.current[0];
    if (first) selectRef.current(first.tabKey);
  }, [open]);

  const finish = () => {
    markTourSeen();
    closeRef.current();
  };

  // Escape closes the tour (and marks it seen).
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

  return (
    <div className="tour-card" role="dialog" aria-label="ORBIT walkthrough">
      <div className="tour-head">
        <span className="tour-step-num">{`${pad(safeIndex + 1)} / ${pad(steps.length)}`}</span>
        <span className="tour-tab-tag">{step.tag}</span>
        <button type="button" className="tour-close" aria-label="Close walkthrough" onClick={finish}>
          ×
        </button>
      </div>

      <h3 className="tour-title">{step.title}</h3>
      <p className="tour-body">{step.body}</p>

      <div className="tour-steps" role="group" aria-label="Walkthrough progress">
        {steps.map((s, i) => (
          <button
            key={s.tabKey}
            type="button"
            className={`tour-seg${i === safeIndex ? ' is-current' : ''}${i < safeIndex ? ' is-done' : ''}`}
            aria-label={`Step ${i + 1}: ${s.title}`}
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
