import { useEffect, useRef } from "react";
import * as echarts from "echarts/core";
import { BarChart } from "echarts/charts";
import { GridComponent, LegendComponent, TooltipComponent } from "echarts/components";
import { CanvasRenderer } from "echarts/renderers";
import type { ExperimentProgressDto, ExperimentRunDto } from "../../shared/types";

echarts.use([BarChart, GridComponent, LegendComponent, TooltipComponent, CanvasRenderer]);

/* -------------------------------------------------------------------------- */
/* Loose DTO readers — the ONLY place that knows DTO property names.          */
/* If a field name differs in types.ts, add it to the key lists below.        */
/* -------------------------------------------------------------------------- */
type R = Record<string, unknown>;

function num(o: unknown, keys: string[]): number {
  for (const k of keys) {
    const v = (o as R | null | undefined)?.[k];
    if (typeof v === "number" && Number.isFinite(v)) return v;
  }
  return 0;
}
function has(o: unknown, keys: string[]): boolean {
  return keys.some((k) => typeof (o as R | null | undefined)?.[k] === "number");
}
function str(o: unknown, keys: string[], fallback = ""): string {
  for (const k of keys) {
    const v = (o as R | null | undefined)?.[k];
    if (typeof v === "string" && v) return v;
  }
  return fallback;
}

export type NodeChip = { name: string; requests: number; pct: number };

export type RunView = {
  id: string;
  name: string;
  workload: string;
  strategy: string;
  status: string;
  fault: boolean;
  targetRps: number;
  durationSeconds: number;
  hasMetrics: boolean;
  rps: number;
  errPct: number;
  avg: number;
  p50: number;
  p95: number;
  p99: number;
  imbalance: number;
  nodes: NodeChip[];
};

export function readRun(run: ExperimentRunDto): RunView {
  const r = run as unknown as R;
  const s = (r.summary ?? r.metrics ?? r.summaryMetrics ?? r) as R;

  const total = num(s, ["totalRequests", "total", "requestCount"]);
  const failed = num(s, ["failedRequests", "failed", "errorCount", "errors"]);
  let errPct: number;
  if (has(s, ["errorRatePercent", "errorPercent"])) errPct = num(s, ["errorRatePercent", "errorPercent"]);
  else if (total > 0) errPct = (failed / total) * 100;
  else {
    const e = num(s, ["errorRate"]);
    errPct = e <= 1 ? e * 100 : e;
  }

  const rawNodes = (Array.isArray(s.nodeBreakdown) ? s.nodeBreakdown : Array.isArray(s.nodeShares) ? s.nodeShares : Array.isArray(r.nodeShares) ? r.nodeShares : []) as unknown[];
  const reqTotal = rawNodes.reduce<number>((a, n) => a + num(n, ["requests", "requestCount", "count"]), 0);
  const nodes: NodeChip[] = rawNodes.map((n) => {
    const requests = num(n, ["requests", "requestCount", "count"]);
    let pct = num(n, ["sharePercent", "sharePct", "percent", "share"]);
    if (!has(n, ["sharePercent", "sharePct", "percent", "share"]) && reqTotal > 0) pct = (requests / reqTotal) * 100;
    return { name: str(n, ["nodeName", "nodeId", "name", "node"], "node"), requests, pct };
  });

  const faultVal = r.faultInjected ?? r.faultInjectAtSecond ?? r.faultAtSecond;

  return {
    id: str(r, ["id", "experimentId"]),
    name: str(r, ["name"], "Untitled"),
    workload: str(r, ["workloadName", "workloadId"], "—"),
    strategy: str(r, ["routingStrategy", "strategy", "routingStrategyName"], "—"),
    status: str(r, ["status"], "Unknown"),
    fault: typeof faultVal === "boolean" ? faultVal : typeof faultVal === "number",
    targetRps: num(r, ["targetRps"]),
    durationSeconds: num(r, ["durationSeconds", "durationSec"]),
    hasMetrics: total > 0,
    rps: num(s, ["achievedRps", "achievedRPS", "rps"]),
    errPct,
    avg: num(s, ["avgLatencyMs", "avgMs", "averageLatencyMs", "avg"]),
    p50: num(s, ["p50LatencyMs", "p50Ms", "p50"]),
    p95: num(s, ["p95LatencyMs", "p95Ms", "p95"]),
    p99: num(s, ["p99LatencyMs", "p99Ms", "p99"]),
    imbalance: num(s, ["nodeImbalanceStdDev", "imbalanceStdDev", "imbalance"]),
    nodes,
  };
}

