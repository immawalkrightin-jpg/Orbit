from __future__ import annotations

import math
import sqlite3
from dataclasses import dataclass
from pathlib import Path
from typing import Any
from urllib.parse import parse_qs, urlparse

import numpy as np

FEATURE_NAMES: list[str] = [
    "node_cpu_percent",
    "node_ram_utilization",
    "node_rtt_ms",
    "target_rps",
    "concurrency",
    "strategy_code",
    "has_gpu",
    "asset_pressure",
]

FEATURE_META: dict[str, dict[str, str]] = {
    "node_cpu_percent": {"label": "Node CPU Load (%)", "category": "infrastructure"},
    "node_ram_utilization": {"label": "Node RAM Utilization (%)", "category": "infrastructure"},
    "node_rtt_ms": {"label": "Network TCP RTT (ms)", "category": "network"},
    "target_rps": {"label": "Traffic Demand (Target RPS)", "category": "traffic"},
    "concurrency": {"label": "Request Concurrency", "category": "traffic"},
    "strategy_code": {"label": "Routing Strategy", "category": "routing"},
    "has_gpu": {"label": "GPU Accelerator Present", "category": "hardware"},
    "asset_pressure": {"label": "Project Asset & Compute Pressure", "category": "project"},
}

STRATEGY_CODES: dict[str, float] = {
    "roundrobin": 0.0,
    "leastconnections": 1.0,
    "infrastructureaware": 2.0,
}

DEFAULT_ASSET_PRESSURE = 25.0
MIN_SQLITE_ROWS = 40
MIN_SQLITE_GROUPS = 2
REQUIRED_TABLES = {"experiment_samples", "experiment_runs", "worker_nodes", "node_capabilities"}
DEFAULT_DB_PATH = (
    Path(__file__).resolve().parents[2]
    / "src"
    / "backend"
    / "Orbit.ControlPlane"
    / "data"
    / "orbit.db"
)


@dataclass
class DatasetBundle:
    X: np.ndarray
    y: np.ndarray
    groups: np.ndarray
    data_source: str
    sample_count: int
    experiment_count: int


def _clamp(value: float, low: float, high: float) -> float:
    return max(low, min(high, value))


def _to_float(value: Any, default: float | None = None) -> float | None:
    if value is None:
        return default
    try:
        result = float(value)
    except (TypeError, ValueError):
        return default
    return result if math.isfinite(result) else default


def _query_number(params: dict[str, list[str]], key: str) -> float | None:
    values = params.get(key)
    if not values:
        return None
    return _to_float(values[0])


def parse_asset_pressure(request_path: str | None) -> float:
    if not request_path:
        return DEFAULT_ASSET_PRESSURE
    try:
        query = urlparse(str(request_path)).query
    except ValueError:
        return DEFAULT_ASSET_PRESSURE
    if not query:
        return DEFAULT_ASSET_PRESSURE
    params = {key.lower(): values for key, values in parse_qs(query).items()}
    cpu_ms = _query_number(params, "cpums")
    mem_mb = _query_number(params, "memmb")
    delay_ms = _query_number(params, "delayms")
    if cpu_ms is None and mem_mb is None and delay_ms is None:
        return DEFAULT_ASSET_PRESSURE
    value = (cpu_ms or 0.0) * 1.5 + (mem_mb or 0.0) * 2.0 + (delay_ms or 0.0) * 0.8
    return _clamp(value, 5.0, 100.0)


def encode_strategy(strategy: str | None) -> float:
    if strategy is None:
        return 0.0
    return STRATEGY_CODES.get(str(strategy).strip().lower(), 0.0)


def _table_columns(conn: sqlite3.Connection, table: str) -> dict[str, str]:
    rows = conn.execute(f"PRAGMA table_info({table})").fetchall()
    return {str(row[1]).lower(): str(row[1]) for row in rows}


def _pick(columns: dict[str, str], alias: str, candidates: tuple[str, ...]) -> str:
    for candidate in candidates:
        actual = columns.get(candidate.lower())
        if actual is not None:
            return f"{alias}.{actual}"
    return "NULL"


