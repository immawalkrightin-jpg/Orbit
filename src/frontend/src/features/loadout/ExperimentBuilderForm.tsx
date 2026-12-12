import { useMemo, useState } from "react";
import { emitTutorialAction } from "../../shared/tutorialBus";
import type {
  RoutingStrategyName,
  StartExperimentRequest,
  WorkloadSummaryDto,
} from "../../shared/types";

type Props = {
  workloads: WorkloadSummaryDto[];
  onStart: (req: StartExperimentRequest) => Promise<void>;
};

const STRATEGIES: RoutingStrategyName[] = ["RoundRobin", "LeastConnections", "InfrastructureAware"];
const DEFAULT_PATH = "/work?cpuMs=15&memMb=2&delayMs=5";

type Preset = {
  key: string;
  label: string;
  hint: string;
  strategy: RoutingStrategyName;
  rps: number;
  conc: number;
  dur: number;
  ramp: number;
  fault?: number;
};

const PRESETS: Preset[] = [
  { key: "baseline", label: "Steady Baseline (RoundRobin)", hint: "25 RPS · 4 conc · 8s · 1s ramp", strategy: "RoundRobin", rps: 25, conc: 4, dur: 8, ramp: 1 },
  { key: "adaptive", label: "Adaptive Load (InfrastructureAware)", hint: "25 RPS · 4 conc · 8s · 1s ramp", strategy: "InfrastructureAware", rps: 25, conc: 4, dur: 8, ramp: 1 },
  { key: "failover", label: "Failover Stress (Fault @ 4s)", hint: "20 RPS · 4 conc · 10s · fault @ 4s", strategy: "InfrastructureAware", rps: 20, conc: 4, dur: 10, ramp: 0, fault: 4 },
];

/** Loose numeric reader so the dropdown works regardless of the exact DTO field name. */
function readNum(o: unknown, keys: string[]): number | null {
  for (const k of keys) {
    const v = (o as Record<string, unknown>)?.[k];
    if (typeof v === "number" && Number.isFinite(v)) return v;
  }
  return null;
}

function inRange(raw: string, min: number, max: number): number | null {
  if (raw.trim() === "") return null;
  const n = Number(raw);
  return Number.isInteger(n) && n >= min && n <= max ? n : null;
}

