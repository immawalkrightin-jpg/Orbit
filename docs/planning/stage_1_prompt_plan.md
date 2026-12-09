# ORBIT — Stage 1 Prompt Plan (`v0.1-discovery`)

This is a **copy-pasteable, sequential prompt plan** you can feed directly to your AI coding assistant to build **Stage 1** from scratch—starting from an empty folder and ending with a verified, demo-ready, working distributed infrastructure discovery system.

---

## How to Use This Plan

1. **Create an empty folder** (e.g., `orbit/`) and initialize Git (`git init`, create an initial empty commit on `main`, then `git checkout -b stage/1-discovery`).
2. **Send one prompt at a time (1A → 1F).** Do not combine them into one giant prompt—small, verified steps prevent half-baked integrations and runaway hallucinations.
3. **Always paste the Master Guardrail Block** at the top of a fresh chat session (or once per prompt if starting a new chat).
4. **Never move to the next prompt until the current prompt's Verification Gate passes.** Commit after each passing gate (`git commit -m "stage-1a: ..."`) so you can roll back cleanly if needed.

### Locked Architecture Constants (Shared Across All Stage 1 Prompts)

| Setting | Value |
|---|---|
| Backend Runtime | `.NET 8.0` (LTS) |
| Frontend Runtime | React + TypeScript + Vite + ECharts |
| Database | PostgreSQL 16 (port `5432`) |
| Control Plane HTTP / SignalR | `http://localhost:5080` (`ASPNETCORE_URLS=http://+:5080`) |
| Control Plane TCP Worker Gateway | TCP port `7100` (4-byte Big-Endian length-prefixed UTF-8 JSON) |
| Frontend Web UI | `http://localhost:3000` (Nginx proxies `/api` & `/hubs` to Control Plane) |
| Heartbeat / Timeout Thresholds | Worker sends telemetry every `2s`; Control Plane pings every `4s`; `Degraded` after `6s`; `Offline` after `15s` |
| Default Worker Profiles | `worker-a-general`, `worker-b-gpu` (simulated GPU), `worker-c-highmem` |

---

## Master Guardrail Block (Paste at the Top of Every Fresh Session)

```markdown
### MASTER GUARDRAILS — ORBIT STAGE 1 (`v0.1-discovery`)
- Project: ORBIT — Distributed Infrastructure Discovery & Workload Optimization Platform (Web Dev + Network Programming academic project).
- Current Branch & Milestone: `stage/1-discovery` -> Release `v0.1-discovery`.
- Stack for Stage 1 ONLY: .NET 8 (ASP.NET Core, EF Core, SignalR, raw `System.Net.Sockets` TCP), PostgreSQL 16, Docker Compose, React + TypeScript + Vite + ECharts.
- Strict Rules:
  1. Stick strictly to the IN-SCOPE tasks of the current prompt. Do NOT scaffold Stage 2+ features (no scheduler, no workload deployment, no reverse proxy, no LOADOUT, no RabbitMQ, no Three.js, no Python/MLflow).
  2. Never silently swallow exceptions in networking code; handle partial TCP reads, abrupt disconnects, timeouts, and cancellation tokens explicitly.
  3. Always distinguish real host/container metrics from simulated hardware capabilities (`isSimulated: true`) in models, APIs, and UI.
  4. Do not modify previously committed EF Core migrations.
  5. Run the Verification Gate commands at the end of your turn and report the exact pass/fail output before finishing.
```

---

## Prompt 1A — Repo Bootstrap, Domain Models & Raw TCP Framing Protocol

**Goal:** Establish the .NET 8 solution, shared domain/contract types, and a rock-solid, unit-tested length-prefixed TCP framing codec (the core Network Programming foundation).

