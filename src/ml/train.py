from __future__ import annotations

import argparse
import json
import os
from datetime import datetime, timezone
from pathlib import Path
from typing import Any

import joblib
import numpy as np
from sklearn.dummy import DummyRegressor
from sklearn.ensemble import GradientBoostingRegressor, RandomForestRegressor
from sklearn.inspection import permutation_importance
from sklearn.linear_model import Ridge
from sklearn.metrics import mean_absolute_error, mean_squared_error, r2_score
from sklearn.model_selection import GroupShuffleSplit
from sklearn.pipeline import Pipeline
from sklearn.preprocessing import StandardScaler

from dataset import DatasetBundle, FEATURE_META, FEATURE_NAMES, load_dataset

MLFLOW_EXPERIMENT = "orbit-latency-prediction"
BASELINE_NAME = "BaselineMean"
SPLIT_STRATEGY = "GroupShuffleSplit(group=experiment_id, test_size=0.25)"
DEFAULT_ARTIFACTS_DIR = Path(__file__).resolve().parent / "artifacts"

MODEL_PARAMS: dict[str, dict[str, Any]] = {
    "BaselineMean": {"strategy": "mean"},
    "RidgeRegression": {"scaler": "StandardScaler", "alpha": 1.0},
    "RandomForest": {"n_estimators": 80, "max_depth": 10, "random_state": 42, "n_jobs": 1},
    "GradientBoosting": {"n_estimators": 100, "max_depth": 4, "learning_rate": 0.08, "random_state": 42},
}


def build_models() -> dict[str, Any]:
    return {
        "BaselineMean": DummyRegressor(strategy="mean"),
        "RidgeRegression": Pipeline([("scaler", StandardScaler()), ("ridge", Ridge(alpha=1.0))]),
        "RandomForest": RandomForestRegressor(n_estimators=80, max_depth=10, random_state=42, n_jobs=1),
        "GradientBoosting": GradientBoostingRegressor(
            n_estimators=100, max_depth=4, learning_rate=0.08, random_state=42
        ),
    }


def split_indices(groups: np.ndarray) -> tuple[np.ndarray, np.ndarray]:
    splitter = GroupShuffleSplit(n_splits=1, test_size=0.25, random_state=42)
    placeholder = np.zeros((len(groups), 1))
    train_idx, test_idx = next(splitter.split(placeholder, groups=groups))
    return train_idx, test_idx


def evaluate(y_true: np.ndarray, y_pred: np.ndarray) -> dict[str, float]:
    return {
        "mae": round(float(mean_absolute_error(y_true, y_pred)), 3),
        "rmse": round(float(np.sqrt(mean_squared_error(y_true, y_pred))), 3),
        "r2": round(float(r2_score(y_true, y_pred)), 3),
    }


def compute_importances(model: Any, X_test: np.ndarray, y_test: np.ndarray) -> list[dict[str, Any]]:
    result = permutation_importance(
        model,
        X_test,
        y_test,
        n_repeats=6,
        random_state=42,
        scoring="neg_mean_absolute_error",
    )
    raw = np.clip(np.asarray(result.importances_mean, dtype=float), 0.0, None)

    if raw.sum() <= 0.0:
        fallback = getattr(model, "feature_importances_", None)
        if fallback is not None and len(fallback) == len(FEATURE_NAMES):
            raw = np.clip(np.asarray(fallback, dtype=float), 0.0, None)
        if raw.sum() <= 0.0:
            raw = np.ones(len(FEATURE_NAMES), dtype=float)

    percents = raw / raw.sum() * 100.0
    items = [
        {
            "feature": name,
            "label": FEATURE_META[name]["label"],
            "category": FEATURE_META[name]["category"],
            "importance_percent": round(float(percent), 1),
        }
        for name, percent in zip(FEATURE_NAMES, percents)
    ]
    items.sort(key=lambda item: item["importance_percent"], reverse=True)

    drift = round(100.0 - sum(item["importance_percent"] for item in items), 1)
    if drift != 0.0:
        items[0]["importance_percent"] = round(items[0]["importance_percent"] + drift, 1)
    return items


