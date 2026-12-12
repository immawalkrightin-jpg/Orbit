import { useCallback, useEffect, useRef, useState } from 'react';
import type { KeyboardEvent as ReactKeyboardEvent } from 'react';
import { deployWorkload, stopDeployment, updateRoutingPolicy } from '../../shared/api';
import { emitTutorialAction } from '../../shared/tutorialBus';
import type {
  PlacementDecisionDto,
  RoutingStrategyName,
  SchedulingStrategyName,
  WorkloadSummaryDto,
} from '../../shared/types';
import type { NodeCableCounts, PeerLinkSpec, ServerArchetype, TwinAudioMode, TwinNodeModel } from './twinTypes';

export type TerminalTone = 'cmd' | 'ok' | 'info' | 'warn' | 'err';

export interface OrbitTerminalProps {
  open: boolean;
  onToggle: () => void;
  nodes: TwinNodeModel[];
  workloads: WorkloadSummaryDto[];
  cableCounts: Record<string, NodeCableCounts>;
  peerLinks: PeerLinkSpec[];
  dataFlowActive: boolean;
  audioMode: TwinAudioMode;
  onSelectNode: (nodeId: string | null) => void;
  onAddPreview: (archetype?: ServerArchetype) => string;
  onRemovePreview: () => string;
  onClearPreviews: () => string;
  onLinkNodes: (fromQuery: string, toQuery: string) => string;
  onUnlinkNodes: (fromQuery: string, toQuery: string) => string;
  onStartFlow: (workloadQuery?: string, rps?: number) => Promise<string>;
  onStopFlow: () => string;
  onRunWhatIf: (target: string, strategy?: SchedulingStrategyName) => Promise<string>;
  onClearWhatIf: () => void;
  onSetAudioMode: (mode: TwinAudioMode | 'auto') => string;
  onRefreshData: () => Promise<void>;
}

export interface TerminalContext {
  props: OrbitTerminalProps;
  print: (text: string, tone?: TerminalTone) => void;
  clear: () => void;
}

/** A terminal command. Stage 6 (MLOps / AI) commands plug in by adding entries to COMMANDS. */
export interface CommandHandler {
  usage: string;
  summary: string;
  run: (args: string[], ctx: TerminalContext) => void | Promise<void>;
}

interface TerminalLine {
  id: number;
  tone: TerminalTone;
  text: string;
}

const WELCOME = 'ORBIT Console v0.5 \u2014 type "help" for commands (press ` to toggle)';
const MAX_LINES = 400;
const MAX_HISTORY = 100;
const ARCHETYPES: ServerArchetype[] = ['general', 'gpu', 'highmem'];

const SCHEDULING: Record<string, SchedulingStrategyName> = {
  firstfit: 'FirstFit',
  ff: 'FirstFit',
  resourceaware: 'ResourceAware',
  ra: 'ResourceAware',
};

const ROUTING: Record<string, RoutingStrategyName> = {
  roundrobin: 'RoundRobin',
  rr: 'RoundRobin',
  leastconnections: 'LeastConnections',
  lc: 'LeastConnections',
  infrastructureaware: 'InfrastructureAware',
  ia: 'InfrastructureAware',
};

const THEMES: Record<string, TwinAudioMode | 'auto'> = {
  shallows: 'shallows',
  simulation: 'simulation',
  sim: 'simulation',
  aichat: 'ai-chat',
  ai: 'ai-chat',
  auto: 'auto',
};

const ALIASES: Record<string, string> = {
  '?': 'help',
  cls: 'clear',
  ls: 'nodes',
  wl: 'workloads',
};

const hasKey = (table: object, key: string) => Object.prototype.hasOwnProperty.call(table, key);

function lookup<T>(table: Record<string, T>, raw: string | undefined): T | undefined {
  if (raw === undefined) return undefined;
  const key = raw.toLowerCase().replace(/[\s_-]/g, '');
  return hasKey(table, key) ? table[key] : undefined;
}

