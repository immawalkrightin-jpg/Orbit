# ORBIT — TODO & Progress Notes

Currently on: **Stage 4 (`v0.4-loadout`) — Core MVP COMPLETE** (paused before Stage 5 for 3D models update)
Last working checkpoint: **Stage 4 verified** (`scripts/verify-stage-4.ps1` passed 11/11 — 88/88 tests, 80/80 A/B runs @ 19.8 RPS with 0% errors, compare API & ML-ready CSV verified)
Next up: **Stage 5 (`v0.5-twin3d`)** — 3D Digital Twin (waiting on user update before starting)

---

## Project Stages (Big Milestones)

Keeping `main` only for finished, tested stages so we always have something demo-ready if we run short on time.

- [x] **Stage 1 (`v0.1-discovery`)** — Node discovery, raw TCP worker protocol, SQLite persistence, live web dashboard
- [x] **Stage 2 (`v0.2-deploy`)** — Workload specs, deterministic scheduler, resource leases, running workloads via pluggable `IWorkloadRunner` (`LocalProcessWorkloadRunner` now, `DockerWorkloadRunner` on deploy)
- [x] **Stage 3 (`v0.3-router`)** — Custom L7 reverse-proxy router (round-robin, least-connections, EWMA latency-aware, circuit breaker)
- [x] **Stage 4 (`v0.4-loadout`)** — LOADOUT load generator, node fault injection, A/B strategy comparison *(core MVP target)*
- [ ] **Stage 5 (`v0.5-twin3d`)** — 3D digital twin in Three.js / R3F *(independent plugin — pause & check updates before starting 3D models)*
- [ ] **Stage 6 (`v0.6-mlops`)** — Latency prediction model (Python / FastAPI / MLflow) plugged into scheduler with deterministic fallback *(independent plugin)*
- [ ] **Stage 7 (`v1.0-polish`)** — Optional extras if time allows (NL-to-spec helper, multi-laptop LAN demo runbook, final report)

---

## Stage 1 — Infrastructure Discovery & Worker Protocol (`v0.1-discovery`)

### 1A — Solution layout & TCP framing
- [x] Repo setup, `.gitignore`, `.NET 8` solution (`Orbit.sln` + 6 projects)
- [x] Length-prefixed TCP framing codec (`TcpFrameCodec`, 4-byte big-endian length + UTF-8 JSON, 1 MB cap)
- [x] Wire message types (`Register`, `RegisterAck`, `Heartbeat`, `Telemetry`, `Ping`, `Pong`, `Error`) + capability DTOs with `IsSimulated`
- [x] Domain models (`WorkerNode`, `NodeCapability`, `NodeTelemetrySnapshot`, `NodeEvent`) & API DTOs
- [x] Framing unit tests passing (5/5 — covers 1-byte chunked reads, coalesced frames, bad/truncated headers)
- [ ] *(nice-to-have)* add round-trip test cases for `RegisterPayload`, `TelemetryPayload`, `PingPayload` individually

### 1B — SQLite persistence & Control Plane REST API
- [x] `INodeRepository` + `OrbitDbContext` + `NodeRepository` (switched from Postgres to SQLite `data/orbit.db` with UTC ticks converter + WAL mode)
- [x] Generated `Stage1_InitialDiscovery` migration via `dotnet-ef` 8.0.34
- [x] REST endpoints on port `5080` (`/api/health`, `/api/system/capabilities`, `/api/nodes`, `/api/nodes/{id}`, `/api/nodes/{id}/telemetry`, `/api/nodes/events`) + Swagger
- [x] Verified migration, build (0 warnings), unit tests (5/5), and all live HTTP responses locally
- [x] Commit 1B on `stage/1-discovery`

### 1C — TCP Worker Gateway, Heartbeat Reaper & SignalR
- [x] SignalR hub (`/hubs/orbit`) with `GetClusterSnapshot()` + live broadcasts (`NodeUpdated`, `TelemetryUpdated`, `NodeEventLogged`)
- [x] `WorkerTcpGatewayService` listening on port `7100` (`Register` handshake timeout, serialized writes, duplicate/reconnect handling)
- [x] Periodic `Ping`/`Pong` loop (every 4s) to measure real TCP RTT (`lastRttMs`)
- [x] `NodeHealthEvaluator` + `HeartbeatReaperService` (tick 2s: `Degraded` > 6s, `Offline` > 15s)
- [x] Unit tests for health state transitions + live loopback TCP gateway test (16/16 passing, verified live on ports `5080` & `7100`)
- [x] Commit 1C on `stage/1-discovery`

