using System.Diagnostics;

namespace Orbit.WorkerAgent.Telemetry;

/// <summary>
/// Models an isolated virtual server. Load comes only from workloads running on this node (via <paramref name="loadProvider"/>)
/// plus a small deterministic per-node baseline; it never reads host OS metrics (Task Manager, /proc, ...).
/// </summary>
public sealed class VirtualResourceSampler(
    string nodeId,
    int totalCpuCores,
    long totalRamMb,
    Func<(int ActiveCount, int ReservedCpuCores, long ReservedRamMb)>? loadProvider = null) : IResourceSampler
{
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly uint _seed = StableHash(nodeId ?? string.Empty);

    public ResourceSnapshot Sample()
    {
        var cores = Math.Max(1, totalCpuCores);
        var ramMb = Math.Max(256L, totalRamMb);

        // Three independent 0..1 fractions derived from the node's stable seed.
        var f1 = Fraction(_seed);
        var f2 = Fraction(Mix(_seed ^ 0x9E3779B9u));
        var f3 = Fraction(Mix(_seed ^ 0x85EBCA6Bu));

        var idleCpu = 3.5 + f1 * (6.8 - 3.5);
        var idleRamPercent = 0.07 + f2 * (0.11 - 0.07);
        var idleRamMb = Math.Clamp((long)Math.Round(ramMb * idleRamPercent), 256L, Math.Max(256L, ramMb / 4));
        var phase = f3 * 2.0 * Math.PI;

        var (activeCount, reservedCpu, reservedRam) = loadProvider?.Invoke() ?? (0, 0, 0L);
        activeCount = Math.Max(0, activeCount);
        reservedCpu = Math.Max(0, reservedCpu);
        reservedRam = Math.Max(0L, reservedRam);

        var elapsed = _clock.Elapsed.TotalSeconds;
        var busy = activeCount > 0;

        var wave = Math.Sin(elapsed * 0.7 + phase) * (busy ? 4.2 : 1.1);
        var cpuPercent = Math.Round(Math.Clamp(
            idleCpu + reservedCpu / (double)cores * 72.0 + Math.Min(12.0, activeCount * 3.5) + wave,
            0.5, 99.0), 2);

        var ramRipple = (long)Math.Round(Math.Cos(elapsed * 0.45 + phase) * (busy ? 96.0 : 24.0));
        var usedRamMb = Math.Clamp(idleRamMb + reservedRam + ramRipple, 0L, ramMb);

        return new ResourceSnapshot(cores, ramMb, cpuPercent, usedRamMb, ramMb - usedRamMb);
    }

    // FNV-1a over UTF-16 code units: stable across runs, processes and platforms (unlike string.GetHashCode).
    private static uint StableHash(string text)
    {
        var hash = 2166136261u;
        foreach (var ch in text)
        {
            hash = (hash ^ ch) * 16777619u;
        }
        return Mix(hash);
    }

    // Finalizer-style avalanche so similar ids (worker-a / worker-b) get well-separated values.
    private static uint Mix(uint value)
    {
        value ^= value >> 16;
        value *= 0x7FEB352Du;
        value ^= value >> 15;
        value *= 0x846CA68Bu;
        value ^= value >> 16;
        return value;
    }

    private static double Fraction(uint value) => value / (double)uint.MaxValue;
}
