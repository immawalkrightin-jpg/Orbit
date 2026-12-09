# ORBIT — Project Roadmap & Living To-Do List

**Active Stage:** Stage 1 (`v0.1-discovery`) — Infrastructure Discovery & TCP Worker Protocol  
**Current Progress:** Prompt **1A Complete & Verified** (`dotnet test`: 5/5 passing, 0 warnings, 0 errors)  
**Next Up:** Initialize Git (`main` + `stage/1-discovery`), then run **Prompt 1B** (PostgreSQL + REST API)  
**Reference Docs:** [Evaluation & Architecture Plan](docs/planning/orbit_evaluation_and_plan.md) · [Stage 1 Prompt Plan](docs/planning/stage_1_prompt_plan.md)

> **Legend:** `[x]` Done · `[/]` In Progress · `[ ]` Pending  
> **Working-Version Rule:** Only merge a stage branch into `main` and check off the big Stage task below once its automated verification gate (`scripts/verify-stage-<n>.ps1`) passes cleanly.

---

## Master Project To-Do List (Stages = Big Milestones)

- [/] **Stage 1 (`v0.1-discovery`) — Infrastructure Discovery & TCP Worker Protocol** *(Active — 1A of 1F done)*
  - Working version: 3 heterogeneous workers connected over raw length-prefixed TCP with RTT probing, timeout detection, PostgreSQL persistence, and a live SignalR + ECharts web dashboard.
- [ ] **Stage 2 (`v0.2-deploy`) — Workload Studio, Deterministic Scheduler, Atomic Leases & Docker Deployment**
  - Working version: Register workloads with hard/soft constraints, explainable placement traces, atomic DB resource leasing, and real Docker container start/stop on workers.
- [ ] **Stage 3 (`v0.3-router`) — Custom L7 Reverse-Proxy Traffic Router**
  - Working version: Infrastructure-aware reverse proxy (`/route/{workload}/*`) with Round-Robin, Least-Connections, and EWMA Latency-Aware strategies, active health probes, and circuit-breaker failover.
- [ ] **Stage 4 (`v0.4-loadout`) — LOADOUT Experimentation & A/B Strategy Benchmarking *(Core MVP Complete)***
  - Working version: Async HTTP load generator, controlled node fault injection, P50/P95/P99 comparison charts, and ML-ready dataset export.
- [ ] **Stage 5 (`v0.5-twin3d`) — 3D Infrastructure Digital Twin *(Independent Plugin)***
  - Working version: Lazy-loaded Three.js / React Three Fiber 3D topology synced to live SignalR state, workload blocks, animated traffic flows, and click-to-inspect failover.
- [ ] **Stage 6 (`v0.6-mlops`) — Predictive Optimization & MLOps Pipeline *(Independent Plugin)***
  - Working version: Python FastAPI + MLflow latency prediction trained on LOADOUT datasets, plugged into the scheduler with strict timeout & deterministic fallback.
- [ ] **Stage 7 (`v1.0-polish`) — Final Polish, Multi-Laptop LAN Demo & Optional Add-Ons**
  - Working version: Optional NL-to-Spec Deployment Studio, Prometheus `/metrics`, multi-host LAN runbook, and final academic benchmark report.

---

## Stage 1 — Infrastructure Discovery & TCP Worker Protocol (`v0.1-discovery`)

**Branch:** `stage/1-discovery` · **Status:** In Progress (`1A` verified; Git setup + `1B`–`1F` remaining)

### Immediate Workflow Hygiene (Do Before Prompt 1B)
- [ ] Initialize Git repository in `D:\Academic_projects\Web-dev\Orbit` (`git init`, create initial commit on `main`).
- [ ] Create and switch to `stage/1-discovery` branch (`git checkout -b stage/1-discovery`) and commit Prompt 1A baseline (`stage-1a: solution bootstrap, domain models, and TCP framing codec`).

