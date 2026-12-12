import { useCallback, useEffect, useRef, useState, type FormEvent } from 'react';
import { init, use, type ECharts } from 'echarts/core';
import { BarChart } from 'echarts/charts';
import { GridComponent, TooltipComponent } from 'echarts/components';
import { CanvasRenderer } from 'echarts/renderers';
import {
  analyzeProject, askMlopsAdvisor, fetchMlopsModels, fetchMlopsStatus, fetchProfilerPresets, retrainMlops,
  runEscalationSimulation,
} from '../../shared/api';
import { useOrbitAudio } from '../../shared/orbitAudioContext';
import { emitTutorialAction } from '../../shared/tutorialBus';
import type { OrbitCluster } from '../../shared/useOrbitCluster';
import type {
  AdvisorChatResponse, AdvisorOptimizationItemDto, ComputationalProfileDto, EscalationReportDto,
  MlFeatureImportanceDto, MlModelInfoDto, MlopsStatusDto, OptimizationSimulationKind, ProfilerPresetSummaryDto,
} from '../../shared/types';
import './mlops.css';

use([BarChart, GridComponent, TooltipComponent, CanvasRenderer]);

type ChartOption = Parameters<ECharts['setOption']>[0];
type SimKind = Exclude<OptimizationSimulationKind, 'none'>;
type EscalationTier = EscalationReportDto['tiers'][number];

const PRESET_3D = '3d-web-showcase';
const WHATIF_RPS = 200;
const WHATIF_TIERS = [25, 50, 100, 200, 400, 800];
const SIM_KINDS: readonly SimKind[] = ['compress-3d', 'quantize-model', 'optimize-media', 'add-gpu-node'];
const START_COMMAND = 'src/ml/.venv/Scripts/python.exe -m uvicorn app:app --app-dir src/ml --port 8100';

const QUICK_PROMPTS: { text: string; needs3d?: boolean }[] = [
  { text: 'Why does my 3D showcase hit a scaling cliff and how do I fix the assets?', needs3d: true },
  { text: 'Which node is predicted fastest right now and why?' },
  { text: 'Compare routing strategies on my cluster and LOADOUT runs' },
  { text: 'How do I cut P95 latency without buying more servers?' },
];

const message = (error: unknown) => (error instanceof Error ? error.message : String(error));
const isSimKind = (key: string | null): key is SimKind => key !== null && (SIM_KINDS as readonly string[]).includes(key);

const sourceLabel = (source: string) =>
  source === 'mlops-service' ? 'MLOps Service' : source === 'analytical-fallback' ? 'Analytical Fallback' : source;

const dataSourceLabel = (source: string | null) =>
  !source ? '—' : /sqlite|loadout/i.test(source) ? 'SQLite LOADOUT' : 'Synthetic Bootstrap';

const impactLabel = (percent: number) => `${percent > 0 ? '+' : ''}${Number(percent.toFixed(1))}%`;

const breakingPoint = (rps: number | null) => (rps === null ? 'none in tested range' : `${Math.round(rps)} RPS`);

const nearestTier = (report: EscalationReportDto): EscalationTier | null =>
  report.tiers.reduce<EscalationTier | null>(
    (best, tier) =>
      best === null || Math.abs(tier.targetRps - WHATIF_RPS) < Math.abs(best.targetRps - WHATIF_RPS) ? tier : best,
    null,
  );

// ---------------------------------------------------------------- chat model

type ChatTurn =
  | { id: number; role: 'user'; text: string }
  | { id: number; role: 'advisor'; reply: AdvisorChatResponse; profile: ComputationalProfileDto | null }
  | { id: number; role: 'error'; text: string };

interface WhatIfState {
  loading: boolean;
  error?: string;
  result?: { title: string; baseline: EscalationReportDto; optimized: EscalationReportDto };
}

interface Notice { tone: 'good' | 'bad' | 'warn'; text: string }

// ---------------------------------------------------------------- feature importance chart

