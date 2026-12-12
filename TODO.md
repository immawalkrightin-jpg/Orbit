# ORBIT — TODO & Progress Notes

Currently on: **Stage 7 (`v1.0-polish`) — COMPLETE & VERIFIED (10/10)**
Last working checkpoint: **v1.0-polish verified 10/10** (`scripts/verify-stage-7.ps1` passed 10/10 — `99/99` C# tests, `3/3` Python tests, 6 binary `.glb` models, `samples/orbit-showcase-app` Candidate Repo profiling & escalation, Interactive Hands-On Mission Tutorial, online/offline MLOps fallback, live TCP `:7100` auth enforcement, `scripts/demo-seed.ps1`, and `docs/ORBIT_TECHNICAL_REPORT.md`)
Next up: Final commit, tag `v1.0-polish`, and push to GitHub!

---

## Project Stages (Big Milestones)

Keeping `main` only for finished, tested stages so we always have something demo-ready if we run short on time.

- [x] **Stage 1 (`v0.1-discovery`)** — Node discovery, raw TCP worker protocol, SQLite persistence, live web dashboard
- [x] **Stage 2 (`v0.2-deploy`)** — Workload specs, deterministic scheduler, resource leases, running workloads via pluggable `IWorkloadRunner` (`LocalProcessWorkloadRunner` now, `DockerWorkloadRunner` on deploy)
- [x] **Stage 3 (`v0.3-router`)** — Custom L7 reverse-proxy router (round-robin, least-connections, EWMA latency-aware, circuit breaker)
- [x] **Stage 4 (`v0.4-loadout`)** — LOADOUT load generator, node fault injection, A/B strategy comparison *(core MVP target)*
- [x] **Stage 5 (`v0.5-twin3d`)** — Stylized toon 3D digital twin, expanding arena, glowing cables, built-in terminal & Undertale-style audio *(independent plugin)*
- [x] **Stage 5.5 (`v0.5.5-profiler`)** — Automated project computational profiler (GitHub/local), virtual per-node scaling escalation (no Task Manager), Server↔Server links, global Undertale audio, pro non-AI UI & guided tour
- [x] **Stage 6 (`v0.6-mlops`)** — Root-cause MLOps optimization factor attribution (Python / scikit-learn / MLflow / FastAPI) + AI Optimization Advisor chat (`AI Chat` theme) *(independent plugin)*
- [x] **Stage 7 (`v1.0-polish`)** — 3D hover silhouette fix, Python `.glb` rack generator, Candidate Repo + Interactive Mission Tutorial, TCP `:7100` auth token, demo seeder & technical report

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

> Note: Stylized cel/toon-shaded top-down/isometric 3D topology with expanding/shrinking arena, glowing interactive cables, internal CPU/RAM/GPU visibility (see `docs/architecture/3d-model-spec.md` for drop-in `.glb` or Python generator hooks), in-3D Orbit Terminal + one-click preview node toggle, and Undertale-style adaptive music (`Shallows` / `Simulation` / `AI Chat`) + warm retro SFX.

### 5A — Backend Hooks (`TrafficPulse` & Dry-Run Placement)
- [x] Add `TrafficPulseDto` + `BroadcastTrafficPulseAsync` (`"TrafficPulse"` SignalR event, ~4 Hz throttled aggregation inside `TrafficRouterService` with trailing flush and zero DB queries)
- [x] Add read-only `POST /api/workloads/preview-placement` endpoint (`DeploymentOrchestrator.PreviewPlacementAsync`) running real `WorkloadScheduler` with zero DB mutations
- [x] Unit tests verifying dry-run isolation and `TrafficPulse` aggregation/throttling (`90/90` passing)

### 5B — Core 3D Scene, Stylized Toon Shader, Drop-In GLB Spec & Dynamic Arena
- [x] Install `three` + `@types/three` and add lazy-loaded `3D Twin` tab (`features.digitalTwin = true`)
- [x] Build cel-shaded toon shader + ink outline pipeline, stylized Control Hub, General/GPU/HighMem servers (visible internal `CpuCore`, `RamBank`, `GpuModule`), and docked workload pods matching `docs/architecture/3d-model-spec.md` (with `GLTFLoader` drop-in override)
- [x] Smooth expanding/shrinking 3D arena grid + camera auto-framing as servers join/leave + HUD `+ Preview Node / - Remove Preview Node` toggle (`npm run build` 0 TS errors, lazy `DigitalTwinPage` chunk 179 kB gzip)

### 5C — Glowing 3D Cables, Hover VFX, Data Flow Simulation & Orbit Terminal
- [x] Curved GLSL glowing 3D cables (`Control` & `Data` sockets) with hover glow + connected-link count / RTT / RPS / circuit readout
- [x] Live `TrafficPulse` packets + interactive Data Flow Simulation controls + clickable Server/Cable Inspector + What-If dry-run placement glow (`green` eligible / `red` rejected)
- [x] Built-in extensible Orbit Terminal drawer (`nodes`, `inspect`, `workloads`, `deploy`, `stop`, `route`, `flow`, `whatif`, `preview`, `theme`, `help`) (`npm run build` 0 TS errors, lazy `DigitalTwinPage` chunk 196 kB gzip)

### 5D — Undertale-Style Adaptive Music & Tactile SFX
- [x] Web Audio retro/chiptune-piano engine (warm filtered triangle/pulse/music-box instruments — never shrill) sharing an ORBIT leitmotif across `Shallows` (idle), `Simulation` (active data flow / LOADOUT), and `AI Chat` (wired for Stage 6), plus drop-in `public/audio/*.mp3` override
- [x] Debounced warm retro RPG SFX for server hover/select, cable hover (voicing scales with connected link count), arena expand/shrink, data flow start, and node fault alert (`npm run build` 0 TS errors, lazy `DigitalTwinPage` chunk 199.6 kB gzip)

### 5E — Cumulative `verify-stage-5.ps1` & Tag `v0.5-twin3d`
- [x] Bump stage label to `v0.5-twin3d`, verify Vite code-split `three` chunk, run cumulative `scripts/verify-stage-5.ps1` (passed 11/11 on first run), update `README.md`
- [x] Commit Stage 5 and tag `v0.5-twin3d` on `main`

---

## Stage 5.5 — Computational Profiler, Virtual Escalation & Pro UI Polish (`v0.5.5-profiler`)

> Refocus note: ORBIT computes a project's own computational profile & optimization factors (3D assets, AI weights, media, dependencies), escalates it across virtualized servers without sacrificing the host laptop, and surfaces full interactive controls in a clean non-AI console UI.

### 5.5A — Virtual Per-Node Telemetry, Live Capabilities & Automatic Computational Profiler (Backend)
- [x] Isolated `VirtualResourceSampler` (`--telemetry-mode virtual` default, keeping `--telemetry-mode host` for real multi-machine LAN) so each worker tracks its own virtual CPU/RAM instead of Windows Task Manager
- [x] Live `PUT /api/nodes/{nodeId}/capabilities` endpoint with SQLite persistence & SignalR `NodeUpdated` broadcast
- [x] Automatic Computational Profiler (`POST /api/profiler/analyze` for GitHub repo URL, local folder path, or sample presets) returning per-component Optimization Factors + calculated workload profile
- [x] Analytical Escalation Simulator (`POST /api/profiler/escalate`) modeling multi-tier load escalation (CPU / RAM / GPU-VRAM / Bandwidth saturation cliffs) without stressing the host laptop + unit tests (`94/94` passing)

### 5.5B — Profiler Studio UI, Peer Cable Links, Bug Fixes & Global Undertale Audio
- [x] Integrate Automatic Profiler + Optimization Factors + Escalation Curve EChart into Workloads / Deployment Studio (`ProjectProfilerPanel.tsx`, `profiler.css`)
- [x] Fix 3D Cable Inspector `×` close bug (`OrbitCableSystem.setSelectedCable(null)`)
- [x] Add Server ↔ Server (East-West) glowing cable linking (`Link Servers` toggle + terminal `link`/`unlink`/`links`, amber peer curves with live East-West traffic packets)
- [x] Add custom Preview Node configurator (`PreviewNodePopover.tsx`) + live Capability Editor in Infrastructure drawer & 3D Server Inspector
- [x] Lift fixed/boosted `OrbitAudioEngine` globally into `App.tsx` (`orbitAudioContext.tsx`, works across all tabs, auto-arms on first click, smooth 1.8s crossfades, Vite `HEAD` MIME fix; `npm run build` 0 TS errors)

### 5.5C — Pro Engineering UI Overhaul, Custom ORBIT Logo & First-Run Guided Tour
- [x] Replace "AI-ish" dark-navy neon/oval pills & glowing orbs across all tabs (`styles.css`, `loadout.css`, `twin3d*.css`) with a flat carbon/graphite engineering console + slim matte 3D toolbar + subtle `SIM` tag + workloads runtime note
- [x] Custom SVG ORBIT orbital emblem + flat topbar telemetry strip in `App.tsx`
- [x] Replayable 5-step First-Run Guided Tour (`GuidedTour.tsx`, `? Tour`) + `scripts/verify-stage-5-5.ps1` passed **8/8** -> bump `v0.5.5-profiler`, update `README.md`, ready to commit & tag `v0.5.5-profiler`

---

## Stage 6 — Predictive Optimization & MLOps (`v0.6-mlops`)

- [x] **6A — Python MLOps Workspace (`src/ml/`):** SQLite LOADOUT loader + deterministic physics-calibrated bootstrap, leakage-free `GroupShuffleSplit(group=experiment_id)`, 4 MLflow-tracked models (`BaselineMean`, `RidgeRegression`, `RandomForest`, `GradientBoosting` champion @ R² `0.812`), permutation feature importances (project + infra), FastAPI `:8100` (`/health`, `/model-info`, `/retrain`, `/predict/latency`, `/advise`), and `test_ml.py` (`3/3` passing)
- [x] **6B — Control Plane Integration:** `MlInferenceClient` (strict 300ms prediction timeout), `PredictiveScoringStrategy` behind `HardConstraintFilter` with automatic fallback to `ResourceAware`, `AnalyticalAdvisorFallback`, `/api/mlops/*` endpoints, `features.mlops = true`, and unit tests (`97/97` passing)
- [x] **6C — Frontend `MLOps` Tab & AI Advisor Chat:** activates global `AI Chat` Undertale theme on mount, renders MLflow model comparison table + tree-shaken ECharts Feature Importance chart + interactive Advisor Chat with project context presets, quick prompts, per-node predictions, project/infra fix cards, and inline Before/After `Simulate What-If` checks + `Predictive (ML)` strategy option in Workloads (`npm run build` 0 TS errors) + Step 6 in `GuidedTour.tsx`
- [x] **6D — `dev-up.ps1` + `scripts/verify-stage-6.ps1`:** auto-starts `:8100` when `src/ml/.venv` exists; `verify-stage-6.ps1` passed **10/10** (proving online ML prediction/advice AND live-kill automatic fallback to `ResourceAware` + `analytical-fallback`); bumped `v0.6-mlops`, updated `README.md`

---

## Stage 7 — Polish & Final Release (`v1.0-polish`)

- [x] **7A — 3D Silhouette, TCP Auth & Relative Local Paths:** per-mesh inverted-hull 3D hover silhouette (`toonAssets.ts`, `OrbitTwinScene.ts`), constant-time optional `SharedToken` on TCP `:7100` (`--auth-token` / `ORBIT_GATEWAY_TOKEN` + loopback unit tests), repo-relative local folder scanning in `ProjectSourceScanner` (`99/99` tests passing)
- [x] **7B — Python `.glb` Generator, Candidate Repo & Hands-On Mission Tutorial:** `tools/generate_server_glbs.py` generating all 5 binary glTF 2.0 server/hub/pod racks + `samples/orbit-showcase-app/public/models/showroom_hero.glb`, real built-in Candidate Repository (`samples/orbit-showcase-app/`), 1-click `Load Tutorial Candidate` in Profiler, and upgraded collapsible 6-step button-by-button Interactive Mission Tutorial (`? Tutorial`, with terminal `nodes` / `link` / `help` starter guide)
- [x] **7C — Demo Seeder, Final Verification & Technical Report:** bumped stage to `v1.0-polish`, added `scripts/demo-seed.ps1`, ran `scripts/verify-stage-7.ps1` (**10/10 PASS** on first run!), wrote `docs/ORBIT_TECHNICAL_REPORT.md`, and updated `README.md`
- [x] **7.5 — Intro + Login Gate & Auto-Checking Spotlight Tutorial:** cinematic geometric boot intro + operator login (`IntroLoginGate.tsx`, auto-arms Undertale audio on entry while staying mutable in topbar, `Sign Out` replay), typed `tutorialBus.ts`, `data-tour` target hooks across all 6 tabs, live non-blocking `NEXT:` spotlight bracket, and 7-mission auto-checking lifecycle from empty slate -> Candidate Repo -> 3D servers/links/terminal -> deploy -> route -> LOADOUT -> AI Advisor -> full Clean Teardown (`npm run build` 0 TS errors)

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
- **Dec 11:** Locked Stage 5 design: stylized cel/toon top-down/isometric 3D space (expanding/shrinking arena, glowing interactive cables, internal CPU/RAM/GPU meshes documented in `docs/architecture/3d-model-spec.md`, `+ Preview Node` toggle + built-in extensible Orbit Terminal, and Undertale-style adaptive music + SFX). Finished 5A (`TrafficPulse` ~4 Hz SignalR event + read-only `POST /api/workloads/preview-placement`, `90/90` tests passing).
- **Dec 11:** Finished 5B — stylized cel/toon 3D Digital Twin core (`three` cleanly code-split into lazy `DigitalTwinPage` chunk, 0 TS errors), visible internal `CpuCore`/`RamBank`/`GpuModule` hardware + `GLTFLoader` drop-in hook, expanding/shrinking arena grid, and `+ Preview Node / - Remove Preview` HUD controls.
- **Dec 11:** Finished 5C — glowing GLSL 3D cables (`cableSystem.ts`), hover scan glow + connected cable count/RTT/RPS/circuit telemetry, live `TrafficPulse` + Data Flow Simulation packets, What-If dry-run placement glow, and built-in extensible Orbit Terminal (`OrbitTerminal.tsx`, toggle via `` ` ``). Fixed 2 `ewma: number | null` TS errors + added `twin3d-extras.css`; `npm run build` clean (0 TS errors).
- **Dec 11:** Finished 5D — Undertale-style Web Audio adaptive music engine (`orbitAudioEngine.ts`: shared 4-bar ORBIT leitmotif across `Shallows` 86 BPM, `Simulation` 126 BPM, `AI Chat` 78 BPM, 2.4 kHz low-pass warmth, drop-in `.mp3` override) + deduplicated warm retro RPG SFX wired into `DigitalTwinPage.tsx` with interactive Sound/Theme/Volume HUD controls (`npm run build` clean, 0 TS errors).
- **Dec 11:** Stage 5 (`v0.5-twin3d`) verified end-to-end! `scripts/verify-stage-5.ps1` passed 11/11 on the first try (`90/90` tests, separate lazy `DigitalTwinPage` chunk confirmed, dry-run `preview-placement` zero-mutation + lease-rejection verified, plus all Stage 1–4 gates green). Ready to tag `v0.5-twin3d` and kick off Stage 6 (`v0.6-mlops`).
- **Dec 12:** Refocused ORBIT into its true core vision: automatic project computational profiling (GitHub/local/presets), isolated virtual per-node scaling escalation without melting the host laptop, Server↔Server peer links, global Undertale audio, and pro non-AI UI polish. Finished **5.5A** backend (`VirtualResourceSampler`, `PUT /api/nodes/{id}/capabilities`, `ProjectProfiler`, `EscalationSimulator`, `ProjectSourceScanner` — `94/94` tests passing).
- **Dec 12:** Finished **5.5B** frontend (`ProjectProfilerPanel` + log-axis Escalation Curve EChart, live Capability Editor in Infrastructure & 3D, Cable Inspector `×` fix, Server↔Server East-West glowing peer links + `link`/`unlink`/`links` terminal commands, custom `PreviewNodePopover`, and global `OrbitAudioProvider` with Vite `HEAD` MIME fix & boosted warm mix; `npm run build` 0 TS errors).
- **Dec 12:** Stage 5.5 (`v0.5.5-profiler`) verified end-to-end! Finished **5.5C** (flat carbon/graphite UI overhaul across all tabs + 3D HUD, custom SVG ORBIT emblem, flat topbar telemetry strip, replayable 5-step Guided Tour, and `scripts/verify-stage-5-5.ps1`). Caught and fixed PS 5.1 `Start-Process -Wait` build-server hang, `Invoke-RestMethod` array unwrapping, and stale-DB `lastSeenUtc` race; all **8/8** checks passed (`94/94` backend tests, `0` TS errors, virtual CPU `5.71% / 3.01% / 4.61%`, live capabilities round-trip, and `compress-3d` cutting 200 RPS P95 from `1689.4 ms` → `982.6 ms`). Updated `README.md`; ready to commit/tag `v0.5.5-profiler` and move to Stage 6 (`v0.6-mlops`).
- **Dec 12:** Stage 6 (`v0.6-mlops`) complete & verified **10/10**! Built isolated Python MLOps workspace (`src/ml/` on Python 3.14.3 `.venv` with `scikit-learn` + `mlflow-skinny` + `fastapi` + `uvicorn`), leakage-free `GroupShuffleSplit`, 4 MLflow-tracked models (`GradientBoosting` champion @ RMSE `94.4 ms`, R² `0.812` vs `BaselineMean` RMSE `221.4 ms`), `PredictiveScoringStrategy` (300ms budget + automatic fallback to `ResourceAware`), C# `AnalyticalAdvisorFallback`, and the **MLOps & AI Advisor** tab (triggering the `AI Chat` Undertale theme + inline `Simulate What-If`). `scripts/verify-stage-6.ps1` passed **10/10** including killing `:8100` mid-run and verifying both automatic fallbacks. Ready to commit & tag `v0.6-mlops`.
- **Dec 12:** Stage 7 (`v1.0-polish`) COMPLETE & VERIFIED **10/10** on first run! Replaced the 3D hover cube with a crisp per-mesh toon silhouette, generated all 6 valid binary glTF 2.0 `.glb` files via `tools/generate_server_glbs.py`, shipped the real `samples/orbit-showcase-app/` Candidate Repository, upgraded `? Tutorial` into a collapsible hands-on button-by-button Mission Tutorial (with Candidate Repo copy/load + concise Orbit Terminal starter commands + `help`), added constant-time TCP `:7100` SharedToken auth (verified live + `99/99` C# tests), added `scripts/demo-seed.ps1`, and wrote `docs/ORBIT_TECHNICAL_REPORT.md`. Ready to tag `v1.0-polish`!
- **Dec 12:** Added **Stage 7.5 onboarding polish**: geometric Intro animation + Login gate (`IntroLoginGate.tsx`, auto-arms global Undertale audio on entry while keeping topbar mute + sidebar `Sign Out` replay) and upgraded `? Tutorial` into a live **Auto-Checking Spotlight** 7-mission flow (`tutorialBus.ts`, `data-tour` targets across all 6 tabs, empty-slate reset -> full pipeline -> Clean Teardown back to zero; `npm run build` 0 TS errors).
