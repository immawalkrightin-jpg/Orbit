# ORBIT

ORBIT is an automated computational profiler, virtual scaling-escalation simulator, distributed workload router/benchmarker, and 3D digital-twin topology workbench. Point it at a project (GitHub repository, local folder, or realistic preset) to discover which internal assets and dependencies drive compute/GPU/bandwidth cost, escalate load across isolated virtual servers without stressing the host machine, and benchmark live routing and failover.

## Current scope: Stage 7 (`v1.0-polish`)

Stage 7 completes the `v1.0-polish` release on top of Stages 1–6 — adding a hands-on Interactive Mission Tutorial with a built-in Candidate Repository (`samples/orbit-showcase-app`), a zero-dependency Python glTF 2.0 `.glb` server rack generator, per-mesh 3D hover silhouettes, constant-time TCP `:7100` shared auth-token enforcement, a one-command live demo seeder (`scripts/demo-seed.ps1`), and the full technical report (`docs/ORBIT_TECHNICAL_REPORT.md`):

- Control Plane (ASP.NET Core): REST API, SignalR hub, TCP gateway on port `7100`.
- Worker Agent: registers with a hardware/capability profile, sends heartbeats and telemetry, reconnects with backoff.
- Dashboard (React + Vite): node list, status, RTT, event timeline, and a Workloads tab for registering and deploying workloads.
- Demo workload (`workloads/orbit-demo-workload`): a small HTTP service with tunable CPU, memory, latency and failure rate. Register it as artifact `orbit-demo-workload` to deploy it from the Workloads tab.

Stage 2 additions:

- Workloads tab: register a workload and deploy it from the dashboard.
- Scheduler: `ResourceAware` placement with hard constraints (minimum CPU and RAM, required capabilities such as `gpu.cuda`, exclusive GPU) and soft preferences (low load, low RTT). A deploy that no node can satisfy is rejected with HTTP 409 and per-node rejection reasons.
- Exclusive GPU leases: a workload with `exclusiveGpu` holds the node's GPU lease until its instance stops, so a second exclusive deploy is rejected while the first is running.
- Pluggable runtime: deployments go through `IWorkloadRunner`. The current implementation, `LocalProcessWorkloadRunner`, starts the workload artifact as a local process.

Stage 3 additions:

- Reverse proxy: the Control Plane forwards `/route/{workloadName}/*` to a running instance of the named workload. Through the dashboard dev server the same path is available at `http://localhost:5173/route/{workloadName}/*`.
- Response headers on every routed response: `X-Orbit-Target-Node`, `X-Orbit-Instance-Id`, `X-Orbit-Strategy`, `X-Orbit-Upstream-Ms` and `X-Orbit-Retries`.
- Routing strategies, set per workload with `PUT /api/workloads/{id}/routing-policy` and a body such as `{"strategy":"InfrastructureAware"}`. The change applies to live traffic without a redeploy:
  - `RoundRobin`: rotates across the running instances.
  - `LeastConnections`: picks the instance with the fewest in-flight requests (tie-breaks by lower EWMA latency).
  - `InfrastructureAware`: scores instances by weighted EWMA latency (50%), active connections (30%), and node CPU load (20%).
- Active health prober: probes each running instance's `/health` every 3s (1.5s timeout) and only routes to passing instances.
- Circuit breaker: opens for 10s after 3 consecutive failures (then allows one half-open probe), while idempotent requests (`GET`/`HEAD`/`OPTIONS`) transparently retry onto a healthy instance. Killing one of two instances mid-traffic produces 0% client errors in `verify-stage-3.ps1`.
- Routing tab: shows per-workload routing policy and request and latency stats. Stats are also available at `GET /api/routing/stats` (optionally `?workloadId={id}`).

Stage 4 additions:

- LOADOUT load generator: `POST /api/loadout/experiments` starts an async run against `/route/{workloadName}/*` with bounded concurrency, linear ramp-up, and optional scheduled instance fault injection.
- Persistence and live updates: samples are written in batches to SQLite (`experiment_runs`, `experiment_samples`), and a 1 Hz SignalR `ExperimentProgress` event reports progress while a run is active.
- A/B comparison and export: `GET /api/loadout/compare?ids=...` returns runs side by side. `GET /api/loadout/experiments/{id}/export.csv` exports samples as ML-ready CSV (invariant culture), including host CPU, RAM and RTT plus load features (target RPS, concurrency) for Stage 6.
- LOADOUT tab: experiment builder with 3 presets, live progress cards, history table, ECharts latency and balance comparison, and a baseline delta table.

