import { useEffect, useRef, useState, type KeyboardEvent } from 'react';
import * as echarts from 'echarts/core';
import type { EChartsCoreOption } from 'echarts/core';
import { LineChart } from 'echarts/charts';
import { GridComponent, LegendComponent, MarkLineComponent, TooltipComponent } from 'echarts/components';
import { CanvasRenderer } from 'echarts/renderers';
import { analyzeProject, fetchProfilerPresets, runEscalationSimulation } from '../../shared/api';
import { emitTutorialAction } from '../../shared/tutorialBus';
import type {
  AnalyzeProjectRequest, ComputationalProfileDto, CreateWorkloadRequest, EscalationReportDto,
  OptimizationSimulationKind, ProfilerPresetSummaryDto, ProfilerSourceType,
} from '../../shared/types';
import './profiler.css';

echarts.use([LineChart, GridComponent, LegendComponent, TooltipComponent, MarkLineComponent, CanvasRenderer]);

const MODES: { id: ProfilerSourceType; label: string }[] = [
  { id: 'preset', label: 'Sample Projects' },
  { id: 'github', label: 'GitHub Repo' },
  { id: 'local', label: 'Local Folder' },
];

const SIMULATIONS: { kind: OptimizationSimulationKind; label: string }[] = [
  { kind: 'none', label: 'None' },
  { kind: 'compress-3d', label: 'Compress 3D (-65% payload / -45% GPU)' },
  { kind: 'quantize-model', label: 'Quantize Model (-50% VRAM)' },
  { kind: 'optimize-media', label: 'Optimize Media' },
  { kind: 'add-gpu-node', label: 'Add Virtual GPU Node' },
];

const message = (error: unknown) => (error instanceof Error ? error.message : String(error));

const formatRam = (mb: number) =>
  mb >= 1024 ? `${(mb / 1024).toFixed(mb % 1024 === 0 ? 0 : 1)} GB` : `${mb} MB`;

const formatMs = (ms: number) => (ms >= 1000 ? `${(ms / 1000).toFixed(2)} s` : `${ms.toFixed(1)} ms`);

const COLORS = {
  text: '#9aa4b2', grid: '#2a323c', p50: '#6b7686', p95: '#4c9aff', p99: '#8b7bff', optimized: '#3fb68b', error: '#e5534b',
};

function buildChartOption(baseline: EscalationReportDto, optimized: EscalationReportDto | null, optimizedLabel: string): EChartsCoreOption {
  const categories = baseline.tiers.map((t) => `${t.targetRps}`);
  const line = (name: string, data: number[], color: string, extra: Record<string, unknown> = {}) => ({
    name, type: 'line', data, showSymbol: true, symbolSize: 5, itemStyle: { color }, lineStyle: { color, width: 2 }, ...extra,
  });

  const series: Record<string, unknown>[] = [
    line('Baseline P50', baseline.tiers.map((t) => t.predictedP50Ms), COLORS.p50, { lineStyle: { color: COLORS.p50, width: 1.5 } }),
    line('Baseline P95', baseline.tiers.map((t) => t.predictedP95Ms), COLORS.p95, {
      markLine: baseline.breakingPointRps === null ? undefined : {
        silent: true,
        symbol: 'none',
        lineStyle: { color: COLORS.error, type: 'dashed', width: 1 },
        label: { formatter: 'Saturation', color: COLORS.error, position: 'insideEndTop' },
        data: [{ xAxis: `${baseline.breakingPointRps}` }],
      },
    }),
    line('Baseline P99', baseline.tiers.map((t) => t.predictedP99Ms), COLORS.p99, {
      lineStyle: { color: COLORS.p99, width: 1.5, type: 'dotted' },
    }),
    line('Baseline error %', baseline.tiers.map((t) => t.predictedErrorRatePercent), COLORS.error, {
      yAxisIndex: 1, lineStyle: { color: COLORS.error, width: 1, type: 'dashed' }, symbol: 'none',
    }),
  ];

  if (optimized) {
    series.push(
      line(`${optimizedLabel} P95`, optimized.tiers.map((t) => t.predictedP95Ms), COLORS.optimized),
      line(`${optimizedLabel} error %`, optimized.tiers.map((t) => t.predictedErrorRatePercent), COLORS.optimized, {
        yAxisIndex: 1, lineStyle: { color: COLORS.optimized, width: 1, type: 'dashed' }, symbol: 'none',
      }),
    );
  }

  const axisLabel = { color: COLORS.text, fontSize: 11 };
  return {
    animation: false,
    color: [COLORS.p50, COLORS.p95, COLORS.p99, COLORS.error, COLORS.optimized],
    grid: { left: 58, right: 46, top: 46, bottom: 28 },
    legend: { top: 0, textStyle: { color: COLORS.text, fontSize: 11 }, itemWidth: 16, itemHeight: 8 },
    tooltip: { trigger: 'axis', confine: true },
    xAxis: {
      type: 'category', data: categories, name: 'RPS', nameTextStyle: { color: COLORS.text },
      axisLabel, axisLine: { lineStyle: { color: COLORS.grid } },
    },
    yAxis: [
      {
        type: 'log', name: 'Latency (ms)', nameTextStyle: { color: COLORS.text }, axisLabel,
        splitLine: { lineStyle: { color: COLORS.grid } },
      },
      {
        type: 'value', name: 'Error %', min: 0, max: 100, nameTextStyle: { color: COLORS.text }, axisLabel,
        splitLine: { show: false },
      },
    ],
    series,
  };
}

