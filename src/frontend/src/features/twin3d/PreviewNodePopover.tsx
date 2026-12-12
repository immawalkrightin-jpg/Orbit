import { useEffect, useState } from 'react';
import type { CustomPreviewConfig, ServerArchetype } from './twinTypes';

interface PreviewNodePopoverProps {
  open: boolean;
  onClose: () => void;
  onAdd: (config: CustomPreviewConfig) => void;
}

const ARCHETYPE_OPTIONS: { id: ServerArchetype; label: string }[] = [
  { id: 'general', label: 'General' },
  { id: 'gpu', label: 'GPU' },
  { id: 'highmem', label: 'High-Mem' },
];

const CORE_OPTIONS = [4, 8, 16, 32, 64];
const RAM_OPTIONS = [8, 16, 32, 64, 128, 256];
const CAPABILITY_OPTIONS = ['gpu.cuda', 'memory.tier', 'video.hw_encode', 'storage.high_throughput'];

const DEFAULTS: Record<ServerArchetype, CustomPreviewConfig> = {
  general: { archetype: 'general', cores: 8, ramGb: 16, capabilities: [] },
  gpu: { archetype: 'gpu', cores: 16, ramGb: 32, capabilities: ['gpu.cuda'] },
  highmem: {
    archetype: 'highmem', cores: 32, ramGb: 128, capabilities: ['memory.tier', 'storage.high_throughput'],
  },
};

const cloneDefaults = (archetype: ServerArchetype): CustomPreviewConfig => ({
  ...DEFAULTS[archetype],
  capabilities: [...DEFAULTS[archetype].capabilities],
});

export default function PreviewNodePopover({ open, onClose, onAdd }: PreviewNodePopoverProps) {
  const [config, setConfig] = useState<CustomPreviewConfig>(() => cloneDefaults('general'));

  useEffect(() => {
    if (open) setConfig(cloneDefaults('general'));
  }, [open]);

  useEffect(() => {
    if (!open) return undefined;
    const onKey = (event: KeyboardEvent) => {
      if (event.key === 'Escape') onClose();
    };
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, [open, onClose]);

  if (!open) return null;

  const toggleCapability = (key: string) =>
    setConfig((previous) => ({
      ...previous,
      capabilities: previous.capabilities.includes(key)
        ? previous.capabilities.filter((item) => item !== key)
        : [...previous.capabilities, key],
    }));

  const handleAdd = () => {
    onAdd({ ...config, capabilities: [...config.capabilities] });
    onClose();
  };

  return (
    <div className="twin-preview-popover" role="dialog" aria-label="Configure preview node">
      <div className="twin-preview-popover-head">
        <strong>Configure Preview Node</strong>
        <button type="button" className="twin-close" onClick={onClose} aria-label="Cancel">{'\u00d7'}</button>
      </div>

      <div className="twin-preview-row">
        <span className="twin-preview-label">Archetype</span>
        <div className="twin-preview-seg">
          {ARCHETYPE_OPTIONS.map((option) => (
            <button
              key={option.id}
              type="button"
              className={`twin-btn tiny${config.archetype === option.id ? ' active' : ''}`}
              aria-pressed={config.archetype === option.id}
              onClick={() => setConfig(cloneDefaults(option.id))}
            >
              {option.label}
            </button>
          ))}
        </div>
      </div>

      <div className="twin-preview-grid">
        <label className="twin-preview-field">
          <span className="twin-preview-label">CPU Cores</span>
          <select
            className="twin-select"
            value={config.cores}
            onChange={(event) => setConfig((previous) => ({ ...previous, cores: Number(event.target.value) }))}
          >
            {CORE_OPTIONS.map((value) => <option key={value} value={value}>{value}</option>)}
          </select>
        </label>
        <label className="twin-preview-field">
          <span className="twin-preview-label">RAM (GB)</span>
          <select
            className="twin-select"
            value={config.ramGb}
            onChange={(event) => setConfig((previous) => ({ ...previous, ramGb: Number(event.target.value) }))}
          >
            {RAM_OPTIONS.map((value) => <option key={value} value={value}>{value}</option>)}
          </select>
        </label>
      </div>

      <div className="twin-preview-row">
        <span className="twin-preview-label">Capabilities</span>
        <div className="twin-preview-caps">
          {CAPABILITY_OPTIONS.map((key) => (
            <label key={key} className="twin-preview-check">
              <input
                type="checkbox"
                checked={config.capabilities.includes(key)}
                onChange={() => toggleCapability(key)}
              />
              <span>{key}</span>
            </label>
          ))}
        </div>
      </div>

      <div className="twin-preview-actions">
        <button type="button" className="twin-btn primary" onClick={handleAdd}>Add Server</button>
        <button type="button" className="twin-btn" onClick={onClose}>Cancel</button>
      </div>
    </div>
  );
}