function buildImportanceOption(items: MlFeatureImportanceDto[]): ChartOption {
  const sorted = [...items].sort((a, b) => b.importancePercent - a.importancePercent);
  return {
    animation: false,
    grid: { left: 8, right: 44, top: 8, bottom: 24, containLabel: true },
    tooltip: {
      trigger: 'axis',
      axisPointer: { type: 'shadow' },
      backgroundColor: '#1b1f24',
      borderColor: '#2e353d',
      textStyle: { color: '#d7dde3', fontSize: 12 },
      valueFormatter: (value: unknown) => `${value}%`,
    },
    xAxis: {
      type: 'value',
      axisLabel: { color: '#8a94a0', formatter: '{value}%' },
      axisLine: { lineStyle: { color: '#2e353d' } },
      splitLine: { lineStyle: { color: '#262c33' } },
    },
    yAxis: {
      type: 'category',
      inverse: true,
      data: sorted.map((item) => item.label || item.feature),
      axisLabel: { color: '#c4ccd4', fontSize: 11 },
      axisLine: { lineStyle: { color: '#2e353d' } },
      axisTick: { show: false },
    },
    series: [
      {
        type: 'bar',
        barMaxWidth: 16,
        data: sorted.map((item) => ({
          value: item.importancePercent,
          itemStyle: { color: item.category === 'project' ? '#2cb5a0' : '#4c9aff' },
        })),
        label: { show: true, position: 'right', color: '#c4ccd4', fontSize: 11, formatter: '{c}%' },
      },
    ],
  };
}

function FeatureImportanceChart({ items }: { items: MlFeatureImportanceDto[] }) {
  const host = useRef<HTMLDivElement>(null);
  const chart = useRef<ECharts | null>(null);

  useEffect(() => {
    const element = host.current;
    if (!element) return undefined;
    const instance = init(element, undefined, { renderer: 'canvas' });
    chart.current = instance;
    const observer = new ResizeObserver(() => instance.resize());
    observer.observe(element);
    return () => {
      observer.disconnect();
      instance.dispose();
      chart.current = null;
    };
  }, []);

  useEffect(() => {
    chart.current?.setOption(buildImportanceOption(items), true);
  }, [items]);

  return <div ref={host} className="ml-chart" role="img" aria-label="Feature importance by latency attribution" />;
}

// ---------------------------------------------------------------- what-if box

function WhatIfBox({ title, baseline, optimized }: NonNullable<WhatIfState['result']>) {
  const before = nearestTier(baseline);
  const after = nearestTier(optimized);
  const rps = before?.targetRps ?? WHATIF_RPS;

  const p95Before = before?.predictedP95Ms ?? null;
  const p95After = after?.predictedP95Ms ?? null;
  const p95Change = p95Before !== null && p95After !== null && p95Before > 0
    ? ((p95After - p95Before) / p95Before) * 100
    : null;
  const worse = p95Change !== null && p95Change > 0;

  const fmtMs = (value: number | null) => (value === null ? '—' : `${value.toFixed(1)} ms`);

  return (
    <div className="ml-whatif-box">
      <p className="ml-whatif-title">{`What-if · ${title}`}</p>
      <div className="ml-whatif-cols">
        <div className="ml-whatif-col">
          <span className="ml-whatif-label">{`Baseline · P95 @ ${rps} RPS`}</span>
          <span className="ml-whatif-value">{fmtMs(p95Before)}</span>
          <span className="ml-whatif-label">Breaking point</span>
          <span className="ml-whatif-value">{breakingPoint(baseline.breakingPointRps)}</span>
        </div>
        <div className="ml-whatif-col">
          <span className="ml-whatif-label">{`Optimized · P95 @ ${after?.targetRps ?? rps} RPS`}</span>
          <span className="ml-whatif-value">{fmtMs(p95After)}</span>
          <span className="ml-whatif-label">Breaking point</span>
          <span className="ml-whatif-value">{breakingPoint(optimized.breakingPointRps)}</span>
        </div>
      </div>
      <p className={`ml-whatif-delta${worse ? ' bad' : ''}`}>
        {p95Change === null
          ? optimized.summary
          : `P95 ${p95Change <= 0 ? 'down' : 'up'} ${Math.abs(p95Change).toFixed(1)}%`
            + ` · breaking point ${breakingPoint(baseline.breakingPointRps)} → ${breakingPoint(optimized.breakingPointRps)}`}
      </p>
    </div>
  );
}

// ---------------------------------------------------------------- advisor turn

interface AdvisorTurnProps {
  turnId: number;
  reply: AdvisorChatResponse;
  profile: ComputationalProfileDto | null;
  whatIfs: Record<string, WhatIfState>;
  onSimulate: (key: string, profile: ComputationalProfileDto, item: AdvisorOptimizationItemDto) => void;
}