### 1A — Repo Bootstrap, Domain Models & TCP Wire Protocol Codec
- [x] Create `.gitignore` for .NET, Node, Docker overrides, `.env`, and IDE files.
- [x] Scaffold `.NET 8.0` solution (`src/backend/Orbit.sln`) with `Orbit.Contracts`, `Orbit.Domain`, `Orbit.Infrastructure`, `Orbit.ControlPlane`, `Orbit.WorkerAgent`, and `tests/Orbit.UnitTests`.
- [x] Implement 4-byte Big-Endian length-prefixed JSON codec (`TcpFrameCodec`) with 1 MB max payload limit, partial-read handling, and `ProtocolFramingException`.
- [x] Define `ProtocolEnvelope`, `MessageType`, all 7 payload records (`Register`, `RegisterAck`, `Heartbeat`, `Telemetry`, `Ping`, `Pong`, `Error`), and `CapabilityDto` (with `IsSimulated`).
- [x] Define Stage 1 domain models (`WorkerNode`, `NodeCapability`, `NodeTelemetrySnapshot`, `NodeEvent`, `NodeStatus`, `NodeEventType`) and REST/SignalR DTOs (`NodeDtos.cs`).
- [x] Pass framing unit tests (`TcpFrameCodecTests`: 5/5 passed — fragmented 1-byte reads, coalesced frames, zero/oversized/truncated rejections).
- [ ] *(Optional minor hardening)* Expand `TcpFrameCodecTests` to round-trip each distinct payload record type (`RegisterPayload`, `TelemetryPayload`, `PingPayload`, etc.) rather than reusing `HeartbeatPayload` across all `MessageType` cases.

### 1B — PostgreSQL Persistence, EF Core Migration & Control Plane REST API
- [ ] Configure `OrbitDbContext` with PostgreSQL (`Npgsql.EntityFrameworkCore.PostgreSQL`) and snake_case schema (`worker_nodes`, `node_capabilities`, `node_telemetry_snapshots`, `node_events`).
- [ ] Generate initial append-only EF Core migration `Stage1_InitialDiscovery`.
- [ ] Implement `INodeRepository` / `NodeRepository` (node upsert + capability sync, telemetry snapshot insert + retention pruning, event logging, query methods).
- [ ] Configure Control Plane (`ASPNETCORE_URLS=http://+:5080`, Swagger, CORS, auto-migrate with startup retry).
- [ ] Implement REST endpoints: `GET /api/health`, `GET /api/system/capabilities`, `GET /api/nodes`, `GET /api/nodes/{nodeId}`, `GET /api/nodes/{nodeId}/telemetry`, `GET /api/nodes/events`.
- [ ] Create `deploy/docker-compose.yml` with healthy PostgreSQL 16 service and pass Prompt 1B Verification Gate.

### 1C — Control Plane TCP Worker Gateway, Heartbeat Reaper & SignalR Hub
- [ ] Add SignalR hub (`Hubs/OrbitHub.cs` at `/hubs/orbit`) with `GetClusterSnapshot()` and `IRealtimeBroadcaster` (`NodeUpdated`, `TelemetryUpdated`, `NodeEventLogged`).
- [ ] Implement `WorkerTcpGatewayService` (`TcpListener` on port `7100`, `NoDelay = true`, 5s `Register` handshake timeout, serialized outbound writes, duplicate/reconnect handling).
- [ ] Add periodic `Ping`/`Pong` loop (every 4s) computing real TCP RTT (`lastRttMs`) and pushing live updates.
- [ ] Implement `NodeHealthEvaluator` + `HeartbeatReaperService` (tick every 2s; `Degraded` > 6s, `Offline` > 15s) logging lifecycle events.
- [ ] Write & pass unit tests for `NodeHealthEvaluator` and live loopback TCP gateway handshake/RTT/disconnect tests.

### 1D — Standalone Worker Agent, 3 Heterogeneous Profiles & Compose Cluster
- [ ] Create 3 worker profile JSONs in `deploy/worker-profiles/`: `worker-a-general.json`, `worker-b-gpu.json` (`isSimulated: true` GPU/VRAM), `worker-c-highmem.json`.
- [ ] Implement cross-platform `SystemResourceSampler` (Linux `/proc` + cgroup v2 memory limits for Docker, clean Windows/macOS fallback for standalone LAN execution).
- [ ] Implement `WorkerClientService` (env/CLI config for Control Plane host/port + profile path, `Register` handshake, immediate `Pong` reply, 2s `Telemetry` + `Heartbeat`, exponential backoff reconnect with jitter).
- [ ] Create `.NET 8` Dockerfiles for `Orbit.ControlPlane` and `Orbit.WorkerAgent` and wire Postgres + Control Plane + 3 resource-limited workers into `deploy/docker-compose.yml`.
- [ ] Verify live 3-node registration, `stop worker-b-gpu` -> `Offline`, and `start worker-b-gpu` -> auto-reconnect `Online`.

