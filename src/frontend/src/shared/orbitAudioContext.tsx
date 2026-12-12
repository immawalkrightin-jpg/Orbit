/**
 * App-wide ORBIT audio: ONE OrbitAudioEngine for every tab.
 *
 * The engine module has no `three` imports, so importing it here keeps `three` code-split inside DigitalTwinPage.
 */
import {
  createContext, useCallback, useContext, useEffect, useMemo, useRef, useState,
  type ReactNode,
} from 'react';
import { OrbitAudioEngine } from '../features/twin3d/orbitAudioEngine';
import type { ExperimentProgressDto } from './types';
import type { useOrbitCluster } from './useOrbitCluster';

export type GlobalAudioMode = 'shallows' | 'simulation' | 'ai-chat';

export interface OrbitAudioController {
  enabled: boolean;
  userMuted: boolean;
  volume: number;
  override: GlobalAudioMode | 'auto';
  effectiveMode: GlobalAudioMode;
  toggleEnabled: () => Promise<void>;
  /** Call synchronously from a real user gesture (e.g. login submit): unmutes and starts audio. */
  armOnEntry: () => Promise<void>;
  setVolume: (v: number) => void;
  setOverride: (mode: GlobalAudioMode | 'auto') => string;
  setSimulationActive: (active: boolean) => void;
  setAiChatActive: (active: boolean) => void;
  playServerHover: (index: number) => void;
  playServerSelect: () => void;
  playCableHover: (connectedCount: number) => void;
  playCableSelect: () => void;
  playArenaResize: (direction: 'expand' | 'shrink') => void;
  playFlowToggle: (active: boolean) => void;
  playFaultAlert: () => void;
}

type OrbitCluster = ReturnType<typeof useOrbitCluster>;

const MODE_LABEL: Record<GlobalAudioMode, string> = {
  shallows: 'Shallows',
  simulation: 'Simulation',
  'ai-chat': 'AI Chat',
};

/** If progress frames stop arriving mid-run (dropped socket), the LOADOUT theme releases after this long. */
const LOADOUT_STALE_MS = 6000;

const AUTO_ARM_EVENTS = ['pointerdown', 'keydown', 'click'] as const;

const OrbitAudioContext = createContext<OrbitAudioController | null>(null);

