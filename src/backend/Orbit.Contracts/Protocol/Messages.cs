using System.Text.Json;
using System.Text.Json.Serialization;
namespace Orbit.Contracts.Protocol;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum MessageType
{
    // Stage 1 (do not reorder)
    Register, RegisterAck, Heartbeat, Telemetry, Ping, Pong, Error,

    // Stage 2: workload scheduling
    DeployWorkload, DeployWorkloadAck, StopWorkload, WorkloadStatus
}

public sealed record ProtocolEnvelope
{
    public int ProtocolVersion { get; init; } = 1;
    public required MessageType Type { get; init; }
    public string? CorrelationId { get; init; }
    public DateTimeOffset TimestampUtc { get; init; } = DateTimeOffset.UtcNow;
    public JsonElement Payload { get; init; }

    public static ProtocolEnvelope Create<T>(MessageType type, T payload, string? correlationId = null) =>
        new() { Type = type, CorrelationId = correlationId, Payload = JsonSerializer.SerializeToElement(payload, ProtocolJson.Options) };

    public T GetPayload<T>() => Payload.Deserialize<T>(ProtocolJson.Options)
        ?? throw new ProtocolFramingException($"Empty payload for {Type}.");
}

public static class ProtocolJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
}

public record CapabilityDto(string Key, string Value, bool IsSimulated);
public record RegisterPayload(string NodeId, string DisplayName, string Hostname, string Region, int TotalCpuCores, long TotalRamMb, List<CapabilityDto> Capabilities, string? AuthToken = null);
public record RegisterAckPayload(bool Accepted, string Message, int HeartbeatIntervalSeconds);
public record HeartbeatPayload(string NodeId, long UptimeSeconds);
public record TelemetryPayload(string NodeId, double CpuUsagePercent, long UsedRamMb, long AvailableRamMb, int ActiveWorkloads = 0);
public record PingPayload(string Nonce, long SentUnixMs);
public record PongPayload(string NodeId, string Nonce, long EchoSentUnixMs);
public record ErrorPayload(string Code, string Message);

// Stage 2: workload scheduling
public record DeployWorkloadPayload(string InstanceId, string WorkloadId, string WorkloadName, string Runtime, string Artifact, string? Arguments, string HealthPath, int MinCpuCores, long MinRamMb);
public record DeployWorkloadAckPayload(string InstanceId, bool Accepted, string Message, string? Host, int? Port, int? ProcessId);
public record StopWorkloadPayload(string InstanceId, string Reason);
public record WorkloadStatusPayload(string InstanceId, string NodeId, string Status, string? Host, int? Port, int? ProcessId, string Message);