export type ProgressView = {
  id: string;
  status: string;
  percent: number | null;
  completed: number;
  failed: number;
  rps: number;
  p95: number;
  fault: boolean;
};

export function readProgress(p: ExperimentProgressDto, durationSeconds = 0): ProgressView {
  const r = p as unknown as R;
  let percent: number | null = null;
  const dur = durationSeconds > 0 ? durationSeconds : num(r, ["durationSeconds"]);
  if (has(r, ["progressPercent", "percent"])) percent = num(r, ["progressPercent", "percent"]);
  else if (has(r, ["progress"])) {
    const x = num(r, ["progress"]);
    percent = x <= 1 ? x * 100 : x;
  } else if (has(r, ["elapsedMs"]) && dur > 0) percent = (num(r, ["elapsedMs"]) / (dur * 1000)) * 100;
  else if (has(r, ["elapsedSeconds"]) && dur > 0) percent = (num(r, ["elapsedSeconds"]) / dur) * 100;
  const f = r.faultInjected ?? r.faultTriggered;
  return {
    id: str(r, ["experimentId", "id", "runId"]),
    status: str(r, ["status"], "Running"),
    percent: percent === null ? null : Math.max(0, Math.min(100, percent)),
    completed: num(r, ["completedRequests", "completed", "successCount"]),
    failed: num(r, ["failedRequests", "failed", "errorCount"]),
    rps: num(r, ["currentRps", "rps"]),
    p95: num(r, ["liveP95LatencyMs", "liveP95Ms", "currentP95Ms", "p95Ms", "p95LatencyMs"]),
    fault: f === true,
  };
}

/* -------------------------------------------------------------------------- */
/* Chart panel                                                                */
/* -------------------------------------------------------------------------- */
const PALETTE = ["#7c9cff", "#2dd4bf", "#f5b94a", "#f26d85", "#a78bfa", "#60a5fa"];
const AXIS = "#8b93a7";
const GRID = "#2a3040";

function BarPanel({ categories, series }: { categories: string[]; series: { name: string; data: number[] }[] }) {
  const ref = useRef<HTMLDivElement>(null);
  const chart = useRef<echarts.ECharts | null>(null);

  useEffect(() => {
    const el = ref.current;
    if (!el) return;
    const c = echarts.init(el);
    chart.current = c;
    const ro = new ResizeObserver(() => c.resize());
    ro.observe(el);
    return () => {
      ro.disconnect();
      c.dispose();
      chart.current = null;
    };
  }, []);

  useEffect(() => {
    chart.current?.setOption(
      {
        animation: false,
        color: PALETTE,
        textStyle: { color: AXIS },
        grid: { left: 44, right: 12, top: 36, bottom: 28 },
        legend: { top: 0, textStyle: { color: AXIS }, type: "scroll" },
        tooltip: { trigger: "axis", axisPointer: { type: "shadow" }, valueFormatter: (v: unknown) => (typeof v === "number" ? v.toFixed(2) : String(v)) },
        xAxis: { type: "category", data: categories, axisLine: { lineStyle: { color: GRID } }, axisLabel: { color: AXIS } },
        yAxis: { type: "value", axisLabel: { color: AXIS }, splitLine: { lineStyle: { color: GRID } } },
        series: series.map((s) => ({ type: "bar", name: s.name, data: s.data, barMaxWidth: 28 })),
      },
      true,
    );
  }, [categories, series]);

  return <div ref={ref} className="lo-chart" />;
}

