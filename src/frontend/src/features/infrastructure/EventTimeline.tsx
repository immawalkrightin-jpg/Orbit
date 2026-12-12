import { useId, useMemo, useState } from 'react';
import { utcMs } from '../../shared/api';
import type { NodeEventDto } from '../../shared/types';

const EVENT_TONE: Record<NodeEventDto['eventType'], string> = {
  Registered: 'info',
  Reconnected: 'good',
  Degraded: 'warn',
  Offline: 'bad',
  Disconnected: 'neutral',
  CapabilitiesUpdated: 'info',
};

const timeFormat = new Intl.DateTimeFormat(undefined, {
  month: 'short', day: '2-digit', hour: '2-digit', minute: '2-digit', second: '2-digit',
});

export function formatLocal(utc: string) {
  const ms = utcMs(utc);
  return Number.isFinite(ms) ? timeFormat.format(ms) : utc;
}

interface EventTimelineProps {
  events: NodeEventDto[];
  nodeIds: string[];
}

export function EventTimeline({ events, nodeIds }: EventTimelineProps) {
  const [filter, setFilter] = useState('all');
  const selectId = useId();

  // Include nodes that only appear in events, so older history stays filterable.
  const options = useMemo(
    () => [...new Set([...nodeIds, ...events.map((e) => e.nodeId)])].sort((a, b) => a.localeCompare(b)),
    [nodeIds, events],
  );
  const visible = filter === 'all' ? events : events.filter((e) => e.nodeId === filter);

  return (
    <section className="panel timeline" aria-label="Cluster events">
      <header className="timeline-head">
        <h2>Live events</h2>
        <label htmlFor={selectId} className="sr-only">Filter events by node</label>
        <select id={selectId} value={filter} onChange={(e) => setFilter(e.target.value)}>
          <option value="all">All nodes</option>
          {options.map((id) => <option key={id} value={id}>{id}</option>)}
        </select>
      </header>
      {visible.length === 0 ? (
        <p className="muted">No events yet.</p>
      ) : (
        <ol className="events" aria-live="polite">
          {visible.map((event) => (
            <li key={event.id} className="event">
              <div className="event-head">
                <span className={`badge ${EVENT_TONE[event.eventType]}`}>{event.eventType}</span>
                <code className="muted">{event.nodeId}</code>
                <time className="muted num" dateTime={event.occurredAtUtc}>{formatLocal(event.occurredAtUtc)}</time>
              </div>
              <p className="event-message">{event.message}</p>
            </li>
          ))}
        </ol>
      )}
    </section>
  );
}
