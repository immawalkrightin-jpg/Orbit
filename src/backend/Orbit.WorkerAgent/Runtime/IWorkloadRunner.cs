using Orbit.Contracts.Protocol;

namespace Orbit.WorkerAgent.Runtime;

public record WorkloadStartResult(bool Accepted, string Message, string? Host = null, int? Port = null, int? ProcessId = null);

public record WorkloadExitedEvent(string InstanceId, int ExitCode, string Message);

/// <summary>Pluggable workload execution backend (local process now, Docker later).</summary>
public interface IWorkloadRunner : IAsyncDisposable
{
    string RuntimeName { get; }
    CapabilityDto AdvertisedCapability { get; }
    int ActiveCount { get; }

    /// <summary>Raised when a running workload dies without having been stopped through this runner.</summary>
    event Action<WorkloadExitedEvent>? UnexpectedExit;

    Task<WorkloadStartResult> StartAsync(DeployWorkloadPayload command, CancellationToken ct);
    Task<bool> StopAsync(string instanceId, string reason, CancellationToken ct);
    Task StopAllAsync(CancellationToken ct);
}