```markdown
[Paste MASTER GUARDRAIL BLOCK]

### PROMPT 1A: Solution Bootstrap, Domain Models & TCP Wire Protocol Codec

Starting from the project root, create the Stage 1 foundation:

1. **Repository & Solution Setup:**
   - Create `.gitignore` covering .NET (`bin/`, `obj/`), Node (`node_modules/`, `dist/`), Docker overrides, `.env`, and IDE folders.
   - Create `src/backend/Orbit.sln` targeting `.NET 8.0` with these projects:
     - `src/backend/Orbit.Contracts` (class library)
     - `src/backend/Orbit.Domain` (class library)
     - `src/backend/Orbit.Infrastructure` (class library, references Domain + Contracts)
     - `src/backend/Orbit.ControlPlane` (web API, references Infrastructure + Domain + Contracts)
     - `src/backend/Orbit.WorkerAgent` (console/worker host, references Contracts)
     - `tests/Orbit.UnitTests` (xUnit test project)

2. **Wire Protocol & Framing (`Orbit.Contracts/Protocol/`):**
   - Implement a strict binary-framed JSON transport helper (`TcpFrameCodec`) operating over `Stream`:
     - Wire format: `[4-byte Big-Endian unsigned int32 payloadLength][payloadLength bytes UTF-8 JSON]`.
     - Guardrails: reject `payloadLength == 0` or `payloadLength > 1_048_576` (1 MB) by throwing a typed `ProtocolFramingException`.
     - Must handle partial reads properly (loop `ReadAsync` until all 4 header bytes and all `payloadLength` body bytes are received, returning `null` cleanly on graceful EOF before a header starts, and throwing on mid-frame EOF).
   - Define `ProtocolEnvelope`:
     - `ProtocolVersion` (int, default `1`)
     - `Type` (enum serialized as string: `Register`, `RegisterAck`, `Heartbeat`, `Telemetry`, `Ping`, `Pong`, `Error`)
     - `CorrelationId` (string?, nullable)
     - `TimestampUtc` (DateTimeOffset)
     - `Payload` (`JsonElement`)
   - Define strongly typed payloads and serialization helpers:
     - `RegisterPayload`: `NodeId`, `DisplayName`, `Hostname`, `Region`, `TotalCpuCores`, `TotalRamMb`, `Capabilities` (`List<CapabilityDto>`)
     - `RegisterAckPayload`: `Accepted` (bool), `Message` (string), `HeartbeatIntervalSeconds` (int)
     - `HeartbeatPayload`: `NodeId`, `UptimeSeconds` (long)
     - `TelemetryPayload`: `NodeId`, `CpuUsagePercent` (double), `UsedRamMb` (long), `AvailableRamMb` (long), `ActiveWorkloads` (int, default 0)
     - `PingPayload`: `Nonce` (string), `SentUnixMs` (long)
     - `PongPayload`: `NodeId`, `Nonce` (string), `EchoSentUnixMs` (long)
     - `ErrorPayload`: `Code`, `Message`
   - Define `CapabilityDto`: `Key` (e.g., `"gpu.cuda"`, `"gpu.vram_gb"`, `"storage.high_throughput"`), `Value` (string), `IsSimulated` (bool).

3. **Domain Entities & REST/SignalR DTOs (`Orbit.Domain/Nodes/` & `Orbit.Contracts/Nodes/`):**
   - `NodeStatus` enum: `Online`, `Degraded`, `Offline`.
   - `NodeEventType` enum: `Registered`, `Reconnected`, `Degraded`, `Offline`, `Disconnected`.
   - Domain models: `WorkerNode`, `NodeCapability`, `NodeTelemetrySnapshot`, `NodeEvent`.
   - Read DTOs: `NodeSummaryDto`, `NodeDetailDto`, `TelemetrySampleDto`, `NodeEventDto`, `ClusterSnapshotDto`, `SystemCapabilitiesDto`.

4. **Protocol Unit Tests (`tests/Orbit.UnitTests/Protocol/TcpFrameCodecTests.cs`):**
   - Test valid round-trip for every frame type.
   - Test **fragmented/chunked stream** (a custom stream returning 1–3 bytes per `ReadAsync` call) to prove partial-read correctness.
   - Test **coalesced stream** (3 frames concatenated back-to-back in a single buffer) read sequentially without corruption.
   - Test oversized header (> 1 MB), zero-length header, and truncated mid-frame EOF error handling.

### OUT OF SCOPE
- No EF Core DbContext, no TCP listener/client runtime, no frontend, no Dockerfiles yet.

### VERIFICATION GATE
Run `dotnet build src/backend/Orbit.sln` and `dotnet test src/backend/Orbit.sln`. All builds and tests must succeed with 0 warnings/errors in our code.
```

