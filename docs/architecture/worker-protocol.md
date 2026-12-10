# Worker protocol (Stage 1)

How worker agents talk to the Control Plane over the TCP gateway (default port `7100`).

## Framing

Every message is one frame:

```
[4-byte big-endian uint32 length][UTF-8 JSON body]
```

- The length counts the JSON body only, not the 4-byte prefix.
- Maximum body size is `1_048_576` bytes (1 MiB). A larger declared length is a protocol error and the connection is closed. The limit is checked before the body buffer is allocated.
- A zero length is invalid.
- Reads loop until the full prefix and then the full body have arrived. A single socket read may return part of a frame or several frames; neither case is an error.
- EOF before any byte of a new frame is a clean disconnect.
- EOF after some bytes of a frame (in the prefix or the body) is a mid-frame error. The connection is treated as broken, not as a clean close.

## Envelope

Every frame body is a JSON envelope:

| Field             | Type            | Meaning |
|-------------------|-----------------|---------|
| `protocolVersion` | number          | Protocol version of the sender. |
| `type`            | string          | One of the message types below. |
| `correlationId`   | string          | Links a reply to its request (`RegisterAck` to `Register`, `Pong` to `Ping`). |
| `timestampUtc`    | ISO 8601 string | Sender wall-clock time. Informational only; not used for RTT or timeouts. |
| `payload`         | object          | Type-specific body. |

Example (payload shape omitted):

```json
{
  "protocolVersion": 1,
  "type": "Ping",
  "correlationId": "5f0c2a9e3b1d4c7a",
  "timestampUtc": "2026-12-10T21:30:00.000Z",
  "payload": { }
}
```

## Message types

| Type          | Direction             | Purpose |
|---------------|-----------------------|---------|
| `Register`    | worker -> control plane | First frame on a connection. Carries node ID and profile (hardware, capabilities). |
| `RegisterAck` | control plane -> worker | Accepts the registration. Worker starts heartbeats and telemetry after this. |
| `Heartbeat`   | worker -> control plane | Liveness signal. |
| `Telemetry`   | worker -> control plane | Resource metrics, sent every 2 s. |
| `Ping`        | control plane -> worker | RTT probe, sent every 4 s. |
| `Pong`        | worker -> control plane | Echo of a `Ping`, same `correlationId`. |
| `Error`       | either                | Protocol or validation failure. The sender usually closes the connection afterwards. |

Payload schemas are defined by the shared contract types in `src/backend`; this document does not duplicate them.

## Connection lifecycle

1. Worker opens TCP to the gateway and sends `Register`.
2. Handshake timeout is 5 s. If no valid `Register` arrives in that window, the control plane closes the socket. No node is created and no event is emitted.
3. Control plane replies `RegisterAck`. The node is `Online`.
4. Steady state:
   - Worker sends `Telemetry` every 2 s, plus `Heartbeat`.
   - Control plane sends `Ping` every 4 s. RTT comes from a monotonic `Stopwatch` started when the `Ping` is written and stopped when the matching `Pong` arrives. Wall-clock timestamps are never used for RTT, because worker laptops have clock skew. The result is exposed as `lastRttMs`.
5. Duplicate `NodeId`: if a node registers while a session with the same ID is still open, the new session replaces the old one and the old socket is closed. That close does not produce a disconnect/`Offline` event, because the node never stopped being reachable.

### Liveness (reaper)

The reaper runs on the control plane and looks at the time since a node was last heard from:

| Silence | State      |
|---------|------------|
| < 6 s   | `Online`   |
| >= 6 s  | `Degraded` |
| >= 15 s | `Offline`  |

A node that comes back after being `Offline` gets a `Reconnected` event. State changes are recorded in `/api/nodes/events` and pushed to the dashboard over SignalR (`/hubs/orbit`).

### Worker reconnect

On disconnect the worker retries with exponential backoff:

```
1s -> 2s -> 4s -> 8s -> 15s (cap), each delay +/-20% jitter
```

- Jitter keeps a fleet of workers from reconnecting at the same moment after a control plane restart.
- If the session that just ended was healthy for at least 10 s, the backoff resets and the first retry is immediate. A worker that loses a long-lived connection reconnects at once; a worker stuck in a connect/fail loop still backs off.

## Known limitation: no authentication

Port `7100` currently accepts any client that speaks the framing. There is no auth token or TLS. That is acceptable on localhost and on a private LAN you control. Before running on an untrusted network (campus Wi-Fi, shared lab), add a shared secret to `Register` that the control plane checks before sending `RegisterAck`.
