using System.Globalization;
using System.Runtime.InteropServices;

namespace Orbit.WorkerAgent.Telemetry;

public record ResourceSnapshot(
    int TotalCpuCores,
    long TotalRamMb,
    double CpuUsagePercent,
    long UsedRamMb,
    long AvailableRamMb);

public interface IResourceSampler
{
    ResourceSnapshot Sample();
}

/// <summary>
/// Samples real host usage. Simulated totals replace the reported capacity, with RAM usage scaled to match.
/// CPU % is the delta since the previous call, so the first call reports 0. Not thread-safe.
/// </summary>
public class SystemResourceSampler(int? simulatedCpuCores = null, long? simulatedRamMb = null) : IResourceSampler
{
    private const long BytesPerMb = 1024 * 1024;

    private (ulong Idle, ulong Total)? _previousCpu;

    public ResourceSnapshot Sample()
    {
        var cpu = SampleCpuPercent();
        var (totalMb, usedMb) = SampleMemory();

        totalMb = Math.Max(1, totalMb);
        usedMb = Math.Clamp(usedMb, 0, totalMb);

        if (simulatedRamMb is { } simulated)
        {
            usedMb = Math.Clamp((long)Math.Round((double)usedMb / totalMb * simulated), 0, simulated);
            totalMb = simulated;
        }

        return new ResourceSnapshot(
            simulatedCpuCores ?? Environment.ProcessorCount, totalMb, cpu, usedMb, totalMb - usedMb);
    }

    private double SampleCpuPercent()
    {
        try
        {
            var current = ReadCpuTimes();
            if (current is not { } now) return 0.0;

            var previous = _previousCpu;
            _previousCpu = now;
            if (previous is not { } before || now.Total <= before.Total || now.Idle < before.Idle) return 0.0;

            var busyRatio = 1.0 - (double)(now.Idle - before.Idle) / (now.Total - before.Total);
            return Math.Round(Math.Clamp(busyRatio * 100.0, 0.0, 100.0), 2);
        }
        catch (Exception)
        {
            return 0.0;
        }
    }

    private static (ulong Idle, ulong Total)? ReadCpuTimes()
    {
        if (OperatingSystem.IsWindows())
        {
            // Kernel time already includes idle time.
            if (!GetSystemTimes(out var idle, out var kernel, out var user)) return null;
            return (idle, kernel + user);
        }

        if (OperatingSystem.IsLinux())
        {
            // cpu user nice system idle iowait irq softirq steal (guest time is already counted in user).
            var values = File.ReadLines("/proc/stat").First()
                .Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Skip(1).Take(8)
                .Select(v => ulong.Parse(v, CultureInfo.InvariantCulture))
                .ToArray();
            var total = values.Aggregate(0UL, (sum, v) => sum + v);
            return (values[3] + values[4], total);
        }

        return null;
    }

    private static (long TotalMb, long UsedMb) SampleMemory()
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                var status = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
                if (GlobalMemoryStatusEx(ref status))
                {
                    var total = (long)(status.TotalPhys / BytesPerMb);
                    return (total, total - (long)(status.AvailPhys / BytesPerMb));
                }
            }
            else if (OperatingSystem.IsLinux())
            {
                return ReadLinuxMemory();
            }
        }
        catch (Exception)
        {
            // Fall through to the runtime's view.
        }

        var info = GC.GetGCMemoryInfo();
        return (info.TotalAvailableMemoryBytes / BytesPerMb, info.MemoryLoadBytes / BytesPerMb);
    }

    private static (long TotalMb, long UsedMb) ReadLinuxMemory()
    {
        var meminfo = File.ReadLines("/proc/meminfo")
            .Select(line => line.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .Where(parts => parts.Length >= 2)
            .ToDictionary(parts => parts[0].TrimEnd(':'), parts => long.Parse(parts[1], CultureInfo.InvariantCulture));
        var hostTotal = meminfo["MemTotal"] * 1024;

        // A cgroup v2 limit applies only when memory.max is a number below the host total ("max" means unlimited).
        if (TryReadBytes("/sys/fs/cgroup/memory.max", out var limit) && limit < hostTotal &&
            TryReadBytes("/sys/fs/cgroup/memory.current", out var current))
        {
            return (limit / BytesPerMb, current / BytesPerMb);
        }

        return (hostTotal / BytesPerMb, (hostTotal - meminfo["MemAvailable"] * 1024) / BytesPerMb);
    }

    private static bool TryReadBytes(string path, out long bytes)
    {
        bytes = 0;
        return File.Exists(path) &&
            long.TryParse(File.ReadAllText(path).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out bytes);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhys;
        public ulong AvailPhys;
        public ulong TotalPageFile;
        public ulong AvailPageFile;
        public ulong TotalVirtual;
        public ulong AvailVirtual;
        public ulong AvailExtendedVirtual;
    }

    // FILETIME is a 64-bit value, so it marshals directly to ulong.
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemTimes(out ulong idleTime, out ulong kernelTime, out ulong userTime);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);
}
