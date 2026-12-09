# ORBIT — Critical Evaluation, File System Plan & Incremental Prompt Plan

This document evaluates the **ORBIT** project concept through the lens of a **Web Development & Network Programming** academic course, validates your incremental **"working version at every stage"** strategy, and lays out a concrete **File System Plan** and **Stage-by-Stage Prompt Plan** before any code is written.

---

## 1. Honest Opinion on the Idea

### Verdict: Strong Concept, High Ceiling — Needs Tight Network-Layer Focus and Stack Discipline

ORBIT is significantly stronger than a typical university web project. Most academic systems stop at CRUD + dashboards; ORBIT tackles a genuine distributed systems problem with **measurable engineering outcomes** (placement quality, P95/P99 latency, throughput, failover recovery, and utilization balance).

What stands out as particularly mature in your spec:

- **Clean architectural boundaries:** Separating *Workload Spec* from *Infrastructure Node*, *Hard Constraints* from *Soft Preferences*, *Scheduler* ("where to run") from *Traffic Router* ("where to send each request"), and *Digital Twin* (live state) from *LOADOUT* (experiments).
- **Scientific defensibility:** Treating ML as an advisory scorer bounded by deterministic constraints — and explicitly accepting a negative result if ML does not outperform heuristics — is exactly how professors want engineering research framed.
- **Built-in data flywheel:** LOADOUT naturally solves the "where does ML training data come from?" cold-start problem by generating labeled latency/utilization datasets under controlled traffic.
- **Your incremental shipping mindset:** Requiring a working, demonstrable version at every stage is the single best safeguard against the #1 killer of ambitious student projects (half-finished integrations the night before defense).

> [!WARNING]
> **Two Big Risks to Address Before Writing Line 1:**
> 1. **The "Network Programming" Grading Gap:** As written, the spec reads heavily like a DevOps + MLOps + 3D Graphics project. If your Network Programming instructor inspects the codebase and only sees high-level REST calls and SignalR, they may dock points for thin low-level networking work.
> 2. **Polyglot Stack Bloat:** Running ASP.NET Core + SignalR + React + Three.js + PostgreSQL + RabbitMQ + Docker + Prometheus + OpenTelemetry + Python + FastAPI + MLflow simultaneously will crush development velocity and laptop RAM if introduced too early.

---

## 2. General Academic Evaluation

### 2.1 Scorecard Against Course & Engineering Criteria

| Dimension | Score (As Written) | Assessment & How to Elevate to 10/10 |
|---|---|---|
| **Problem Clarity & Real-World Fit** | 9 / 10 | Crisp domain model, concrete heterogeneous-node motivation, clear user journey. |
| **Web Development Depth** | 9 / 10 | Rich SPA, real-time state sync (SignalR), interactive analytics (ECharts), and WebGL 3D Digital Twin cover frontend and backend web engineering thoroughly. |
| **Network Programming Depth** | 6.5 / 10 | Currently implicit behind frameworks. **Elevate to 9.5/10** by implementing: (1) a custom persistent **TCP or WebSocket framed control/heartbeat protocol** with RTT probing and half-open disconnect detection between Workers and Control Plane, and (2) a **custom L7 Reverse-Proxy Traffic Router** with connection pooling, active/passive health checks, circuit breaking, and pluggable load-balancing algorithms. |
| **Scope Feasibility (Academic Term)** | 6 / 10 | Full v1.0 is ~2–3 semesters of work if built loosely. **Elevate to 9/10** by trimming early infrastructure (defer RabbitMQ, Prometheus, OTel, and NL-to-Spec AI) and shipping strict vertical stages. |
| **Demo & Grading Impact** | 9.5 / 10 | Live deployment → live traffic generation → killing a worker node mid-test → watching automatic failover and A/B strategy charts is an unforgettable live defense. |

### 2.2 Technical Traps to Watch Out For

1. **Stack Trimming (Early Stages):**
   - **Defer RabbitMQ:** PostgreSQL + .NET `Channel<T>` / `IHostedService` handles asynchronous background coordination in Stages 0–4 with zero broker maintenance.
   - **Defer Prometheus + OpenTelemetry:** Store time-series telemetry and LOADOUT samples directly in **PostgreSQL** first. You need Postgres for ML training datasets anyway, so keeping metrics there avoids stitching PromQL and SQL together. Add a `/metrics` scrape endpoint later only if time permits.
   - **Defer Natural-Language Deployment Studio:** Keep LLM-to-Spec strictly as a final optional enhancement (Stage 7). Never put an LLM in the critical path of core orchestration.
2. **Atomic Resource Leasing (Concurrency Bug Magnet):**
   - Never track GPU/CPU reservations only in RAM. Two simultaneous deploy requests for the last GPU must be serialized inside a **PostgreSQL transaction** (`SELECT ... FOR UPDATE` or serializable lease table) with UTC `expires_at` TTL leases renewed by worker heartbeats.
3. **Container Start ≠ Container Ready:**
   - Docker reporting `running` does not mean the app inside is accepting HTTP traffic. The worker must dynamically bind an available host port, report `host:port` to the Control Plane, and the Traffic Router must wait for a passing `/health` readiness probe before admitting requests.
