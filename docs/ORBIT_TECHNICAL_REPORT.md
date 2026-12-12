# ORBIT — Technical Report & Demo Runbook (`v1.0-polish`)

**Project:** ORBIT — Automated Computational Profiler, Virtual Scaling Escalation Simulator, Distributed Workload Router & 3D Digital-Twin Workbench  
**Scope:** Web Development, Network Programming, Distributed Systems & Applied MLOps  
**Repository:** `D:\Academic_projects\Web-dev\Orbit` (GitHub: `immawalkrightin-jpg/Orbit`)  
**Release Tag:** `v1.0-polish`

---

## 1. Problem Statement & Core Value Proposition

Modern software projects combine heterogeneous computational workloads — 3D WebGL meshes and textures, AI/ONNX weights, video/image pipelines, high-memory data frames, and low-latency APIs — while compute infrastructure itself is heterogeneous (general CPU nodes, GPU accelerators, high-memory servers, varying LAN latencies).

Developers testing on a single laptop face two practical barriers:
1. Running production-scale load against heavy workloads directly on a laptop saturates the host machine and mirrors Windows Task Manager rather than true distributed scaling.
2. Standard monitoring dashboards show *that* a server is overloaded, not *which internal artifact inside the project* (for example, an uncompressed `.glb` 3D mesh or FP32 AI model weights) caused the saturation cliff or how much latency a pipeline fix would recover.

**ORBIT solves both without sacrificing the host machine:**
- **Automatic Computational Profiling:** Scans a real project (GitHub repository URL, local folder such as `samples/orbit-showcase-app`, or realistic presets), classifies assets and manifest dependencies, ranks **Optimization Factors** with exact evidence, and calculates hardware/latency/scaling parameters.
- **Virtual Per-Node Escalation Simulation:** Workers report isolated virtual telemetry (`VirtualResourceSampler` by default, keeping `--telemetry-mode host` for real multi-laptop LAN runs). ORBIT escalates a project's computational profile across the virtual cluster to expose CPU, RAM, GPU/VRAM, and network-bandwidth breaking points and compare Before-vs-After mitigations (`compress-3d`, `quantize-model`, `optimize-media`, `add-gpu-node`).
- **Real Network Programming & Distributed Systems Core:** Underneath the simulator sits a real raw-TCP worker protocol (`:7100`), deterministic constraint scheduler with atomic SQLite leases, custom L7 reverse proxy (`/route/{workloadName}/*`) with active probing and circuit breakers, async LOADOUT benchmarking, an isolated Python MLOps pipeline (`scikit-learn` + `MLflow` + `FastAPI`), and a stylized 3D Digital Twin workbench.

---

## 2. System Architecture

ORBIT is structured as an incrementally delivered **Modular Monolith** Control Plane (`.NET 8`), standalone **Worker Agents** (`.NET 8`), a lazy code-split **React 18 + TypeScript + Three.js + ECharts** dashboard, and an isolated **Python MLOps Service** (`src/ml/`).

| Component | Port / Transport | Responsibility |
|---|---|---|
| `Orbit.ControlPlane` (ASP.NET Core 8) | HTTP/WS `:5080`, Raw TCP `:7100` | REST APIs, SignalR hub (`/hubs/orbit`), raw TCP gateway, deterministic scheduler, L7 reverse proxy, LOADOUT engine, project profiler & escalation simulator, MLOps proxy + analytical fallback |
| `Orbit.WorkerAgent` (.NET 8 CLI) | Outbound TCP `:7100` | Registers hardware & capabilities (`runtime.process`, `gpu.cuda`, `memory.tier`), answers `Ping` with `Pong`, streams virtual or host telemetry, launches/stops workloads via `IWorkloadRunner` |
| `Orbit.Infrastructure` (EF Core 8 + SQLite WAL) | `data/orbit.db` | Persists nodes, capabilities, telemetry snapshots, events, workload specs, deployments, atomic leases, placement decisions, routing policies, LOADOUT runs & samples |
| `src/frontend` (React 18 + TS + Vite) | HTTP `:5173` (proxies `/api`, `/hubs`, `/route`) | 6-tab engineering console (Infrastructure, Workloads, Routing, LOADOUT, lazy-loaded 3D Twin, MLOps & AI Advisor), global Undertale-style Web Audio engine, interactive Mission Tutorial |
| `src/ml` (Python + scikit-learn + MLflow + FastAPI) | HTTP `127.0.0.1:8100` | Leakage-free grouped training (`experiment_id`), 4-model MLflow comparison, permutation feature importance attribution, sub-300 ms latency prediction, Root-Cause Optimization Advisor |

---

## 3. Network Programming & Core Systems

