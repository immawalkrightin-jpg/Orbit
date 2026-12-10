using System.Text.Json;
using Orbit.Contracts.Protocol;

namespace Orbit.WorkerAgent.Config;

public record WorkerProfile(
    string NodeId,
    string DisplayName,
    string Region,
    int? SimulatedCpuCores,
    long? SimulatedRamMb,
    List<CapabilityDto> Capabilities);

public static class WorkerProfileLoader
{
    public static WorkerProfile Load(string path)
    {
        var profile = JsonSerializer.Deserialize<WorkerProfile>(File.ReadAllText(path), ProtocolJson.Options)
            ?? throw new InvalidDataException($"Worker profile '{path}' is empty.");

        if (string.IsNullOrWhiteSpace(profile.NodeId))
            throw new InvalidDataException($"Worker profile '{path}' has no nodeId.");
        if (string.IsNullOrWhiteSpace(profile.DisplayName))
            throw new InvalidDataException($"Worker profile '{path}' has no displayName.");

        return profile with { Region = profile.Region ?? "", Capabilities = profile.Capabilities ?? [] };
    }
}