### 1D — Worker Agent & 3 Node Profiles
- [x] 3 worker profile JSONs (`worker-a-general`, `worker-b-gpu` with simulated GPU/VRAM, `worker-c-highmem`)
- [x] Cross-platform CPU/RAM sampler (Windows `GetSystemTimes` + `GlobalMemoryStatusEx`, Linux `/proc` + cgroup v2)
- [x] `Orbit.WorkerAgent` TCP client (connect, register, answer `Ping` with `Pong`, push telemetry every 2s, reconnect with exponential backoff + jitter)
- [x] Live end-to-end test: Control Plane + 3 local Worker Agents, verified RTT, `Degraded -> Offline`, worker restart, and Control Plane restart auto-reconnect (21/21 tests passing)
- [x] Commit 1D

### 1E — Live React + TypeScript Dashboard
- [x] Vite + React + TS + `@microsoft/signalr` + `echarts` under `src/frontend/` (proxy `/api` & `/hubs` to `localhost:5080`)
- [x] SignalR cluster store with auto-reconnect + snapshot resync
- [x] Infrastructure page: cluster summary bar, live node cards (CPU/RAM/RTT + clear `SIM` badge on simulated hardware), clickable node drawer with live ECharts, live event feed
- [x] Verified `npm run build` (0 TS errors) + live Vite `:5173` proxy with Control Plane + 3 Online workers
- [x] Fix empty-state command in `InfrastructurePage.tsx` (`Orbit.Worker` -> `Orbit.WorkerAgent`)
- [x] Commit 1E

### 1F — Demo Workload & Stage 1 Sign-off
- [x] Small deterministic test workload (`workloads/orbit-demo-workload/` — `/health`, `/info`, `/work`) ready for Stage 2
- [x] One-command local runner (`scripts/dev-up.ps1`) + automated verification script (`scripts/verify-stage-1.ps1` — 8/8 passed)
- [x] Protocol notes (`docs/architecture/worker-protocol.md`) + `README.md` (including multi-laptop LAN setup)
- [x] Commit 1F and tag `v0.1-discovery` on `main`

---

## Stage 2 — Workload Deployment & Scheduling (`v0.2-deploy`)

> Runtime note: build behind `IWorkloadRunner` with `LocalProcessWorkloadRunner` during development, then drop in `DockerWorkloadRunner` when deploying.

### 2A — Contracts, Domain Models, Scheduler Engine & Atomic Leases
- [x] Extend `MessageType` + wire payloads (`DeployWorkload`, `DeployWorkloadAck`, `StopWorkload`, `WorkloadStatus`) and add `WorkloadDtos.cs`
- [x] Add Domain models (`WorkloadSpec`, `DeploymentInstance`, `ResourceLease`, `PlacementDecision`) + pure deterministic scheduler (`HardConstraintFilter`, `FirstFitStrategy`, `ResourceAwareStrategy`)
- [x] Add EF Core SQLite mappings (`workload_specs`, `deployment_instances`, `resource_leases`, `placement_decisions`) + `IWorkloadRepository` with atomic lease acquisition + `Stage2_WorkloadScheduling` migration
- [x] Unit tests for hard-constraint rejection reasons, strategy scoring, and concurrent exclusive-GPU lease race test (37/37 passing; Stage 1 verify 8/8 clean)
- [x] Commit 2A

### 2B — Control Plane Orchestration, TCP Dispatch, Lease Reaper & APIs
- [x] Extend `WorkerTcpGatewayService` to send `DeployWorkload`/`StopWorkload` commands and handle `DeployWorkloadAck`/`WorkloadStatus` + lease renewals
- [x] Add `LeaseReaperService` (expire leases on dead/offline nodes, release on stop/fail)
- [x] Add Workload/Deployment REST endpoints, SignalR `DeploymentUpdated` broadcast, and flip `features.workloads = true` (42/42 tests passing; live REST smoke test passed)
- [x] Commit 2B

