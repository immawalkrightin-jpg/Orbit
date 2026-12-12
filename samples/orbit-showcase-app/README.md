# ORBIT Showcase App

A small 3D + AI product configurator. It is the candidate project used in the ORBIT Interactive Tutorial: ORBIT's profiler scans this repository to decide what kind of server it needs.

It is deliberately unoptimized so the profiler has something to find:

- `public/models/showroom_hero.glb` is a dense, uncompressed glTF mesh (no Draco or meshopt). Generate it with `python tools/generate_server_glbs.py` from the ORBIT repo root.
- `public/shaders/cel_pbr.glsl` is a custom cel-shading fragment shader, so rendering is GPU-bound.
- `src/inference.py` is a FastAPI sidecar that runs an ONNX model for part recommendations.
- The telemetry analytics pipeline uses `pandas` to aggregate session events.

## Run locally

```bash
npm install
npm run dev
```

```bash
pip install -r requirements.txt
uvicorn src.inference:app --port 8200
```

## Container

```bash
docker build -t orbit-showcase-app .
docker run -p 8200:8200 orbit-showcase-app
```