def load_from_sqlite(db_path: Path) -> tuple[np.ndarray, np.ndarray, np.ndarray] | None:
    db_path = Path(db_path)
    if not db_path.exists():
        return None

    conn: sqlite3.Connection | None = None
    try:
        conn = sqlite3.connect(f"{db_path.resolve().as_uri()}?mode=ro", uri=True)
        tables = {
            str(row[0])
            for row in conn.execute("SELECT name FROM sqlite_master WHERE type = 'table'")
        }
        if not REQUIRED_TABLES.issubset(tables):
            return None

        sample_cols = _table_columns(conn, "experiment_samples")
        run_cols = _table_columns(conn, "experiment_runs")
        node_cols = _table_columns(conn, "worker_nodes")

        select_parts = [
            "s.experiment_id",
            "s.node_id",
            "s.latency_ms",
            _pick(sample_cols, "s", ("node_cpu_percent", "cpu_percent", "node_cpu", "cpu")),
            _pick(sample_cols, "s", ("node_ram_utilization", "ram_utilization", "ram_percent", "node_ram_percent")),
            _pick(sample_cols, "s", ("node_rtt_ms", "rtt_ms", "tcp_rtt_ms")),
            _pick(node_cols, "w", ("latest_cpu_percent", "cpu_percent")),
            _pick(node_cols, "w", ("latest_used_ram_mb", "used_ram_mb")),
            _pick(node_cols, "w", ("total_ram_mb", "ram_mb")),
            _pick(node_cols, "w", ("last_rtt_ms", "rtt_ms")),
            _pick(run_cols, "r", ("target_rps", "rps", "requests_per_second")),
            _pick(run_cols, "r", ("concurrency", "concurrent_requests")),
            _pick(run_cols, "r", ("routing_strategy", "strategy")),
            _pick(run_cols, "r", ("request_path", "path", "target_path", "endpoint")),
            _pick(sample_cols, "s", ("request_path", "path")),
        ]
        sql = (
            f"SELECT {', '.join(select_parts)} "
            "FROM experiment_samples s "
            "JOIN experiment_runs r ON s.experiment_id = r.experiment_id "
            "LEFT JOIN worker_nodes w ON s.node_id = w.node_id "
            "WHERE s.succeeded = 1 AND s.latency_ms > 0"
        )
        rows = conn.execute(sql).fetchall()
        gpu_nodes = {
            str(row[0])
            for row in conn.execute(
                'SELECT DISTINCT node_id FROM node_capabilities WHERE "key" = ?',
                ("gpu.cuda",),
            )
        }
    except (sqlite3.Error, OSError, ValueError):
        return None
    finally:
        if conn is not None:
            conn.close()

    if len(rows) < MIN_SQLITE_ROWS:
        return None

    features: list[list[float]] = []
    targets: list[float] = []
    groups: list[str] = []

    for row in rows:
        latency = _to_float(row[2])
        if latency is None or latency <= 0:
            continue

        cpu = _to_float(row[3])
        if cpu is None:
            cpu = _to_float(row[6], 30.0)
        ram = _to_float(row[4])
        if ram is None:
            used = _to_float(row[7])
            total = _to_float(row[8])
            ram = used / total * 100.0 if used is not None and total and total > 0 else 40.0
        rtt = _to_float(row[5])
        if rtt is None:
            rtt = _to_float(row[9], 5.0)
        target_rps = _to_float(row[10], 30.0)
        concurrency = _to_float(row[11], 4.0)
        strategy_code = encode_strategy(row[12])
        has_gpu = 1.0 if str(row[1]) in gpu_nodes else 0.0
        request_path = row[13] if row[13] else row[14]

        features.append(
            [
                _clamp(float(cpu), 0.0, 100.0),
                _clamp(float(ram), 0.0, 100.0),
                max(0.0, float(rtt)),
                max(0.0, float(target_rps)),
                max(1.0, float(concurrency)),
                strategy_code,
                has_gpu,
                parse_asset_pressure(request_path),
            ]
        )
        targets.append(float(latency))
        groups.append(str(row[0]))

    if len(features) < MIN_SQLITE_ROWS or len(set(groups)) < MIN_SQLITE_GROUPS:
        return None

    return (
        np.asarray(features, dtype=float),
        np.asarray(targets, dtype=float),
        np.asarray(groups, dtype=str),
    )


def _synthetic_latency(
    cpu: float,
    ram: float,
    rtt: float,
    rps: float,
    concurrency: float,
    strategy_code: float,
    has_gpu: float,
    asset_pressure: float,
) -> float:
    rtt_term = 1.8 * rtt
    cpu_term = 0.22 * cpu + 0.28 * max(0.0, cpu - 70.0) ** 2
    ram_term = 0.10 * ram + 0.12 * max(0.0, ram - 85.0) ** 2
    gpu_relief = 0.4 if has_gpu >= 0.5 else 1.0
    asset_term = (asset_pressure / 100.0) ** 2 * 320.0 * (1.0 + cpu / 150.0) * gpu_relief
    load = min(0.94, rps * (1.0 + asset_pressure / 100.0) / 160.0)
    queue_term = 0.9 * concurrency**1.1 * (1.0 / (1.0 - load) - 1.0)
    strategy_multiplier = {0.0: 1.0, 1.0: 0.92, 2.0: 0.8}.get(strategy_code, 1.0)
    pressure_terms = (cpu_term + ram_term + asset_term + queue_term) * strategy_multiplier
    return 6.0 + rtt_term + 0.15 * rps + pressure_terms