> **Check before continuing:** `dotnet test` passes all framing tests (including 1-byte fragmented reads and multi-frame coalescing). Commit: `git commit -am "stage-1a: solution bootstrap, domain models, and TCP framing codec"`.

---

## Prompt 1B — PostgreSQL Persistence, Migrations & Control Plane REST API

**Goal:** Wire up PostgreSQL via EF Core, create the Stage 1 database schema, expose the health/capabilities/nodes REST endpoints, and verify DB startup via Docker Compose.

```markdown
[Paste MASTER GUARDRAIL BLOCK]

### PROMPT 1B: PostgreSQL Persistence, EF Core Migration & Control Plane REST API

Build the persistence layer and Control Plane REST endpoints:

1. **EF Core Persistence (`Orbit.Infrastructure/Persistence/`):**
   - Configure `Npgsql.EntityFrameworkCore.PostgreSQL` in `OrbitDbContext` with explicit Fluent API mappings and snake_case table/column naming:
     - `worker_nodes` (PK `node_id` string, `display_name`, `hostname`, `region`, `total_cpu_cores`, `total_ram_mb`, `status`, `last_seen_utc`, `last_rtt_ms`, `latest_cpu_percent`, `latest_used_ram_mb`, `registered_at_utc`)
     - `node_capabilities` (PK `id`, FK `node_id` cascade delete, `key`, `value`, `is_simulated`, unique index on `(node_id, key)`)
     - `node_telemetry_snapshots` (PK `id` bigserial, FK `node_id` cascade delete, `captured_at_utc`, `cpu_usage_percent`, `used_ram_mb`, `available_ram_mb`, `rtt_ms`; composite index on `(node_id, captured_at_utc DESC)`)
     - `node_events` (PK `id` bigserial, FK `node_id` cascade delete, `event_type`, `message`, `occurred_at_utc`; index on `occurred_at_utc DESC`)
   - Generate the initial EF Core migration named `Stage1_InitialDiscovery` under `Orbit.Infrastructure/Persistence/Migrations/`.
   - Implement a clean `INodeRepository` / `NodeRepository` supporting:
     - Upsert node + replace capabilities on registration.
     - Record telemetry snapshot + update latest node fields (and prune old telemetry rows beyond the most recent 500 per node so DB stays fast).
     - Record node events and update node status + RTT.
     - Queries for node summaries, node details, telemetry history, and recent events.

2. **Control Plane Web API (`Orbit.ControlPlane/`):**
   - Configure `ASPNETCORE_URLS=http://+:5080`, Swagger/OpenAPI, JSON string enums, CORS (allow local Vite dev origin `http://localhost:5173` and `http://localhost:3000` with credentials for SignalR), and automatic `db.Database.MigrateAsync()` on startup with brief retry backoff while Postgres boots.
   - Implement endpoints under `Modules/Nodes/` and `Program.cs`:
     - `GET /api/health` -> checks Postgres `CanConnectAsync()` and returns `{ status: "Healthy", database: "Connected", utcTime, stage: "v0.1-discovery" }` (503 if DB down).
     - `GET /api/system/capabilities` -> returns `{ stage: "v0.1-discovery", features: { infrastructure: true, workloads: false, routing: false, loadout: false, digitalTwin: false, mlops: false } }`.
     - `GET /api/nodes` -> returns list of `NodeSummaryDto` ordered by `nodeId`.
     - `GET /api/nodes/{nodeId}` -> returns `NodeDetailDto` (including capabilities + latest telemetry) or 404.
     - `GET /api/nodes/{nodeId}/telemetry?limit=60` -> returns chronological telemetry points (clamped 1..300).
     - `GET /api/nodes/events?limit=50` -> returns latest cluster lifecycle events (clamped 1..200).

3. **Initial Docker Compose (`deploy/docker-compose.yml`):**
   - Add `postgres` (PostgreSQL 16 Alpine, named volume, healthcheck via `pg_isready`, credentials via sensible defaults) so we can verify DB + migrations immediately.

### OUT OF SCOPE
- No TCP Worker Gateway, no HeartbeatReaper, no SignalR Hub, no WorkerAgent runtime, no Frontend yet.

