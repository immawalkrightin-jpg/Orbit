import io
from pathlib import Path

import numpy as np
import onnxruntime as ort
from fastapi import FastAPI, File, UploadFile
from PIL import Image

MODEL_PATH = Path(__file__).resolve().parent.parent / "models" / "part_recommender.onnx"
LABELS = ["chassis", "rack", "shelf", "console"]

app = FastAPI(title="Showcase inference")
session = ort.InferenceSession(str(MODEL_PATH)) if MODEL_PATH.exists() else None


def preprocess(raw: bytes) -> np.ndarray:
    image = Image.open(io.BytesIO(raw)).convert("RGB").resize((224, 224))
    array = np.asarray(image, dtype=np.float32) / 255.0
    return np.transpose(array, (2, 0, 1))[None, ...]


@app.get("/health")
def health():
    return {"status": "ok", "modelLoaded": session is not None}


@app.post("/recommend")
async def recommend(file: UploadFile = File(...)):
    if session is None:
        return {"error": "model not loaded"}
    batch = preprocess(await file.read())
    scores = session.run(None, {session.get_inputs()[0].name: batch})[0][0]
    best = int(np.argmax(scores))
    return {"label": LABELS[best % len(LABELS)], "score": float(scores[best])}
