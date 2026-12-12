import { useState, type FormEvent } from 'react';
import type { CreateWorkloadRequest, SchedulingStrategyName, WorkloadRuntime } from '../../shared/types';

interface FormValues {
  name: string;
  runtime: WorkloadRuntime;
  artifact: string;
  healthPath: string;
  minCpuCores: string;
  minRamMb: string;
  requiredCapabilities: string;
  exclusiveGpu: boolean;
  preferLowLoad: boolean;
  preferLowRtt: boolean;
  schedulingStrategy: SchedulingStrategyName;
}

const DEFAULTS: FormValues = {
  name: '',
  runtime: 'process',
  artifact: 'orbit-demo-workload',
  healthPath: '/health',
  minCpuCores: '1',
  minRamMb: '256',
  requiredCapabilities: '',
  exclusiveGpu: false,
  preferLowLoad: false,
  preferLowRtt: false,
  schedulingStrategy: 'ResourceAware',
};

const PRESETS: { label: string; hint: string; values: Partial<FormValues> }[] = [
  {
    label: 'General Demo API',
    hint: '1 CPU · 256 MB',
    values: {
      name: 'demo-api', runtime: 'process', artifact: 'orbit-demo-workload', minCpuCores: '1', minRamMb: '256',
      requiredCapabilities: '', exclusiveGpu: false, schedulingStrategy: 'ResourceAware',
    },
  },
  {
    label: 'GPU AI Inference',
    hint: '1 CPU · 512 MB · gpu.cuda',
    values: {
      name: 'gpu-inference', runtime: 'process', artifact: 'orbit-demo-workload', minCpuCores: '1', minRamMb: '512',
      requiredCapabilities: 'gpu.cuda', exclusiveGpu: true, schedulingStrategy: 'ResourceAware',
    },
  },
  {
    label: 'High-Memory Batch',
    hint: '2 CPU · 4096 MB · memory.tier',
    values: {
      name: 'highmem-batch', runtime: 'process', artifact: 'orbit-demo-workload', minCpuCores: '2', minRamMb: '4096',
      requiredCapabilities: 'memory.tier', exclusiveGpu: false, schedulingStrategy: 'FirstFit',
    },
  },
];

interface Props {
  /** Rejects with the server's error message on failure. */
  onCreate: (request: CreateWorkloadRequest) => Promise<void>;
}