### VERIFICATION GATE
1. Start Postgres via `docker compose -f deploy/docker-compose.yml up -d postgres`.
2. Run `Orbit.ControlPlane` locally (`dotnet run`) and verify migrations apply cleanly.
3. Verify `GET http://localhost:5080/api/health`, `GET http://localhost:5080/api/system/capabilities`, and `GET http://localhost:5080/api/nodes` all return HTTP 200 with valid JSON.
4. Run `dotnet test src/backend/Orbit.sln` and confirm all tests pass.
```

> **Check before continuing:** Migrations apply cleanly to PostgreSQL and `/api/health` reports `Connected`. Commit: `git commit -am "stage-1b: postgres persistence, migrations, and nodes REST API"`.

---

## Prompt 1C — Control Plane TCP Worker Gateway, Heartbeat Reaper & SignalR Hub

**Goal:** Implement the real Network Programming core on the server side—concurrent TCP worker connection handling, RTT Ping/Pong probing, timeout-based failure detection, and throttled SignalR broadcasting.

```markdown
[Paste MASTER GUARDRAIL BLOCK]

### PROMPT 1C: TCP Worker Gateway, Heartbeat Reaper & SignalR Real-Time Hub

Implement the real-time server networking layer inside `Orbit.ControlPlane`:

1. **SignalR Hub & Broadcaster (`Hubs/OrbitHub.cs` & `Orbit.Infrastructure/Realtime/`):**
   - Add SignalR mapped at `/hubs/orbit`.
   - Implement `OrbitHub.GetClusterSnapshot()` returning `ClusterSnapshotDto` (all current nodes + 50 most recent events) so newly connected or reconnecting browsers hydrate cleanly.
   - Implement `IRealtimeBroadcaster` pushing:
     - `NodeUpdated(NodeSummaryDto)`
     - `TelemetryUpdated(TelemetrySampleDto)`
     - `NodeEventLogged(NodeEventDto)`

2. **Live Connection Registry & TCP Worker Gateway (`Modules/Nodes/WorkerTcpGatewayService.cs`):**
   - Implement a `BackgroundService` running `TcpListener` on `0.0.0.0:7100` (configurable via `Orbit:TcpGatewayPort`).
   - For each accepted `TcpClient`:
     - Enable `NoDelay = true` for accurate RTT measurement.
     - Enforce a **5-second registration handshake timeout**: the first frame MUST be `Register`; otherwise send `Error` and close.
     - Handle duplicate/reconnecting `NodeId` cleanly by closing any stale prior socket for that `NodeId` and logging a `Reconnected` event if the node already existed (`Registered` if brand new).
     - Reply with `RegisterAckPayload(Accepted: true, HeartbeatIntervalSeconds: 2)`.
     - Maintain a thread-safe outbound write lock/channel per connection so the receive loop and Ping loop never interleave bytes on the TCP stream.
     - Run a periodic **Ping loop every 4 seconds**: send `PingPayload` with unique `Nonce` + `Stopwatch`-backed timestamp; when `PongPayload` arrives, compute round-trip latency in milliseconds (`lastRttMs`), update node state, and broadcast `NodeUpdated`.
     - Handle `Heartbeat` and `Telemetry` frames: update `lastSeenUtc`, persist telemetry snapshot, transition `Degraded`/`Offline` back to `Online` if needed, and broadcast `TelemetryUpdated` + `NodeUpdated`.
     - On abrupt socket disconnect (`IOException`, `SocketException`, EOF), clean up connection tracking and log a `Disconnected` event (do NOT crash the gateway).

3. **Heartbeat Reaper (`Modules/Nodes/HeartbeatReaperService.cs`):**
   - Implement a `BackgroundService` ticking every 2 seconds (configurable thresholds with defaults: `DegradedAfterSeconds = 6`, `OfflineAfterSeconds = 15`).
   - Evaluate all known nodes against `lastSeenUtc`:
     - `Online` and silent > 6s -> transition to `Degraded`, persist + log `NodeEvent(Degraded)` + broadcast `NodeUpdated` & `NodeEventLogged`.
     - `Online` or `Degraded` and silent > 15s -> transition to `Offline`, persist + log `NodeEvent(Offline)` + broadcast `NodeUpdated` & `NodeEventLogged`.
   - Extract the pure timeout transition decision into a testable service/policy (`NodeHealthEvaluator`) so unit tests can assert transitions without sleeping 15 seconds.