def generate_synthetic_dataset(
    seed: int = 42,
    num_experiments: int = 16,
    samples_per_experiment: int = 45,
) -> tuple[np.ndarray, np.ndarray, np.ndarray]:
    rng = np.random.default_rng(seed)
    rps_choices = np.array([10.0, 20.0, 30.0, 45.0, 60.0, 90.0, 120.0])
    concurrency_choices = np.array([1.0, 2.0, 4.0, 8.0, 16.0, 32.0])

    features: list[list[float]] = []
    targets: list[float] = []
    groups: list[str] = []

    for experiment_index in range(num_experiments):
        experiment_id = f"synth-exp-{experiment_index + 1:02d}"
        strategy_code = float(experiment_index % 3)
        target_rps = float(rng.choice(rps_choices))
        concurrency = float(rng.choice(concurrency_choices))
        asset_base = float(rng.uniform(8.0, 85.0))
        cpu_center = float(rng.uniform(20.0, 75.0))
        ram_center = float(rng.uniform(25.0, 70.0))
        rtt_center = float(rng.uniform(0.6, 30.0))
        gpu_rate = float(rng.uniform(0.15, 0.6))
        experiment_bias = float(rng.normal(1.0, 0.04))

        for _ in range(samples_per_experiment):
            cpu = float(np.clip(rng.normal(cpu_center, 20.0), 2.0, 99.0))
            ram = float(np.clip(rng.normal(ram_center + 0.2 * (cpu - 50.0), 14.0), 5.0, 99.0))
            rtt = float(np.clip(rtt_center * rng.lognormal(0.0, 0.5), 0.3, 120.0))
            has_gpu = 1.0 if rng.random() < gpu_rate else 0.0
            asset_pressure = float(np.clip(asset_base + rng.normal(0.0, 8.0), 5.0, 100.0))

            latency = _synthetic_latency(
                cpu, ram, rtt, target_rps, concurrency, strategy_code, has_gpu, asset_pressure
            )
            latency = latency * experiment_bias
            latency += float(rng.normal(0.0, 1.5 + 0.03 * latency))
            latency = float(np.clip(latency, 2.0, 2500.0))

            features.append(
                [cpu, ram, rtt, target_rps, concurrency, strategy_code, has_gpu, asset_pressure]
            )
            targets.append(latency)
            groups.append(experiment_id)

    return (
        np.asarray(features, dtype=float),
        np.asarray(targets, dtype=float),
        np.asarray(groups, dtype=str),
    )


def load_dataset(db_path: Path | None = None) -> DatasetBundle:
    path = Path(db_path) if db_path is not None else DEFAULT_DB_PATH
    loaded = load_from_sqlite(path)
    if loaded is not None:
        X, y, groups = loaded
        data_source = "sqlite"
    else:
        X, y, groups = generate_synthetic_dataset()
        data_source = "synthetic_bootstrap"
    return DatasetBundle(
        X=X,
        y=y,
        groups=groups,
        data_source=data_source,
        sample_count=int(len(y)),
        experiment_count=int(len(set(groups.tolist()))),
    )


def features_to_matrix(rows: list[dict[str, Any]]) -> np.ndarray:
    matrix = np.zeros((len(rows), len(FEATURE_NAMES)), dtype=float)
    for row_index, row in enumerate(rows):
        for column_index, name in enumerate(FEATURE_NAMES):
            value = row.get(name)
            if name == "strategy_code":
                if value is None:
                    matrix[row_index, column_index] = encode_strategy(row.get("strategy"))
                else:
                    matrix[row_index, column_index] = _to_float(value, 0.0)
            elif name == "has_gpu":
                matrix[row_index, column_index] = 1.0 if value in (True, 1, 1.0, "1", "true", "True") else 0.0
            elif name == "asset_pressure":
                matrix[row_index, column_index] = _to_float(value, DEFAULT_ASSET_PRESSURE)
            else:
                matrix[row_index, column_index] = _to_float(value, 0.0)
    return matrix