export function OrbitAudioProvider({ cluster, autoArmEnabled = true, children }: {
  cluster: OrbitCluster;
  /** When false (intro/login screen), stray clicks and keys do not arm audio. */
  autoArmEnabled?: boolean;
  children: ReactNode;
}) {
  const engineRef = useRef<OrbitAudioEngine | null>(null);
  const [enabled, setEnabled] = useState(false);
  const [userMuted, setUserMuted] = useState(false);
  const [volume, setVolumeState] = useState(0.72);
  const [override, setOverrideState] = useState<GlobalAudioMode | 'auto'>('auto');
  const [simActive, setSimActive] = useState(false);
  const [aiChatActive, setAiChatActive] = useState(false);
  const [loadoutActive, setLoadoutActive] = useState(false);

  // Mirrors for the long-lived auto-arm listener, so it never needs re-attaching.
  const enabledRef = useRef(false);
  const mutedRef = useRef(false);
  const armingRef = useRef(false);
  const autoArmRef = useRef(autoArmEnabled);
  autoArmRef.current = autoArmEnabled;
  enabledRef.current = enabled;
  mutedRef.current = userMuted;

  const effectiveMode: GlobalAudioMode =
    override !== 'auto' ? override
      : aiChatActive ? 'ai-chat'
        : simActive || loadoutActive ? 'simulation'
          : 'shallows';

  // One engine per mount. Declared first so every effect below sees it.
  useEffect(() => {
    const engine = new OrbitAudioEngine();
    engineRef.current = engine;
    return () => {
      engine.dispose();
      if (engineRef.current === engine) engineRef.current = null;
    };
  }, []);

  useEffect(() => { engineRef.current?.setTheme(effectiveMode); }, [effectiveMode]);
  useEffect(() => { engineRef.current?.setVolume(volume); }, [volume]);

  // Any running LOADOUT experiment switches the whole app to the simulation theme.
  const { subscribeExperimentProgress } = cluster;
  useEffect(() => {
    let staleTimer: number | undefined;
    const onProgress = (progress: ExperimentProgressDto) => {
      window.clearTimeout(staleTimer);
      const running = progress.status === 'Running' || progress.status === 'Pending';
      setLoadoutActive(running);
      if (running) staleTimer = window.setTimeout(() => setLoadoutActive(false), LOADOUT_STALE_MS);
    };
    const unsubscribe: unknown = subscribeExperimentProgress(onProgress);
    return () => {
      window.clearTimeout(staleTimer);
      if (typeof unsubscribe === 'function') unsubscribe();
    };
  }, [subscribeExperimentProgress]);

  // Auto-arm: unlock Web Audio on the first real gesture anywhere, unless the user muted on purpose.
  useEffect(() => {
    const detach = () => AUTO_ARM_EVENTS.forEach((type) => window.removeEventListener(type, onGesture, true));
    function onGesture(event: Event) {
      if (enabledRef.current) { detach(); return; }
      if (!autoArmRef.current) return;
      if (mutedRef.current) return;
      // The sound controls own their own clicks; arming first would make "Sound: On" read as a mute click.
      if (event.target instanceof Element && event.target.closest('[data-audio-control]')) return;
      const engine = engineRef.current;
      if (!engine || armingRef.current) return;
      armingRef.current = true;
      // Called synchronously inside the gesture so the AudioContext may resume.
      void engine.setEnabled(true).then((ok) => {
        armingRef.current = false;
        if (ok && !mutedRef.current) {
          setEnabled(true);
          detach();
        } else if (ok) {
          void engine.setEnabled(false);
        }
      });
    }
    AUTO_ARM_EVENTS.forEach((type) => window.addEventListener(type, onGesture, true));
    return detach;
  }, []);

  const toggleEnabled = useCallback(async () => {
    const engine = engineRef.current;
    if (!engine) return;
    if (engine.isEnabled()) {
      mutedRef.current = true;
      setUserMuted(true);
      setEnabled(false);
      await engine.setEnabled(false);
      return;
    }
    mutedRef.current = false;
    setUserMuted(false);
    setEnabled(await engine.setEnabled(true));
  }, []);

  const armOnEntry = useCallback(async () => {
    mutedRef.current = false;
    setUserMuted(false);
    // setEnabled is invoked synchronously here so it stays inside the caller's user gesture.
    const ok = await engineRef.current?.setEnabled(true);
    setEnabled(Boolean(ok));
  }, []);

  const setVolume = useCallback((v: number) => {
    setVolumeState(Math.min(1, Math.max(0, v)));
  }, []);

  const setOverride = useCallback((mode: GlobalAudioMode | 'auto') => {
    setOverrideState(mode);
    return mode === 'auto' ? 'Theme: Auto' : `Theme: ${MODE_LABEL[mode]}`;
  }, []);

  const controller = useMemo<OrbitAudioController>(() => ({
    enabled,
    userMuted,
    volume,
    override,
    effectiveMode,
    toggleEnabled,
    armOnEntry,
    setVolume,
    setOverride,
    setSimulationActive: setSimActive,
    setAiChatActive,
    playServerHover: (index) => engineRef.current?.playServerHover(index),
    playServerSelect: () => engineRef.current?.playServerSelect(),
    playCableHover: (count) => engineRef.current?.playCableHover(count),
    playCableSelect: () => engineRef.current?.playCableSelect(),
    playArenaResize: (direction) => engineRef.current?.playArenaResize(direction),
    playFlowToggle: (active) => engineRef.current?.playFlowToggle(active),
    playFaultAlert: () => engineRef.current?.playFaultAlert(),
  }), [enabled, userMuted, volume, override, effectiveMode, toggleEnabled, armOnEntry, setVolume, setOverride]);

  return <OrbitAudioContext.Provider value={controller}>{children}</OrbitAudioContext.Provider>;
}

export function useOrbitAudio(): OrbitAudioController {
  const controller = useContext(OrbitAudioContext);
  if (!controller) throw new Error('useOrbitAudio must be used inside <OrbitAudioProvider>.');
  return controller;
}
