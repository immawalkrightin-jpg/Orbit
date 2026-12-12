namespace Orbit.Domain.Experiments;

public enum ExperimentStatus
{
    Pending,
    Running,
    Completed,
    Cancelled,
    Failed
}

public class ExperimentRun
{
    public required string ExperimentId { get; set; }
    public required string Name { get; set; }
    public required string WorkloadId { get; set; }
    public required string WorkloadName { get; set; }

    public string SchedulingStrategy { get; set; } = "ResourceAware";
    public string RoutingStrategy { get; set; } = "RoundRobin";

    public int TargetRps { get; set; }
    public int Concurrency { get; set; }
    public int DurationSeconds { get; set; }
    public int RampUpSeconds { get; set; }
    public string RequestPath { get; set; } = "/work?cpuMs=15&memMb=2&delayMs=5";

    public int? InjectFaultAtSecond { get; set; }
    public bool FaultInjected { get; set; }

    public ExperimentStatus Status { get; set; }
    public string Message { get; set; } = "";

    public DateTimeOffset StartedAtUtc { get; set; }
    public DateTimeOffset? CompletedAtUtc { get; set; }

    public long TotalRequests { get; set; }
    public long SucceededRequests { get; set; }
    public long FailedRequests { get; set; }
    public double ErrorRatePercent { get; set; }
    public double AchievedRps { get; set; }
    public double? AvgLatencyMs { get; set; }
    public double? P50LatencyMs { get; set; }
    public double? P95LatencyMs { get; set; }
    public double? P99LatencyMs { get; set; }
    public double? NodeImbalanceStdDev { get; set; }
    public string NodeBreakdownJson { get; set; } = "[]";
}

public class ExperimentSample
{
    public long Id { get; set; }
    public required string ExperimentId { get; set; }
    public DateTimeOffset CapturedAtUtc { get; set; }

    public string? NodeId { get; set; }
    public string? InstanceId { get; set; }

    public double? NodeCpuPercent { get; set; }
    public long? NodeUsedRamMb { get; set; }
    public double? NodeRttMs { get; set; }

    public int TargetRps { get; set; }
    public int Concurrency { get; set; }

    public double LatencyMs { get; set; }

    public double? UpstreamMs { get; set; }

    public int HttpStatusCode { get; set; }

    public int Retries { get; set; }

    public bool Succeeded { get; set; }
}