function AdvisorTurn({ turnId, reply, profile, whatIfs, onSimulate }: AdvisorTurnProps) {
  const nodes = [...reply.nodePredictions].sort((a, b) => a.predictedLatencyMs - b.predictedLatencyMs);

  const sections: { title: string; prefix: string; items: AdvisorOptimizationItemDto[] }[] = [
    { title: 'Project Pipeline Fixes', prefix: 'project', items: reply.projectOptimizations },
    { title: 'Infrastructure Fixes', prefix: 'infra', items: reply.infraOptimizations },
  ];

  const results: { key: string; result: NonNullable<WhatIfState['result']> }[] = [];
  for (const section of sections) {
    section.items.forEach((_, index) => {
      const key = `${turnId}:${section.prefix}:${index}`;
      const state = whatIfs[key];
      if (state?.result) results.push({ key, result: state.result });
    });
  }

  return (
    <div className="ml-msg ml-msg-advisor">
      <div className="ml-msg-meta">
        {[sourceLabel(reply.source), reply.championModel, profile?.projectName].filter(Boolean).join(' · ')}
      </div>
      <p className="ml-msg-answer">{reply.answer}</p>
      {reply.predictedGainSummary && <p className="ml-gain">{reply.predictedGainSummary}</p>}

      {nodes.length > 0 && (
        <div className="ml-node-preds" aria-label="Predicted latency per node">
          {nodes.map((node, index) => (
            <span key={node.nodeId} className={index === 0 ? 'ml-node-best' : undefined}>
              {`${node.nodeId} · ${node.predictedLatencyMs.toFixed(1)} ms`}
            </span>
          ))}
        </div>
      )}

      <div className="ml-opt-grid">
        {sections.map((section) => (
          <div key={section.prefix} className="ml-opt-col">
            <h4 className="ml-opt-col-title">{section.title}</h4>
            {section.items.length === 0 && <p className="muted small">None identified.</p>}
            {section.items.map((item, index) => {
              const key = `${turnId}:${section.prefix}:${index}`;
              const state = whatIfs[key];
              const canSimulate = profile !== null && isSimKind(item.whatIfKey);
              return (
                <div key={key} className="ml-opt-item">
                  <div className="ml-opt-item-head">
                    <span className="ml-opt-title">{item.title}</span>
                    <span className="ml-opt-impact">{impactLabel(item.impactPercent)}</span>
                  </div>
                  <p className="ml-opt-action">{item.action}</p>
                  {canSimulate && (
                    <button
                      type="button"
                      className="btn"
                      data-tour="mlops-whatif"
                      disabled={state?.loading}
                      onClick={() => profile && onSimulate(key, profile, item)}
                    >
                      {state?.loading ? 'Simulating…' : 'Simulate What-If'}
                    </button>
                  )}
                  {state?.error && <p className="error" role="alert">{state.error}</p>}
                </div>
              );
            })}
          </div>
        ))}
      </div>

      {results.map(({ key, result }) => (
        <WhatIfBox key={key} title={result.title} baseline={result.baseline} optimized={result.optimized} />
      ))}
    </div>
  );
}

// ---------------------------------------------------------------- page