export function ExperimentBuilderForm({ workloads, onStart }: Props) {
  const [name, setName] = useState("");
  const [workloadId, setWorkloadId] = useState("");
  const [strategy, setStrategy] = useState<"" | RoutingStrategyName>("");
  const [rps, setRps] = useState("25");
  const [conc, setConc] = useState("4");
  const [dur, setDur] = useState("8");
  const [ramp, setRamp] = useState("1");
  const [path, setPath] = useState(DEFAULT_PATH);
  const [fault, setFault] = useState(false);
  const [faultAt, setFaultAt] = useState("4");
  const [preset, setPreset] = useState<string | null>(null);
  const [touched, setTouched] = useState(false);
  const [busy, setBusy] = useState(false);
  const [serverError, setServerError] = useState<string | null>(null);

  const effectiveWorkload = workloadId || workloads[0]?.workloadId || "";

  const v = useMemo(() => {
    const durN = inRange(dur, 2, 120);
    const errors: Record<string, string> = {};
    if (!name.trim()) errors.name = "Name is required";
    if (!effectiveWorkload) errors.workload = "Select a workload";
    if (inRange(rps, 1, 200) === null) errors.rps = "Whole number 1–200";
    if (inRange(conc, 1, 32) === null) errors.conc = "Whole number 1–32";
    if (durN === null) errors.dur = "Whole number 2–120";
    if (durN !== null && inRange(ramp, 0, durN) === null) errors.ramp = `Whole number 0–${durN}`;
    else if (durN === null && inRange(ramp, 0, 120) === null) errors.ramp = "Whole number ≥ 0";
    if (!path.trim().startsWith("/")) errors.path = "Path must start with /";
    if (fault) {
      const max = durN !== null ? durN - 1 : 119;
      if (inRange(faultAt, 1, max) === null) errors.fault = `Whole number 1–${max}`;
    }
    return errors;
  }, [name, effectiveWorkload, rps, conc, dur, ramp, path, fault, faultAt]);

  const hasErrors = Object.keys(v).length > 0;
  const show = (k: string) => (touched ? v[k] : undefined);

  function applyPreset(p: Preset) {
    setPreset(p.key);
    setName(p.label.replace(/\s*\(.*\)\s*$/, ""));
    setStrategy(p.strategy);
    setRps(String(p.rps));
    setConc(String(p.conc));
    setDur(String(p.dur));
    setRamp(String(p.ramp));
    setFault(p.fault !== undefined);
    if (p.fault !== undefined) setFaultAt(String(p.fault));
    setServerError(null);
    emitTutorialAction("loadout-preset-selected");
  }

  async function submit(e: React.FormEvent) {
    e.preventDefault();
    setTouched(true);
    setServerError(null);
    if (hasErrors) return;

    // If the backend DTO uses different property names, adjust them here (single place).
    const req: StartExperimentRequest = {
      name: name.trim(),
      workloadId: effectiveWorkload,
      routingStrategy: strategy || null,
      targetRps: Number(rps),
      concurrency: Number(conc),
      durationSeconds: Number(dur),
      rampUpSeconds: Number(ramp),
      requestPath: path.trim(),
      injectFaultAtSecond: fault ? Number(faultAt) : null,
    };

    setBusy(true);
    try {
      await onStart(req);
      emitTutorialAction("loadout-started");
      setTouched(false);
    } catch (err) {
      setServerError(err instanceof Error ? err.message : String(err));
    } finally {
      setBusy(false);
    }
  }

  const field = (key: string, label: string, input: React.ReactNode, wide = false) => (
    <div className={`lo-field${wide ? " wide" : ""}${show(key) ? " invalid" : ""}`}>
      <label>{label}</label>
      {input}
      {show(key) && <span className="lo-err">{v[key]}</span>}
    </div>
  );

  return (
    <form className="panel" onSubmit={submit} noValidate>
      <h3 className="lo-section-title">New experiment</h3>

      <div className="lo-presets" data-tour="loadout-preset">
        {PRESETS.map((p) => (
          <button
            type="button"
            key={p.key}
            className={`lo-preset${preset === p.key ? " active" : ""}`}
            onClick={() => applyPreset(p)}
          >
            {p.label}
            <small>{p.hint}</small>
          </button>
        ))}
      </div>

      <div className="lo-form">
        {field("name", "Name", <input type="text" value={name} onChange={(e) => setName(e.target.value)} placeholder="e.g. RR baseline" />)}

        {field(
          "workload",
          "Workload",
          <select value={effectiveWorkload} onChange={(e) => setWorkloadId(e.target.value)}>
            {workloads.length === 0 && <option value="">No workloads</option>}
            {workloads.map((w) => {
              const n = readNum(w, ["activeInstanceCount", "activeInstances", "instanceCount", "instances"]);
              return (
                <option key={w.workloadId} value={w.workloadId}>
                  {w.name}
                  {n !== null ? ` (${n} active)` : ""}
                </option>
              );
            })}
          </select>,
        )}

        {field(
          "strategy",
          "Routing Strategy",
          <select value={strategy} onChange={(e) => setStrategy(e.target.value as "" | RoutingStrategyName)}>
            <option value="">Keep Current</option>
            {STRATEGIES.map((s) => (
              <option key={s} value={s}>{s}</option>
            ))}
          </select>,
        )}

        {field("rps", "Target RPS (1–200)", <input type="number" min={1} max={200} value={rps} onChange={(e) => setRps(e.target.value)} />)}
        {field("conc", "Concurrency (1–32)", <input type="number" min={1} max={32} value={conc} onChange={(e) => setConc(e.target.value)} />)}
        {field("dur", "Duration (2–120s)", <input type="number" min={2} max={120} value={dur} onChange={(e) => setDur(e.target.value)} />)}
        {field("ramp", "Ramp-Up (s)", <input type="number" min={0} value={ramp} onChange={(e) => setRamp(e.target.value)} />)}

        {field("path", "Request Path", <input type="text" className="mono-input" value={path} onChange={(e) => setPath(e.target.value)} />, true)}

        <div className={`lo-field${show("fault") ? " invalid" : ""}`}>
          <label className="lo-fault">
            <input type="checkbox" checked={fault} onChange={(e) => setFault(e.target.checked)} />
            Fault injection
          </label>
          {fault && (
            <>
              <input type="number" min={1} value={faultAt} onChange={(e) => setFaultAt(e.target.value)} aria-label="Fault at second" />
              {show("fault") && <span className="lo-err">{v.fault}</span>}
            </>
          )}
        </div>
      </div>

      {serverError && <div className="banner error" style={{ marginTop: 12 }}>{serverError}</div>}

      <div className="lo-actions">
        <button type="submit" className="btn primary" data-tour="loadout-start" disabled={busy || workloads.length === 0}>
          {busy ? "Starting…" : "Start experiment"}
        </button>
        {touched && hasErrors && <span className="muted">Fix the highlighted fields.</span>}
      </div>
    </form>
  );
}
