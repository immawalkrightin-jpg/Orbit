using System.Text.Json;
using System.Text.Json.Serialization;
namespace Orbit.Contracts.Protocol;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum MessageType { Register, RegisterAck, Heartbeat, Telemetry, Ping, Pong, Error }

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
public record RegisterPayload(string NodeId, string DisplayName, string Hostname, string Region, int TotalCpuCores, long TotalRamMb, List<CapabilityDto> Capabilities);
public record RegisterAckPayload(bool Accepted, string Message, int HeartbeatIntervalSeconds);
public record HeartbeatPayload(string NodeId, long UptimeSeconds);
public record TelemetryPayload(string NodeId, double CpuUsagePercent, long UsedRamMb, long AvailableRamMb, int ActiveWorkloads = 0);
public record PingPayload(string Nonce, long SentUnixMs);
public record PongPayload(string NodeId, string Nonce, long EchoSentUnixMs);
public record ErrorPayload(string Code, string Message);