export function MlopsPage({ cluster }: { cluster: OrbitCluster }) {
  const { syncCount } = cluster;

  // Global "AI Chat" Undertale theme while this page is open. The setter is read through a ref so a
  // re-created context object can never flip the theme off and on again between renders.
  const { setAiChatActive } = useOrbitAudio();
  const setAiChatActiveRef = useRef(setAiChatActive);
  setAiChatActiveRef.current = setAiChatActive;
  useEffect(() => {
    setAiChatActiveRef.current(true);
    return () => setAiChatActiveRef.current(false);
  }, []);

  const [status, setStatus] = useState<MlopsStatusDto | null>(null);
  const [models, setModels] = useState<MlModelInfoDto | null>(null);
  const [presets, setPresets] = useState<ProfilerPresetSummaryDto[]>([]);
  const [loaded, setLoaded] = useState(false);
  const [loadError, setLoadError] = useState<string | null>(null);
  const [refreshing, setRefreshing] = useState(false);
  const [retraining, setRetraining] = useState(false);
  const [notice, setNotice] = useState<Notice | null>(null);

  const [presetId, setPresetId] = useState('');
  const [activeProfile, setActiveProfile] = useState<ComputationalProfileDto | null>(null);
  const [profiling, setProfiling] = useState(false);
  const [profileError, setProfileError] = useState<string | null>(null);
  const profileSeq = useRef(0);

  const [turns, setTurns] = useState<ChatTurn[]>([]);
  const [input, setInput] = useState('');
  const [asking, setAsking] = useState(false);
  const [whatIfs, setWhatIfs] = useState<Record<string, WhatIfState>>({});
  const turnSeq = useRef(0);
  const feed = useRef<HTMLDivElement>(null);

  const load = useCallback(async () => {
    const [s, m, p] = await Promise.allSettled([fetchMlopsStatus(), fetchMlopsModels(), fetchProfilerPresets()]);
    if (s.status === 'fulfilled') setStatus(s.value);
    if (m.status === 'fulfilled') setModels(m.value);
    if (p.status === 'fulfilled') setPresets(p.value);
    setLoadError(
      s.status === 'rejected' && m.status === 'rejected'
        ? `Could not reach the Control Plane: ${message(s.reason)}`
        : null,
    );
    setLoaded(true);
  }, []);

  // Reload on mount and whenever the cluster re-syncs (e.g. after a Control Plane restart).
  useEffect(() => {
    void load();
  }, [load, syncCount]);

  useEffect(() => {
    const element = feed.current;
    if (element) element.scrollTop = element.scrollHeight;
  }, [turns, asking]);

  const refresh = async () => {
    setRefreshing(true);
    try {
      await load();
    } finally {
      setRefreshing(false);
    }
  };

  const retrain = async () => {
    setRetraining(true);
    setNotice(null);
    try {
      const info = await retrainMlops();
      setModels(info);
      try {
        setStatus(await fetchMlopsStatus());
      } catch {
        // Keep the previous status; the next refresh will correct it.
      }
      setNotice({
        tone: 'good',
        text: `Retrained on ${info.sampleCount} samples${info.championModel ? ` · champion ${info.championModel}` : ''}.`,
      });
    } catch (e) {
      setNotice({ tone: 'bad', text: `Retrain failed: ${message(e)}` });
    } finally {
      setRetraining(false);
    }
  };

  /** Selects a Project Context preset and profiles it. Resolves to the profile, or null when none/failed. */
  const selectPreset = async (id: string): Promise<ComputationalProfileDto | null> => {
    const seq = ++profileSeq.current;
    setPresetId(id);
    setProfileError(null);
    if (!id) {
      setActiveProfile(null);
      setProfiling(false);
      return null;
    }
    setProfiling(true);
    try {
      const profile = await analyzeProject({ sourceType: 'preset', target: id });
      if (seq === profileSeq.current) setActiveProfile(profile);
      return profile;
    } catch (e) {
      if (seq === profileSeq.current) {
        setActiveProfile(null);
        setProfileError(`Profiling failed: ${message(e)}`);
      }
      return null;
    } finally {
      if (seq === profileSeq.current) setProfiling(false);
    }
  };

  const send = async (question: string, profileOverride?: ComputationalProfileDto | null) => {
    const text = question.trim();
    if (!text || asking) return;
    const profile = profileOverride !== undefined ? profileOverride : activeProfile;

    setTurns((prev) => [...prev, { id: ++turnSeq.current, role: 'user', text }]);
    setInput('');
    setAsking(true);
    try {
      const reply = await askMlopsAdvisor({ question: text, profile });
      setTurns((prev) => [...prev, { id: ++turnSeq.current, role: 'advisor', reply, profile }]);
      emitTutorialAction('mlops-advisor-replied');
    } catch (e) {
      setTurns((prev) => [...prev, { id: ++turnSeq.current, role: 'error', text: message(e) }]);
    } finally {
      setAsking(false);
    }
  };

  const askQuick = async (prompt: { text: string; needs3d?: boolean }) => {
    if (asking || profiling) return;
    // The scaling-cliff question needs the 3D asset evidence, so profile the showcase preset first.
    if (prompt.needs3d && !presetId && presets.some((p) => p.id === PRESET_3D)) {
      const profile = await selectPreset(PRESET_3D);
      await send(prompt.text, profile);
      return;
    }
    await send(prompt.text);
  };

  const submit = (event: FormEvent) => {
    event.preventDefault();
    void send(input);
  };

  const simulate = async (key: string, profile: ComputationalProfileDto, item: AdvisorOptimizationItemDto) => {
    if (!isSimKind(item.whatIfKey)) return;
    const kind = item.whatIfKey;
    setWhatIfs((prev) => ({ ...prev, [key]: { loading: true } }));
    try {
      const [baseline, optimized] = await Promise.all([
        runEscalationSimulation({ profile, rpsTiers: WHATIF_TIERS, optimizationSimulation: 'none' }),
        runEscalationSimulation({ profile, rpsTiers: WHATIF_TIERS, optimizationSimulation: kind }),
      ]);
      setWhatIfs((prev) => ({ ...prev, [key]: { loading: false, result: { title: item.title, baseline, optimized } } }));
      emitTutorialAction('mlops-whatif-simulated');
    } catch (e) {
      setWhatIfs((prev) => ({ ...prev, [key]: { loading: false, error: message(e) } }));
    }
  };

  // ---- derived view state
  const online = status?.online === true;
  const championName = models?.championModel ?? status?.championModel ?? null;
  const modelRows = models?.models ?? [];
  const bestRmse = modelRows.length > 0 ? Math.min(...modelRows.map((m) => m.rmse)) : null;
  const importances = models?.featureImportances ?? [];
  const busy = asking || profiling;

  return (
    <main className="page">
      <h1>MLOps</h1>

      {loadError && <p className="error" role="alert">{loadError}</p>}
      {notice && (
        <div className={`banner ${notice.tone}`} role="status">
          <span>{notice.text}</span>
          <button type="button" className="icon-btn" aria-label="Dismiss" onClick={() => setNotice(null)}>×</button>
        </div>
      )}

      {/* ---------------- Section 1: status bar ---------------- */}
      <div className="ml-status-bar">
        <div className="ml-status-badges">
          {!loaded ? (
            <span className="ml-badge">Checking MLOps service…</span>
          ) : online ? (
            <span className="ml-badge good">MLOps Online</span>
          ) : (
            <span className="ml-badge warn">ML Service Offline — Analytical Fallback</span>
          )}
          {championName && <span className="ml-badge accent">{`Champion: ${championName}`}</span>}
          {models?.mlflowLogged && <span className="ml-badge good">MLflow Tracked</span>}
        </div>

        <div className="ml-status-summary">
          <span>Data <strong>{dataSourceLabel(models?.dataSource ?? status?.dataSource ?? null)}</strong></span>
          {models?.online && (
            <>
              <span><strong>{models.sampleCount}</strong> samples · <strong>{models.experimentCount}</strong> groups</span>
              {models.splitStrategy && <span>{models.splitStrategy}</span>}
            </>
          )}
        </div>

        <div className="ml-status-actions">
          <button
            type="button"
            className="btn"
            disabled={!status?.online || retraining}
            onClick={() => void retrain()}
          >
            {retraining ? 'Retraining…' : 'Retrain'}
          </button>
          <button type="button" className="btn" disabled={refreshing} onClick={() => void refresh()}>
            {refreshing ? 'Refreshing…' : 'Refresh'}
          </button>
        </div>
      </div>

      {loaded && !models?.online && (
        <p className="ml-offline-note">
          {'The Python MLOps service is not reachable. Start it from the repo root with '}
          <code>{START_COMMAND}</code>
          {'. Until then, Predictive placement automatically falls back to ResourceAware and the Advisor Chat stays live in analytical fallback mode.'}
        </p>
      )}

      {/* ---------------- Section 2: models + attribution ---------------- */}
      <div className="ml-grid">
        <section className="panel">
          <div className="panel-head">
            <div>
              <h2>Model Comparison</h2>
              <p className="muted">
                {models?.online
                  ? `${models.trainRows} train · ${models.testRows} test rows${models.mlflowExperiment ? ` · ${models.mlflowExperiment}` : ''}`
                  : 'Latency regression models, evaluated on held-out experiments.'}
              </p>
            </div>
          </div>
          {modelRows.length === 0 ? (
            <p className="muted empty">
              {models?.online
                ? 'No trained models yet. Press Retrain to fit them.'
                : 'No model metrics available while the ML service is offline.'}
            </p>
          ) : (
            <table className="ml-table">
              <thead>
                <tr>
                  <th>Model</th>
                  <th className="r">MAE (ms)</th>
                  <th className="r">RMSE (ms)</th>
                  <th className="r">R²</th>
                  <th>Role</th>
                </tr>
              </thead>
              <tbody>
                {modelRows.map((m) => (
                  <tr key={m.name} className={m.isChampion ? 'ml-champ-row' : undefined}>
                    <td>{m.name}</td>
                    <td className="num">{m.mae.toFixed(2)}</td>
                    <td className={`num${bestRmse !== null && m.rmse === bestRmse ? ' ml-best' : ''}`}>{m.rmse.toFixed(2)}</td>
                    <td className="num">{m.r2.toFixed(3)}</td>
                    <td>
                      {m.isChampion
                        ? <span className="ml-badge accent">Champion</span>
                        : <span className="muted small">{/baseline/i.test(m.name) ? 'Baseline' : 'Challenger'}</span>}
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          )}
        </section>

        <section className="panel">
          <div className="panel-head">
            <div>
              <h2>Latency Attribution</h2>
              <p className="muted">
                Permutation importance of the champion model.{' '}
                <span style={{ color: '#2cb5a0' }}>■</span> project{' '}
                <span style={{ color: '#4c9aff' }}>■</span> infrastructure
              </p>
            </div>
          </div>
          {importances.length === 0
            ? <p className="muted empty">No feature importances available yet.</p>
            : <FeatureImportanceChart items={importances} />}
        </section>
      </div>

      {/* ---------------- Section 3: AI Optimization Advisor ---------------- */}
      <section className="ml-advisor" aria-label="AI Optimization Advisor">
        <div className="ml-advisor-head">
          <div style={{ display: 'flex', alignItems: 'center', gap: 10, flexWrap: 'wrap' }}>
            <h2>AI Optimization Advisor</h2>
            <span className="ml-advisor-tag">AI Chat Theme</span>
          </div>
          <div style={{ display: 'flex', alignItems: 'center', gap: 10, flexWrap: 'wrap' }}>
            <select
              aria-label="Project context"
              value={presetId}
              disabled={profiling || asking}
              onChange={(e) => void selectPreset(e.target.value)}
            >
              <option value="">Cluster Only (No Project Profile)</option>
              {presets.map((preset) => (
                <option key={preset.id} value={preset.id}>{preset.name}</option>
              ))}
            </select>
            {profiling && <span className="muted small" role="status">Profiling project…</span>}
            {!profiling && activeProfile && (
              <span className="muted small">{`${activeProfile.projectName} · ${activeProfile.scalingClass}`}</span>
            )}
          </div>
        </div>
        {profileError && <p className="error" role="alert">{profileError}</p>}

        <div className="ml-prompts" role="group" aria-label="Quick prompts">
          {QUICK_PROMPTS.map((prompt, index) => (
            <button
              key={prompt.text}
              type="button"
              className="ml-prompt-chip"
              data-tour={index === 0 ? 'mlops-prompt-3d' : undefined}
              disabled={busy}
              onClick={() => void askQuick(prompt)}
            >
              {prompt.text}
            </button>
          ))}
        </div>

        <div
          ref={feed}
          className="ml-messages"
          data-empty="Ask a question or pick a quick prompt to begin."
          aria-live="polite"
        >
          {turns.map((turn) => {
            if (turn.role === 'user') {
              return (
                <div key={turn.id} className="ml-msg ml-msg-user">
                  <p className="ml-msg-answer">{turn.text}</p>
                </div>
              );
            }
            if (turn.role === 'error') {
              return (
                <div key={turn.id} className="ml-msg ml-msg-advisor">
                  <div className="ml-msg-meta">Advisor request failed</div>
                  <p className="ml-msg-answer">{turn.text}</p>
                </div>
              );
            }
            return (
              <AdvisorTurn
                key={turn.id}
                turnId={turn.id}
                reply={turn.reply}
                profile={turn.profile}
                whatIfs={whatIfs}
                onSimulate={(key, profile, item) => void simulate(key, profile, item)}
              />
            );
          })}
          {asking && (
            <div className="ml-msg ml-msg-advisor">
              <div className="ml-msg-meta">Analyzing…</div>
            </div>
          )}
        </div>

        <form className="ml-chat-form" onSubmit={submit}>
          <input
            type="text"
            value={input}
            placeholder="Ask about bottlenecks, 3D/AI asset impact, routing, or scaling..."
            aria-label="Question for the advisor"
            onChange={(e) => setInput(e.target.value)}
          />
          <button type="submit" className="btn primary" disabled={busy || !input.trim()}>
            {asking ? 'Analyzing…' : 'Ask Advisor'}
          </button>
        </form>
      </section>
    </main>
  );
}

export default MlopsPage;