def log_to_mlflow(
    results: list[dict[str, Any]],
    champion_name: str,
    bundle: DatasetBundle,
    train_rows: int,
    test_rows: int,
) -> bool:
    try:
        os.environ.setdefault("MLFLOW_ALLOW_FILE_STORE", "true")
        os.environ.setdefault("MLFLOW_DISABLE_AGENT_HINT", "1")
        import mlflow

        mlflow.set_tracking_uri((Path(__file__).resolve().parent / "mlruns").as_uri())
        mlflow.set_experiment(MLFLOW_EXPERIMENT)
        for result in results:
            with mlflow.start_run(run_name=result["name"]):
                params = {key: str(value) for key, value in MODEL_PARAMS[result["name"]].items()}
                params.update(
                    {
                        "data_source": bundle.data_source,
                        "train_rows": str(train_rows),
                        "test_rows": str(test_rows),
                        "split_strategy": SPLIT_STRATEGY,
                    }
                )
                mlflow.log_params(params)
                mlflow.log_metrics(
                    {"mae": result["mae"], "rmse": result["rmse"], "r2": result["r2"]}
                )
                mlflow.set_tag("champion", "true" if result["name"] == champion_name else "false")
                mlflow.set_tag("champion_model", champion_name)
        return True
    except Exception:
        return False


def train_and_save(db_path: Path | None = None, artifacts_dir: Path | None = None) -> dict:
    target_dir = Path(artifacts_dir) if artifacts_dir is not None else DEFAULT_ARTIFACTS_DIR
    target_dir.mkdir(parents=True, exist_ok=True)

    bundle = load_dataset(Path(db_path) if db_path is not None else None)
    train_idx, test_idx = split_indices(bundle.groups)
    X_train, y_train = bundle.X[train_idx], bundle.y[train_idx]
    X_test, y_test = bundle.X[test_idx], bundle.y[test_idx]

    fitted: dict[str, Any] = {}
    results: list[dict[str, Any]] = []
    for name, model in build_models().items():
        model.fit(X_train, y_train)
        metrics = evaluate(y_test, model.predict(X_test))
        fitted[name] = model
        results.append({"name": name, **metrics})

    candidates = [result for result in results if result["name"] != BASELINE_NAME]
    champion_name = min(candidates or results, key=lambda result: result["rmse"])["name"]
    for result in results:
        result["is_champion"] = result["name"] == champion_name

    champion = fitted[champion_name]
    importances = compute_importances(champion, X_test, y_test)
    mlflow_logged = log_to_mlflow(results, champion_name, bundle, len(train_idx), len(test_idx))

    manifest: dict[str, Any] = {
        "trained_at_utc": datetime.now(timezone.utc).isoformat(timespec="seconds"),
        "data_source": bundle.data_source,
        "sample_count": bundle.sample_count,
        "train_rows": int(len(train_idx)),
        "test_rows": int(len(test_idx)),
        "experiment_count": bundle.experiment_count,
        "split_strategy": SPLIT_STRATEGY,
        "mlflow_experiment": MLFLOW_EXPERIMENT,
        "mlflow_logged": mlflow_logged,
        "champion_model": champion_name,
        "models": results,
        "feature_importances": importances,
    }

    joblib.dump(champion, target_dir / "champion.joblib")
    (target_dir / "model_manifest.json").write_text(
        json.dumps(manifest, indent=2), encoding="utf-8"
    )
    return manifest


def main() -> None:
    parser = argparse.ArgumentParser(description="Train the ORBIT latency prediction models")
    parser.add_argument("--db", type=Path, default=None, help="Path to the ORBIT SQLite database")
    args = parser.parse_args()
    manifest = train_and_save(db_path=args.db)
    print(json.dumps(manifest, indent=2))


if __name__ == "__main__":
    main()