### 2C — Worker `IWorkloadRunner` & `LocalProcessWorkloadRunner`
- [x] Auto-advertise `runtime.process` capability on workers
- [x] Implement `IWorkloadRunner` + `LocalProcessWorkloadRunner` (dynamic free port allocation, launch `Orbit.DemoWorkload`, `/health` readiness probe, clean stop + exit monitoring)
- [x] Wire `DeployWorkload`/`StopWorkload` handlers into `WorkerClient` + tests (44/44 passing + live end-to-end GPU deploy/contention/stop/re-deploy verified)
- [x] Commit 2C

### 2D — Frontend Workload Deployment Studio & Decision Trace
- [x] Activate `Workloads` tab via `/api/system/capabilities`
- [x] Build Deployment Studio form + preset templates (General API, GPU Inference, High-Mem Batch)
- [x] Live Deployments table (assigned node, endpoint, lease TTL, Stop/Redeploy) + expandable Scheduler Decision Trace viewer (`npm run build` 0 TS errors)
- [x] Commit 2D

### 2E — Cumulative `verify-stage-2.ps1` & Tag `v0.2-deploy`
- [x] Bump stage label to `v0.2-deploy`, add `Orbit.DemoWorkload` build & stray-process cleanup to `scripts/dev-up.ps1`, update `README.md`
- [x] Cumulative `scripts/verify-stage-2.ps1` passed 10/10 on first run (Stage 1 + GPU placement, live `/work`, 409 contention, stop/lease release/re-deploy, failover)
- [x] Commit 2E and tag `v0.2-deploy` on `main`

---

## Stage 3 — L7 Reverse-Proxy Traffic Router (`v0.3-router`)

### 3A — Routing Engine, Load-Balancing Strategies, Circuit Breaker & Metrics
- [x] Add `RoutingDtos.cs` (`RoutingPolicyDto`, `UpdateRoutingPolicyRequest`, `InstanceRoutingStatsDto`, `RoutingSnapshotDto`)
- [x] Implement pure `IRoutingStrategy` (`RoundRobin`, `LeastConnections`, `InfrastructureAware`) + `TrafficRouterSelector`
- [x] Implement thread-safe `InstanceCircuitBreaker` (`Closed -> Open -> HalfOpen`) and `InstanceMetricsTracker` (EWMA latency, P50/P95, active connections, error counters)
- [x] Unit tests covering all 3 strategies, circuit-breaker state machine, and latency percentiles (79/79 passing)
- [x] Commit 3A

### 3B — Custom L7 Reverse Proxy, Active Health Prober & Routing APIs
- [x] Persist `WorkloadRoutingPolicy` (`workload_routing_policies`) + `Stage3_TrafficRouting` SQLite migration
- [x] Implement `TrafficRouterService` (`SocketsHttpHandler` pooling, `/route/{workloadName}/{**path}`, `X-Orbit-*` headers, idempotent failover retry)
- [x] Implement `ActiveHealthProberService` (3s `/health` probing), SignalR `RoutingStatsUpdated` push, and `RoutingEndpoints` (`features.routing = true`)
- [x] Integration failover test proving circuit opening and 0% error rate across healthy upstream (81/81 tests passing)

### 3C — Frontend Traffic Routing Panel
- [x] Proxy `/route` in `vite.config.ts` and activate `Routing` tab via `/api/system/capabilities`
- [x] Build live policy switcher, ECharts traffic share & latency charts, circuit/probe table, and "Send Test Request / Burst 10" `X-Orbit-*` header inspector (`npm run build` 0 TS errors; live 2-instance `/route` + kill-by-PID failover verified)
- [x] Commit 3B + 3C

### 3D — Cumulative `verify-stage-3.ps1` & Tag `v0.3-router`
- [x] Cumulative `scripts/verify-stage-3.ps1` passed 10/10 on first run (Stage 1 + 2 + 2-instance 10/10 `/route` distribution + live kill-by-PID 15/15 0%-error failover)
- [x] Bump stage label to `v0.3-router`, fill in `LeastConnections` & prober/breaker details in `README.md`
- [x] Commit 3D and tag `v0.3-router` on `main`