/* -------------------------------------------------------------------------- */
/* Delta table                                                                */
/* -------------------------------------------------------------------------- */
type Metric = { label: string; get: (r: RunView) => number; digits: number; lowerIsBetter: boolean };
const METRICS: Metric[] = [
  { label: "Achieved RPS", get: (r) => r.rps, digits: 1, lowerIsBetter: false },
  { label: "Error rate %", get: (r) => r.errPct, digits: 2, lowerIsBetter: true },
  { label: "Avg ms", get: (r) => r.avg, digits: 1, lowerIsBetter: true },
  { label: "P50 ms", get: (r) => r.p50, digits: 1, lowerIsBetter: true },
  { label: "P95 ms", get: (r) => r.p95, digits: 1, lowerIsBetter: true },
  { label: "P99 ms", get: (r) => r.p99, digits: 1, lowerIsBetter: true },
  { label: "Imbalance σ", get: (r) => r.imbalance, digits: 2, lowerIsBetter: true },
];

function DeltaTable({ views }: { views: RunView[] }) {
  const base = views[0];
  return (
    <div className="lo-table-wrap">
      <table className="lo-table lo-delta">
        <thead>
          <tr>
            <th>Metric</th>
            {views.map((v, i) => (
              <th key={v.id} className="r">
                {v.name}
                {i === 0 ? " (baseline)" : ""}
              </th>
            ))}
          </tr>
        </thead>
        <tbody>
          {METRICS.map((m) => {
            const b = m.get(base);
            return (
              <tr key={m.label}>
                <td>{m.label}</td>
                {views.map((v, i) => {
                  const val = m.get(v);
                  if (i === 0) return <td key={v.id} className="r num base">{val.toFixed(m.digits)}</td>;
                  const diff = val - b;
                  const pct = b !== 0 ? (diff / b) * 100 : null;
                  const better = m.lowerIsBetter ? diff < 0 : diff > 0;
                  const cls = Math.abs(diff) < 1e-9 ? "" : better ? "good" : "bad";
                  return (
                    <td key={v.id} className={`r num ${cls}`}>
                      {val.toFixed(m.digits)}
                      <small>
                        {diff >= 0 ? "+" : ""}
                        {diff.toFixed(m.digits)}
                        {pct !== null ? ` (${pct >= 0 ? "+" : ""}${pct.toFixed(1)}%)` : ""}
                      </small>
                    </td>
                  );
                })}
              </tr>
            );
          })}
        </tbody>
      </table>
    </div>
  );
}

/* -------------------------------------------------------------------------- */
/* Public component                                                           */
/* -------------------------------------------------------------------------- */
export function ComparisonCharts({ runs }: { runs: ExperimentRunDto[] }) {
  if (runs.length < 2) return null;
  const views = runs.map(readRun);

  const latency = {
    categories: ["Avg", "P50", "P95", "P99"],
    series: views.map((v) => ({ name: v.name, data: [v.avg, v.p50, v.p95, v.p99] })),
  };
  const balance = {
    categories: ["Achieved RPS", "Error Rate %", "Imbalance StdDev"],
    series: views.map((v) => ({ name: v.name, data: [v.rps, v.errPct, v.imbalance] })),
  };

  return (
    <div className="lo-compare">
      <div className="panel">
        <h3 className="lo-section-title">Comparison — deltas vs. {views[0].name}</h3>
        <DeltaTable views={views} />
      </div>

      <div className="lo-charts">
        <div className="panel lo-chart-panel">
          <h3 className="lo-section-title">Latency (ms)</h3>
          <BarPanel categories={latency.categories} series={latency.series} />
        </div>
        <div className="panel lo-chart-panel">
          <h3 className="lo-section-title">Throughput, Errors &amp; Balance</h3>
          <BarPanel categories={balance.categories} series={balance.series} />
          <div className="lo-nodes">
            {views.map((v) => (
              <div key={v.id} className="lo-nodes-row">
                <strong>{v.name}</strong>
                {v.nodes.length === 0 && <span className="muted">no node data</span>}
                {v.nodes.map((n) => (
                  <span key={n.name} className="lo-chip">
                    {n.name} <b>{n.pct.toFixed(0)}%</b>
                    <span className="muted">{n.requests}</span>
                  </span>
                ))}
              </div>
            ))}
          </div>
        </div>
      </div>
    </div>
  );
}
