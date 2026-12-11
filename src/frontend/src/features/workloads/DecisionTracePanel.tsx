import { useState } from 'react';
import { utcMs } from '../../shared/api';
import type { NodeEvaluationDto, PlacementDecisionDto } from '../../shared/types';

interface Props {
  workloadName: string | null;
  decisions: PlacementDecisionDto[];
  onClose: () => void;
}

const formatScore = (value: number) => (Number.isInteger(value) ? String(value) : value.toFixed(1));
const formatTime = (iso: string) => new Date(utcMs(iso)).toLocaleString();

// Eligible nodes first (best score on top), then rejected ones.
const orderEvaluations = (evaluations: NodeEvaluationDto[]) =>
  [...evaluations].sort((a, b) =>
    Number(b.eligible) - Number(a.eligible)
    || (b.score ?? -Infinity) - (a.score ?? -Infinity)
    || a.nodeId.localeCompare(b.nodeId));

export function DecisionTracePanel({ workloadName, decisions, onClose }: Props) {
  const [selectedId, setSelectedId] = useState<string | null>(null);
  const decision = decisions.find((d) => d.decisionId === selectedId) ?? decisions[0];
  if (!decision) return null;

  return (
    <section className="panel trace">
      <div className="panel-head">
        <div>
          <h2>Scheduler decision trace{workloadName ? ` · ${workloadName}` : ''}</h2>
          <p className="muted">{formatTime(decision.decidedAtUtc)}</p>
        </div>
        <div className="head-actions">
          {decisions.length > 1 && (
            <select
              aria-label="Select decision"
              value={decision.decisionId}
              onChange={(e) => setSelectedId(e.target.value)}
            >
              {decisions.map((d) => (
                <option key={d.decisionId} value={d.decisionId}>
                  {new Date(utcMs(d.decidedAtUtc)).toLocaleTimeString()} · {d.strategyName} · {d.succeeded ? 'Succeeded' : 'Failed'}
                </option>
              ))}
            </select>
          )}
          <button type="button" className="icon-btn" aria-label="Close trace" onClick={onClose}>×</button>
        </div>
      </div>

      <div className="trace-head">
        <span className="badge info">{decision.strategyName}</span>
        <span className={`pill ${decision.succeeded ? 'good' : 'bad'}`}>{decision.succeeded ? 'Succeeded' : 'Failed'}</span>
        <span className="muted">Selected node:</span>
        <span className="num strong">{decision.selectedNodeId ?? 'None'}</span>
      </div>
      <p className="trace-summary">{decision.summary}</p>

      <ul className="trace-list">
        {orderEvaluations(decision.evaluations).map((evaluation) => {
          const winner = evaluation.nodeId === decision.selectedNodeId;
          return (
            <li
              key={evaluation.nodeId}
              className={`trace-node ${evaluation.eligible ? 'eligible' : 'rejected'}${winner ? ' winner' : ''}`}
            >
              <div className="trace-node-head">
                <span className="num strong">{evaluation.nodeId}</span>
                <span className={`badge ${evaluation.eligible ? 'ok' : 'no'}`}>
                  {evaluation.eligible ? 'Eligible' : 'Rejected'}
                </span>
                {winner && <span className="badge win">Selected</span>}
                {evaluation.eligible && evaluation.score !== null && (
                  <span className="trace-score num">score {formatScore(evaluation.score)}</span>
                )}
              </div>

              {evaluation.eligible ? (
                <div className="chips">
                  {Object.entries(evaluation.scoreBreakdown).map(([factor, value]) => (
                    <span key={factor} className="chip real">
                      <span className="chip-key">{factor}:</span> {formatScore(value)}
                    </span>
                  ))}
                </div>
              ) : (
                <ul className="reasons">
                  {evaluation.rejectionReasons.map((reason) => <li key={reason}>{reason}</li>)}
                </ul>
              )}
            </li>
          );
        })}
        {decision.evaluations.length === 0 && <li className="muted">No nodes were evaluated.</li>}
      </ul>
    </section>
  );
}
