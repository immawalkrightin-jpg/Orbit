# ORBIT

ORBIT turns a group of ordinary machines (laptops on a LAN, lab PCs) into a small compute cluster with one control plane and a live dashboard.

## Current scope: Stage 2 (`v0.2-deploy`)

Stage 2 adds workload deployment on top of the Stage 1 cluster base:

- Control Plane (ASP.NET Core): REST API, SignalR hub, TCP gateway on port `7100`.
- Worker Agent: registers with a hardware/capability profile, sends heartbeats and telemetry, reconnects with backoff.
- Dashboard (React + Vite): node list, status, RTT, event timeline, and a Workloads tab for registering and deploying workloads.
- Demo workload (`workloads/orbit-demo-workload`): a small HTTP service with tunable CPU, memory, latency and failure rate. Register it as artifact `orbit-demo-workload` to deploy it from the Workloads tab.

Stage 2 additions:

- Workloads tab: register a workload and deploy it from the dashboard.
- Scheduler: `ResourceAware` placement with hard constraints (minimum CPU and RAM, required capabilities such as `gpu.cuda`, exclusive GPU) and soft preferences (low load, low RTT). A deploy that no node can satisfy is rejected with HTTP 409 and per-node rejection reasons.
- Exclusive GPU leases: a workload with `exclusiveGpu` holds the node's GPU lease until its instance stops, so a second exclusive deploy is rejected while the first is running.
- Pluggable runtime: deployments go through `IWorkloadRunner`. The current implementation, `LocalProcessWorkloadRunner`, starts the workload artifact as a local process.

Traffic routing (Stage 3), LOADOUT, 3D and Dockerfiles are not part of Stage 2.

Wire protocol: [docs/architecture/worker-protocol.md](docs/architecture/worker-protocol.md).

## Layout

```
src/backend/       Orbit.sln: Control Plane, Worker Agent, tests
src/frontend/      Dashboard (Vite)
deploy/worker-profiles/   Worker profiles (worker-a-general, worker-b-gpu, worker-c-highmem)
workloads/orbit-demo-workload/   Demo workload (standalone, not in Orbit.sln)
scripts/           dev-up.ps1, verify-stage-1.ps1, verify-stage-2.ps1
```

## Prerequisites

- .NET 8 SDK
- Node.js (LTS). Using `fnm` is fine; the scripts activate it if it is on PATH.
- Windows PowerShell 5.1 or later for the scripts.
- Frontend dependencies installed once: `cd src/frontend` then `npm install`.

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
- The gateway has no authentication yet. Use it only on a network you trust.