/** Pops a trailing argument off `args` when it parses against `table`. */
function splitTrailing<T>(args: string[], table: Record<string, T>): { rest: string[]; value?: T } {
  if (args.length === 0) return { rest: [] };
  const value = lookup(table, args[args.length - 1]);
  return value === undefined ? { rest: args } : { rest: args.slice(0, -1), value };
}

function errorMessage(error: unknown): string {
  if (error instanceof Error) return error.message;
  if (typeof error === 'string') return error;
  return 'Unexpected error';
}

function asRecord(value: unknown): Record<string, unknown> | null {
  return value !== null && typeof value === 'object' ? (value as Record<string, unknown>) : null;
}

/** Finds a placement decision in a deploy response or a 409 error payload, whatever its wrapping. */
function extractDecision(value: unknown, depth = 0): PlacementDecisionDto | null {
  const record = asRecord(value);
  if (!record || depth > 2) return null;
  if (Array.isArray(record.evaluations) && 'succeeded' in record) return record as unknown as PlacementDecisionDto;
  for (const key of ['decision', 'placement', 'body', 'data', 'details', 'response']) {
    const found = extractDecision(record[key], depth + 1);
    if (found) return found;
  }
  return null;
}

function toneFor(message: string): TerminalTone {
  return /\b(no |not |cannot|can't|unknown|limit|failed|falling back|0 running)/i.test(message) ? 'warn' : 'ok';
}

const nodeName = (nodes: TwinNodeModel[], nodeId: string | null | undefined) => {
  if (!nodeId) return '\u2014';
  return nodes.find((node) => node.nodeId === nodeId)?.displayName ?? nodeId;
};

const fmtScore = (score: number | null | undefined) =>
  score === null || score === undefined || !Number.isFinite(score) ? '\u2014' : score.toFixed(2);

function formatTable(rows: string[][], alignRight: boolean[]): string[] {
  const widths = rows[0].map((_, column) => Math.max(...rows.map((row) => row[column].length)));
  return rows.map((row) =>
    row
      .map((cell, column) => (alignRight[column] ? cell.padStart(widths[column]) : cell.padEnd(widths[column])))
      .join('  ')
      .trimEnd(),
  );
}

function findWorkloads(workloads: WorkloadSummaryDto[], query: string): WorkloadSummaryDto[] {
  const q = query.trim().toLowerCase();
  if (!q) return [];
  const exact = workloads.filter((w) => w.workloadId.toLowerCase() === q || w.name.toLowerCase() === q);
  if (exact.length > 0) return exact;
  return workloads.filter((w) => w.name.toLowerCase().startsWith(q) || w.workloadId.toLowerCase().startsWith(q));
}

function resolveWorkload(ctx: TerminalContext, query: string): WorkloadSummaryDto | null {
  const matches = findWorkloads(ctx.props.workloads, query);
  if (matches.length === 1) return matches[0];
  if (matches.length === 0) ctx.print(`No workload matches "${query}". Try "workloads".`, 'err');
  else ctx.print(`"${query}" is ambiguous: ${matches.map((m) => m.name).join(', ')}`, 'warn');
  return null;
}

function describeDecision(ctx: TerminalContext, decision: PlacementDecisionDto) {
  const { nodes } = ctx.props;
  if (decision.succeeded && decision.selectedNodeId) {
    ctx.print(`\u2714 ${decision.strategyName}: placed on ${nodeName(nodes, decision.selectedNodeId)}`, 'ok');
  } else {
    ctx.print(`\u2716 ${decision.strategyName}: placement failed`, 'err');
  }
  if (decision.summary) ctx.print(`  ${decision.summary}`, 'info');
  for (const evaluation of decision.evaluations) {
    const name = nodeName(nodes, evaluation.nodeId);
    if (evaluation.eligible) {
      const winner = evaluation.nodeId === decision.selectedNodeId;
      ctx.print(`  ${winner ? '\u2605' : '\u00b7'} ${name}  score ${fmtScore(evaluation.score)}`, winner ? 'ok' : 'info');
    } else {
      ctx.print(`  \u2717 ${name}: ${evaluation.rejectionReasons.join('; ') || 'rejected'}`, 'warn');
    }
  }
}

const COMMANDS: Record<string, CommandHandler> = {
  help: {
    usage: 'help',
    summary: 'List all commands',
    run: (_args, ctx) => {
      const entries = Object.values(COMMANDS);
      const width = Math.max(...entries.map((entry) => entry.usage.length));
      ctx.print('Available commands:', 'info');
      entries.forEach((entry) => ctx.print(`  ${entry.usage.padEnd(width)}  ${entry.summary}`, 'info'));
      ctx.print('Keys: \u2191/\u2193 history \u00b7 Tab complete \u00b7 Enter run \u00b7 Esc close', 'info');
    },
  },
  clear: {
    usage: 'clear',
    summary: 'Clear the output',
    run: (_args, ctx) => ctx.clear(),
  },
  nodes: {
    usage: 'nodes',
    summary: 'List real + preview nodes with live load and cables',
    run: (_args, ctx) => {
      const { nodes, cableCounts } = ctx.props;
      if (nodes.length === 0) {
        ctx.print('No nodes registered. Try "preview add".', 'warn');
        return;
      }
      const rows = [['NODE ID', 'STATUS', 'CPU', 'RAM', 'RTT', 'INST', 'CABLES']];
      nodes.forEach((node) => {
        const ram = node.totalRamMb > 0 ? (node.liveUsedRamMb / node.totalRamMb) * 100 : 0;
        rows.push([
          `${node.nodeId}${node.isPreview ? '*' : ''}`,
          node.status,
          `${node.liveCpuPercent.toFixed(0)}%`,
          `${ram.toFixed(0)}%`,
          node.liveRttMs === null || node.liveRttMs === undefined ? '\u2014' : `${node.liveRttMs.toFixed(1)}ms`,
          String(node.activeInstances.length),
          String(cableCounts[node.nodeId]?.total ?? 0)
            + ((cableCounts[node.nodeId]?.peer ?? 0) > 0 ? ` (${cableCounts[node.nodeId].peer} peer)` : ''),
        ]);
      });
      const lines = formatTable(rows, [false, false, true, true, true, true, true]);
      ctx.print(lines[0], 'cmd');
      lines.slice(1).forEach((line, index) => {
        const status = nodes[index].status.toLowerCase();
        ctx.print(line, status === 'online' ? 'ok' : status === 'degraded' ? 'warn' : 'err');
      });
      const previews = nodes.filter((node) => node.isPreview).length;
      ctx.print(`${nodes.length} nodes (${nodes.length - previews} real, ${previews} preview) \u00b7 * = preview`, 'info');
    },
  },
  inspect: {
    usage: 'inspect <nodeId>',
    summary: 'Open the server inspector (exact or prefix match)',
    run: (args, ctx) => {
      const q = args.join(' ').trim().toLowerCase();
      if (!q) {
        ctx.print('Usage: inspect <nodeId>', 'warn');
        return;
      }
      const { nodes } = ctx.props;
      let matches = nodes.filter((n) => n.nodeId.toLowerCase() === q || n.displayName.toLowerCase() === q);
      if (matches.length === 0) {
        matches = nodes.filter((n) => n.nodeId.toLowerCase().startsWith(q) || n.displayName.toLowerCase().startsWith(q));
      }
      if (matches.length === 0) {
        ctx.print(`No node matches "${q}". Try "nodes".`, 'err');
      } else if (matches.length > 1) {
        ctx.print(`"${q}" is ambiguous: ${matches.map((m) => m.nodeId).join(', ')}`, 'warn');
      } else {
        ctx.props.onSelectNode(matches[0].nodeId);
        ctx.print(`Inspecting ${matches[0].displayName} (${matches[0].nodeId})`, 'ok');
      }
    },
  },
  workloads: {
    usage: 'workloads',
    summary: 'List registered workloads',
    run: (_args, ctx) => {
      const { workloads } = ctx.props;
      if (workloads.length === 0) {
        ctx.print('No workloads registered.', 'warn');
        return;
      }
      const rows = [['NAME', 'ID', 'ACTIVE', 'STRATEGY', 'GPU']];
      workloads.forEach((w) =>
        rows.push([w.name, w.workloadId, String(w.activeInstances), String(w.schedulingStrategy), w.exclusiveGpu ? 'excl' : '\u2014']));
      const lines = formatTable(rows, [false, false, true, false, false]);
      ctx.print(lines[0], 'cmd');
      lines.slice(1).forEach((line, index) => ctx.print(line, workloads[index].activeInstances > 0 ? 'ok' : 'info'));
    },
  },
  deploy: {
    usage: 'deploy <workload> [FirstFit|ResourceAware]',
    summary: 'Deploy a workload and show the placement decision',
    run: async (args, ctx) => {
      const { rest, value: strategy } = splitTrailing(args, SCHEDULING);
      if (rest.length === 0) {
        ctx.print('Usage: deploy <workloadName|id> [FirstFit|ResourceAware]', 'warn');
        return;
      }
      const workload = resolveWorkload(ctx, rest.join(' '));
      if (!workload) return;
      ctx.print(`Deploying ${workload.name}${strategy ? ` with ${strategy}` : ''}\u2026`, 'info');
      try {
        const response: unknown = await deployWorkload(workload.workloadId, strategy ?? null);
        const decision = extractDecision(response);
        if (decision) describeDecision(ctx, decision);
        const record = asRecord(response);
        const instance = asRecord(record?.instance) ?? asRecord(record?.deployment);
        if (instance && typeof instance.instanceId === 'string') {
          ctx.print(
            `Instance ${String(instance.instanceId)} \u2192 ${nodeName(ctx.props.nodes, String(instance.nodeId ?? ''))} [${String(instance.status ?? 'Pending')}]`,
            'ok',
          );
        }
        if (!decision && !instance) ctx.print(`Deploy request accepted for ${workload.name}.`, 'ok');
      } catch (error) {
        const record = asRecord(error);
        const status = record?.status ?? record?.statusCode;
        ctx.print(`Deploy failed${status === 409 ? ' (409 \u2014 no eligible node)' : ''}: ${errorMessage(error)}`, 'err');
        const decision = extractDecision(error);
        if (decision) describeDecision(ctx, decision);
      }
      await ctx.props.onRefreshData();
    },
  },
  stop: {
    usage: 'stop <instanceId>',
    summary: 'Stop a running deployment instance (prefix ok)',
    run: async (args, ctx) => {
      const raw = args[0];
      if (!raw) {
        ctx.print('Usage: stop <instanceId>', 'warn');
        return;
      }
      const q = raw.toLowerCase();
      const all = ctx.props.nodes.flatMap((node) => node.activeInstances);
      const exact = all.filter((i) => i.instanceId.toLowerCase() === q);
      const matches = exact.length > 0 ? exact : all.filter((i) => i.instanceId.toLowerCase().startsWith(q));
      if (matches.length > 1) {
        ctx.print(`"${raw}" is ambiguous: ${matches.map((m) => m.instanceId).join(', ')}`, 'warn');
        return;
      }
      const instanceId = matches[0]?.instanceId ?? raw;
      ctx.print(`Stopping ${instanceId}\u2026`, 'info');
      const updated = await stopDeployment(instanceId);
      ctx.print(`Instance ${updated.instanceId} (${updated.workloadName}) \u2192 ${updated.status}`, 'ok');
      await ctx.props.onRefreshData();
    },
  },
  route: {
    usage: 'route <workload> <RoundRobin|LeastConnections|InfrastructureAware>',
    summary: 'Change a workload\'s routing strategy',
    run: async (args, ctx) => {
      const { rest, value: strategy } = splitTrailing(args, ROUTING);
      if (!strategy || rest.length === 0) {
        ctx.print('Usage: route <workloadName|id> <RoundRobin|LeastConnections|InfrastructureAware>', 'warn');
        return;
      }
      const workload = resolveWorkload(ctx, rest.join(' '));
      if (!workload) return;
      await updateRoutingPolicy(workload.workloadId, strategy);
      ctx.print(`Routing for ${workload.name} \u2192 ${strategy}`, 'ok');
      await ctx.props.onRefreshData();
    },
  },
  whatif: {
    usage: 'whatif <workload|gpu|general|highmem|clear> [FirstFit|ResourceAware]',
    summary: 'Dry-run placement overlay (no deployment)',
    run: async (args, ctx) => {
      const first = args[0]?.toLowerCase();
      if (!first) {
        ctx.print('Usage: whatif <workloadName|id|gpu|general|highmem|clear> [FirstFit|ResourceAware]', 'warn');
        return;
      }
      if (first === 'clear' || first === 'off') {
        ctx.props.onClearWhatIf();
        ctx.print('What-if overlay cleared.', 'ok');
        return;
      }
      const { rest, value: strategy } = splitTrailing(args, SCHEDULING);
      const target = rest.join(' ');
      ctx.print(`Dry-run placement for ${target}${strategy ? ` (${strategy})` : ''}\u2026`, 'info');
      const message = await ctx.props.onRunWhatIf(target, strategy);
      ctx.print(message, toneFor(message));
    },
  },
  flow: {
    usage: 'flow start [workload] [rps] | flow stop',
    summary: 'Start/stop the data flow simulation',
    run: async (args, ctx) => {
      const sub = args[0]?.toLowerCase();
      if (sub === 'start') {
        const rest = args.slice(1);
        let rps: number | undefined;
        if (rest.length > 0 && /^\d+(\.\d+)?$/.test(rest[rest.length - 1])) rps = Number(rest.pop());
        const message = await ctx.props.onStartFlow(rest.length > 0 ? rest.join(' ') : undefined, rps);
        ctx.print(message, toneFor(message));
      } else if (sub === 'stop') {
        ctx.print(ctx.props.onStopFlow(), 'ok');
      } else if (!sub || sub === 'status') {
        ctx.print(`Data flow is ${ctx.props.dataFlowActive ? 'ACTIVE' : 'off'}.`, 'info');
      } else {
        ctx.print('Usage: flow start [workloadName] [rps] | flow stop', 'warn');
      }
    },
  },
  preview: {
    usage: 'preview add [general|gpu|highmem] | remove | clear',
    summary: 'Manage simulated preview nodes',
    run: (args, ctx) => {
      const sub = args[0]?.toLowerCase();
      let message: string;
      if (sub === 'add') {
        const archetype = args[1]?.toLowerCase();
        if (archetype && !ARCHETYPES.includes(archetype as ServerArchetype)) {
          ctx.print(`Unknown archetype "${archetype}". Use general, gpu or highmem.`, 'err');
          return;
        }
        message = ctx.props.onAddPreview(archetype as ServerArchetype | undefined);
      } else if (sub === 'remove') {
        message = ctx.props.onRemovePreview();
      } else if (sub === 'clear') {
        message = ctx.props.onClearPreviews();
      } else {
        ctx.print('Usage: preview add [general|gpu|highmem] | preview remove | preview clear', 'warn');
        return;
      }
      ctx.print(message, toneFor(message));
    },
  },
  links: {
    usage: 'links',
    summary: 'List Server \u2194 Server peer cables',
    run: (_args, ctx) => {
      const { peerLinks, nodes } = ctx.props;
      if (peerLinks.length === 0) {
        ctx.print("No peer links. Use 'link <nodeA> <nodeB>'.", 'warn');
        return;
      }
      ctx.print(`${peerLinks.length} peer link${peerLinks.length === 1 ? '' : 's'}:`, 'info');
      peerLinks.forEach((link) =>
        ctx.print(`  ${nodeName(nodes, link.fromNodeId)} \u2194 ${nodeName(nodes, link.toNodeId)}  [${link.id}]`, 'ok'));
    },
  },
  link: {
    usage: 'link <nodeA> <nodeB>',
    summary: 'Connect two servers with an East-West peer cable',
    run: (args, ctx) => {
      if (args.length < 2) {
        ctx.print('Usage: link <nodeA> <nodeB>', 'warn');
        return;
      }
      const message = ctx.props.onLinkNodes(args[0], args[1]);
      ctx.print(message, toneFor(message));
    },
  },
  unlink: {
    usage: 'unlink <nodeA> <nodeB>',
    summary: 'Remove the peer cable between two servers',
    run: (args, ctx) => {
      if (args.length < 2) {
        ctx.print('Usage: unlink <nodeA> <nodeB>', 'warn');
        return;
      }
      const message = ctx.props.onUnlinkNodes(args[0], args[1]);
      ctx.print(message, toneFor(message));
    },
  },
  theme: {
    usage: 'theme <shallows|simulation|aichat|auto>',
    summary: 'Set the twin theme / audio mode',
    run: (args, ctx) => {
      const mode = lookup(THEMES, args[0]);
      if (!mode) {
        ctx.print(`Usage: theme <shallows|simulation|aichat|auto> (current: ${ctx.props.audioMode})`, 'warn');
        return;
      }
      ctx.print(ctx.props.onSetAudioMode(mode), 'ok');
    },
  },
  refresh: {
    usage: 'refresh',
    summary: 'Re-fetch deployments, workloads and routing stats',
    run: async (_args, ctx) => {
      await ctx.props.onRefreshData();
      ctx.print('Cluster data refreshed.', 'ok');
    },
  },
};

export default function OrbitTerminal(props: OrbitTerminalProps) {
  const { open, onToggle, nodes, dataFlowActive, audioMode } = props;

  const propsRef = useRef(props);
  const outputRef = useRef<HTMLDivElement>(null);
  const inputRef = useRef<HTMLInputElement>(null);
  const lineIdRef = useRef(1);
  const historyRef = useRef<string[]>([]);
  const historyIndexRef = useRef(-1);
  const draftRef = useRef('');

  const [lines, setLines] = useState<TerminalLine[]>(() => [{ id: 0, tone: 'info', text: WELCOME }]);
  const [input, setInput] = useState('');
  const [busy, setBusy] = useState(false);

  useEffect(() => {
    propsRef.current = props;
  });

  useEffect(() => {
    if (!open) return undefined;
    const frame = window.requestAnimationFrame(() => inputRef.current?.focus());
    return () => window.cancelAnimationFrame(frame);
  }, [open]);

  useEffect(() => {
    const output = outputRef.current;
    if (output) output.scrollTop = output.scrollHeight;
  }, [lines, busy, open]);

  const print = useCallback((text: string, tone: TerminalTone = 'info') => {
    const id = lineIdRef.current;
    lineIdRef.current += 1;
    setLines((previous) => [...previous, { id, tone, text }].slice(-MAX_LINES));
  }, []);

  const clear = useCallback(() => setLines([]), []);

  const execute = useCallback(async (raw: string) => {
    const trimmed = raw.trim();
    if (!trimmed) return;
    emitTutorialAction('twin-terminal-command');
    print(`orbit> ${trimmed}`, 'cmd');

    const history = historyRef.current;
    if (history[history.length - 1] !== trimmed) history.push(trimmed);
    if (history.length > MAX_HISTORY) history.shift();
    historyIndexRef.current = -1;
    draftRef.current = '';

    const [name, ...args] = trimmed.split(/\s+/);
    const lowered = name.toLowerCase();
    const key = hasKey(ALIASES, lowered) ? ALIASES[lowered] : lowered;
    if (!hasKey(COMMANDS, key)) {
      print(`Unknown command "${name}". Type "help".`, 'err');
      return;
    }

    const ctx: TerminalContext = { props: propsRef.current, print, clear };
    try {
      const result = COMMANDS[key].run(args, ctx);
      if (result instanceof Promise) {
        setBusy(true);
        await result;
      }
    } catch (error) {
      print(errorMessage(error), 'err');
    } finally {
      setBusy(false);
    }
  }, [print, clear]);

  const handleKeyDown = (event: ReactKeyboardEvent<HTMLInputElement>) => {
    const history = historyRef.current;
    if (event.key === 'Enter') {
      event.preventDefault();
      if (busy) return;
      const command = input;
      setInput('');
      void execute(command);
    } else if (event.key === 'ArrowUp') {
      if (history.length === 0) return;
      event.preventDefault();
      if (historyIndexRef.current === -1) {
        draftRef.current = input;
        historyIndexRef.current = history.length - 1;
      } else {
        historyIndexRef.current = Math.max(0, historyIndexRef.current - 1);
      }
      setInput(history[historyIndexRef.current]);
    } else if (event.key === 'ArrowDown') {
      if (historyIndexRef.current === -1) return;
      event.preventDefault();
      historyIndexRef.current += 1;
      if (historyIndexRef.current >= history.length) {
        historyIndexRef.current = -1;
        setInput(draftRef.current);
      } else {
        setInput(history[historyIndexRef.current]);
      }
    } else if (event.key === 'Tab') {
      event.preventDefault();
      const partial = input.trimStart().toLowerCase();
      if (!partial || partial.includes(' ')) return;
      const candidates = Object.keys(COMMANDS).filter((command) => command.startsWith(partial));
      if (candidates.length === 1) setInput(`${candidates[0]} `);
      else if (candidates.length > 1) print(candidates.join('  '), 'info');
    } else if (event.key === 'Escape' || (event.key === '`' && input === '')) {
      event.preventDefault();
      onToggle();
    }
  };

  const focusInput = () => {
    if (window.getSelection()?.toString()) return;
    inputRef.current?.focus();
  };

  if (!open) return null;

  return (
    <section className="twin-terminal" aria-label="ORBIT console">
      <header className="twin-terminal-head">
        <span className="twin-terminal-title"><i className="twin-terminal-dot" />ORBIT Console</span>
        <span className="twin-terminal-meta">
          {nodes.length} nodes {'\u00b7'} flow {dataFlowActive ? 'active' : 'off'} {'\u00b7'} {audioMode}
        </span>
        <button type="button" className="twin-close" onClick={onToggle} aria-label="Close terminal">{'\u00d7'}</button>
      </header>
      <div className="twin-terminal-output" ref={outputRef} onClick={focusInput} role="log" aria-live="polite">
        {lines.map((line) => (
          <div key={line.id} className={`term-line term-${line.tone}`}>{line.text}</div>
        ))}
        {busy && <div className="term-line term-info term-busy">working{'\u2026'}</div>}
      </div>
      <div className="twin-terminal-prompt">
        <span className="twin-terminal-caret">orbit&gt;</span>
        <input
          ref={inputRef}
          value={input}
          onChange={(event) => {
            setInput(event.target.value);
            historyIndexRef.current = -1;
          }}
          onKeyDown={handleKeyDown}
          placeholder={busy ? 'running\u2026' : 'type a command'}
          spellCheck={false}
          autoComplete="off"
          autoCapitalize="off"
          aria-label="Terminal command"
        />
      </div>
    </section>
  );
}
