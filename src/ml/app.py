import json
import threading
from contextlib import asynccontextmanager
from pathlib import Path
from typing import Any

import joblib
import numpy as np
from fastapi import FastAPI, HTTPException
from pydantic import BaseModel, Field

from advisor import build_advice
from dataset import features_to_matrix
from train import train_and_save

ARTIFACTS_DIR = Path(__file__).resolve().parent / "artifacts"


class ModelStore:
    def __init__(self) -> None:
        self.model: Any = None
        self.manifest: dict[str, Any] = {}
        self.lock = threading.RLock()


store = ModelStore()


def _read_artifacts() -> bool:
    model_path = ARTIFACTS_DIR / "champion.joblib"
    manifest_path = ARTIFACTS_DIR / "model_manifest.json"
    if not model_path.exists() or not manifest_path.exists():
        return False
    try:
        model = joblib.load(model_path)
        manifest = json.loads(manifest_path.read_text(encoding="utf-8"))
    except Exception:
        return False
    store.model = model
    store.manifest = manifest
    return True


def load_or_train() -> None:
    with store.lock:
        if store.model is not None and store.manifest:
            return
        if _read_artifacts():
            return
        train_and_save(artifacts_dir=ARTIFACTS_DIR)
        if not _read_artifacts():
            raise RuntimeError("Model artifacts could not be loaded after training")


def predict_with_model(model: Any, rows: list[dict[str, Any]]) -> list[float]:
    values = model.predict(features_to_matrix(rows))
    return [float(value) for value in np.clip(values, 2.0, 2500.0)]


@asynccontextmanager
async def lifespan(_: FastAPI):
    load_or_train()
    yield


app = FastAPI(title="ORBIT MLOps Service", version="0.6.0", lifespan=lifespan)


class HealthResponse(BaseModel):
    status: str
    model_loaded: bool
    champion_model: str
    trained_at_utc: str
    data_source: str
    sample_count: int


class RetrainRequest(BaseModel):
    db_path: str | None = None


class CandidateIn(BaseModel):
    node_id: str
    node_cpu_percent: float = Field(ge=0.0, le=100.0)
    node_ram_utilization: float = Field(ge=0.0, le=100.0)
    node_rtt_ms: float = Field(ge=0.0)
    has_gpu: bool = False


class PredictRequest(BaseModel):
    workload_name: str | None = None
    target_rps: float = Field(default=30.0, ge=0.0)
    concurrency: float = Field(default=4.0, ge=1.0)
    asset_pressure: float = Field(default=25.0, ge=0.0, le=100.0)
    strategy: str = "InfrastructureAware"
    candidates: list[CandidateIn] = Field(min_length=1)


class PredictionItem(BaseModel):
    node_id: str
    predicted_latency_ms: float


class PredictResponse(BaseModel):
    champion_model: str
    predictions: list[PredictionItem]


class AdviseRequest(BaseModel):
    question: str
    nodes: list[dict[str, Any]] = []
    profile: dict[str, Any] | None = None
    recent_runs: list[dict[str, Any]] = []


class AdviseResponse(BaseModel):
    source: str
    champion_model: str
    answer: str
    predicted_gain_summary: str
    suggested_whatif: str | None = None
    top_ml_drivers: list[dict[str, Any]]
    node_predictions: list[dict[str, Any]]
    project_optimizations: list[dict[str, Any]]
    infra_optimizations: list[dict[str, Any]]


@app.get("/health", response_model=HealthResponse)
def health() -> HealthResponse:
    manifest = store.manifest
    return HealthResponse(
        status="Healthy",
        model_loaded=store.model is not None,
        champion_model=str(manifest.get("champion_model", "")),
        trained_at_utc=str(manifest.get("trained_at_utc", "")),
        data_source=str(manifest.get("data_source", "")),
        sample_count=int(manifest.get("sample_count", 0)),
    )


@app.get("/model-info")
def model_info() -> dict[str, Any]:
    load_or_train()
    return store.manifest


@app.post("/retrain")
def retrain(body: RetrainRequest | None = None) -> dict[str, Any]:
    db_path = Path(body.db_path) if body is not None and body.db_path else None
    with store.lock:
        train_and_save(db_path=db_path, artifacts_dir=ARTIFACTS_DIR)
        if not _read_artifacts():
            raise HTTPException(status_code=500, detail="Retrained artifacts could not be loaded")
        return store.manifest


@app.post("/predict/latency", response_model=PredictResponse)
def predict_latency(request: PredictRequest) -> PredictResponse:
    load_or_train()
    model = store.model
    manifest = store.manifest
    rows = [
        {
            "node_cpu_percent": candidate.node_cpu_percent,
            "node_ram_utilization": candidate.node_ram_utilization,
            "node_rtt_ms": candidate.node_rtt_ms,
            "target_rps": request.target_rps,
            "concurrency": request.concurrency,
            "strategy": request.strategy,
            "has_gpu": 1.0 if candidate.has_gpu else 0.0,
            "asset_pressure": request.asset_pressure,
        }
        for candidate in request.candidates
    ]
    values = predict_with_model(model, rows)
    return PredictResponse(
        champion_model=str(manifest.get("champion_model", "unknown")),
        predictions=[
            PredictionItem(node_id=candidate.node_id, predicted_latency_ms=round(value, 1))
            for candidate, value in zip(request.candidates, values)
        ],
    )


@app.post("/advise", response_model=AdviseResponse)
def advise(request: AdviseRequest) -> AdviseResponse:
    load_or_train()
    model = store.model
    manifest = store.manifest

    def predict_fn(candidates: list[dict[str, Any]]) -> list[float]:
        return predict_with_model(model, candidates)

    advice = build_advice(
        question=request.question,
        nodes=request.nodes,
        profile=request.profile,
        recent_runs=request.recent_runs,
        manifest=manifest,
        predict_fn=predict_fn,
    )
    return AdviseResponse(
        source="mlops-service",
        champion_model=str(manifest.get("champion_model", "unknown")),
        **advice,
    )