4. **Simulated vs. Physical Hardware Transparency:**
   - On a single laptop, running 3 worker agents with real cgroup CPU/memory limits (Docker `--cpus` / `--memory`) plus explicitly flagged `simulated: true` capabilities (e.g., `gpu.cuda`, `vram_gb: 16`) is clean and honest. Even better: design `Orbit.WorkerAgent` to run identically on **localhost (3 containers/ports)** *and* across **3 real laptops on a LAN** for your live Network Programming demo.
5. **Deterministic Test Workload (Hidden Superpower):**
   - Build one tiny custom container (`orbit-demo-workload`) in Stage 0 with endpoints like `/health`, `/info`, and `/work?cpuMs=40&memMb=16&delayMs=20&failRate=0`. This eliminates flaky external Docker images and gives you reproducible latency, CPU spikes, and error injection across every stage.

---

## 3. Incremental "Always-Working Version" Architecture

To guarantee that **stopping at any stage leaves you with a complete, uncontaminated, demo-ready product**, reorganize the roadmap into **strictly shippable releases** where each stage is a vertical slice.

> [!IMPORTANT]
> **Key Roadmap Re-Ordering Recommendation:**
> Notice that **Stage 5 (3D Digital Twin)** and **Stage 6 (MLOps)** are completely independent plugins that both sit cleanly on top of **Stage 4 (LOADOUT)**. For a **Web Dev + Network Programming** course, building the **3D Digital Twin before MLOps** gives higher visual & web-engineering payoff with zero new backend runtimes — or two sub-teams can build Stage 5 and Stage 6 in parallel without colliding.

### 3.1 Stage-Gate Dependency & Safe Stopping Points

```mermaid
flowchart LR
    S0["Stage 0: v0.1<br/>Skeleton + Demo Workload"]
    S1["Stage 1: v0.2<br/>Worker Protocol + Discovery"]
    S2["Stage 2: v0.3<br/>Scheduler + Leases + Docker Deploy"]
    S3["Stage 3: v0.4<br/>Custom L7 Traffic Router"]
    S4["Stage 4: v0.5<br/>LOADOUT Benchmark MVP"]
    S5["Stage 5: v0.6<br/>3D Digital Twin"]
    S6["Stage 6: v0.7<br/>MLOps Predictive Scorer"]
    S7["Stage 7: v1.0<br/>Polish + NL Studio + OTel"]

    S0 --> S1 --> S2 --> S3 --> S4
    S4 --> S5
    S4 --> S6
    S5 --> S7
    S6 --> S7
```

### 3.2 Release Matrix (Every Stage = Safe Stopping Point)

| Stage | Release Tag | Working Product Delivered | Safe to Stop Here? |
|---|---|---|---|
| **0** | `v0.1-skeleton` | Docker Compose, Postgres, Control Plane `/health`, React shell, built-in `orbit-demo-workload` image, CI/smoke script template. | Internal baseline |
| **1** | `v0.2-discovery` | 3 Worker Agents connect via persistent **framed TCP/WebSocket heartbeat protocol**; live CPU/RAM/RTT telemetry streams over SignalR to a real-time infrastructure dashboard; automatic offline detection when a worker dies. | Working Distributed Monitor |
| **2** | `v0.3-deploy` | Workload Studio UI, hard/soft constraint validation, Deterministic Scheduler (First-Fit + Resource-Aware + decision explanation trace), atomic DB leases with TTL, real Docker container start/stop on workers. | Working Container Orchestrator |
| **3** | `v0.4-router` | **Custom L7 Reverse-Proxy Traffic Router** (`/route/{workload}/*`) with Round-Robin, Least-Connections, and EWMA Latency-Aware policies, active health probes, circuit breaker, live per-instance traffic dashboard. | Strong Web + Networking Prototype |
| **4** | `v0.5-loadout` | **LOADOUT Experiment Engine:** controlled async HTTP load generator, node fault injection, strategy A/B comparison charts (P50/P95/P99, RPS, errors, utilization), CSV/SQL dataset logging. | **Complete Grade-A Core MVP** |
| **5** | `v0.6-twin3d` | Lazy-loaded **3D Infrastructure Digital Twin** (Three.js / React Three Fiber) bound to the exact same SignalR store: live node utilization, workload blocks, animated traffic flows, click-to-inspect, visual failover. | **Standout Web + Networking Showcase** |
| **6** | `v0.7-mlops` | Isolated Python **FastAPI + MLflow** inference service trained on Stage 4 LOADOUT data; plugged into Scheduler as `PredictiveScoringStrategy` with strict timeout & deterministic fallback if offline. | **Full ORBIT Vision (with MLOps)** |
| **7** | `v1.0-polish` | Optional extras if time permits: NL-to-Spec Deployment Assistant, Prometheus `/metrics`, multi-laptop LAN setup guide, final benchmark report. | Portfolio / Publication Grade |

### 3.3 Engineering Guardrails That Prevent Incomplete Work From Breaking Working Versions