Stage 5 additions:

- Lazy-loaded `3D Twin` tab (`three` code-split into its own async chunk so the Stage 1–4 bundle stays untouched): stylized cel/toon-shaded Control Hub and server racks with visible internal `CpuCore`, `RamBank`, and `GpuModule` hardware plus drop-in `.glb` model support.
- Expanding/shrinking 3D arena: resizes smoothly as real workers join/leave or via the `+ Preview Node / - Remove Preview` HUD toggle.
- Glowing GLSL 3D cables (`Control` TCP `:7100` and `Data Flow`): hover highlights cables and displays connected cable counts, TCP RTT, live RPS, and circuit state; animated packets react to ~4 Hz `TrafficPulse` SignalR broadcasts and interactive Data Flow Simulation.
- Dry-run What-If placement (`POST /api/workloads/preview-placement`): runs the real scheduler read-only with zero DB writes and highlights eligible/winner servers green and rejected servers red.
- Built-in collapsible Orbit Terminal (`~` / backtick): live commands for `nodes`, `inspect`, `workloads`, `deploy`, `stop`, `route`, `whatif`, `flow`, `preview`, `theme`, `clear`, and `help`.
- Adaptive Web Audio music (`Shallows`, `Simulation`, `AI Chat`, with drop-in `public/audio/*.mp3` override) and warm retro RPG SFX.

Stage 5.5 additions:

- Automatic Project Computational Profiler (`GET /api/profiler/presets`, `POST /api/profiler/analyze`): inspects a GitHub repository URL, local folder, or one of 4 built-in presets (`3d-web-showcase`, `llm-inference-api`, `video-transcoder`, `high-mem-analytics`), calculates its computational profile, ranks project-level Optimization Factors with concrete pipeline fixes, and registers the suggested workload in one click.
- Analytical Scaling Escalation Simulator (`POST /api/profiler/escalate`): models multi-tier traffic escalation across the live virtual cluster (CPU, RAM, GPU/VRAM, and network bandwidth saturation cliffs) and plots Before-vs-After overlays for pipeline fixes (`compress-3d`, `quantize-model`, `optimize-media`, `add-gpu-node`) with zero host-laptop stress.
- Isolated Virtual Per-Node Telemetry (`--telemetry-mode virtual`, default): each worker simulates its own hardware utilization from its profile and active reservations rather than mirroring Windows Task Manager (`--telemetry-mode host` remains available for real multi-laptop LAN runs).
- Live Capability Editing (`PUT /api/nodes/{nodeId}/capabilities`): toggle Real/Simulated capabilities or add/remove tags live from the Infrastructure drawer and 3D Server Inspector, persisted in SQLite and broadcast over SignalR (`CapabilitiesUpdated`).
- 3D Digital Twin upgrades: Server↔Server East-West glowing peer cables (`Link Servers` mode + `link`/`unlink`/`links` terminal commands + East-West traffic packets), custom Preview Node configurator popover, and fixed Cable Inspector close button.
- Global Undertale-style adaptive audio (`OrbitAudioProvider` in the topbar): plays across all tabs, auto-arms on first interaction unless muted, transitions smoothly (`1.8s` crossfade) between `Shallows`, `Simulation`, and `AI Chat`, and supports drop-in `public/audio/*.mp3` tracks.
- Engineering console UI overhaul & replayable 5-step Guided Tour (`? Tour` in the topbar): flat matte carbon/graphite theme, custom SVG ORBIT emblem, quiet topbar telemetry strip.

Stage 6 additions:

