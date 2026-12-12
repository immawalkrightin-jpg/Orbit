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
  for (const listener of Array.from(listeners)) {
    try {
      listener(action);
    } catch {
    }
  }
}

export function subscribeTutorialAction(listener: TutorialActionListener): () => void {
  listeners.add(listener);
  return () => {
    listeners.delete(listener);
  };
}