---

## Stage 4 — LOADOUT Benchmarking (`v0.4-loadout` — Core MVP)

### 4A — Contracts, Models, Metrics Aggregator & Batched SQLite Repository
- [x] Add `LoadoutDtos.cs` (`StartExperimentRequest`, `ExperimentRunDto`, `ExperimentProgressDto`, `ExperimentComparisonDto`)
- [x] Add `ExperimentRun` & ML-ready `ExperimentSample` domain entities + pure `ExperimentMetricsCalculator` (Avg, P50, P95, P99, RPS, error %, node balance)
- [x] Add `experiment_runs` & `experiment_samples` tables in `OrbitDbContext` + `IExperimentRepository` / `ExperimentRepository` (batched sample inserts for zero SQLite lock contention) + `Stage4_LoadoutExperiments` migration
- [x] Unit tests for percentile/balance math and SQLite batch persistence + CSV formatter (86/86 passing)
- [x] Commit 4A

### 4B — Async Load Generator, Fault Injector & LOADOUT REST/SignalR APIs
- [x] Implement `LoadoutRunnerService` (bounded-concurrency paced HTTP generator targeting `/route/{workloadName}/*`, ramp-up, optional mid-run instance fault injection, 500ms batched sample flushes, 1 Hz SignalR `ExperimentProgress`)
- [x] Add `LoadoutEndpoints` (`POST/GET /api/loadout/experiments`, `cancel`, `compare?ids=...`, `export.csv`) and flip `features.loadout = true`
- [x] Loopback load-generator integration test + live A/B benchmark + CSV export verified (88/88 passing)
- [x] Populate `TargetRps` & `Concurrency` on `ExperimentSample` in `LoadoutRunnerService.cs`
- [x] Commit 4B–4D (pending user commit & tag `v0.4-loadout`)

### 4C — Frontend LOADOUT Builder, Live Progress & A/B Comparison Charts
- [x] Activate `LOADOUT` tab via `/api/system/capabilities`
- [x] Build Experiment Builder form, live SignalR progress bar/ticker, Experiment History table (with CSV download & multi-select), and side-by-side A/B comparison ECharts (Avg/P50/P95/P99, RPS/Error %, Per-Node share) (`npm run build` 0 TS errors)

### 4D — Cumulative `verify-stage-4.ps1` & Tag `v0.4-loadout` (Core MVP)
- [x] Cumulative verification script (`scripts/verify-stage-4.ps1` passed 11/11 — Stage 1 + 2 + 3 + 80/80 `RoundRobin` vs `InfrastructureAware` A/B runs @ 19.8 RPS, 0% errors, Compare API & 80-row ML CSV export with `target_rps`/`concurrency`)
- [x] Bump stage label to `v0.4-loadout`, update `README.md`
- [ ] Commit Stage 4 and tag `v0.4-loadout` on `main`

---

## Stage 5 — 3D Digital Twin (`v0.5-twin3d`)

> Note: Top-down / isometric 3D topology with interactive glowing cable connectors between servers and live traffic pulses (dropped FPS walk-around). Check in on 3D models before starting this stage.

- [ ] Throttled (~4 Hz) `TrafficPulse` SignalR event for routed request intensity
- [ ] Lightweight `.glb` models or procedural placeholders bound to the existing SignalR store
- [ ] Lazy-loaded React Three Fiber / Three.js view (racks, utilization indicators, workload blocks, animated traffic pulses, clickable inspector + dry-run what-if preview)
- [ ] Verify code-splitting + no Stage 4 regressions, merge, tag `v0.5-twin3d`

---

## Stage 6 — Predictive Optimization & MLOps (`v0.6-mlops`)

- [ ] Isolated Python workspace (`src/ml/`): export LOADOUT samples from DB (split grouped by experiment run to avoid leakage)
- [ ] Train & compare baseline mean, Ridge regression, Random Forest, Gradient Boosting in MLflow
- [ ] FastAPI inference service (`/health`, `/model-info`, `/predict/latency`)
- [ ] `PredictiveScoringStrategy` behind deterministic hard-constraint filter with 300ms timeout + fallback to `ResourceAware`
- [ ] Frontend MLOps metrics view + `scripts/verify-stage-6.ps1` (including offline fallback check), merge, tag `v0.6-mlops`

