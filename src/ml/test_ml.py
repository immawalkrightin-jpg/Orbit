"""Stage 6A tests for the Orbit ML service.

Run from `src/ml/`:
    python -m unittest test_ml.py
"""

import tempfile
import unittest
from pathlib import Path

from fastapi.testclient import TestClient

import app as app_module
from dataset import generate_synthetic_dataset
from train import split_indices, train_and_save


class MlServiceTests(unittest.TestCase):
    def test_group_split_has_no_experiment_leakage(self):
        X, y, groups = generate_synthetic_dataset()
        train_idx, test_idx = split_indices(groups)

        self.assertGreater(len(train_idx), 0)
        self.assertGreater(len(test_idx), 0)
        self.assertTrue(set(groups[train_idx]).isdisjoint(set(groups[test_idx])))

    def test_train_and_save_beats_baseline(self):
        with tempfile.TemporaryDirectory() as tmp:
            tmp_path = Path(tmp)
            manifest = train_and_save(
                db_path=tmp_path / "missing.db", artifacts_dir=tmp_path
            )

            models = manifest["models"]
            self.assertEqual(len(models), 4)

            by_name = {m["name"]: m for m in models}
            for expected in (
                "BaselineMean",
                "RidgeRegression",
                "RandomForest",
                "GradientBoosting",
            ):
                self.assertIn(expected, by_name)

            baseline = by_name["BaselineMean"]
            champion = by_name[manifest["champion_model"]]
            self.assertLess(champion["rmse"], baseline["rmse"])

            self.assertTrue((tmp_path / "champion.joblib").exists())
            self.assertTrue((tmp_path / "model_manifest.json").exists())

            total = sum(f["importance_percent"] for f in manifest["feature_importances"])
            self.assertAlmostEqual(total, 100.0, delta=0.5)

    def test_fastapi_health_predict_and_advise(self):
        original_dir = app_module.ARTIFACTS_DIR
        with tempfile.TemporaryDirectory() as tmp:
            app_module.ARTIFACTS_DIR = Path(tmp)
            app_module.store.model = None
            app_module.store.manifest = {}
            try:
                with TestClient(app_module.app) as client:
                    # /health
                    r = client.get("/health")
                    self.assertEqual(r.status_code, 200)
                    body = r.json()
                    self.assertEqual(body["status"], "Healthy")
                    self.assertIs(body["model_loaded"], True)

                    # /model-info
                    r = client.get("/model-info")
                    self.assertEqual(r.status_code, 200)
                    info = r.json()
                    self.assertEqual(len(info["models"]), 4)
                    self.assertTrue(info["feature_importances"])

                    # /predict/latency
                    predict_body = {
                        "workload_name": "showroom-3d",
                        "target_rps": 50,
                        "concurrency": 8,
                        "asset_pressure": 0.6,
                        "strategy": "latency-aware",
                        "candidates": [
                            {
                                "node_id": "idle",
                                "node_cpu_percent": 12,
                                "node_ram_utilization": 25,
                                "node_rtt_ms": 1.0,
                                "has_gpu": True,
                            },
                            {
                                "node_id": "hot",
                                "node_cpu_percent": 94,
                                "node_ram_utilization": 90,
                                "node_rtt_ms": 45.0,
                                "has_gpu": False,
                            },
                        ],
                    }
                    r = client.post("/predict/latency", json=predict_body)
                    self.assertEqual(r.status_code, 200)
                    preds = r.json()["predictions"]
                    self.assertEqual(len(preds), 2)
                    latency = {p["node_id"]: p["predicted_latency_ms"] for p in preds}
                    self.assertGreater(latency["hot"], latency["idle"])

                    # /advise
                    advise_body = {
                        "question": "How can I reduce latency for my 3D showcase?",
                        "nodes": [
                            {
                                "node_id": "node-a",
                                "status": "Online",
                                "cpu_percent": 20,
                                "ram_utilization": 30,
                                "rtt_ms": 2.0,
                                "has_gpu": True,
                            },
                            {
                                "node_id": "node-b",
                                "status": "Online",
                                "cpu_percent": 70,
                                "ram_utilization": 65,
                                "rtt_ms": 20.0,
                                "has_gpu": False,
                            },
                        ],
                        "profile": {
                            "workload_name": "3d-showcase",
                            "optimizationFactors": [
                                {
                                    "factor": "Uncompressed 3D Assets",
                                    "category": "gpu_graphics",
                                    "impactPercent": 61.0,
                                    "severity": "Critical",
                                    "evidence": "showroom_4k.glb (48 MB)",
                                    "recommendedPipelineFix": "Draco + KTX2 compression",
                                    "estimatedLatencyReductionPercent": 42.0,
                                }
                            ],
                        },
                        "recent_runs": [],
                    }
                    r = client.post("/advise", json=advise_body)
                    self.assertEqual(r.status_code, 200)
                    advice = r.json()
                    self.assertEqual(advice["source"], "mlops-service")
                    self.assertTrue(advice["answer"])
                    self.assertEqual(len(advice["node_predictions"]), 2)
                    keys = [o.get("whatif_key") for o in advice["project_optimizations"]]
                    self.assertIn("compress-3d", keys)
            finally:
                app_module.ARTIFACTS_DIR = original_dir
                app_module.store.model = None
                app_module.store.manifest = {}


if __name__ == "__main__":
    unittest.main()
