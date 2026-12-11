# ORBIT — 3D Model Specification (`v0.5-twin3d`)

This spec defines the exact geometry, scale, material hooks, and named child nodes that ORBIT's Three.js Digital Twin loader expects.

The built-in procedural toon models in `src/frontend/src/features/twin3d/` follow this exact hierarchy, so custom `.glb` assets (downloaded from Sketchfab and prepared in Blender, or generated via a Python `bpy`/`trimesh` script) can be dropped into `src/frontend/public/models/` without changing scene code.

---

## 1. Expected File Paths (Drop-In Override)

Place optional `.glb` files in `src/frontend/public/models/`:

| File | Used for |
|---|---|
| `control-hub.glb` | Central Control Plane / L7 Reverse Proxy core |
| `server-general.glb` | Standard compute worker (`worker-a-general` or default) |
| `server-gpu.glb` | Worker advertising `gpu.cuda` (`worker-b-gpu`) |
| `server-highmem.glb` | High-memory worker (`>= 32 GB` RAM or `storage.high_throughput`, e.g., `worker-c-highmem`) |
| `workload-pod.glb` | Docked container / process instance pod |

If any file is missing, the loader falls back cleanly to the built-in stylized procedural toon mesh for that type.

---

## 2. Coordinate System, Pivot & Scale

- **Format:** glTF 2.0 binary (`.glb`), right-handed **Y-up** (`+Y` up, `+Z` front facing the Control Hub).
- **Scale:** `1 unit = 1 meter`. Apply transforms (`Ctrl+A -> All Transforms` in Blender) before exporting so every node has scale `(1, 1, 1)`.
- **Origin / Pivot:** Bottom-center `(0, 0, 0)` resting flush on the arena floor `y = 0`.
- **Target Bounding Boxes:**
  - Server racks (`server-*.glb`): **1.4 m (W) x 2.2 m (H) x 1.2 m (D)**
  - Control Hub (`control-hub.glb`): **2.2 m (W) x 2.4 m (H) x 2.2 m (D)**
  - Workload Pod (`workload-pod.glb`): **0.45 m (W) x 0.35 m (H) x 0.45 m (D)**
- **Triangle Budget:** `500 - 4,000` triangles per server rack, `<= 1,000` per workload pod. Flat or lightly beveled stylized silhouettes read sharpest under the cel/toon shader and ink outline pass.

---

## 3. Required Named Sub-Meshes & Anchor Empties

ORBIT binds live telemetry, cables, and VFX by traversing `scene.getObjectByName(...)` (case-sensitive).

### Server Models (`server-general.glb`, `server-gpu.glb`, `server-highmem.glb`)

| Node Name | Type | Live ORBIT Binding |
|---|---|---|
| `Chassis` | Mesh | Outer server frame/cabinet. Receives cel-shaded toon material + dark ink outline + hover Fresnel rim glow. |
| `GlassFront` | Mesh *(optional)* | Semi-transparent front cutaway window (`opacity ~0.25`) so internal CPU/RAM/GPU hardware stays visible from the isometric camera. |
| `CpuCore` | Mesh | Internal CPU die / heatsink block inside the bay. Emissive intensity & color scale live with `latestCpuPercent` (teal -> amber >65% -> red >85%). |
| `RamBank` | Mesh | Internal vertical RAM stack / meter bar. Vertical scale or emissive fill tracks `latestUsedRamMb / totalRamMb`. |
| `GpuModule` | Mesh *(required on `server-gpu.glb`)* | Dedicated internal GPU card/shroud inside the lower/mid bay. Soft amber pulse when idle (`SIM` badge if `isSimulated`); vivid gold/magenta glow when an `exclusiveGpu` lease is held. |
| `StatusStrip` | Mesh | Top/front LED bar reflecting node status (`Online` = teal, `Degraded` = pulsing amber, `Offline` = dim red). |
| `CableSocket_Control` | Empty / Node | Exact world anchor (near bottom front `(0, 0.25, 0.6)`) where the Hub <-> Server TCP/control cable terminates. |
| `CableSocket_Data` | Empty / Node | Exact world anchor (near upper front `(0, 1.55, 0.6)`) where active Data Flow Simulation / routed traffic cables attach. |
| `WorkloadBay_0` .. `WorkloadBay_2` | Empty / Node | Docking positions (top shelf or front bays) where `workload-pod` instances attach. Extra instances beyond 3 stack cleanly above `WorkloadBay_0..2`. |

### Control Hub (`control-hub.glb`)

| Node Name | Type | Live ORBIT Binding |
|---|---|---|
| `HubBody` | Mesh | Central cel-shaded core + ink outline. |
| `HubRing` | Mesh *(optional)* | Slowly rotating accent ring whose speed increases during active Data Flow / LOADOUT runs. |
| `HubCore` | Mesh | Glowing status crystal/core reflecting Control Plane health and active traffic intensity. |
| `CableOrigin` | Empty / Node | Anchor height (around `(0, 0.35, 0)`) from which outgoing server cables fan out around the hub perimeter. |

### Workload Pod (`workload-pod.glb`)

| Node Name | Type | Live ORBIT Binding |
|---|---|---|
| `PodBody` | Mesh | Cel-shaded pod housing. Tinted per workload / status (`Running` teal, `Starting` blue, `Stopping` amber, `Failed` red). |
| `PodBeacon` | Mesh *(optional)* | Small top indicator that flashes when that specific instance receives a `TrafficPulse`. |

---

## 4. Fallback Behavior

- If a custom `.glb` omits optional anchor empties (`CableSocket_*`, `WorkloadBay_*`), the loader computes safe defaults from the model's `Box3` bounding box so nothing breaks.
- Materials inside imported `.glb` files are automatically converted (or wrapped) into ORBIT's quantized `MeshToonMaterial` palette while preserving base colors, keeping Sketchfab/Python assets visually cohesive with the rest of the scene.