1. **Sacred `main` Branch:** `main` *only* ever holds the latest fully verified release tag (`v0.1` → `v0.2` → ...). Every stage runs on `stage/<n>-<name>` and only merges into `main` after passing all **cumulative regression tests**. If deadlines hit mid-Stage 6, you present `main` (`v0.6-twin3d`) with zero broken code.
2. **Additive Vertical Slices:** Each stage adds a new backend folder (`Modules/<StageFeature>`) and a new frontend folder (`features/<stage-feature>`) wired through explicit strategy interfaces (`ISchedulingStrategy`, `IRoutingStrategy`) and feature flags. Avoid rewriting already-verified modules.
3. **Append-Only Migrations:** Never modify an EF Core / SQL migration that has already been merged to `main`. Every stage only adds new migrations.
4. **Docker Compose Overlays:** `deploy/docker-compose.yml` runs the stable core. Optional stacks (MLOps in Stage 6, Prometheus in Stage 7) live in separate override files (`docker-compose.ml.yml`) so core startup stays fast and reliable.
5. **Cumulative Smoke Scripts:** Each stage ships a `scripts/verify-stage-<n>.ps1` script that runs all checks from Stages 1 through N automatically.

---

## 4. File System Plan

Designed as a clean monorepo with strict stage ownership. **Only create directories when you enter the stage labeled beside them** — never scaffold empty Stage 6 folders during Stage 0.

```text
orbit/
├── README.md                              # [Stage 0+] Quickstart, current stable stage, architecture link
├── .gitignore                             # [Stage 0] .NET, Node, Python, Docker, MLflow artifacts
├── docs/
│   ├── architecture/
│   │   ├── domain-model.md                # [Stage 0] Entities, constraints, lease state machine
│   │   └── worker-protocol.md             # [Stage 1] Wire framing, heartbeats, RTT probes, error codes
│   ├── stages/
│   │   └── stage-checklists.md            # [Stage 0+] Exit criteria & verification logs per tag
│   └── evaluation/                        # [Stage 4/6] Strategy benchmarks & ML evaluation reports
│
├── deploy/
│   ├── docker-compose.yml                 # [Stage 0+] Postgres, ControlPlane, Frontend, 3 Worker profiles
│   ├── docker-compose.ml.yml              # [Stage 6] Optional overlay: ml-inference (FastAPI) + mlflow
│   ├── docker-compose.observability.yml   # [Stage 7] Optional overlay: Prometheus
│   └── worker-profiles/                   # [Stage 1] Explicit real vs. simulated capability configs
│       ├── worker-a-general.json          # e.g., 4 CPU, 8GB RAM, no GPU
│       ├── worker-b-gpu.json              # e.g., 4 CPU, 8GB RAM, simulated gpu.cuda + 16GB VRAM
│       └── worker-c-highmem.json          # e.g., 8 CPU, 16GB RAM, storage.high_throughput
│
├── scripts/
│   ├── verify-stage-0.ps1                 # [Stage 0] Health + demo workload container check
│   ├── verify-stage-1.ps1                 # [Stage 1] 3 workers register, telemetry flows, disconnect detected
│   ├── verify-stage-2.ps1                 # [Stage 2] Hard-constraint filter, atomic lease, real Docker deploy
│   ├── verify-stage-3.ps1                 # [Stage 3] Multi-instance proxy routing + circuit-breaker failover
│   ├── verify-stage-4.ps1                 # [Stage 4] LOADOUT run + strategy comparison export
│   └── verify-stage-6.ps1                 # [Stage 6] ML scorer + graceful fallback when ML container stops
│
├── workloads/                             # Built-in deterministic test containers
│   └── orbit-demo-workload/               # [Stage 0] Lightweight HTTP workload (/health, /info, /work)
│       ├── Dockerfile
│       └── Program.cs (or server.py)
│
├── src/
│   ├── backend/                           # ASP.NET Core (.NET 8+) Solution
│   │   ├── Orbit.sln                      # [Stage 0]
│   │   ├── Orbit.Contracts/               # [Stage 0+] Shared DTOs, Wire Frames, SignalR payloads
│   │   │   ├── Protocol/                  # [Stage 1] Frame envelopes, Heartbeat, Command, Ack
│   │   │   ├── Nodes/                     # [Stage 1] NodeDto, CapabilityDto, TelemetryDto
│   │   │   ├── Workloads/                 # [Stage 2] WorkloadSpecDto, PlacementDecisionDto
│   │   │   ├── Routing/                   # [Stage 3] RoutingPolicyDto, InstanceMetricsDto
│   │   │   └── Loadout/                   # [Stage 4] ExperimentConfigDto, ComparisonReportDto
│   │   │
│   │   ├── Orbit.Domain/                  # [Stage 0+] Pure domain models & pluggable strategy interfaces
│   │   │   ├── Nodes/                     # [Stage 1] WorkerNode, NodeCapability, NodeStatus
│   │   │   ├── Workloads/                 # [Stage 2] Workload, DeploymentInstance, ResourceLease
│   │   │   ├── Scheduling/                # [Stage 2] ISchedulingStrategy, IScorer, SchedulingResult
│   │   │   ├── Routing/                   # [Stage 3] IRoutingStrategy, UpstreamEndpoint
│   │   │   └── Experiments/               # [Stage 4] ExperimentRun, ExperimentSample
│   │   │
│   │   ├── Orbit.Infrastructure/          # [Stage 0+] Persistence, Migrations, External Clients
│   │   │   ├── Persistence/
│   │   │   │   ├── OrbitDbContext.cs      # [Stage 0+]
│   │   │   │   └── Migrations/            # [Stage 1+] Strictly append-only per stage
│   │   │   ├── Realtime/                  # [Stage 1+] SignalR broadcaster w/ throttle/delta snapshots
│   │   │   └── MlInference/               # [Stage 6] HttpMlPredictor + timeout/fallback wrapper
│   │   │
│   │   ├── Orbit.ControlPlane/            # [Stage 0+] Main ASP.NET Core Host
│   │   │   ├── Program.cs                 # Wires active stage modules & feature flags
│   │   │   ├── Hubs/                      # [Stage 1+] OrbitHub (SignalR)
│   │   │   └── Modules/                   # Vertical slices — 1 new folder per stage
│   │   │       ├── Nodes/                 # [Stage 1] Worker Gateway (TCP/WS), Registry, Heartbeat Reaper
│   │   │       ├── Workloads/             # [Stage 2] Spec Validation, Lease Manager, Deploy Coordinator
│   │   │       ├── Scheduling/            # [Stage 2] HardFilter, FirstFit, ResourceAware, [S6] Predictive
│   │   │       ├── Routing/               # [Stage 3] Custom L7 Reverse Proxy, Health Prober, Circuit Breaker
│   │   │       └── Loadout/               # [Stage 4] Async Load Generator, Fault Injector, Comparator
│   │   │
│   │   └── Orbit.WorkerAgent/             # [Stage 1+] Runs in Docker or standalone on LAN machines
│   │       ├── Program.cs
│   │       ├── Protocol/                  # [Stage 1] Persistent client, framing, RTT echo, backoff reconnect
│   │       ├── Telemetry/                 # [Stage 1] CPU/RAM/network sampler + capability loader
│   │       └── Runtime/                   # [Stage 2] Docker container start/stop/logs + dynamic host ports
│   │
│   ├── frontend/                          # React + TypeScript + Vite
│   │   ├── package.json                   # [Stage 0]
│   │   ├── tsconfig.json
│   │   └── src/
│   │       ├── app/                       # [Stage 0] App shell, navigation, stage feature-flag registry
│   │       ├── shared/                    # [Stage 0+] Typed HTTP client, SignalR state store, common UI
│   │       └── features/                  # Vertical slices — 1 new folder per stage
│   │           ├── infrastructure/        # [Stage 1] Live node cards, capabilities, RTT & health status
│   │           ├── workloads/             # [Stage 2] Deployment Studio, spec editor, placement trace
│   │           ├── routing/               # [Stage 3] Routing strategy selector, live RPS/latency panel
│   │           ├── loadout/               # [Stage 4] Experiment builder, fault toggle, A/B ECharts view
│   │           ├── digital-twin/          # [Stage 5] Lazy-loaded Three.js / R3F scene (zero core coupling)
│   │           └── mlops/                 # [Stage 6] Model registry status, predicted vs. actual charts
│   │
│   └── ml/                                # [Stage 6] Self-contained Python MLOps workspace
│       ├── requirements.txt
│       ├── dataset/                       # Pulls labeled feature rows from Postgres experiment_samples
│       ├── training/                      # Baseline, Linear, RandomForest, GradientBoosting + MLflow
│       ├── evaluation/                    # Metrics comparison & plots
│       └── inference_api/                 # FastAPI (/health, /predict, /model-info) + Dockerfile
│
└── tests/
    ├── Orbit.UnitTests/                   # [Stage 1+] Protocol framing, scheduler rules, routing algorithms
    ├── Orbit.IntegrationTests/            # [Stage 2+] Postgres atomic lease races, reverse proxy failover
    └── Orbit.E2E/                         # [Stage 4+] End-to-end scenario runners
```