### 3.1 Custom Length-Prefixed TCP Worker Protocol (`:7100`)
- **Framing (`TcpFrameCodec`):** 4-byte big-endian unsigned length prefix followed by UTF-8 JSON `ProtocolEnvelope` (`protocolVersion`, `type`, `correlationId`, `timestampUtc`, `payload`), capped at 1 MB to defend against malformed frames. Tested against 1-byte chunked reads, coalesced frames, and truncated headers.
- **Message Types:** `Register`, `RegisterAck`, `Heartbeat`, `Telemetry`, `Ping`, `Pong`, `Error`, `DeployWorkload`, `DeployWorkloadAck`, `StopWorkload`, `WorkloadStatus`.
- **RTT & Liveness:** Control Plane sends periodic `Ping` every 4 s; workers echo `Pong` for real TCP RTT (`lastRttMs`). `HeartbeatReaperService` marks nodes `Degraded` after 6 s silence and `Offline` after 15 s, re-logging `Reconnected` when a worker recovers. Workers reconnect with exponential backoff + jitter (`1s -> 2s -> 4s ... 15s cap`).
- **Gateway Authentication (`v1.0-polish`):** Optional `Orbit:TcpGateway:SharedToken` (worker CLI `--auth-token` / `ORBIT_GATEWAY_TOKEN`). Checked in constant time via `CryptographicOperations.FixedTimeEquals`; invalid or missing tokens are rejected with `RegisterAck(Accepted: false)` before any DB mutation.

### 3.2 Deterministic Scheduler & Atomic SQLite Leases
- **Hard Constraint Filter (`HardConstraintFilter`):** Always executes first (even under ML `Predictive` scoring). Enforces `Online` status, available CPU cores, available RAM, runtime capability (`runtime.process` / `runtime.docker`), required capability keys, and exclusive GPU availability. Every rejected node records explicit human-readable reasons returned in `PlacementDecisionDto`.
- **Scoring Strategies:**
  - `FirstFit`: deterministic ordinal node order.
  - `ResourceAware`: composite score combining CPU headroom, RAM headroom, optional low-load preference, and optional low-RTT preference.
  - `Predictive` (Stage 6): queries Python `/predict/latency` within a strict **300 ms** HTTP budget (`score = 1000 / (10 + predictedLatencyMs)`). If `:8100` is offline or times out, automatically falls back to `ResourceAware` (`fallbackToResourceAware: 1`) with zero failed deployments.
- **Atomic Leases:** `TryAcquireLeaseAndCreateInstanceAsync` re-verifies constraints under a lease lock inside a SQLite transaction, guaranteeing two concurrent exclusive-GPU deploys cannot race (`HTTP 409 Conflict` with full decision trace). `LeaseReaperService` reaps expired leases (30 s TTL) on dead nodes.

### 3.3 Custom L7 Reverse Proxy & Circuit Breaker (`/route/{workloadName}/*`)
- Pooled `SocketsHttpHandler` reverse proxy with per-workload hot-swappable strategies (`RoundRobin`, `LeastConnections`, `InfrastructureAware` weighted `0.50` EWMA latency + `0.30` active connections + `0.20` node CPU load).
- Injects `X-Orbit-Target-Node`, `X-Orbit-Instance-Id`, `X-Orbit-Strategy`, `X-Orbit-Upstream-Ms`, and `X-Orbit-Retries` headers on every proxied response.
- **Active Health Probing & Failover:** `ActiveHealthProberService` probes `/health` every 3 s (1.5 s timeout). `InstanceCircuitBreaker` transitions `Closed -> Open` after 3 consecutive failures (10 s open window) and allows 1 `HalfOpen` probe. Idempotent requests transparently retry onto a healthy instance (verified 15/15 `HTTP 200`, 0% client error rate after killing an active upstream PID mid-traffic).

### 3.4 LOADOUT Benchmarking & Observed A/B Metrics
- Bounded-concurrency paced async HTTP load generator with linear ramp-up, optional mid-run fault injection, 500 ms batched SQLite sample flushes, 1 Hz SignalR `ExperimentProgress`, side-by-side comparison API, and invariant-culture ML-ready CSV export.
- **Live Verified A/B Result (2-instance cluster, 20 RPS, concurrency 4):**
  - `RoundRobin`: 0% errors, P95 `47.1 ms`, P99 `124.8 ms`, node imbalance StdDev `0.67`.
  - `InfrastructureAware`: 0% errors, P95 `33.3 ms` (**-29% P95**), P99 `36.7 ms` (**-71% P99**).

---

## 4. Computational Profiler, Escalation Simulator & MLOps