---

## Stage 7 — Polish & Optional Extras (`v1.0-polish`)

- [ ] *(optional)* NL-to-spec preview assistant (always requires user confirmation)
- [ ] *(optional)* Prometheus `/metrics` export
- [ ] Multi-laptop LAN demo test + `scripts/demo-seed.ps1` + final benchmark notes
- [ ] Tag `v1.0-polish`

---

## Dev Notes / Log

- **Dec 10:** Initialized local Git repo on `main` (`Kickstarting`), branched `stage/1-discovery`.
- **Dec 10:** Finished 1A (solution structure, raw TCP 4-byte length-prefixed JSON codec, 5/5 tests passing).
- **Dec 10:** Switched Stage 1 DB from PostgreSQL/Docker to SQLite (`data/orbit.db`, WAL mode, UTC ticks converter) so anyone can run Stage 1 locally with just `dotnet run` and zero Docker setup. Generated `Stage1_InitialDiscovery` migration and verified all REST endpoints on port `5080`.
- **Dec 10:** Finished 1C — TCP worker gateway (port `7100`), RTT ping/pong, heartbeat reaper, SignalR `/hubs/orbit`, and loopback TCP tests (16/16 passing). Note to revisit later: add a shared auth token on port `7100` before testing on a public/campus LAN.
- **Dec 10:** Finished 1D — 3 heterogeneous worker profiles + standalone `Orbit.WorkerAgent` (21/21 tests passing). Live-tested Control Plane + all 3 workers locally: real Windows CPU/RAM + scaled 32 GB on worker-c, RTT ~7-12ms, exact `Degraded` (6s) -> `Offline` (16s) timeout, and 3/3 automatic reconnect after killing and restarting the Control Plane.
- **Dec 11:** Finished 1E — React/TS/SignalR/ECharts live dashboard under `src/frontend/` (`npm run build` clean with 0 TS errors; verified `:5173` Vite proxy serving live `/api/health`, `/api/nodes` 3/3 Online, and `/hubs/orbit/negotiate` WebSocket).
- **Dec 11:** Stage 1 (`v0.1-discovery`) verified end-to-end! Added `Orbit.DemoWorkload`, `scripts/dev-up.ps1`, `scripts/verify-stage-1.ps1`, `docs/architecture/worker-protocol.md`, and `README.md`. Caught and fixed PowerShell case-insensitive `$cp`/`$vite` variable collisions in the verify script; all 8/8 steps now pass cleanly.
- **Dec 11:** Tagged `v0.1-discovery` cleanly on `main`. Starting Stage 2 (`v0.2-deploy`) using a Nomad-style pluggable `IWorkloadRunner` (`LocalProcessWorkloadRunner` during dev, `DockerWorkloadRunner` plugged in for deployment). Stage 5 3D view will stay top-down/isometric with interactive glowing cable connectors for traffic & node links rather than FPS.
- **Dec 11:** Finished 2A — Stage 2 wire messages, workload/lease/decision models, deterministic scheduler (`FirstFit` + `ResourceAware`), atomic SQLite lease repository, `Stage2_WorkloadScheduling` migration, 37/37 tests passing, and Stage 1 regression gate still 8/8 green.
- **Dec 11:** Finished 2B — `DeploymentOrchestrator`, `LeaseReaperService`, TCP command dispatch & ack/status handlers, and all 8 Workload/Deployment REST endpoints (`42/42` tests passing + live HTTP smoke test clean).
- **Dec 11:** Finished 2C — pluggable `IWorkloadRunner` + `LocalProcessWorkloadRunner` (44/44 tests passing). Live-tested full flow: GPU workload rejected A & C, landed on `worker-b-gpu`, spawned real `Orbit.DemoWorkload` serving `/work` 200 OK, blocked 2nd GPU deploy with 409 (`Exclusive GPU is already leased`), stopped & freed lease, and re-deployed cleanly. Note to revisit later: reconcile or stop running child workloads if a worker's TCP session drops mid-flight.
- **Dec 11:** Finished 2D — Frontend Workload Deployment Studio (3 presets, strategy override, live SignalR `DeploymentUpdated` table with TTL countdown, and Scheduler Decision Trace panel for both 200 & 409 responses). `tsc --noEmit && vite build` passed cleanly on the first run.
- **Dec 11:** Stage 2 (`v0.2-deploy`) verified end-to-end! `scripts/verify-stage-2.ps1` passed 10/10 on the first try (44/44 backend tests, frontend build, GPU scheduling onto `worker-b-gpu`, live `/work` 200, 409 exclusive-GPU contention, stop + lease release + re-deploy, and Stage 1 failover). Ready to tag `v0.2-deploy` and move to Stage 3 (custom L7 Reverse Proxy).
- **Dec 11:** Tagged `v0.2-deploy` cleanly on `main`. Starting Stage 3 (`v0.3-router`) — building the custom L7 reverse-proxy traffic router in 4 slices (`3A`–`3D`).
- **Dec 11:** Finished 3A — pure routing engine (`RoundRobin`, `LeastConnections`, `InfrastructureAware` EWMA), per-instance circuit breaker (`Closed -> Open -> HalfOpen`), and 200-sample P50/P95 metrics tracker (`79/79` tests passing).
- **Dec 11:** Finished 3B + 3C — `Stage3_TrafficRouting` SQLite migration, pooled `SocketsHttpHandler` reverse proxy (`/route/{workloadName}/{**path}`), active `/health` prober, Routing UI tab with ECharts & Burst-10 tester (`81/81` backend tests + 0 TS errors). Live-verified 20/20 exact 10-10 RoundRobin spread through Vite `:5173/route`, live switch to `InfrastructureAware`, and killed one child workload by PID mid-traffic -> 15/15 HTTP 200 (0% errors).
- **Dec 11:** Stage 3 (`v0.3-router`) verified end-to-end! `scripts/verify-stage-3.ps1` passed 10/10 on the first try (81/81 backend tests, frontend build, Stage 2 GPU scheduling + 409 contention, exact 10/10 RoundRobin `/route` split, live `InfrastructureAware` switch, kill-by-PID 15/15 0%-error failover, Stage 1 failover). Ready to tag `v0.3-router` and start Stage 4 (LOADOUT Core MVP).
- **Dec 11:** Tagged `v0.3-router` cleanly on `main`. Starting Stage 4 (`v0.4-loadout`) — LOADOUT load generator, fault injection & A/B benchmarking with batched SQLite sample writes (keeps high-RPS runs lock-free and creates labeled datasets for Stage 6 ML).
- **Dec 11:** Finished 4A — LOADOUT DTOs, `ExperimentRun`/`ExperimentSample` models, `ExperimentMetricsCalculator`, invariant ML-ready CSV formatter, batched SQLite `ExperimentRepository`, and `Stage4_LoadoutExperiments` migration (`86/86` tests passing).
- **Dec 11:** Finished 4B — async LOADOUT load generator, scheduled fault injector, 500ms batched SQLite flushes, SignalR `ExperimentProgress`, compare & CSV export endpoints (`88/88` tests passing). Live A/B run on 2 instances showed `RoundRobin` (P95 47.1ms, P99 124.8ms, imbalance 0.67) vs `InfrastructureAware` (P95 33.3ms, P99 36.7ms, imbalance 12.86), 0% errors. Caught `TargetRps`/`Concurrency` missing from sample initializer (folding into 4D).
- **Dec 11:** Finished 4C — LOADOUT frontend tab (builder with 3 presets, live SignalR progress cards, history table with CSV link & multi-select, ECharts latency/balance comparison + baseline delta table). Fixed 4 TS errors + 3 DTO mismatches (`nodeBreakdown`, `liveP95LatencyMs`, `hasMetrics`), `tsc --noEmit && vite build` clean.
- **Dec 11:** Stage 4 (`v0.4-loadout` — Core MVP) verified end-to-end! `scripts/verify-stage-4.ps1` passed 11/11 (`88/88` backend tests, Vite build, Stage 1–3 checks, plus `RoundRobin` vs `InfrastructureAware` 80/80 runs @ 19.8 RPS with 0% errors, Compare API, and 80-row ML-ready CSV export with `target_rps`/`concurrency` fixed). Pausing right before Stage 5 to sync on 3D models.