---

## 5. Incremental Prompt Plan

Use these prompts sequentially with your coding agent (or divide them cleanly across team milestones).

### 5.1 Master Preamble (Include at the Top of Every Stage Prompt)

```markdown
### MASTER PROJECT GUARDRAILS (ALWAYS ENFORCE)
- Project: ORBIT (Heterogeneous Workload Deployment & Infrastructure Optimization Platform).
- Stack: ASP.NET Core (.NET 8+), PostgreSQL (EF Core), SignalR, Docker, React + TypeScript + Vite (plus Python/FastAPI/MLflow ONLY in Stage 6).
- Strict Incremental Stability Rule:
  1. Work ONLY on the current stage branch (`stage/<n>-<name>`). Never break any API, SignalR contract, database migration, or behavior verified in earlier stages.
  2. Never edit previously committed EF Core migrations — only add new migrations.
  3. Keep new logic isolated inside this stage's vertical slice (`Modules/<Name>` and `features/<name>`) wired through existing interfaces/feature flags.
  4. Explicitly distinguish real host/container metrics from simulated hardware capabilities (`isSimulated: true`) in both data models and UI.
  5. Do NOT scaffold code, placeholder tabs, or unused dependencies for future stages.
  6. Every stage is complete ONLY when unit/integration tests and its cumulative verification script (`scripts/verify-stage-<n>.ps1`) pass cleanly.
```

---

### Stage 0 — Foundation Skeleton & Test Workload (`v0.1-skeleton`)

- **Branch:** `stage/0-skeleton`
- **Deliverable:** One-command local environment (`docker compose up`), healthy Control Plane + Postgres + React shell, and a deterministic `orbit-demo-workload` container.

