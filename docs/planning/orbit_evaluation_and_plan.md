# ORBIT — Architecture & Planning Notes

Working design notes for ORBIT (Web Development & Network Programming project). Updated as decisions change during development.

---

## Core Idea & Boundaries

ORBIT schedules workloads onto heterogeneous worker nodes based on hardware capabilities and live utilization, routes traffic across running instances, and benchmarks scheduling/routing strategies via LOADOUT.

Key boundaries we want to keep clean in code:
- **Workload spec vs. infrastructure:** apps declare what they need (CPU, RAM, capabilities, soft preferences), not which machine they run on.
- **Hard constraints vs. soft preferences:** hard constraints filter out incompatible nodes; soft preferences only score eligible ones.
- **Scheduler vs. traffic router:** the scheduler picks *where a workload runs*; the router picks *which live instance handles each incoming request*.
- **Real vs. simulated hardware:** on laptops without GPUs, capabilities like `gpu.cuda` / `gpu.vram_gb` are explicitly flagged `isSimulated: true` in both backend and UI.
- **ML as advisory only (Stage 6):** predictions can rank eligible nodes, never override hard hardware constraints, and must fall back cleanly if the ML service is down.
- **3D digital twin vs. LOADOUT:** the 3D view only mirrors live backend state (never invents fake state); LOADOUT runs controlled traffic/fault experiments.

---

## Technical Decisions So Far

- **Backend:** `.NET 8.0` (ASP.NET Core Minimal APIs + SignalR + EF Core 8).
- **Frontend:** React + TypeScript + Vite + ECharts (+ React Three Fiber / Three.js lazy-loaded in Stage 5).
- **Database:** Started with PostgreSQL in mind, switched to **SQLite** (`data/orbit.db` with WAL mode and `DateTimeOffset -> UtcTicks` converter) for Stage 1 so the project runs locally with zero Docker/DB installation friction. If Stage 4 write concurrency ever needs it, EF Core + `INodeRepository` keep swapping back to Postgres straightforward (or we can batch LOADOUT sample inserts in SQLite).
- **Networking focus (for Network Programming credit):**
  - *Stage 1:* Custom persistent **raw TCP** protocol on port `7100` (`[4-byte Big-Endian uint32 length][UTF-8 JSON]`) between Worker Agents and Control Plane — handles partial reads, coalesced frames, `Register` handshake timeout, `Ping`/`Pong` RTT probing, heartbeat timeout detection (`Online -> Degraded -> Offline`), and exponential-backoff reconnection.
  - *Stage 1:* **SignalR** (`/hubs/orbit`) for real-time Control Plane -> Browser state sync.
  - *Stage 3:* Custom **L7 Reverse Proxy** (`/route/{workloadName}/{**path}`) using `SocketsHttpHandler` connection pooling, active `/health` probes, circuit breaking, and pluggable routing algorithms (Round-Robin, Least-Connections, EWMA Latency-Aware).
  - *Demo bonus:* `Orbit.WorkerAgent` takes host/port via env/CLI so we can run 3 workers locally OR connect teammates' laptops over Wi-Fi/LAN.
- **Deferred until actually needed:** RabbitMQ, Prometheus/OpenTelemetry, Kubernetes, NL-to-spec LLM assistant.

---

## Branching & Incremental Releases

Every stage should end in a self-contained, demo-ready build:

- `main` only holds the last verified stage (`v0.1-discovery`, `v0.2-deploy`, ...).
- Active work happens on `stage/<n>-<name>` branches and merges into `main` only after that stage's checks pass.
- Stages 5 (3D Twin) and 6 (MLOps) sit cleanly on top of Stage 4 as independent plugins, so either can be built first, skipped, or split across teammates without breaking Stage 4.

```text
Stage 1 (v0.1-discovery) -> Stage 2 (v0.2-deploy) -> Stage 3 (v0.3-router) -> Stage 4 (v0.4-loadout)
                                                                                    |          |
                                                                          Stage 5 (3D Twin)  Stage 6 (MLOps)
                                                                                    \          /
                                                                                 Stage 7 (v1.0-polish)
```

---

## Repo Layout (Grow Only as Each Stage Starts)

```text
orbit/
├── TODO.md                          # Living stage checklist & dev log
├── docs/
│   ├── planning/                    # These working notes
│   └── architecture/                # [1F] worker-protocol.md, etc.
├── deploy/
│   └── worker-profiles/             # [1D] worker-a-general.json, worker-b-gpu.json, worker-c-highmem.json
├── scripts/                         # [1F+] verify-stage-<n>.ps1 scripts
├── workloads/
│   └── orbit-demo-workload/         # [1F] deterministic test HTTP app (/health, /info, /work)
├── src/
│   ├── backend/
│   │   ├── Orbit.sln
│   │   ├── Orbit.Contracts/         # Wire codec, protocol payloads, REST/SignalR DTOs (no deps)
│   │   ├── Orbit.Domain/            # Pure entities & repository/strategy interfaces (no deps)
│   │   ├── Orbit.Infrastructure/    # EF Core SQLite DbContext, migrations, repositories
│   │   ├── Orbit.ControlPlane/      # API host, Hubs/OrbitHub, Modules/{Nodes,Workloads,Scheduling,Routing,Loadout}
│   │   └── Orbit.WorkerAgent/       # Standalone TCP worker agent (local or LAN)
│   ├── frontend/                    # [1E+] React + TS + Vite (features/{infrastructure,workloads,routing,loadout,digital-twin,mlops})
│   └── ml/                          # [Stage 6] Python + scikit-learn + MLflow + FastAPI
└── tests/
    └── Orbit.UnitTests/             # xUnit tests (framing, health timeouts, loopback TCP, scheduler, router)
```

---

## Ports & Timing Defaults (Stage 1)

| Item | Value |
|---|---|
| Control Plane HTTP / Swagger / SignalR | `http://localhost:5080` (`/api/*`, `/hubs/orbit`) |
| Control Plane TCP Worker Gateway | TCP port `7100` |
| Frontend dev server | `http://localhost:5173` (proxies `/api` & `/hubs` -> `5080`) |
| SQLite DB file | `data/orbit.db` (WAL mode, gitignored) |
| Worker telemetry interval | `2s` |
| Control Plane Ping/Pong interval | `4s` |
| Health timeouts | `Degraded` after `6s`, `Offline` after `15s` |