### 1E — Live React + TypeScript Infrastructure Dashboard
- [ ] Scaffold `src/frontend/` (Vite + React + TypeScript + `@microsoft/signalr` + `echarts`) with Vite dev proxy and Nginx production `Dockerfile` wired on port `3000` in `deploy/docker-compose.yml`.
- [ ] Implement typed REST client and resilient SignalR store (`useOrbitCluster`) with auto-reconnect + snapshot resync.
- [ ] Build app shell driven by `/api/system/capabilities` (showing only active Stage 1 Infrastructure view + live health/SignalR header).
- [ ] Build Infrastructure Dashboard: Cluster KPI bar, live Node Cards (CPU/RAM gauges, RTT, clear `Real` vs `SIM` capability badges), clickable Node Inspector Drawer (live ECharts CPU/RAM & RTT charts), and Live Event Timeline.
- [ ] Verify `npm run build` succeeds with 0 TS errors and browser updates live on worker stop/start without reload.

### 1F — Demo Workload Prep, Automated Verification & Stage 1 Release Gate
- [ ] Create standalone deterministic test container `workloads/orbit-demo-workload/` (`/health`, `/info`, `/work?cpuMs=&memMb=&delayMs=&failRate=`).
- [ ] Write and run automated `scripts/verify-stage-1.ps1` passing all 8 end-to-end checks.
- [ ] Write `docs/architecture/worker-protocol.md` and `README.md` (including multi-laptop LAN demo instructions).
- [ ] Merge `stage/1-discovery` into `main` (`--no-ff`) and tag `v0.1-discovery`.

---

## Stage 2 — Workload Studio, Scheduler, Atomic Leases & Docker Deployment (`v0.2-deploy`)

**Branch:** `stage/2-deployment` *(branch from `v0.1-discovery`)* · **Status:** Pending

- [ ] Define `WorkloadSpec`, `DeploymentInstance`, `ResourceLease`, and `PlacementDecision` models + append-only EF Core migration.
- [ ] Implement `ISchedulingStrategy` pipeline: Hard-Constraint Filter (with rejection reasons) + Soft-Preference Scorer (`FirstFitStrategy` & `ResourceAwareScoringStrategy`).
- [ ] Implement atomic PostgreSQL resource lease acquisition with UTC TTL expiry and heartbeat renewal (verified with concurrent double-booking integration test).
- [ ] Extend TCP worker protocol (`DeployContainer`, `StopContainer`, `ContainerStatus`) and add `Docker.DotNet` container runtime + dynamic host port mapping + `/health` readiness probing in `Orbit.WorkerAgent`.
- [ ] Build Frontend Workload Deployment Studio (`src/features/workloads/`) with preset templates, deployment list, stop/redeploy actions, and Scheduler Decision Trace viewer.
- [ ] Add cumulative `scripts/verify-stage-2.ps1`, merge to `main`, and tag `v0.2-deploy`.

---

## Stage 3 — Custom L7 Reverse-Proxy Traffic Router (`v0.3-router`)

**Branch:** `stage/3-router` *(branch from `v0.2-deploy`)* · **Status:** Pending

- [ ] Build custom reverse proxy endpoint (`ANY /route/{workloadName}/{**path}`) using pooled `SocketsHttpHandler` and diagnostic `X-Orbit-*` response headers.
- [ ] Implement `IRoutingStrategy`: `RoundRobinRoutingStrategy`, `LeastConnectionsRoutingStrategy`, and `InfrastructureAwareEwmaStrategy`.
- [ ] Add active background `/health` probing, passive failure tracking with per-instance Circuit Breaker (`Closed` -> `Open` -> `HalfOpen`), and safe failover retries.
- [ ] Stream live per-instance RPS, active connections, latency, and circuit state over SignalR + expose live policy switcher API.
- [ ] Build Frontend Traffic Routing panel (`src/features/routing/`) with live policy switcher, ECharts traffic share/latency charts, and test request inspector.
- [ ] Add cumulative `scripts/verify-stage-3.ps1` (including live mid-traffic container kill failover test), merge to `main`, and tag `v0.3-router`.

---