export function CreateWorkloadForm({ onCreate }: Props) {
  const [open, setOpen] = useState(false);
  const [values, setValues] = useState<FormValues>(DEFAULTS);
  const [error, setError] = useState<string | null>(null);
  const [submitting, setSubmitting] = useState(false);

  const set = <K extends keyof FormValues>(key: K, value: FormValues[K]) =>
    setValues((prev) => ({ ...prev, [key]: value }));

  const applyPreset = (preset: Partial<FormValues>) => {
    setValues({ ...DEFAULTS, ...preset });
    setError(null);
  };

  const validate = (): CreateWorkloadRequest | string => {
    const name = values.name.trim();
    const artifact = values.artifact.trim();
    const cpu = Number(values.minCpuCores);
    const ram = Number(values.minRamMb);
    if (!name) return 'Name is required.';
    if (!artifact) return 'Artifact is required.';
    if (!Number.isInteger(cpu) || cpu < 1) return 'Min CPU cores must be a whole number of at least 1.';
    if (!Number.isInteger(ram) || ram < 32) return 'Min RAM must be a whole number of at least 32 MB.';
    const healthPath = values.healthPath.trim() || '/health';
    return {
      name,
      runtime: values.runtime,
      artifact,
      arguments: null,
      healthPath: healthPath.startsWith('/') ? healthPath : `/${healthPath}`,
      replicas: 1,
      minCpuCores: cpu,
      minRamMb: ram,
      requiredCapabilities: values.requiredCapabilities.split(',').map((c) => c.trim()).filter(Boolean),
      exclusiveGpu: values.exclusiveGpu,
      preferLowLoad: values.preferLowLoad,
      preferLowRtt: values.preferLowRtt,
      schedulingStrategy: values.schedulingStrategy,
    };
  };

  const submit = async (event: FormEvent) => {
    event.preventDefault();
    const result = validate();
    if (typeof result === 'string') {
      setError(result);
      return;
    }
    setSubmitting(true);
    setError(null);
    try {
      await onCreate(result);
      setValues(DEFAULTS);
      setOpen(false);
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e));
    } finally {
      setSubmitting(false);
    }
  };

  return (
    <section className="panel">
      <div className="panel-head">
        <div>
          <h2>Deployment Studio</h2>
          <p className="muted">Use the Project Profiler above to auto-calculate specs from a real repo or folder, or define a custom workload manually. Local process runs use orbit-demo-workload to model scaling safely without stressing your machine.</p>
        </div>
        <button type="button" className="btn" aria-expanded={open} onClick={() => setOpen((o) => !o)}>
          {open ? 'Close' : 'New workload'}
        </button>
      </div>

      {open && (
        <form className="studio-form" onSubmit={submit} noValidate>
          <div className="preset-row" role="group" aria-label="Presets">
            {PRESETS.map((preset) => (
              <button key={preset.label} type="button" className="preset" onClick={() => applyPreset(preset.values)}>
                <strong>{preset.label}</strong>
                <span className="muted">{preset.hint}</span>
              </button>
            ))}
          </div>

          <div className="form-grid">
            <label className="field">
              <span>Name</span>
              <input type="text" value={values.name} onChange={(e) => set('name', e.target.value)} />
            </label>
            <label className="field">
              <span>Runtime</span>
              <select value={values.runtime} onChange={(e) => set('runtime', e.target.value as WorkloadRuntime)}>
                <option value="process">process</option>
                <option value="docker">docker</option>
              </select>
            </label>
            <label className="field">
              <span>Artifact</span>
              <input type="text" value={values.artifact} onChange={(e) => set('artifact', e.target.value)} />
            </label>
            <label className="field">
              <span>Health path</span>
              <input type="text" value={values.healthPath} onChange={(e) => set('healthPath', e.target.value)} />
            </label>
            <label className="field">
              <span>Min CPU cores</span>
              <input type="number" min={1} value={values.minCpuCores} onChange={(e) => set('minCpuCores', e.target.value)} />
            </label>
            <label className="field">
              <span>Min RAM (MB)</span>
              <input type="number" min={32} value={values.minRamMb} onChange={(e) => set('minRamMb', e.target.value)} />
            </label>
            <label className="field wide">
              <span>Required capabilities (comma-separated)</span>
              <input
                type="text"
                placeholder="gpu.cuda, memory.tier"
                value={values.requiredCapabilities}
                onChange={(e) => set('requiredCapabilities', e.target.value)}
              />
            </label>
            <label className="field">
              <span>Scheduling strategy</span>
              <select
                value={values.schedulingStrategy}
                onChange={(e) => set('schedulingStrategy', e.target.value as SchedulingStrategyName)}
              >
                <option value="ResourceAware">ResourceAware</option>
                <option value="FirstFit">FirstFit</option>
                <option value="Predictive">Predictive (ML)</option>
              </select>
            </label>
          </div>

          <div className="check-row">
            <label className="check">
              <input type="checkbox" checked={values.exclusiveGpu} onChange={(e) => set('exclusiveGpu', e.target.checked)} />
              Exclusive GPU
            </label>
            <label className="check">
              <input type="checkbox" checked={values.preferLowLoad} onChange={(e) => set('preferLowLoad', e.target.checked)} />
              Prefer low load
            </label>
            <label className="check">
              <input type="checkbox" checked={values.preferLowRtt} onChange={(e) => set('preferLowRtt', e.target.checked)} />
              Prefer low RTT
            </label>
          </div>

          {error && <p className="error" role="alert">{error}</p>}

          <div className="form-actions">
            <button type="submit" className="btn primary" disabled={submitting}>
              {submitting ? 'Creating…' : 'Create workload'}
            </button>
          </div>
        </form>
      )}
    </section>
  );
}