```markdown
[Paste MASTER PROJECT GUARDRAILS]

### STAGE 0 GOAL: Reproducible Skeleton & Deterministic Test Workload (`v0.1-skeleton`)

Build the minimal runnable foundation for ORBIT:
1. Create the repository structure for Stage 0 only: `src/backend/` (`Orbit.sln`, `Orbit.Contracts`, `Orbit.Domain`, `Orbit.Infrastructure`, `Orbit.ControlPlane`), `src/frontend/` (Vite + React + TypeScript), `workloads/orbit-demo-workload/`, `deploy/docker-compose.yml`, and `scripts/verify-stage-0.ps1`.
2. In `Orbit.ControlPlane`:
   - Configure PostgreSQL with EF Core (`OrbitDbContext`), health endpoint `GET /api/health` (verifying DB connectivity), OpenAPI/Swagger, CORS, and a `GET /api/system/capabilities` endpoint returning active enabled feature flags.
3. In `workloads/orbit-demo-workload`:
   - Build a tiny containerized HTTP service exposing:
     - `GET /health` -> 200 OK + instance ID + uptime
     - `GET /info` -> container hostname, configured profile, allocated env flags
     - `GET /work?cpuMs=30&memMb=8&delayMs=10&failRate=0` -> performs deterministic CPU burn, temporary memory allocation, sleep delay, and optional probabilistic 500 error, returning actual processing time in JSON.
4. In `src/frontend/`:
   - Create a clean dark-mode application shell with navigation sidebar driven by `/api/system/capabilities`, showing System Health status in the header.
5. In `deploy/docker-compose.yml`:
   - Wire PostgreSQL, `control-plane`, `frontend`, and build `orbit-demo-workload`.
6. Create `scripts/verify-stage-0.ps1` verifying all containers start, `/api/health` returns 200 with DB connected, frontend serves, and `orbit-demo-workload` responds correctly on `/health` and `/work`.

### OUT OF SCOPE
- No Worker Agents, no Scheduler, no SignalR hubs, no RabbitMQ, no ML, no Three.js.
```

---

### Stage 1 — Worker Protocol & Live Infrastructure Discovery (`v0.2-discovery`)

- **Branch:** `stage/1-discovery`
- **Deliverable:** 3 Worker Agents communicating over a real persistent framed protocol (Network Programming highlight) + live SignalR infrastructure dashboard with automatic disconnect detection.