4. **Tests (`tests/Orbit.UnitTests/`):**
   - Unit tests for `NodeHealthEvaluator` covering `Online -> Degraded -> Offline` and recovery back to `Online`.
   - Live loopback TCP integration test spinning up the gateway handler on an ephemeral port (`port 0`), connecting a raw `TcpClient`, performing `Register -> RegisterAck`, responding to `Ping -> Pong`, sending `Telemetry`, and asserting handshake + RTT calculation + clean disconnect handling.

### OUT OF SCOPE
- No `Orbit.WorkerAgent` implementation yet, no frontend yet.

### VERIFICATION GATE
Run `dotnet test src/backend/Orbit.sln` (including the live TCP loopback and heartbeat transition tests). All tests must pass deterministically with no flaky sleeps.
```

> **Check before continuing:** All unit tests + loopback TCP gateway tests pass cleanly. Commit: `git commit -am "stage-1c: TCP worker gateway, RTT probing, heartbeat reaper, and SignalR hub"`.

---

## Prompt 1D — Standalone Worker Agent, 3 Profiles & Docker Compose Integration

**Goal:** Build the lightweight `Orbit.WorkerAgent` that runs identically inside Docker Compose (3 heterogeneous nodes on one machine) AND standalone across multiple laptops on a LAN, with real CPU/RAM sampling and automatic reconnect.

```markdown
[Paste MASTER GUARDRAIL BLOCK]

### PROMPT 1D: Worker Agent, Heterogeneous Profiles & Full Backend Docker Compose

Implement `src/backend/Orbit.WorkerAgent/` and wire the 3-node cluster in Docker Compose:

1. **Worker Capability Profiles (`deploy/worker-profiles/`):**
   Create 3 JSON config files loaded by the worker at startup:
   - `worker-a-general.json`: `nodeId: "worker-a-general"`, `displayName: "Worker A (General)"`, `region: "zone-a"`, `simulatedCpuCores: null` (use real/cgroup cores), `capabilities`: `runtime.dotnet` (real), `workload.general` (real).
   - `worker-b-gpu.json`: `nodeId: "worker-b-gpu"`, `displayName: "Worker B (AI GPU)"`, `region: "zone-a"`, `capabilities`: `gpu.cuda = "12.4"` (`isSimulated: true`), `gpu.vram_gb = "16"` (`isSimulated: true`), `runtime.python` (`isSimulated: true`).
   - `worker-c-highmem.json`: `nodeId: "worker-c-highmem"`, `displayName: "Worker C (High-Mem)"`, `region: "zone-b"`, `capabilities`: `storage.high_throughput = "nvme"` (`isSimulated: true`), `memory.tier = "high"` (`isSimulated: true`), `network.low_latency = "true"` (`isSimulated: true`).

