/**
 * Tiny typed in-memory event bus: feature pages emit tutorial actions, the guided tour subscribes
 * to auto-check steps. Never throws — a broken listener must not break the emitting feature.
 */
export type TutorialActionId =
  | 'clean-slate-ready'
  | 'profiler-local-tab'
  | 'profiler-candidate-analyzed'
  | 'profiler-whatif-3d'
  | 'profiler-registered'
  | 'twin-preview-added'
  | 'twin-peer-linked'
  | 'twin-data-flow-on'
  | 'twin-terminal-command'
  | 'workload-deployed'
  | 'workload-trace-viewed'
  | 'routing-policy-changed'
  | 'routing-burst-sent'
  | 'loadout-preset-selected'
  | 'loadout-started'
  | 'mlops-advisor-replied'
  | 'mlops-whatif-simulated'
  | 'twin-previews-cleared'
  | 'sandbox-cleaned';

type TutorialActionListener = (action: TutorialActionId) => void;

const listeners = new Set<TutorialActionListener>();

export function emitTutorialAction(action: TutorialActionId): void {
  // Snapshot so listeners may unsubscribe while being notified.
  for (const listener of Array.from(listeners)) {
    try {
      listener(action);
    } catch {
      /* a failing listener never affects the emitter or other listeners */
    }
  }
}

export function subscribeTutorialAction(listener: TutorialActionListener): () => void {
  listeners.add(listener);
  return () => {
    listeners.delete(listener);
  };
}
