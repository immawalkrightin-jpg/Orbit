using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace Orbit.Domain.Workloads;

public enum DeploymentStatus { Pending, Starting, Running, Stopping, Stopped, Failed }

/// <summary>Desired workload definition. Runtime is "process" or "docker".</summary>
public class WorkloadSpec
{
    public required string WorkloadId { get; set; }
    public required string Name { get; set; }
    public string Runtime { get; set; } = "process";
    public required string Artifact { get; set; }
    public string? Arguments { get; set; }
    public string HealthPath { get; set; } = "/health";
    public int Replicas { get; set; } = 1;
    public int MinCpuCores { get; set; } = 1;
    public long MinRamMb { get; set; } = 256;
    public string RequiredCapabilitiesJson { get; set; } = "[]";
    public bool ExclusiveGpu { get; set; }
    public bool PreferLowLoad { get; set; } = true;
    public bool PreferLowRtt { get; set; } = true;
    public string SchedulingStrategy { get; set; } = "ResourceAware";
    public DateTimeOffset CreatedAtUtc { get; set; }

    public IReadOnlyList<string> GetRequiredCapabilities()
    {
        if (string.IsNullOrWhiteSpace(RequiredCapabilitiesJson))
            return Array.Empty<string>();

        try
        {
            var keys = JsonSerializer.Deserialize<List<string>>(RequiredCapabilitiesJson);
            return keys is null ? Array.Empty<string>() : Normalize(keys);
        }
        catch (JsonException)
        {
            return Array.Empty<string>();
        }
    }

    public void SetRequiredCapabilities(IEnumerable<string>? keys) =>
        RequiredCapabilitiesJson = JsonSerializer.Serialize(keys is null ? new List<string>() : Normalize(keys));

    private static List<string> Normalize(IEnumerable<string> keys) => keys
        .Where(k => !string.IsNullOrWhiteSpace(k))
        .Select(k => k.Trim())
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToList();
}

public class DeploymentInstance
{
    public required string InstanceId { get; set; }
    public required string WorkloadId { get; set; }
    public required string NodeId { get; set; }
    public DeploymentStatus Status { get; set; }
    public string? Host { get; set; }
    public int? Port { get; set; }
    public int? ProcessId { get; set; }
    public string Message { get; set; } = "";
    public DateTimeOffset CreatedAtUtc { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; }
    public ResourceLease? Lease { get; set; }
}

public class ResourceLease
{
    public required string LeaseId { get; set; }
    public required string InstanceId { get; set; }
    public required string NodeId { get; set; }
    public int ReservedCpuCores { get; set; }
    public long ReservedRamMb { get; set; }
    public bool ExclusiveGpu { get; set; }
    public DateTimeOffset ExpiresAtUtc { get; set; }
    public bool IsActive { get; set; } = true;
}

public class PlacementDecision
{
    public required string DecisionId { get; set; }
    public required string WorkloadId { get; set; }
    public required string StrategyName { get; set; }
    public string? SelectedNodeId { get; set; }
    public bool Succeeded { get; set; }
    public string Summary { get; set; } = "";
    public string EvaluationsJson { get; set; } = "[]";
    public DateTimeOffset DecidedAtUtc { get; set; }
}