2. **Cross-Platform Resource Sampler (`Orbit.WorkerAgent/Telemetry/SystemResourceSampler.cs`):**
   - Sample real CPU utilization (%) and RAM (used MB / total MB / available MB) cleanly:
     - On Linux (including Docker containers): read `/proc/stat` delta for real CPU % and respect cgroup v2 (`/sys/fs/cgroup/memory.max` & `memory.current`) with fallback to `/proc/meminfo` so container memory limits are accurately reported!
     - On Windows/macOS (for running standalone on teammates' laptops): provide a clean non-crashing fallback using `GC.GetGCMemoryInfo()` / process CPU sampling so the exact same binary runs on any OS without native crashes.

3. **Resilient TCP Worker Client (`Orbit.WorkerAgent/Protocol/WorkerClientService.cs`):**
   - Configure via env vars (with CLI overrides):
     - `ORBIT_CONTROL_PLANE_HOST` (default `localhost`)
     - `ORBIT_CONTROL_PLANE_PORT` (default `7100`)
     - `ORBIT_PROFILE_PATH`
   - Connection lifecycle:
     - Connect with TCP `NoDelay = true`.
     - Send `Register` frame and await `RegisterAck`.
     - Run concurrent loops with a shared outbound write lock:
       - **Receive loop:** immediately reply to `Ping` frames with `Pong` echoing `Nonce` and `EchoSentUnixMs`.
       - **Telemetry loop (every 2s):** send `Telemetry` + `Heartbeat` frames.
     - On any socket failure, Control Plane restart, or timeout: log clearly, dispose socket, and reconnect using **exponential backoff with jitter** (`1s -> 2s -> 4s -> 8s -> max 15s`), resetting backoff to `1s` once a session stays healthy for > 10s.

4. **Dockerfiles & Compose (`src/backend/Orbit.ControlPlane/Dockerfile`, `src/backend/Orbit.WorkerAgent/Dockerfile`, `deploy/docker-compose.yml`):**
   - Write multi-stage `.NET 8` Dockerfiles for both `Orbit.ControlPlane` and `Orbit.WorkerAgent`.
   - Update `deploy/docker-compose.yml` to run:
     - `postgres` (with healthcheck)
     - `control-plane` (ports `5080:5080` and `7100:7100`, depends on healthy `postgres`)
     - `worker-a-general` (`cpus: 1.0`, `mem_limit: 512m`, mounts `worker-a-general.json`)
     - `worker-b-gpu` (`cpus: 1.0`, `mem_limit: 512m`, mounts `worker-b-gpu.json`)
     - `worker-c-highmem` (`cpus: 1.5`, `mem_limit: 1024m`, mounts `worker-c-highmem.json`)

### OUT OF SCOPE
- No Docker socket mounting on workers yet (that's Stage 2), no workload execution yet, no frontend yet.

### VERIFICATION GATE
1. Run `docker compose -f deploy/docker-compose.yml up -d --build`.
2. Wait 10 seconds and query `GET http://localhost:5080/api/nodes`: confirm all 3 workers are `Online`, have non-zero telemetry + `lastRttMs >= 0`, and `worker-b-gpu` shows simulated GPU capabilities.
3. Run `docker compose -f deploy/docker-compose.yml stop worker-b-gpu`, wait 18 seconds, query `/api/nodes` and confirm `worker-b-gpu` is `Offline`.
4. Run `docker compose -f deploy/docker-compose.yml start worker-b-gpu`, wait 8 seconds, and confirm it automatically returns to `Online`.
```

> **Check before continuing:** All 3 workers register live, show real CPU/RAM + RTT, transition to `Offline` when stopped, and auto-reconnect when restarted. Commit: `git commit -am "stage-1d: worker agent, heterogeneous profiles, and compose cluster"`.

---

## Prompt 1E — Live React + TypeScript Infrastructure Dashboard

**Goal:** Build the web frontend connected to REST + SignalR so users can inspect nodes, real vs. simulated capabilities, live CPU/RAM/RTT telemetry charts, and real-time disconnect/reconnect events.

```markdown
[Paste MASTER GUARDRAIL BLOCK]

### PROMPT 1E: React + TypeScript Live Infrastructure Discovery Dashboard

Build the Stage 1 frontend under `src/frontend/` and add it to Docker Compose:

1. **Frontend Project Setup (`src/frontend/`):**
   - Scaffold Vite + React 18 + TypeScript + Tailwind CSS (or clean CSS modules with a crisp dark control-plane theme) + `@microsoft/signalr` + `echarts`.
   - Configure Vite dev proxy (`/api` and `/hubs` -> `http://localhost:5080`, `ws: true`) so local dev works seamlessly.
   - Create `src/frontend/Dockerfile` (Node build -> Nginx serving static files on port `80` and reverse-proxying `/api` and `/hubs` including WebSocket upgrade headers to `http://control-plane:5080`).
   - Add `frontend` service on port `3000:80` in `deploy/docker-compose.yml`.

2. **Shared Client & Real-Time Store (`src/frontend/src/shared/`):**
   - Strongly typed API client matching `Orbit.Contracts` DTOs (`fetchHealth`, `fetchSystemCapabilities`, `fetchNodes`, `fetchNodeDetail`, `fetchNodeTelemetry`, `fetchNodeEvents`).
   - SignalR connection manager (`useOrbitCluster` hook/store):
     - Connects to `/hubs/orbit` with `.withAutomaticReconnect()`.
     - Calls `GetClusterSnapshot()` immediately on connect AND on every `onreconnected` event so state never goes stale.
     - Subscribes to `NodeUpdated`, `TelemetryUpdated`, and `NodeEventLogged` and updates React state immutably without unnecessary full-tree re-renders.
     - Tracks live SignalR connection state (`Connected` | `Reconnecting` | `Disconnected`).

3. **App Shell (`src/frontend/src/app/`):**
   - Sidebar navigation driven by `/api/system/capabilities` (in Stage 1, ONLY show the active **Infrastructure** page + a subtle footer badge showing `ORBIT v0.1-discovery`—do NOT render broken links to unbuilt stages).
   - Top status header displaying Control Plane Health, SignalR Live Indicator pill, and Online Node count (`3 / 3 Online`).

4. **Infrastructure Discovery View (`src/frontend/src/features/infrastructure/`):**
   - **Cluster Summary Strip:** Total Nodes, Online / Degraded / Offline counts, Total CPU Cores, Total RAM, Average RTT (ms).
   - **Live Node Grid:** One card per worker node displaying:
     - Status pill (`Online` green, `Degraded` amber, `Offline` red) + Region + Hostname.
     - Live CPU % and RAM Used/Total progress bars + live RTT readout (`ms`) + "Last seen Xs ago" ticker.
     - Capability chips clearly badging **Real** vs. **Simulated** (e.g., dashed amber pill `SIM` for simulated GPU/VRAM so real vs. simulated hardware is visually unmistakable).
   - **Node Inspector Drawer (on clicking any node card):**
     - Fetches `/api/nodes/{nodeId}/telemetry?limit=60` and appends live SignalR `TelemetryUpdated` samples in real time.
     - Renders an **ECharts** live dual-line chart for **CPU % & Memory %** and a second mini chart for **TCP RTT (ms)**.
     - Lists full capability table (Key, Value, Real/Simulated badge).
   - **Live Event Timeline Panel:** Displays streaming `Registered`, `Reconnected`, `Degraded`, `Offline`, and `Disconnected` events with timestamps and node filter.

### OUT OF SCOPE
- No Three.js, no Workload forms, no Routing tabs, no LOADOUT UI.

### VERIFICATION GATE
1. Run `npm run build` inside `src/frontend/` (must pass with 0 TypeScript errors).
2. Run `docker compose -f deploy/docker-compose.yml up -d --build`.
3. Open `http://localhost:3000`: verify 3 live nodes appear, clicking `worker-b-gpu` shows live ECharts CPU/RAM/RTT charts and `SIM` GPU badges, and stopping `worker-b-gpu` updates the card to `Degraded` -> `Offline` live in the browser without refreshing the page.
```

> **Check before continuing:** Browser updates live without page reload when you stop/start a worker container. Commit: `git commit -am "stage-1e: live React + SignalR + ECharts infrastructure dashboard"`.

---

## Prompt 1F — Demo Workload Prep, Automated Stage 1 Verification Script & Release Docs

**Goal:** Add the deterministic `orbit-demo-workload` container (ready for Stage 2), automate end-to-end Stage 1 regression verification, document the wire protocol & multi-laptop LAN setup, and lock release `v0.1-discovery`.

```markdown
[Paste MASTER GUARDRAIL BLOCK]

### PROMPT 1F: Deterministic Test Workload, Automated Stage 1 Gate & Documentation

Finalize Stage 1 (`v0.1-discovery`) so it is repeatable, self-verifying, and demo-ready:

1. **Deterministic Test Workload (`workloads/orbit-demo-workload/`):**
   - Create a tiny, self-contained .NET 8 Minimal API container (`Dockerfile` + `Program.cs`, listening on port `8080`, image tag `orbit-demo-workload:latest`) exposing:
     - `GET /health` -> `{ status: "ok", instanceId, uptimeSeconds }`
     - `GET /info` -> `{ hostname, cpuCount, environment }`
     - `GET /work?cpuMs=30&memMb=8&delayMs=10&failRate=0` -> performs deterministic CPU spin for `cpuMs` (clamped 0..2000), temporary byte-array allocation of `memMb` (clamped 0..256), async delay `delayMs` (clamped 0..5000), optional probabilistic HTTP 500 based on `failRate` (0.0..1.0), returning `{ elapsedMs, cpuMs, memMb, delayMs, instanceId }`.
   - Do NOT auto-run it inside the main `deploy/docker-compose.yml` cluster—keep it as a clean standalone image ready to be built and verified.

2. **Automated Stage 1 Verification Script (`scripts/verify-stage-1.ps1`):**
   Write a Windows PowerShell 5.1-compatible script (`scripts/verify-stage-1.ps1`) that fails fast with clear PASS/FAIL output on every step:
   - Step 1: Verify `GET http://localhost:5080/api/health` returns 200 and `database == "Connected"`.
   - Step 2: Verify `GET http://localhost:3000` returns HTTP 200.
   - Step 3: Poll `GET http://localhost:5080/api/nodes` (up to 20s) until all 3 workers (`worker-a-general`, `worker-b-gpu`, `worker-c-highmem`) are `Online` and have `lastRttMs != null`.
   - Step 4: Verify `worker-b-gpu` reports `gpu.cuda` with `isSimulated == true`.
   - Step 5: Stop `worker-b-gpu` via `docker compose -f deploy/docker-compose.yml stop worker-b-gpu`, poll up to 22s, and assert `worker-b-gpu` transitions to `Offline` while `worker-a-general` and `worker-c-highmem` remain `Online`.
   - Step 6: Restart `worker-b-gpu` via `docker compose -f deploy/docker-compose.yml start worker-b-gpu`, poll up to 15s, and assert it reconnects back to `Online`.
   - Step 7: Verify `/api/nodes/events` contains `Offline` and `Reconnected` entries for `worker-b-gpu`.
   - Step 8: Build `workloads/orbit-demo-workload`, run a temporary container, verify `/health` and `/work?cpuMs=25&memMb=4&delayMs=10` return 200, then remove the temporary container.

3. **Documentation (`docs/` & `README.md`):**
   - `docs/architecture/worker-protocol.md`: document the binary framing layout, frame types, handshake sequence, RTT ping/pong formula, heartbeat timeout state machine (`Online -> Degraded -> Offline`), and reconnect backoff.
   - `README.md`: quickstart commands, architecture summary, Stage 1 verification command, AND a short **"Multi-Laptop LAN Demo"** section showing how a teammate runs `Orbit.WorkerAgent` on a second laptop pointing `ORBIT_CONTROL_PLANE_HOST=<your-lan-ip>` to port `7100` for your Network Programming demo.

### VERIFICATION GATE
1. Run `dotnet test src/backend/Orbit.sln` -> 100% pass.
2. Run `powershell -ExecutionPolicy Bypass -File scripts/verify-stage-1.ps1` -> ALL 8 steps PASS.
3. Confirm `git status` has no untracked junk or build artifacts.
```

---

## Stage 1 Release Merge Checklist (Run Yourself After Prompt 1F Passes)

Once **every step** of `scripts/verify-stage-1.ps1` passes:

```powershell
git add -A
git commit -m "stage-1f: demo workload, automated verification script, and docs"
git checkout main
git merge --no-ff stage/1-discovery -m "Release v0.1-discovery: Stage 1 Infrastructure Discovery & TCP Worker Protocol"
git tag -a v0.1-discovery -m "Working Stage 1: TCP worker protocol, 3-node discovery, live SignalR dashboard"
```

At this point, **`main` holds a complete, working, grade-worthy `v0.1-discovery` release**. When you are ready for Stage 2, branch `git checkout -b stage/2-deployment` from `main`—your working Stage 1 stays completely protected.

---

## Troubleshooting Follow-Up Prompt (If Any Sub-Prompt Fails Verification)

If your AI assistant hits a compile error, Docker networking issue, or failing check during any prompt (1A–1F), paste this instead of letting it improvise wildly:

```markdown
The Verification Gate for Prompt [1X] failed with the following exact output:
[Paste exact error / logs here]

Fix ONLY the root cause of this failure while staying strictly within Prompt [1X]'s scope:
1. Explain the root cause in 2–3 sentences before editing files.
2. Do not weaken assertions, disable timeouts, or fake telemetry to make tests pass.
3. Re-run the full Verification Gate for Prompt [1X] and show the passing output.
```
