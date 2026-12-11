using System;
using System.Collections.Concurrent;

namespace Orbit.Domain.Routing;

public sealed class InstanceCircuitBreaker
{
    private sealed class Entry
    {
        public readonly object Gate = new();
        public CircuitState State = CircuitState.Closed;
        public int ConsecutiveFailures;
        public DateTimeOffset OpenedUntilUtc;
        public bool HalfOpenProbeInFlight;
    }

    private readonly ConcurrentDictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private readonly int _failureThreshold;
    private readonly TimeSpan _openDuration;
    private readonly Func<DateTimeOffset> _clock;

    public InstanceCircuitBreaker(int failureThreshold = 3, TimeSpan? openDuration = null, Func<DateTimeOffset>? clock = null)
    {
        _failureThreshold = Math.Max(1, failureThreshold);
        _openDuration = openDuration ?? TimeSpan.FromSeconds(10);
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    public CircuitState GetState(string instanceId)
    {
        if (!_entries.TryGetValue(instanceId, out var entry)) return CircuitState.Closed;

        lock (entry.Gate)
        {
            if (entry.State == CircuitState.Open && _clock() >= entry.OpenedUntilUtc)
                return CircuitState.HalfOpen;
            return entry.State;
        }
    }

    public bool TryAcquirePermission(string instanceId)
    {
        var entry = _entries.GetOrAdd(instanceId, _ => new Entry());

        lock (entry.Gate)
        {
            switch (entry.State)
            {
                case CircuitState.Closed:
                    return true;
                case CircuitState.Open:
                    if (_clock() < entry.OpenedUntilUtc) return false;
                    entry.State = CircuitState.HalfOpen;
                    entry.HalfOpenProbeInFlight = true;
                    return true;
                default:
                    if (entry.HalfOpenProbeInFlight) return false;
                    entry.HalfOpenProbeInFlight = true;
                    return true;
            }
        }
    }

    public void RecordSuccess(string instanceId)
    {
        var entry = _entries.GetOrAdd(instanceId, _ => new Entry());

        lock (entry.Gate)
        {
            entry.ConsecutiveFailures = 0;
            entry.State = CircuitState.Closed;
            entry.HalfOpenProbeInFlight = false;
        }
    }

    public void RecordFailure(string instanceId)
    {
        var entry = _entries.GetOrAdd(instanceId, _ => new Entry());

        lock (entry.Gate)
        {
            var now = _clock();

            if (entry.State == CircuitState.HalfOpen || (entry.State == CircuitState.Open && now >= entry.OpenedUntilUtc))
            {
                Open(entry, now);
                return;
            }

            if (entry.State == CircuitState.Closed)
            {
                entry.ConsecutiveFailures++;
                if (entry.ConsecutiveFailures >= _failureThreshold)
                    Open(entry, now);
            }
        }
    }

    public void Remove(string instanceId)
    {
        _entries.TryRemove(instanceId, out _);
    }

    private void Open(Entry entry, DateTimeOffset now)
    {
        entry.State = CircuitState.Open;
        entry.OpenedUntilUtc = now + _openDuration;
        entry.HalfOpenProbeInFlight = false;
    }
}