### 4.1 Automatic Project Profiler & Escalation Simulator
- `ProjectSourceScanner` scans public GitHub repositories (via GitHub Trees + Contents API), local project folders (including repo-relative paths such as `samples/orbit-showcase-app`), or 4 realistic built-in presets (`3d-web-showcase`, `llm-inference-api`, `video-transcoder`, `high-mem-analytics`).
- `ProjectProfiler` classifies files by extension and manifest keywords (`Three.js`, `PyTorch`, `ONNX`, `FFmpeg`, `Polars`, `FastAPI`, `ASP.NET Core`, `Docker`), normalizes **Optimization Factors** to 100%, and outputs concrete pipeline fixes.
- `EscalationSimulator` models nonlinear M/M/c-style queueing latency, error rates, and bottlenecks (`CPU`, `RAM`, `GPU / VRAM`, `Network Payload`) across load tiers against live cluster capacity snapshots.
  - **Verified Candidate Impact (`3d-web-showcase` @ 200 RPS):** Baseline P95 `1689.4 ms` -> `compress-3d` P95 `982.6 ms` (with `showroom_hero.glb` in `samples/orbit-showcase-app` similarly ranked #1 under `gpu_graphics`).

### 4.2 Applied MLOps Pipeline (`src/ml/`)
- **Data & Leakage Prevention:** Loads labeled `experiment_samples` joined with `experiment_runs`, `worker_nodes`, and `node_capabilities` from SQLite (bootstrapping from a deterministic physics-calibrated dataset when `< 2` runs exist). Splits strictly with `GroupShuffleSplit(group=experiment_id, test_size=0.25)` so samples from the same experiment never leak between train and test sets.
- **8 Interpretable Features:** `node_cpu_percent`, `node_ram_utilization`, `node_rtt_ms`, `target_rps`, `concurrency`, `strategy_code`, `has_gpu`, and `asset_pressure`.
- **MLflow 4-Model Benchmark (Experiment: `orbit-latency-prediction`, 720 samples / 16 experiment groups):**

| Model | MAE (ms) | RMSE (ms) | R² | Role |
|---|---:|---:|---:|---|
| `BaselineMean` | 195.541 | 221.381 | -0.036 | Baseline |
| `RidgeRegression` | 123.063 | 177.613 | 0.333 | Linear |
| `RandomForest` | 65.691 | 104.568 | 0.769 | Ensemble |
| **`GradientBoosting`** | **59.494** | **94.357** | **0.812** | **Champion** |

- **Top Permutation Feature Importances:** Traffic Demand (`51.7%`), Project Asset & Compute Pressure (`17.3%`), Request Concurrency (`12.1%`), GPU Accelerator (`7.8%`), Node CPU Load (`6.2%`), Network TCP RTT (`4.3%`).
- **Graceful Degradation:** Stopping `:8100` mid-operation triggers zero downtime: `Predictive` placement falls back to `ResourceAware` within 300 ms and `/api/mlops/advisor/chat` transitions transparently to C# `AnalyticalAdvisorFallback`.

---

## 5. 3D Digital Twin, Procedural `.glb` Assets & Adaptive Audio

- **Code-Split 3D Viewport:** `DigitalTwinPage` is lazy-loaded via `React.lazy`, keeping `three` isolated in its own async Vite chunk (~199 kB gzip).
- **Stylized Toon Pipeline & `.glb` Assets:** Pure-Python stdlib generator (`tools/generate_server_glbs.py`) outputs valid binary glTF 2.0 `.glb` rigs (`control-hub.glb`, `server-general.glb`, `server-gpu.glb`, `server-highmem.glb`, `workload-pod.glb`) conforming to `docs/architecture/3d-model-spec.md`. Internal `CpuCore`, `RamBank`, `GpuModule`, spinning GPU `Fan`s, and `StatusStrip` animate from live telemetry, framed by a per-mesh additive **hover silhouette outline**.
- **Interactive Topology & Terminal:** Dynamic expanding/shrinking arena as real or custom Preview Nodes join/leave; Hub->Server control/data cables plus amber Server<->Server East-West peer links; live ~4 Hz `TrafficPulse` packet animations; What-If dry-run placement glow; built-in Orbit Terminal (`` ` ``).
- **Global Undertale-Style Adaptive Audio:** Single app-wide `OrbitAudioEngine` (warm low-pass filtered triangle/pulse/music-box voices sharing an ORBIT leitmotif across `Shallows`, `Simulation`, and `AI Chat`, with smooth `1.8 s` crossfades and drop-in `public/audio/*.mp3` support).

---

## 6. Incremental Verification Matrix

Every stage ships with an automated PowerShell 5.1 verification script and a tagged release on `main`:

| Stage | Tag | Automated Script | Result | Key Proven Properties |
|---|---|---|---|---|
| Stage 1 | `v0.1-discovery` | `scripts/verify-stage-1.ps1` | 8/8 PASS | Raw TCP `:7100` framing, RTT, `Offline -> Reconnected` recovery, SignalR dashboard |
| Stage 2 | `v0.2-deploy` | `scripts/verify-stage-2.ps1` | 10/10 PASS | GPU hard constraints, live `/work` HTTP 200, HTTP 409 exclusive-GPU contention, lease release |
| Stage 3 | `v0.3-router` | `scripts/verify-stage-3.ps1` | 10/10 PASS | Exact 10/10 `RoundRobin` split, live `InfrastructureAware` switch, kill-by-PID 15/15 0%-error failover |
| Stage 4 | `v0.4-loadout` | `scripts/verify-stage-4.ps1` | 11/11 PASS | 80/80 A/B runs @ 19.8 RPS (0% errors), Compare API, ML-ready CSV export |
| Stage 5 | `v0.5-twin3d` | `scripts/verify-stage-5.ps1` | 11/11 PASS | Lazy `three` chunk split, dry-run `preview-placement` zero-mutation, 3D twin & audio |
| Stage 5.5 | `v0.5.5-profiler` | `scripts/verify-stage-5-5.ps1` | 8/8 PASS | Virtual CPU isolation (`5.71 / 3.01 / 4.61%`), live capability edits, 3D profiler + `compress-3d` gain |
| Stage 6 | `v0.6-mlops` | `scripts/verify-stage-6.ps1` | 10/10 PASS | MLflow 4-model tracking, online `Predictive` + Advisor, live-kill fallback to `ResourceAware` + `analytical-fallback` |
| Stage 7 | `v1.0-polish` | `scripts/verify-stage-7.ps1` | 10/10 PASS | 99/99 C# + 3/3 Python tests, 6 valid `.glb` binaries, `samples/orbit-showcase-app` scan, live TCP `:7100` auth enforcement |

---

## 7. Five-Minute Live Demo Runbook

1. **Start the full stack** (Terminal 1, PowerShell):
   ```powershell
   powershell -ExecutionPolicy Bypass -File scripts/dev-up.ps1
   ```
   Wait for `ORBIT is running.` (`http://localhost:5173`, Control Plane `:5080`, TCP Gateway `:7100`, MLOps `:8100`).
2. **Pre-seed live demo state** (Terminal 2, optional — takes ~20 s):
   ```powershell
   powershell -ExecutionPolicy Bypass -File scripts/demo-seed.ps1
   ```
   Profiles `samples/orbit-showcase-app`, deploys `orbit-showcase-api` (2 replicas) + `showcase-gpu-render` (Predictive GPU), runs a live `RoundRobin` vs `InfrastructureAware` A/B benchmark, and retrains MLflow on real SQLite LOADOUT samples.
3. **Sign in & walk through the 6 tabs at `http://localhost:5173`** (watch the geometric ORBIT intro reveal the Operator Login screen; clicking **Enter ORBIT** automatically starts the Undertale `Shallows` audio — mute anytime in the topbar — and can launch the 7-mission **Auto-Checking Spotlight Tutorial** from empty slate to full teardown):
   - **Infrastructure:** Show 3 distinct virtual CPU/RAM curves, open a node drawer, toggle/add a capability live.
   - **Workloads:** Open **Local Folder → Load Tutorial Candidate** (`samples/orbit-showcase-app`), inspect `showroom_hero.glb` ranked #1 Optimization Factor, toggle **Compress 3D** on the Escalation Curve, and inspect a `Predictive (ML)` Decision Trace.
   - **Routing:** Switch `orbit-showcase-api` live between `RoundRobin` and `InfrastructureAware`, click **Send Burst (10×)**, and inspect `X-Orbit-*` headers.
   - **LOADOUT:** Check both seeded A/B runs to show the side-by-side latency delta table & ECharts and download the ML-ready CSV.
   - **3D Twin:** Hover servers (per-mesh toon silhouette + internal live `CpuCore`/`RamBank`/`GpuModule` from the generated `.glb` racks), add a custom **Preview Node** (arena expands), click **Link Servers** to wire an amber East-West peer cable, toggle **Data Flow: Active**, and open the Orbit Terminal (`` ` ``) to run `nodes` and `help`.
   - **MLOps:** Notice the global Undertale theme smoothly crossfade to **`AI Chat`**, review the MLflow 4-model table & Feature Importance chart, ask the AI Optimization Advisor about the 3D bottleneck, and click **Simulate What-If** inline.
4. **Optional Multi-Laptop LAN Demo with Auth Token:**
   - Host: `$env:Orbit__TcpGateway__SharedToken = 'demo-secret'` before starting Control Plane (allow inbound TCP `7100` in Windows Firewall).
   - Teammate laptop: `dotnet run --project src/backend/Orbit.WorkerAgent -- --host <HOST_LAN_IP> --port 7100 --telemetry-mode host --auth-token demo-secret --profile deploy/worker-profiles/worker-b-gpu.json`.