function EscalationChart({ baseline, optimized, optimizedLabel }: {
  baseline: EscalationReportDto;
  optimized: EscalationReportDto | null;
  optimizedLabel: string;
}) {
  const host = useRef<HTMLDivElement>(null);
  const chart = useRef<ReturnType<typeof echarts.init> | null>(null);

  // Created and disposed per mount, so StrictMode's double-invoke is safe.
  useEffect(() => {
    const el = host.current;
    if (!el) return undefined;
    const instance = echarts.init(el);
    chart.current = instance;
    const observer = new ResizeObserver(() => instance.resize());
    observer.observe(el);
    return () => {
      observer.disconnect();
      instance.dispose();
      chart.current = null;
    };
  }, []);

  useEffect(() => {
    chart.current?.setOption(buildChartOption(baseline, optimized, optimizedLabel), true);
  }, [baseline, optimized, optimizedLabel]);

  return <div ref={host} className="profiler-chart" role="img" aria-label="Escalation latency curve by requests per second" />;
}

interface Props {
  onRegisterWorkload: (request: CreateWorkloadRequest) => Promise<void>;
}

export function ProjectProfilerPanel({ onRegisterWorkload }: Props) {
  const [presets, setPresets] = useState<ProfilerPresetSummaryDto[]>([]);
  const [presetError, setPresetError] = useState<string | null>(null);
  const [mode, setMode] = useState<ProfilerSourceType>('preset');
  const [githubTarget, setGithubTarget] = useState('');
  const [localTarget, setLocalTarget] = useState('');
  const [activePreset, setActivePreset] = useState<string | null>(null);

  const [scanning, setScanning] = useState(false);
  const [simulating, setSimulating] = useState(false);
  const [error, setError] = useState<string | null>(null);

  const [profile, setProfile] = useState<ComputationalProfileDto | null>(null);
  const [baseline, setBaseline] = useState<EscalationReportDto | null>(null);
  const [optimized, setOptimized] = useState<EscalationReportDto | null>(null);
  const [simulation, setSimulation] = useState<OptimizationSimulationKind>('none');

  const [registering, setRegistering] = useState(false);
  const [registerResult, setRegisterResult] = useState<{ ok: boolean; text: string } | null>(null);

  // Latest-request-wins guards so a slow older response never overwrites a newer one.
  const analyzeSeq = useRef(0);
  const simulateSeq = useRef(0);

  useEffect(() => {
    let cancelled = false;
    fetchProfilerPresets().then(
      (list) => { if (!cancelled) setPresets(list); },
      (e: unknown) => { if (!cancelled) setPresetError(message(e)); },
    );
    return () => { cancelled = true; };
  }, []);

  const analyze = async (request: AnalyzeProjectRequest) => {
    const id = ++analyzeSeq.current;
    simulateSeq.current += 1;
    setScanning(true);
    setSimulating(false);
    setError(null);
    setRegisterResult(null);
    try {
      const result = await analyzeProject(request);
      if (id !== analyzeSeq.current) return;
      setProfile(result);
      emitTutorialAction('profiler-candidate-analyzed');
      setSimulation('none');
      setOptimized(null);
      setBaseline(null);
      const report = await runEscalationSimulation({ profile: result, optimizationSimulation: 'none' });
      if (id !== analyzeSeq.current) return;
      setBaseline(report);
    } catch (e) {
      if (id === analyzeSeq.current) setError(message(e));
    } finally {
      if (id === analyzeSeq.current) setScanning(false);
    }
  };

  const chooseSimulation = async (kind: OptimizationSimulationKind) => {
    if (!profile) return;
    const id = ++simulateSeq.current;
    setSimulation(kind);
    setError(null);
    if (kind === 'none') {
      setOptimized(null);
      setSimulating(false);
      return;
    }
    setSimulating(true);
    try {
      const report = await runEscalationSimulation({ profile, optimizationSimulation: kind });
      if (id === simulateSeq.current) {
        setOptimized(report);
        emitTutorialAction('profiler-whatif-3d');
      }
    } catch (e) {
      if (id === simulateSeq.current) setError(message(e));
    } finally {
      if (id === simulateSeq.current) setSimulating(false);
    }
  };

  const register = async () => {
    if (!profile) return;
    setRegistering(true);
    setRegisterResult(null);
    try {
      await onRegisterWorkload(profile.suggestedWorkload);
      emitTutorialAction('profiler-registered');
      setRegisterResult({ ok: true, text: `Registered '${profile.suggestedWorkload.name}'. Deploy it from the list below.` });
    } catch (e) {
      setRegisterResult({ ok: false, text: message(e) });
    } finally {
      setRegistering(false);
    }
  };

  const submitOnEnter = (request: AnalyzeProjectRequest) => (e: KeyboardEvent<HTMLInputElement>) => {
    if (e.key === 'Enter' && request.target.trim() && !scanning) void analyze(request);
  };

  const githubRequest: AnalyzeProjectRequest = { sourceType: 'github', target: githubTarget.trim() };
  const localRequest: AnalyzeProjectRequest = { sourceType: 'local', target: localTarget.trim() };
  const optimizedLabel = SIMULATIONS.find((s) => s.kind === simulation)?.label.split(' (')[0] ?? 'Optimized';
  const activeReport = optimized ?? baseline;

  return (
    <section className="panel profiler-panel" aria-label="Project computational profiler">
      <div className="panel-head">
        <div>
          <h2>Project profiler</h2>
          <p className="profiler-lede">
            Scan a project to derive its computational profile and see how it escalates across the virtual cluster.
            Everything is computed analytically, so your machine is never stressed.
          </p>
        </div>
      </div>

      <div className="profiler-tabs" role="tablist" aria-label="Project source">
        {MODES.map((m) => (
          <button
            key={m.id}
            type="button"
            role="tab"
            aria-selected={mode === m.id}
            data-tour={m.id === 'local' ? 'profiler-local-tab' : undefined}
            onClick={() => {
              setMode(m.id);
              if (m.id === 'local') emitTutorialAction('profiler-local-tab');
            }}
          >
            {m.label}
          </button>
        ))}
      </div>

      {mode === 'preset' && (
        <>
          {presetError && <p className="profiler-hint">Preset catalogue unavailable ({presetError}). GitHub and local scans still work.</p>}
          <div className="profiler-preset-grid">
            {presets.map((p) => (
              <button
                key={p.id}
                type="button"
                className={`profiler-preset-card${activePreset === p.id ? ' active' : ''}`}
                disabled={scanning}
                onClick={() => { setActivePreset(p.id); void analyze({ sourceType: 'preset', target: p.id }); }}
              >
                <strong>{p.name}</strong>
                <p>{p.description}</p>
                <ul>{p.highlights.map((h) => <li key={h}>{h}</li>)}</ul>
              </button>
            ))}
          </div>
        </>
      )}

      {mode === 'github' && (
        <>
          <div className="profiler-input-row">
            <input
              type="text"
              value={githubTarget}
              placeholder="https://github.com/owner/repo"
              aria-label="GitHub repository URL"
              onChange={(e) => setGithubTarget(e.target.value)}
              onKeyDown={submitOnEnter(githubRequest)}
            />
            <button type="button" className="btn primary" disabled={scanning || !githubRequest.target}
              onClick={() => void analyze(githubRequest)}>
              {scanning ? 'Analyzing…' : 'Analyze Repo'}
            </button>
          </div>
          <p className="profiler-hint">Reads the file tree and a few manifests through the public GitHub API (rate limited).</p>
        </>
      )}

      {mode === 'local' && (
        <>
          <div className="profiler-input-row">
            <input
              type="text"
              value={localTarget}
              placeholder="samples/orbit-showcase-app or D:\path\to\project"
              aria-label="Local project folder"
              onChange={(e) => setLocalTarget(e.target.value)}
              onKeyDown={submitOnEnter(localRequest)}
            />
            <button type="button" className="btn primary" disabled={scanning || !localRequest.target}
              onClick={() => void analyze(localRequest)}>
              {scanning ? 'Scanning…' : 'Scan Folder'}
            </button>
            <button
              type="button"
              className="btn"
              data-tour="profiler-load-candidate"
              disabled={scanning}
              onClick={() => {
                const candidate = 'samples/orbit-showcase-app';
                setLocalTarget(candidate);
                void analyze({ sourceType: 'local', target: candidate });
              }}
            >
              Load Tutorial Candidate
            </button>
          </div>
          <p className="profiler-hint">The path is read on the machine running the Control Plane.</p>
        </>
      )}

      {scanning && !profile && <p className="muted" role="status">Scanning project…</p>}
      {error && <p className="profiler-error" role="alert">{error}</p>}

      {profile && (
        <>
          <div className="profiler-result-head">
            <div>
              <h3>{profile.projectName}</h3>
              <span className="muted small num">
                {profile.sourceType} · {profile.filesScanned} files · {profile.totalAssetMb.toFixed(1)} MB assets
              </span>
            </div>
            <div className="profiler-register">
              <button
                type="button"
                className="btn primary"
                data-tour="profiler-register"
                disabled={registering}
                onClick={() => void register()}
              >
                {registering ? 'Registering…' : 'Register Workload in ORBIT'}
              </button>
              {registerResult && (
                <span className={`small ${registerResult.ok ? 'profiler-ok' : 'profiler-error'}`} role="status">
                  {registerResult.text}
                </span>
              )}
            </div>
          </div>

          <dl className="profiler-kpis">
            <div><dt>CPU</dt><dd>{profile.recommendedMinCpuCores} <small>cores</small></dd></div>
            <div><dt>RAM</dt><dd>{formatRam(profile.recommendedMinRamMb)}</dd></div>
            <div>
              <dt>VRAM</dt>
              <dd>{profile.recommendedMinVramMb > 0 ? formatRam(profile.recommendedMinVramMb) : 'None'}
                {profile.exclusiveGpu && <> <small>exclusive</small></>}</dd>
            </div>
            <div><dt>Scaling</dt><dd>{profile.scalingClass} <small>k={profile.scalingExponent.toFixed(2)}</small></dd></div>
            <div><dt>Payload</dt><dd>{profile.payloadKbPerRequest.toFixed(0)} <small>KB/req</small></dd></div>
            <div><dt>Max RPS (1 node)</dt><dd>{profile.estimatedMaxRpsSingleNode.toFixed(0)}</dd></div>
            <div>
              <dt>Breaking point</dt>
              <dd>{baseline ? (baseline.breakingPointRps === null ? 'None in range' : `${baseline.breakingPointRps} RPS`) : '…'}</dd>
            </div>
          </dl>

          <div className="profiler-tags">
            {profile.requiredCapabilities.map((c) => <span key={`cap-${c}`} className="profiler-tag">requires {c}</span>)}
            {profile.detectedStack.map((s) => <span key={`stack-${s}`} className="profiler-tag">{s}</span>)}
          </div>

          <div>
            <h3>Optimization factors</h3>
            {profile.optimizationFactors.length === 0 ? (
              <p className="muted">No significant compute-heavy components detected.</p>
            ) : (
              <ol className="profiler-factors">
                {profile.optimizationFactors.map((f, i) => {
                  const sev = f.severity.toLowerCase();
                  return (
                    <li key={f.category}>
                      <div className="profiler-factor-head">
                        <span className="rank num">#{i + 1}</span>
                        <strong>{f.factor}</strong>
                        <span className={`profiler-sev sev-${sev}`}>{f.severity}</span>
                        <span className="pct num">{f.impactPercent.toFixed(1)}%</span>
                      </div>
                      <div className={`profiler-bar sev-${sev}`} aria-hidden="true">
                        <span style={{ width: `${Math.min(100, Math.max(0, f.impactPercent))}%` }} />
                      </div>
                      <p className="profiler-evidence">{f.evidence}</p>
                      <p className="profiler-fix">
                        {f.recommendedPipelineFix}{' '}
                        <span className="gain num">(up to -{f.estimatedLatencyReductionPercent.toFixed(1)}% latency)</span>
                      </p>
                    </li>
                  );
                })}
              </ol>
            )}
          </div>

          <div className="profiler-escalation">
            <h3>Escalation curve</h3>
            <div className="profiler-sim-row" role="radiogroup" aria-label="Optimization what-if">
              {SIMULATIONS.map((s) => (
                <button key={s.kind} type="button" role="radio" aria-checked={simulation === s.kind}
                  data-tour={s.kind === 'compress-3d' ? 'profiler-whatif-3d' : undefined}
                  disabled={simulating || scanning} onClick={() => void chooseSimulation(s.kind)}>
                  {s.label}
                </button>
              ))}
            </div>

            {baseline ? (
              <>
                <EscalationChart baseline={baseline} optimized={optimized} optimizedLabel={optimizedLabel} />
                <p className="profiler-summary">{(optimized ?? baseline).summary}</p>
                <p className="profiler-hint">
                  {baseline.eligibleNodeCount} eligible node(s): {baseline.eligibleNodeIds.join(', ') || 'none'}
                  {simulating && ' · simulating…'}
                </p>

                {activeReport && (
                  <div className="profiler-table-wrap">
                    <table className="profiler-tier-table">
                      <thead>
                        <tr>
                          <th>RPS</th><th>Users</th><th>CPU %</th><th>RAM %</th><th>GPU %</th><th>BW %</th>
                          {optimized && <th>Base P95</th>}
                          <th>P95</th><th>Err %</th><th>Bottleneck</th><th>Status</th>
                        </tr>
                      </thead>
                      <tbody>
                        {activeReport.tiers.map((t, i) => (
                          <tr key={t.targetRps}>
                            <td>{t.targetRps}</td>
                            <td>{t.concurrentUsers}</td>
                            <td>{t.predictedCpuPercent.toFixed(1)}</td>
                            <td>{t.predictedRamPercent.toFixed(1)}</td>
                            <td>{t.predictedGpuPercent.toFixed(1)}</td>
                            <td>{t.predictedBandwidthPercent.toFixed(1)}</td>
                            {optimized && <td>{formatMs(baseline.tiers[i]?.predictedP95Ms ?? 0)}</td>}
                            <td>{formatMs(t.predictedP95Ms)}</td>
                            <td>{t.predictedErrorRatePercent.toFixed(1)}</td>
                            <td className="text">{t.primaryBottleneck}</td>
                            <td className={`text st-${t.status.toLowerCase()}`}>{t.status}</td>
                          </tr>
                        ))}
                      </tbody>
                    </table>
                  </div>
                )}
              </>
            ) : (
              <p className="muted" role="status">{scanning ? 'Simulating escalation…' : 'No escalation data yet.'}</p>
            )}
          </div>
        </>
      )}
    </section>
  );
}
