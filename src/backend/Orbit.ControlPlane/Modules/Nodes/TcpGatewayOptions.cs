namespace Orbit.ControlPlane.Modules.Nodes;

public class TcpGatewayOptions
{
    public const string SectionName = "Orbit:TcpGateway";

    public int Port { get; set; } = 7100;

    // When non-empty, workers must supply a matching AuthToken in RegisterPayload.
    public string? SharedToken { get; set; }

    public TimeSpan HandshakeTimeout { get; set; } = TimeSpan.FromSeconds(5);
    public TimeSpan PingInterval { get; set; } = TimeSpan.FromSeconds(4);
    public int HeartbeatIntervalSeconds { get; set; } = 2;
    public TimeSpan ReaperInterval { get; set; } = TimeSpan.FromSeconds(2);
    public TimeSpan DegradedAfter { get; set; } = TimeSpan.FromSeconds(6);
    public TimeSpan OfflineAfter { get; set; } = TimeSpan.FromSeconds(15);

    // Stage 2: resource leases held by deployments; renewed on every worker heartbeat/telemetry.
    public TimeSpan LeaseTtl { get; set; } = TimeSpan.FromSeconds(30);
    public TimeSpan LeaseReaperInterval { get; set; } = TimeSpan.FromSeconds(5);
}