- Isolated Python MLOps workspace (`src/ml/`): reads labeled LOADOUT samples from SQLite (`experiment_runs` + `experiment_samples`, with a deterministic physics-calibrated synthetic bootstrap when `< 2` runs exist), splits strictly by `GroupShuffleSplit(group=experiment_id)` to prevent leakage, trains and compares 4 models (`BaselineMean`, `RidgeRegression`, `RandomForest`, `GradientBoosting`) logged to local **MLflow** (`mlruns/`), and computes permutation feature importances across both project asset pressure and cluster telemetry.
- FastAPI inference & advisor service (`src/ml/app.py` on `127.0.0.1:8100`): exposes `/health`, `/model-info`, `/retrain`, `/predict/latency`, and `/advise`. Auto-started by `scripts/dev-up.ps1` whenever `src/ml/.venv` is installed.
- Control Plane `PredictiveScoringStrategy`: sits behind deterministic `HardConstraintFilter`, scores eligible nodes via inverted ML predicted latency within a strict 300 ms HTTP budget, and falls back automatically to `ResourceAware` (`fallbackToResourceAware: 1`) if the Python service is offline or times out.
- MLOps & AI Optimization Advisor tab (`features.mlops = true`): activates the global `AI Chat` Undertale music theme on mount, displays the MLflow 4-model comparison table and ECharts Feature Importance attribution chart, and provides an interactive Advisor Chat (with automatic C# analytical fallback when Python is offline) returning ranked Project Pipeline Fixes, Infrastructure Fixes, per-node predicted latencies, and inline Before-vs-After `Simulate What-If` escalation checks.

Stage 7 (`v1.0-polish`) additions:

- Per-mesh 3D hover silhouette (`toonAssets.ts` / `OrbitTwinScene.ts`): replaces the generic bounding cube with an inverted-hull silhouette outline hugging every chassis edge, GPU fin, cooling shroud, duct, and custom `.glb` contour.
- Zero-dependency Python `.glb` server rack & showcase generator (`tools/generate_server_glbs.py`): generates valid binary glTF 2.0 rigs (`control-hub.glb`, `server-general.glb`, `server-gpu.glb`, `server-highmem.glb`, `workload-pod.glb`) in `src/frontend/public/models/` conforming to `docs/architecture/3d-model-spec.md`, plus `showroom_hero.glb` for the tutorial candidate repo.
- Built-in Candidate Repository (`samples/orbit-showcase-app/`) + repo-relative local folder scanning: realistic Three.js + React + ONNX + FastAPI candidate project with a 1-click `Load Tutorial Candidate` button in Workloads → Project Profiler.
- Intro animation & operator login gate (`IntroLoginGate.tsx`, `introLogin.css`): crisp geometric SVG boot sequence transitioning into a flat carbon login screen that automatically arms the global Undertale `Shallows` audio on entry (while staying 1-click mutable in the topbar, with a sidebar `Sign Out` button to replay anytime).
- Auto-checking Spotlight End-to-End Tutorial (`GuidedTour.tsx`, `tutorialBus.ts`, `? Tutorial` in the topbar): 7-mission empty-start -> Candidate Repo (`samples/orbit-showcase-app`) -> 3D servers/peer links/terminal (`nodes`, `link worker-a worker-b`, `help`) -> deploy -> route -> LOADOUT -> AI Advisor -> full Clean Teardown back to zero, highlighting each target button with a live non-blocking `NEXT:` spotlight frame and auto-checking each step the moment you perform it.
- Constant-time TCP `:7100` gateway shared auth token: optional `Orbit:TcpGateway:SharedToken` (worker CLI `--auth-token` / `ORBIT_GATEWAY_TOKEN`) validated via `CryptographicOperations.FixedTimeEquals`.
- Presentation seeder (`scripts/demo-seed.ps1`) + final verification (`scripts/verify-stage-7.ps1`) + academic technical report ([docs/ORBIT_TECHNICAL_REPORT.md](docs/ORBIT_TECHNICAL_REPORT.md)).

Note: local dev runs behind `IWorkloadRunner` (`LocalProcessWorkloadRunner`); a `DockerWorkloadRunner` can be dropped in for container-based deployment.

Wire protocol: [docs/architecture/worker-protocol.md](docs/architecture/worker-protocol.md).  
3D model spec: [docs/architecture/3d-model-spec.md](docs/architecture/3d-model-spec.md).  
Technical report & demo runbook: [docs/ORBIT_TECHNICAL_REPORT.md](docs/ORBIT_TECHNICAL_REPORT.md).

## Layout

```
src/backend/       Orbit.sln: Control Plane, Worker Agent, tests
src/frontend/      Dashboard (Vite) + generated public/models/*.glb
src/ml/            Python MLOps service (scikit-learn, MLflow, FastAPI)
tools/             generate_server_glbs.py (pure-stdlib glTF 2.0 .glb generator)
samples/           orbit-showcase-app/ (built-in tutorial Candidate Repository)
deploy/worker-profiles/   Worker profiles (worker-a-general, worker-b-gpu, worker-c-highmem)
workloads/orbit-demo-workload/   Demo workload (standalone, not in Orbit.sln)
scripts/           dev-up.ps1, demo-seed.ps1, verify-stage-1.ps1 .. verify-stage-7.ps1
```

## Prerequisites

- .NET 8 SDK
- Node.js (LTS). Using `fnm` is fine; the scripts activate it if it is on PATH.
- Windows PowerShell 5.1 or later for the scripts.
- Frontend dependencies installed once: `cd src/frontend` then `npm install`.
- Python 3.11+ (optional, for live Stage 6 ML predictions & MLflow; Control Plane falls back cleanly if omitted):
  ```powershell
  cd src/ml
  python -m venv .venv
  .\.venv\Scripts\python.exe -m pip install --only-binary=:all: -r requirements.txt
  ```

## Quickstart

```powershell
powershell -ExecutionPolicy Bypass -File scripts/dev-up.ps1
```

This builds `Orbit.sln` and the demo workload (so deploying `orbit-demo-workload` from the Workloads tab works out of the box), then starts the Control Plane, three workers (A general, B simulated GPU, C high-memory) and the Vite dev server in the background. On shutdown it also kills any leftover `Orbit.DemoWorkload` processes. When everything is up it prints:

```
Dashboard:     http://localhost:5173
API / Swagger: http://localhost:5080/swagger
TCP Gateway:   127.0.0.1:7100
```

Press Enter in that window to stop all processes. Process logs go to `%TEMP%\orbit-dev-logs`.

To pre-populate the running stack for an instant demo (profiles `samples/orbit-showcase-app`, deploys workloads, runs an A/B LOADOUT benchmark, and retrains MLflow on real SQLite samples):

```powershell
powershell -ExecutionPolicy Bypass -File scripts/demo-seed.ps1
```

## Verification

```powershell
powershell -ExecutionPolicy Bypass -File scripts/verify-stage-1.ps1
```

Runs backend tests, the frontend build and the demo workload build, then starts the full stack and checks:

- health and capabilities endpoints
- all three workers `Online` with RTT, simulated `gpu.cuda` on worker B
- killing worker B: it goes `Offline` while A and C stay `Online`, then returns after restart with `Offline` and `Reconnected` events recorded
- Vite proxy for `/api` and the SignalR negotiate endpoint
- demo workload `/health` and `/work`

Each step prints `[PASS]` or `[FAIL]`. The script stops at the first failure, stops every process it started, and exits non-zero. Logs go to `%TEMP%\orbit-verify-logs`. Ports `5080`, `5173`, `5099` and `7100` must be free.

### Stage 2 (cumulative)

```powershell
powershell -ExecutionPolicy Bypass -File scripts/verify-stage-2.ps1
```

Covers Stage 1 and Stage 2. Runs backend tests, the frontend build and the demo workload build, starts the full stack, then checks:

- health and capabilities: stage `v0.2-deploy`, `infrastructure` and `workloads` enabled
- all three workers `Online` with RTT, `runtime.process` on all three, simulated `gpu.cuda` on worker B
- Vite proxy for `/api/nodes`, `/api/workloads` and the SignalR negotiate endpoint
- an exclusive-GPU workload (`requiredCapabilities: ["gpu.cuda"]`, `exclusiveGpu: true`) deploys to `worker-b-gpu`, workers A and C are ineligible, and the running instance answers `/work` over HTTP
- a second deploy while the first instance runs is rejected with HTTP 409 (`Exclusive GPU is already leased`)
- stopping the instance releases the lease, a third deploy succeeds on `worker-b-gpu`, and deleting the workload returns 204
- worker B goes `Offline` while A and C stay `Online`, then returns `Online` after restart

Output format, fail-fast behaviour and cleanup match the Stage 1 script, plus any `Orbit.DemoWorkload` process is stopped on exit. Logs go to `%TEMP%\orbit-verify-stage2-logs`. Ports `5080`, `5173` and `7100` must be free. `scripts/verify-stage-1.ps1` is unchanged and still passes on its own.

Note: `verify-stage-2.ps1` asserts the stage string `v0.2-deploy`, so it fails against a `v0.3-router` build at the capabilities step. Use `verify-stage-3.ps1`, which covers the same checks.

### Stage 3 (cumulative)

```powershell
powershell -ExecutionPolicy Bypass -File scripts/verify-stage-3.ps1
```

Covers Stage 1, Stage 2 and Stage 3. Runs backend tests, the frontend build and the demo workload build, starts the full stack, then checks:

- health and capabilities: stage `v0.3-router`, `infrastructure`, `workloads` and `routing` enabled
- all three workers `Online` with RTT, `runtime.process` on all three, simulated `gpu.cuda` on worker B
- Vite proxy for `/api/nodes`, `/api/workloads`, `/api/routing/stats` and the SignalR negotiate endpoint
- Stage 2 scheduling: an exclusive-GPU workload (`verify-gpu-s3`) lands on `worker-b-gpu` and answers `/work`, a second deploy returns HTTP 409, stopping the instance releases the lease, and deleting the workload returns 204
- routing: a 2-replica workload (`verify-route-s3`) gets 20 requests through `http://localhost:5173/route/verify-route-s3/work`; all return 200 with the `X-Orbit-*` headers, strategy `RoundRobin`, and each instance handles at least 8
- live policy switch to `InfrastructureAware` via `PUT /api/workloads/{id}/routing-policy`, then one instance is killed by PID and the next 15 requests all return 200 from the surviving instance, and `/api/routing/stats?workloadId={id}` returns metrics
- worker B goes `Offline` while A and C stay `Online`, then returns `Online` after restart

Output format, fail-fast behaviour and cleanup match the Stage 2 script: test workloads are deleted, spawned process trees are killed, and stray `Orbit.DemoWorkload` processes are stopped on exit. Logs go to `%TEMP%\orbit-verify-stage3-logs`. Ports `5080`, `5173` and `7100` must be free. `scripts/verify-stage-1.ps1` and `scripts/verify-stage-2.ps1` are unchanged.

Note: `verify-stage-3.ps1` asserts the stage string `v0.3-router`, so it fails against a `v0.4-loadout` build at the capabilities step. Use `verify-stage-4.ps1`, which covers the same checks.

### Stage 4 (cumulative)

```powershell
powershell -ExecutionPolicy Bypass -File scripts/verify-stage-4.ps1
```

Covers Stage 1 through Stage 4 in 11 steps. Runs backend tests, the frontend build and the demo workload build, starts the full stack, then checks:

- health and capabilities: stage `v0.4-loadout`, `infrastructure`, `workloads`, `routing` and `loadout` enabled
- all three workers `Online` with RTT, `runtime.process` on all three, simulated `gpu.cuda` on worker B
- Vite proxy for `/api/nodes`, `/api/workloads`, `/api/routing/stats`, `/api/loadout/experiments` and the SignalR negotiate endpoint
- Stage 2 scheduling: an exclusive-GPU workload (`verify-gpu-s4`) lands on `worker-b-gpu` and answers `/work`, a second deploy returns HTTP 409, stopping the instance releases the lease, and deleting the workload returns 204
- routing: a 2-replica workload (`verify-route-s4`) gets 20 requests through `http://localhost:5173/route/verify-route-s4/work`; all return 200 with the `X-Orbit-*` headers, strategy `RoundRobin`, and each instance handles at least 8
- LOADOUT: two 4-second runs against `verify-route-s4` (`RoundRobin`, then `InfrastructureAware`, 20 RPS, concurrency 4) complete with 0 failed requests and a non-zero P95; `/api/loadout/compare` returns both runs in order; `export.csv` returns the expected header, at least 20 rows, and the run's `target_rps` and `concurrency`; both runs are deleted (204)
- live policy switch to `InfrastructureAware`, then one instance is killed by PID and the next 15 requests all return 200 from the surviving instance, and `/api/routing/stats?workloadId={id}` returns metrics
- worker B goes `Offline` while A and C stay `Online`, then returns `Online` after restart

Output format, fail-fast behaviour and cleanup match the Stage 3 script: any remaining experiments and test workloads are deleted, spawned process trees are killed, and stray `Orbit.DemoWorkload` processes are stopped on exit. Logs go to `%TEMP%\orbit-verify-stage4-logs`. Ports `5080`, `5173` and `7100` must be free. `verify-stage-1.ps1`, `verify-stage-2.ps1` and `verify-stage-3.ps1` are unchanged.

Note: `verify-stage-4.ps1` asserts the stage string `v0.4-loadout`, so it fails against a `v0.5-twin3d` build at the capabilities step. Use `verify-stage-5.ps1`, which covers the same checks plus Stage 5.

### Stage 5 (cumulative)

```powershell
powershell -ExecutionPolicy Bypass -File scripts/verify-stage-5.ps1
```

Covers Stage 1 through Stage 5 in 11 steps. Runs backend tests (`90` tests including `TrafficPulse` & dry-run preview), the frontend build, and the demo workload build, starts the full stack, then checks:

- Vite code-splitting: confirms `src/frontend/dist/assets/` emits a separate lazy `DigitalTwinPage-*.js` chunk alongside `index-*.js`
- health and capabilities: stage `v0.5-twin3d`, `infrastructure`, `workloads`, `routing`, `loadout` and `digitalTwin` all enabled
- all three workers `Online` with RTT, `runtime.process` on all three, simulated `gpu.cuda` on worker B
- Vite proxy for `/api/nodes`, `/api/workloads`, `/api/routing/stats`, `/api/loadout/experiments` and the SignalR negotiate endpoint
- dry-run placement (`POST /api/workloads/preview-placement`): ad-hoc GPU preview picks `worker-b-gpu` with zero DB mutations; after deploying `verify-gpu-s5`, dry-run preview by `workloadId` returns `succeeded: false` (`Exclusive GPU is already leased`) alongside the real 409 contention check and stop/lease release
- routing: 2-replica `verify-route-s5` gets 20/20 requests through `/route/verify-route-s5/work` (`RoundRobin`, >= 8 per instance, `X-Orbit-*` headers)
- LOADOUT: `RoundRobin` vs `InfrastructureAware` A/B runs complete with 0% errors, `/api/loadout/compare` returns both in order, and `export.csv` verifies header + `target_rps`/`concurrency`
- live failover: policy switch to `InfrastructureAware`, kill one instance by PID -> 15/15 HTTP 200 on survivor; worker B `Offline -> Online` reconnect with A and C unaffected

Logs go to `%TEMP%\orbit-verify-stage5-logs`. Ports `5080`, `5173` and `7100` must be free. Earlier `verify-stage-1..4.ps1` scripts are unchanged.

Note: `verify-stage-5.ps1` asserts the stage string `v0.5-twin3d`, so use `verify-stage-5-5.ps1` against Stage 5.5 builds.

### Stage 5.5 (`v0.5.5-profiler`)

```powershell
powershell -ExecutionPolicy Bypass -File scripts/verify-stage-5-5.ps1
```

Runs 8 checks covering the Stage 5.5 additions in ~40 seconds:

- backend + `Orbit.DemoWorkload` build, full unit test suite (`94` tests), and frontend Vite build with separate lazy `DigitalTwinPage-*.js` chunk
- Control Plane + 3 workers online with `stage = "v0.5.5-profiler"` and all 5 feature flags enabled
- virtual telemetry isolation: verifies `worker-a-general`, `worker-b-gpu`, and `worker-c-highmem` report distinct per-node virtual CPU readings rather than identical host readings
- live capability editing: `PUT /api/nodes/worker-a-general/capabilities` adds `verify.tag`, confirms persistence + `CapabilitiesUpdated` event, then restores original capabilities
- automatic profiler + escalation: checks presets, analyzes `3d-web-showcase` (`gpu_graphics` ranked #1), and confirms `compress-3d` reduces 200 RPS predicted P95 latency vs baseline
- dry-run `POST /api/workloads/preview-placement` selects `worker-b-gpu` with zero DB mutations

Logs go to `%TEMP%\orbit-verify-stage55-logs`. Ports `5080` and `7100` must be free.

### Stage 6 (`v0.6-mlops`)

```powershell
powershell -ExecutionPolicy Bypass -File scripts/verify-stage-6.ps1
```

Runs 10 checks covering the full Stage 6 MLOps pipeline and offline resilience:

- backend + `Orbit.DemoWorkload` build, `97` xUnit tests, Python `test_ml.py` + `train.py` (verifying `mlflow_logged: true`, 4 models, champion RMSE below `BaselineMean`), and frontend Vite build with lazy `DigitalTwinPage-*.js` chunk
- live stack bring-up (Control Plane + 3 virtual workers + Python MLOps on `:8100`): verifies `stage = "v0.6-mlops"`, all 6 feature flags enabled, and 3 fresh `Online` workers
- live `GET /api/mlops/status` and `GET /api/mlops/models` (4 models, 8 feature importances, MLflow logged)
- online `Predictive` dry-run placement (`fallbackToResourceAware == 0`, `predictedLatencyMs > 0`) and online AI Optimization Advisor (`source == "mlops-service"`, `suggestedWhatIf == "compress-3d"`, 3 node predictions)
- live kill of `:8100` followed by offline `Predictive` placement falling back cleanly to `ResourceAware` (`fallbackToResourceAware == 1`) and offline Advisor Chat falling back cleanly to `source == "analytical-fallback"`

Logs go to `%TEMP%\orbit-verify-stage6-logs`. Ports `5080`, `7100` and `8100` must be free.

### Stage 7 (`v1.0-polish`)

```powershell
powershell -ExecutionPolicy Bypass -File scripts/verify-stage-7.ps1
```

Runs 10 final end-to-end checks covering builds, `99` backend unit tests, all 6 binary `.glb` headers + Python ML tests, Vite lazy `DigitalTwinPage` chunk, `v1.0-polish` stack + virtual telemetry isolation, local `samples/orbit-showcase-app` Candidate Repo profiling (`showroom_hero.glb` #1) + `compress-3d` escalation gain, online `Predictive` placement + Advisor, offline MLOps fallback (`ResourceAware` + `analytical-fallback`), and live TCP `:7100` shared auth-token rejection and acceptance.

Logs go to `%TEMP%\orbit-verify-stage7-logs`. Ports `5080`, `7100` and `8100` must be free.

## Multi-laptop LAN demo

One laptop hosts the Control Plane, the others run workers.

On the host laptop:

1. Find the LAN IP: run `ipconfig` and take the IPv4 address of the Wi-Fi or Ethernet adapter (for example `192.168.1.20`).
2. Allow inbound TCP 7100 (elevated PowerShell):
   ```powershell
   New-NetFirewallRule -DisplayName "ORBIT gateway 7100" -Direction Inbound -Protocol TCP -LocalPort 7100 -Action Allow
   ```
   The Windows network profile should be Private; Public profiles often block inbound traffic regardless.
3. Start the Control Plane. Either run `scripts/dev-up.ps1`, or start only the Control Plane and dashboard if you do not want local workers:
   ```powershell
   dotnet run --project src/backend/Orbit.ControlPlane
   ```

On a teammate's laptop (same repo, .NET 8 SDK):

```powershell
dotnet run --project src/backend/Orbit.WorkerAgent -- --host <HOST_LAN_IP> --port 7100 --profile deploy/worker-profiles/worker-b-gpu.json
```

Notes:

- Node IDs come from the profile. If the host is also running a local `worker-b-gpu` (as `dev-up.ps1` does), the remote worker replaces it as a duplicate `NodeId`. Use a profile whose ID is not already connected, or start only the Control Plane on the host.
- If the worker cannot connect, run `netstat -an | findstr 7100` on the host. The listener must show `0.0.0.0:7100`; `127.0.0.1:7100` means the gateway is bound to loopback only.
- To secure TCP `:7100` on a shared/campus LAN, set `$env:Orbit__TcpGateway__SharedToken = 'your-secret'` before starting the Control Plane and pass `--auth-token your-secret` (or `ORBIT_GATEWAY_TOKEN`) to each worker. Use `--telemetry-mode host` on physical LAN machines to report real host CPU/RAM instead of virtual telemetry.