## Stage 4 — LOADOUT Experimentation & A/B Benchmarking (`v0.4-loadout` — Core MVP)

**Branch:** `stage/4-loadout` *(branch from `v0.3-router`)* · **Status:** Pending

- [ ] Add `ExperimentRun` and ML-ready `ExperimentSample` tables + append-only EF Core migration.
- [ ] Build high-concurrency async HTTP load generator (`PeriodicTimer` + bounded workers) with configurable RPS, concurrency, duration, and ramp-up.
- [ ] Add controlled Fault Injection (scheduled worker drain/disconnect mid-experiment) and metrics aggregation (Avg, P50, P95, P99, RPS, error rate, node imbalance).
- [ ] Expose comparison and export APIs (`/api/loadout/compare`, `/api/loadout/experiments/{id}/export.csv`).
- [ ] Build Frontend LOADOUT UI (`src/features/loadout/`) with experiment builder, live progress view, and side-by-side A/B strategy comparison ECharts.
- [ ] Add cumulative `scripts/verify-stage-4.ps1`, merge to `main`, and tag `v0.4-loadout`.

---

## Stage 5 — 3D Infrastructure Digital Twin (`v0.5-twin3d` — Independent Plugin)

**Branch:** `stage/5-digital-twin` *(branches from `v0.4-loadout` or later)* · **Status:** Pending

- [ ] Add throttled (~4 Hz) `TrafficPulse` SignalR event emitting routed request counts per `(controlPlane -> worker -> instance)`.
- [ ] Prepare lightweight `.glb` hardware silhouettes (Control Hub, Server Rack, optional GPU Module) or start with procedural placeholders.
- [ ] Build lazy-loaded React Three Fiber / Three.js scene (`src/features/digital-twin/`) bound strictly to the live SignalR store: node racks, utilization visuals, stacked workload pods, and animated traffic pulses.
- [ ] Add Orbit/preset cameras, clickable Node/Workload Inspector Drawer, live failure-simulation toggle, and dry-run scheduling "What-If Preview Mode".
- [ ] Verify bundle code-splitting and zero regression on `scripts/verify-stage-4.ps1`, merge to `main`, and tag `v0.5-twin3d`.

---

## Stage 6 — Predictive Optimization & MLOps Pipeline (`v0.6-mlops` — Independent Plugin)

**Branch:** `stage/6-mlops` *(branches from `v0.4-loadout` or later)* · **Status:** Pending

- [ ] Create isolated `src/ml/` workspace + `deploy/docker-compose.ml.yml` overlay (FastAPI inference service + MLflow).
- [ ] Build Postgres dataset exporter (`ExperimentSample` -> cleaned feature rows, split grouped by experiment run to prevent leakage).
- [ ] Train and compare 4 latency predictors (Historical Mean Baseline, Ridge Linear Regression, Random Forest, Gradient Boosting) tracked in MLflow (MAE, RMSE, R^2).
- [ ] Implement FastAPI inference service (`/health`, `/model-info`, `/predict/latency`).
- [ ] Plug `PredictiveScoringStrategy` into Control Plane Scheduler behind deterministic hard-constraint filtering with strict 300ms timeout + automatic fallback to `ResourceAwareScoringStrategy`.
- [ ] Build Frontend MLOps evaluation panel (`src/features/mlops/`) showing model version, fallback state, and Predicted vs. Actual latency charts.
- [ ] Verify `scripts/verify-stage-6.ps1` (including stopping the ML container to prove graceful fallback), merge to `main`, and tag `v0.6-mlops`.

---

## Stage 7 — Final Polish, LAN Demo & Optional Add-Ons (`v1.0-polish`)

**Branch:** `stage/7-polish` *(only if schedule permits)* · **Status:** Pending

- [ ] *(Optional)* Natural-Language-to-Spec Deployment Assistant (preview & user confirmation required; never auto-deploys).
- [ ] *(Optional)* Prometheus `/metrics` export + `deploy/docker-compose.observability.yml`.
- [ ] Verify multi-laptop LAN demonstration (Control Plane on host laptop, Worker Agents on teammates' laptops over Wi-Fi/Ethernet).
- [ ] Add one-click `scripts/demo-seed.ps1`, `docs/demo-runbook.md`, and final benchmark comparison report (`docs/evaluation/final-report.md`).
- [ ] Tag final release `v1.0-polish`.