```markdown
[Paste MASTER PROJECT GUARDRAILS]

### STAGE 1 GOAL: Worker Protocol & Real-Time Infrastructure Discovery (`v0.2-discovery`)

Implement live node registration, telemetry, and failure detection:
1. Protocol Design (`docs/architecture/worker-protocol.md` + `Orbit.Contracts/Protocol`):
   - Implement a persistent bidirectional WebSocket (or length-prefixed TCP) protocol between `Orbit.WorkerAgent` and `Orbit.ControlPlane` with typed envelopes: `Register`, `Heartbeat`, `Telemetry`, `Ping/Pong` (for live RTT ms measurement), and `Ack`.
   - Include exponential-backoff reconnection on the worker and a server-side `HeartbeatReaper` background service that transitions silent workers to `Degraded` (after 6s) and `Offline` (after 15s), handling abrupt socket drops cleanly.
2. `Orbit.WorkerAgent`:
   - Loads static hardware/capability profiles from `deploy/worker-profiles/*.json` (explicitly marking simulated capabilities such as `gpu.cuda` and `vram_gb` with `isSimulated: true`) while sampling real CPU %, available RAM, and Control-Plane RTT every 2 seconds.
   - Add 3 worker instances (`worker-a-general`, `worker-b-gpu`, `worker-c-highmem`) to `deploy/docker-compose.yml` so they work both locally and standalone on separate LAN hosts via env vars (`ORBIT_CONTROL_PLANE_URL`, `ORBIT_PROFILE_PATH`).
3. Control Plane (`Modules/Nodes` + `Hubs/OrbitHub`):
   - Persist nodes, capabilities, and latest status snapshots in PostgreSQL (new EF Core migration).
   - Expose REST APIs: `GET /api/nodes`, `GET /api/nodes/{id}`.
   - Broadcast throttled live node updates to frontend clients via SignalR (`OrbitHub`).
4. Frontend (`features/infrastructure`):
   - Display live node cards with status badges (`Online`/`Degraded`/`Offline`), CPU/RAM gauges, RTT latency (ms), capability tags (clearly badging `Real` vs `Simulated`), and a live connection event log.
5. Tests & Verification:
   - Unit tests for protocol framing, RTT calculation, and heartbeat timeout state transitions.
   - `scripts/verify-stage-1.ps1`: runs Stage 0 checks + verifies all 3 workers register `Online`, stops `worker-b-gpu`, asserts it transitions to `Offline` within 20s, restarts it, and asserts automatic reconnect to `Online`.

### OUT OF SCOPE
- No Workload registration, no Docker container launching, no Scheduling, no Routing.
```

---

### Stage 2 — Workload Studio, Deterministic Scheduler, Atomic Leases & Docker Deployment (`v0.3-deploy`)

- **Branch:** `stage/2-deployment`
- **Deliverable:** End-to-end workload registration → hard/soft scheduling with explainable trace → atomic DB resource reservation → real Docker container deployment on the chosen worker.

```markdown
[Paste MASTER PROJECT GUARDRAILS]

### STAGE 2 GOAL: Workload Deployment, Deterministic Scheduling & Atomic Resource Leases (`v0.3-deploy`)

Implement real container scheduling and lifecycle management:
1. Domain & Persistence (`Orbit.Domain/Workloads`, `Scheduling`, new EF migration):
   - `WorkloadSpec`: name, Docker image (defaulting to `orbit-demo-workload`), container port, health endpoint, replicas, hard constraints (required capabilities, min CPU cores, min RAM MB, min VRAM MB, exclusive GPU flag), soft preferences (prefer low load, prefer low RTT, prefer headroom).
   - `ResourceLease`: links a deployment instance to reserved CPU/RAM/exclusive capabilities on a node, with `expires_at` UTC TTL renewed by worker heartbeats and released on teardown or expiry.
   - Enforce atomic reservation in PostgreSQL (transactional row locking on the target node) so concurrent deployments cannot double-book an exclusive GPU or overcommit capacity.
2. Pluggable Scheduler (`Modules/Scheduling`):
   - Define `ISchedulingStrategy` and implement two strategies: `FirstFitStrategy` and `ResourceAwareScoringStrategy`.
   - Pipeline: (a) Hard-Constraint Filter (records explicit rejection reasons per excluded node), (b) Soft-Preference Scorer (produces normalized score breakdown per eligible node), (c) Atomic Lease Acquisition.
   - Persist and return the full `PlacementDecision` trace so users can see *why* each node was accepted or rejected.
3. Worker Docker Runtime (`Orbit.WorkerAgent/Runtime`):
   - Extend the Stage 1 worker protocol with `DeployContainer`, `StopContainer`, and `ContainerStatus` commands.
   - Worker uses Docker API (`Docker.DotNet`) to start containers with real CPU/RAM limits (`--cpus`, `--memory`), dynamic host port mapping, and local `/health` readiness probing before reporting `Running` + `host:port` back to Control Plane.
4. Frontend (`features/workloads`):
   - Workload Deployment Studio form (with one-click preset templates: General API, GPU Inference, High-Memory Batch).
   - Deployment list showing running instances, assigned worker, bound endpoint, active leases, stop/redeploy actions, and an expandable "Scheduler Decision Trace" panel showing rejected vs. scored nodes.
5. Tests & Verification:
   - Unit tests for hard-constraint filtering and scoring tie-breakers.
   - Integration test firing two concurrent GPU-exclusive deployments against 1 GPU node and asserting exactly 1 succeeds and 1 cleanly fails/queues with zero double-booking.
   - `scripts/verify-stage-2.ps1`: runs Stage 1 checks + deploys a GPU workload (asserting it lands ONLY on `worker-b-gpu` and rejects A & C), verifies container responds on its mapped port, then stops it and verifies lease release.

### OUT OF SCOPE
- No Reverse-Proxy Traffic Router, no LOADOUT traffic generator, no 3D, no ML.
```

---

### Stage 3 — Custom L7 Reverse-Proxy Traffic Router (`v0.4-router`)

- **Branch:** `stage/3-router`
- **Deliverable:** Core Network Programming centerpiece — an infrastructure-aware reverse proxy distributing real HTTP traffic across multiple running workload instances with live failover.

```markdown
[Paste MASTER PROJECT GUARDRAILS]

### STAGE 3 GOAL: Infrastructure-Aware L7 Reverse-Proxy Traffic Router (`v0.4-router`)

Build the custom traffic router separating request routing from workload scheduling:
1. Routing Engine (`Modules/Routing` + `Orbit.Domain/Routing`):
   - Expose proxy entry endpoint: `ANY /route/{workloadName}/{**path}` that forwards HTTP requests (method, headers, query, body, streaming response) to healthy running instances using pooled `SocketsHttpHandler` connections.
   - Define `IRoutingStrategy` and implement 3 selectable strategies per workload:
     1. `RoundRobinRoutingStrategy`
     2. `LeastConnectionsRoutingStrategy`
     3. `InfrastructureAwareEwmaStrategy` (combines instance EWMA response latency + active connections + latest node CPU utilization).
   - Implement active background health probing (`/health`), passive failure tracking with a per-instance Circuit Breaker (`Closed` -> `Open` -> `HalfOpen`), and safe idempotent retry on connection failure.
   - Attach diagnostic response headers (`X-Orbit-Target-Node`, `X-Orbit-Instance-Id`, `X-Orbit-Strategy`, `X-Orbit-Upstream-Ms`).
2. Real-Time Telemetry:
   - Track per-instance RPS, active in-flight connections, P50/P95 latency, error count, and circuit-breaker state; push updates via SignalR (`OrbitHub`).
   - Add API to switch a workload's active routing policy live (`PUT /api/workloads/{id}/routing-policy`).
3. Frontend (`features/routing`):
   - Live Traffic Routing panel: select workload, live-switch routing policy, view per-instance traffic share chart (ECharts), latency trends, circuit-breaker status, and a quick "Send Test Request" inspector displaying `X-Orbit-*` headers.
4. Tests & Verification:
   - Unit tests for all 3 routing strategies and circuit-breaker state machine.
   - Integration test simulating an instance returning 500s / dropping connection and verifying circuit opens and traffic automatically shifts to remaining healthy instances.
   - `scripts/verify-stage-3.ps1`: runs Stage 2 checks + deploys 2 instances of `orbit-demo-workload`, sends 50 requests through `/route/...`, verifies distribution across both instances, kills 1 container, sends 20 more requests, and asserts 0% error rate via automatic failover.

### OUT OF SCOPE
- No LOADOUT batch experiment runner, no 3D Twin, no MLOps.
```

---

### Stage 4 — LOADOUT Experimentation & Strategy Benchmark Engine (`v0.5-loadout` — Core MVP Complete)

- **Branch:** `stage/4-loadout`
- **Deliverable:** Controlled load generator, fault injector, side-by-side strategy comparison, and ML-ready dataset collection. **At the end of Stage 4, you have a complete, A+ defendable project.**

```markdown
[Paste MASTER PROJECT GUARDRAILS]

### STAGE 4 GOAL: LOADOUT Experimentation, Fault Injection & A/B Strategy Benchmarking (`v0.5-loadout`)

Build the experimentation subsystem and structured data collection pipeline:
1. Experiment Engine (`Modules/Loadout`, new EF migration):
   - Data models: `ExperimentRun` (workload, scheduling strategy, routing strategy, target RPS, concurrency, duration, ramp-up, fault schedule, status) and `ExperimentSample` (timestamp, node ID, instance ID, node CPU %, RAM %, RTT ms, concurrent requests, target RPS, latency ms, HTTP status — specifically structured as clean feature rows for future Stage 6 ML training!).
   - High-concurrency async load generator using `PeriodicTimer` + bounded worker tasks targeting `/route/{workloadName}/work?...` without exhausting sockets.
   - Controlled Fault Injection: allow scheduling a temporary worker drain/disconnect mid-experiment to measure recovery time and error impact.
   - Aggregation service computing Avg, P50, P95, P99 latency, achieved RPS, error rate %, average/peak node CPU & RAM imbalance across workers, and allocation failure counts.
   - Export endpoint: `GET /api/loadout/experiments/{id}/export.csv` and `GET /api/loadout/compare?ids=a,b`.
2. Frontend (`features/loadout`):
   - Experiment Builder UI (choose workload, scheduling/routing strategy, RPS, concurrency, duration, optional node-failure injection).
   - Live experiment progress chart + **Side-by-Side Comparison View** comparing 2+ runs (e.g., First-Fit vs. Resource-Aware, or Round-Robin vs. EWMA Latency-Aware) with ECharts bar/line charts for P95/P99 latency, throughput, error rate, and node utilization balance.
3. Tests & Verification:
   - Unit tests for percentile (P50/P95/P99) calculation and dataset schema integrity.
   - `scripts/verify-stage-4.ps1`: runs Stage 3 checks + executes two controlled LOADOUT runs under different routing/scheduling strategies, asserts `ExperimentSample` rows are persisted, and asserts the comparison API returns valid metrics for both runs.

### OUT OF SCOPE
- No Three.js 3D scene, no Python ML service yet.
```

---

### Stage 5 — 3D Infrastructure Digital Twin (`v0.6-twin3d`)

- **Branch:** `stage/5-digital-twin` *(can run independently of Stage 6)*
- **Deliverable:** Interactive Three.js / React Three Fiber 3D visualization synchronized in real time with the backend's SignalR state.

```markdown
[Paste MASTER PROJECT GUARDRAILS]

### STAGE 5 GOAL: Live 3D Infrastructure Digital Twin (`v0.6-twin3d`)

Add a decoupled 3D digital twin synchronized strictly with the existing SignalR store (never maintaining separate fake simulation state):
1. Backend SignalR Enhancement (non-breaking additive event only):
   - Add a lightweight aggregated `TrafficPulse` SignalR event (throttled to ~4 Hz) emitting recent routed request counts per `(controlPlane -> workerNode -> instanceId)` so the 3D scene animates real traffic intensity without flooding WebSockets.
2. Frontend (`features/digital-twin`, lazy-loaded via `React.lazy`):
   - Install `three`, `@react-three/fiber`, and `@react-three/drei`.
   - Render:
     - Central Control Plane / Router hub.
     - 3D server racks/pillars for each worker node (height/glow/color reflecting real-time CPU & RAM utilization, distinct badge/halo for GPU-capable or reserved nodes, dimmed red pulsing state when `Offline`).
     - Stacked 3D workload blocks mounted onto their assigned worker nodes (highlighting unhealthy/open-circuit instances).
     - Network links from Control Plane to each node with animated traffic pulses proportional to live RPS from `TrafficPulse`.
   - Interactions:
     - Orbit/pan/zoom camera + camera preset buttons (Overview, Focus Node).
     - Click any node or workload block to open a docked Inspector Drawer showing live specs, active leases, capabilities, and a "Simulate Node Failure / Restore" button (for live demos).
     - Optional "What-If Preview Mode" toggle that calls a dry-run scheduling endpoint (`POST /api/scheduling/simulate`) to preview where a new workload *would* land without deploying it.
3. Verification:
   - Verify frontend builds cleanly with code-splitting (non-3D pages do not load Three.js bundle).
   - Verify 2D Infrastructure, Workloads, Routing, and LOADOUT tabs remain 100% functional and `scripts/verify-stage-4.ps1` still passes.

### OUT OF SCOPE
- No custom shader physics engine, no geographical globe map, no ML model changes.
```

---

### Stage 6 — Predictive Optimization & MLOps Pipeline (`v0.7-mlops`)

- **Branch:** `stage/6-mlops` *(can run independently of Stage 5)*
- **Deliverable:** Real end-to-end MLOps pipeline (Dataset → Train/Compare Baselines → MLflow → FastAPI Inference → Resilient Scheduler Plugin) that degrades safely if offline.

```markdown
[Paste MASTER PROJECT GUARDRAILS]

### STAGE 6 GOAL: Predictive Latency Modeling & MLOps Integration (`v0.7-mlops`)

Integrate a scientifically evaluated predictive model into scheduling without compromising deterministic safety:
1. Python MLOps Workspace (`src/ml/` + `deploy/docker-compose.ml.yml`):
   - `dataset/export_dataset.py`: extracts feature rows from PostgreSQL `ExperimentSample` joined with node capabilities & workload metadata; handles cleaning, train/test split (grouped by experiment run to prevent data leakage!).
   - `training/train.py`: trains and evaluates 4 models predicting instance latency (ms) on candidate nodes:
     1. Baseline (historical mean per node)
     2. Ridge Linear Regression
     3. Random Forest Regressor
     4. Gradient Boosting Regressor (HistGradientBoosting / XGBoost)
   - Logs parameters, dataset hash, MAE, RMSE, $R^2$, and model artifacts to **MLflow**; registers the best model.
   - `inference_api/`: FastAPI service exposing `GET /health`, `GET /model-info`, and `POST /predict/latency` (accepts batch of candidate node feature vectors, returns predicted latency + model version).
2. Control Plane Plugin (`Orbit.Infrastructure/MlInference` + `Modules/Scheduling/PredictiveScoringStrategy`):
   - Implement `PredictiveScoringStrategy` behind `ISchedulingStrategy`.
   - **Hard Safety Rule:** Deterministic hard-constraint filtering ALWAYS runs first; ML only ranks *eligible* nodes.
   - **Resilience Rule:** Call FastAPI with a strict 300ms timeout and circuit breaker; if the ML service is stopped or slow, automatically fall back to `ResourceAwareScoringStrategy` and record `fallbackUsed: true` in the placement decision trace!
3. Frontend (`features/mlops`):
   - Display active ML model status (version, online/fallback badge, MAE/RMSE metrics from last training run) and a Predicted vs. Actual Latency comparison chart using LOADOUT runs.
4. Verification:
   - `scripts/verify-stage-6.ps1`: runs LOADOUT to collect samples -> runs training script -> starts ML overlay (`docker-compose.ml.yml`) -> schedules a workload with `Predictive` strategy and asserts ML predictions appear in decision trace -> stops ML container -> schedules again and asserts seamless fallback to deterministic scoring without error!
```

---

### Stage 7 — Final Polish, Multi-Host Demo & Optional Add-Ons (`v1.0-polish`)

- **Branch:** `stage/7-polish` *(only if time permits after Stage 5/6)*
- **Deliverable:** Select **only** the add-ons that fit your remaining schedule:
  - Optional A: **NL-to-Spec Deployment Assistant** (translates natural language into a validated, editable JSON `WorkloadSpec` preview — never auto-deploys without user confirmation).
  - Optional B: **Multi-Laptop LAN Demo Script** (run 1 laptop as Control Plane + Frontend and 2–3 teammates' laptops as real physical Worker Agents over campus/hotspot Wi-Fi — massive Network Programming bonus!).
  - Optional C: **Prometheus `/metrics` endpoint** (`deploy/docker-compose.observability.yml`) + Final Benchmark Report (`docs/evaluation/final-report.md`) comparing First-Fit vs. Resource-Aware vs. Predictive under identical LOADOUT profiles.

---

### 5.2 Emergency Scope-Cut / Stabilization Prompt (Use Before Any Deadline)

If a deadline approaches while you are mid-stage, run this prompt instead of rushing broken code onto `main`:

```markdown
### FREEZE & DEMO-HARDEN PROMPT
We are freezing scope on our current stable `main` release for academic presentation.
1. Do NOT add new features or merge unfinished stage branches.
2. Audit `main` end-to-end: run all `scripts/verify-stage-*.ps1` scripts and fix any flaky timing, console errors, or edge-case crashes.
3. Add a one-click "Demo Reset & Seed" script (`scripts/demo-seed.ps1`) that cleanly resets the DB, ensures all 3 workers are online, and pre-loads 2–3 realistic workload templates so our live demo starts cleanly in under 30 seconds.
4. Write a concise `docs/demo-runbook.md` with exact step-by-step talking points and backup recovery commands in case Docker hiccups live.
```

---

## 6. Quick Pre-Kickoff Checklist

Before kicking off Stage 0, lock down these four parameters so Stage 0 matches your exact constraints:

1. **Team size & timeline:** How many teammates, and how many weeks until final submission?
2. **Backend stack confirmation:** Are you firmly committed to **ASP.NET Core (C#)** for the Control Plane + Worker Agent, or is your team faster in Node/TypeScript or Go? *(ASP.NET Core is actually a strong choice here — `SocketsHttpHandler`, `System.Threading.Channels`, SignalR, EF Core, and `Docker.DotNet` are all first-class — just confirm everyone on the team is comfortable in C#.)*
3. **Network Programming syllabus requirements:** Does your professor explicitly require raw TCP/UDP sockets, custom binary/text framing, TLS, or multi-machine LAN testing? *(Knowing this now lets us pick raw framed TCP vs. WebSockets in Stage 1 without rework.)*
4. **Stage 5 vs. Stage 6 priority:** After hitting the Stage 4 Core MVP, do you want to prioritize **3D Digital Twin (Stage 5)** first, **MLOps (Stage 6)** first, or assign them in parallel?
