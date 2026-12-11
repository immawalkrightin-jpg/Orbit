using System;
using System.Collections.Concurrent;
using System.Threading;

namespace Orbit.Domain.Routing;

public sealed class InstanceMetricsTracker
{
    private const double EwmaAlpha = 0.3;
    private const int SampleCapacity = 200;

    private sealed class MetricsEntry
    {
        public readonly object Gate = new();
        public int Active;
        public long TotalRequests;
        public long TotalErrors;
        public double? Ewma;
        public readonly double[] Samples = new double[SampleCapacity];
        public int SampleCount;
        public int SampleHead;
        public bool ProbePassing = true;
        public DateTimeOffset? LastProbedUtc;
    }

    private sealed class RequestScope : IDisposable
    {
        private readonly MetricsEntry _entry;
        private int _disposed;

        public RequestScope(MetricsEntry entry)
        {
            _entry = entry;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

            int current;
            do
            {
                current = Volatile.Read(ref _entry.Active);
                if (current <= 0) return;
            }
            while (Interlocked.CompareExchange(ref _entry.Active, current - 1, current) != current);
        }
    }

    private readonly ConcurrentDictionary<string, MetricsEntry> _entries = new(StringComparer.Ordinal);

    public IDisposable BeginRequest(string instanceId)
    {
        var entry = _entries.GetOrAdd(instanceId, _ => new MetricsEntry());
        Interlocked.Increment(ref entry.Active);
        return new RequestScope(entry);
    }

    public void RecordRequest(string instanceId, double latencyMs, bool succeeded)
    {
        var entry = _entries.GetOrAdd(instanceId, _ => new MetricsEntry());

        lock (entry.Gate)
        {
            entry.TotalRequests++;
            if (!succeeded) entry.TotalErrors++;

            entry.Ewma = entry.Ewma is null
                ? latencyMs
                : EwmaAlpha * latencyMs + (1.0 - EwmaAlpha) * entry.Ewma.Value;

            entry.Samples[entry.SampleHead] = latencyMs;
            entry.SampleHead = (entry.SampleHead + 1) % SampleCapacity;
            if (entry.SampleCount < SampleCapacity) entry.SampleCount++;
        }
    }

    public void RecordHealthProbe(string instanceId, bool healthy, DateTimeOffset probedAtUtc)
    {
        var entry = _entries.GetOrAdd(instanceId, _ => new MetricsEntry());

        lock (entry.Gate)
        {
            entry.ProbePassing = healthy;
            entry.LastProbedUtc = probedAtUtc;
        }
    }

    public InstanceMetricsSnapshot GetSnapshot(string instanceId)
    {
        if (!_entries.TryGetValue(instanceId, out var entry))
            return new InstanceMetricsSnapshot(instanceId, 0, 0, 0, null, null, null, true, null);

        lock (entry.Gate)
        {
            double? p50 = null;
            double? p95 = null;

            if (entry.SampleCount > 0)
            {
                var sorted = new double[entry.SampleCount];
                Array.Copy(entry.Samples, sorted, entry.SampleCount);
                Array.Sort(sorted);
                p50 = Percentile(sorted, 50.0);
                p95 = Percentile(sorted, 95.0);
            }

            return new InstanceMetricsSnapshot(
                instanceId,
                Math.Max(0, Volatile.Read(ref entry.Active)),
                entry.TotalRequests,
                entry.TotalErrors,
                entry.Ewma,
                p50,
                p95,
                entry.ProbePassing,
                entry.LastProbedUtc);
        }
    }

    public void Remove(string instanceId)
    {
        _entries.TryRemove(instanceId, out _);
    }

    private static double Percentile(double[] sorted, double percentile)
    {
        var rank = (int)Math.Ceiling(percentile * sorted.Length / 100.0);
        var index = Math.Clamp(rank - 1, 0, sorted.Length - 1);
        return Math.Round(sorted[index], 2);
    }
}
