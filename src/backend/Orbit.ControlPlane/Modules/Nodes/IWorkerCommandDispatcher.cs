using Orbit.Contracts.Protocol;

namespace Orbit.ControlPlane.Modules.Nodes;

public interface IWorkerCommandDispatcher
{
    Task<bool> TrySendAsync<T>(string nodeId, MessageType type, T payload, CancellationToken ct = default);

    bool IsNodeConnected(string nodeId);
}
