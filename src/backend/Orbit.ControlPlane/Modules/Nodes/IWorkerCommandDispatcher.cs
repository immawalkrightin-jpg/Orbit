using Orbit.Contracts.Protocol;

namespace Orbit.ControlPlane.Modules.Nodes;

/// <summary>Sends control-plane commands to workers connected on the TCP gateway.</summary>
public interface IWorkerCommandDispatcher
{
    /// <summary>Returns false when the node is not connected or the send failed.</summary>
    Task<bool> TrySendAsync<T>(string nodeId, MessageType type, T payload, CancellationToken ct = default);

    bool IsNodeConnected(string nodeId);
}
