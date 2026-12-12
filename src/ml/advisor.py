from __future__ import annotations

import math
from dataclasses import dataclass, field
from statistics import mean, median
from typing import Any, Callable

PredictFn = Callable[[list[dict[str, Any]]], list[float]]

WHATIF_BY_CATEGORY: dict[str, str] = {
    "gpu_graphics": "compress-3d",
    "ai_ml": "quantize-model",
    "media_bandwidth": "optimize-media",
}

DEFAULT_FACTOR_TEXT: dict[str, tuple[str, str]] = {
    "gpu_graphics": (
        "Compress 3D assets and textures",
        "Reduce mesh polygon counts, bake lighting and serve compressed textures so each GPU frame does less work.",
    ),
    "ai_ml": (
        "Quantize the inference model",
        "Quantize weights to INT8 or FP16 and batch requests to cut compute time and VRAM per inference.",
    ),
    "media_bandwidth": (
        "Optimize media delivery",
        "Transcode media to efficient codecs and cache static payloads close to the client to shrink bytes per request.",
    ),
}

DRIVER_ACTIONS: dict[str, str] = {
    "asset_pressure": "Per-request CPU, memory and delay inside the project is a leading latency driver; profile the project and trim heavy assets or per-request compute.",
    "target_rps": "Traffic demand strongly shapes latency; add caching or rate shaping for peak request rates.",
    "concurrency": "Request concurrency drives queueing delay; cap concurrent requests per node or add backpressure.",
    "has_gpu": "GPU presence changes latency materially; place accelerated workloads on GPU nodes.",
}

NON_GPU_VALUES = {"false", "0", "none", "no", "", "null"}


@dataclass
class _Context:
    question: str
    nodes: list[dict[str, Any]]
    online: list[dict[str, Any]]
    profile: dict[str, Any]
    runs: list[dict[str, Any]]
    manifest: dict[str, Any]
    names: dict[str, str]
    predictions: list[dict[str, Any]]
    gain_percent: float | None
    gain_summary: str
    gpu_gain: float | None
    project_opts: list[dict[str, Any]]
    infra_opts: list[dict[str, Any]]
    drivers: list[dict[str, Any]]
    routing: dict[str, float | None] = field(default_factory=dict)


def _num(value: Any, default: float = 0.0) -> float:
    if value is None:
        return default
    try:
        result = float(value)
    except (TypeError, ValueError):
        return default
    return result if math.isfinite(result) else default


def _first(source: dict[str, Any], *keys: str) -> Any:
    for key in keys:
        value = source.get(key)
        if value is not None and value != "":
            return value
    return None


def _fmt(value: float) -> str:
    return f"{value:.1f}"


def _clamp(value: float, low: float, high: float) -> float:
    return max(low, min(high, value))


def _node_id(node: dict[str, Any]) -> str:
    return str(_first(node, "nodeId", "node_id", "id", "displayName") or "unknown-node")


def _node_name(node: dict[str, Any]) -> str:
    return str(_first(node, "displayName", "nodeId", "node_id", "name") or "unknown-node")


def _node_status(node: dict[str, Any]) -> str:
    return str(node.get("status") or "Unknown")


def _is_online(node: dict[str, Any]) -> bool:
    return _node_status(node).strip().lower() == "online"


def _node_cpu(node: dict[str, Any]) -> float:
    return _clamp(_num(node.get("latestCpuPercent")), 0.0, 100.0)


def _node_ram_percent(node: dict[str, Any]) -> float:
    total = _num(node.get("totalRamMb"))
    used = _num(node.get("latestUsedRamMb"))
    if total <= 0:
        return 0.0
    return _clamp(used / total * 100.0, 0.0, 100.0)


def _node_rtt(node: dict[str, Any]) -> float:
    return max(0.0, _num(node.get("lastRttMs"), 5.0))


def _capability_is_gpu(key: Any, value: Any) -> bool:
    return "gpu" in str(key).lower() and str(value).strip().lower() not in NON_GPU_VALUES


def _node_has_gpu(node: dict[str, Any]) -> bool:
    if node.get("hasGpu") is True:
        return True
    capabilities = node.get("capabilities")
    if isinstance(capabilities, dict):
        return any(_capability_is_gpu(key, value) for key, value in capabilities.items())
    if isinstance(capabilities, str):
        return _capability_is_gpu(capabilities, "true")
    if isinstance(capabilities, (list, tuple, set)):
        for item in capabilities:
            if isinstance(item, dict):
                key = _first(item, "key", "name", "capability") or ""
                value = item.get("value", "true")
                if _capability_is_gpu(key, value):
                    return True
            elif _capability_is_gpu(item, "true"):
                return True
    return False


def _infer_asset_pressure(profile: dict[str, Any]) -> float:
    if not profile:
        return 25.0
    pressure = 15.0
    pressure += min(30.0, _num(profile.get("payloadKbPerRequest")) / 40.0)
    if profile.get("requiresGpu"):
        pressure += 20.0
    pressure += min(20.0, _num(profile.get("recommendedMinVramMb")) / 400.0)
    scaling = str(profile.get("scalingClass") or "").lower()
    if any(token in scaling for token in ("heavy", "compute", "gpu", "cpu")):
        pressure += 10.0
    impacts = [_factor_impact(item) for item in _extract_factors(profile)]
    impacts = [impact for impact in impacts if impact > 0]
    if impacts:
        pressure += min(15.0, mean(impacts) * 0.2)
    return _clamp(pressure, 5.0, 100.0)


def _factor_impact(item: dict[str, Any]) -> float:
    return _num(_first(item, "impactPercent", "impact_percent", "impact", "weight", "score", "percent"))


def _extract_factors(profile: dict[str, Any]) -> list[dict[str, Any]]:
    raw = profile.get("optimizationFactors")
    items: list[dict[str, Any]] = []
    if isinstance(raw, dict):
        for key, value in raw.items():
            if isinstance(value, dict):
                items.append({"category": key, **value})
            else:
                items.append({"category": key, "impact": value})
    elif isinstance(raw, (list, tuple)):
        items = [item for item in raw if isinstance(item, dict)]
    return items


def _candidate(
    node: dict[str, Any],
    pressure: float,
    target_rps: float,
    concurrency: float,
    strategy_code: float,
) -> dict[str, Any]:
    return {
        "node_id": _node_id(node),
        "node_cpu_percent": _node_cpu(node),
        "node_ram_utilization": _node_ram_percent(node),
        "node_rtt_ms": _node_rtt(node),
        "target_rps": target_rps,
        "concurrency": concurrency,
        "strategy_code": strategy_code,
        "has_gpu": 1.0 if _node_has_gpu(node) else 0.0,
        "asset_pressure": pressure,
    }


def _workload(runs: list[dict[str, Any]]) -> tuple[float, float]:
    rates = [_num(run.get("achievedRps")) for run in runs]
    rates = [rate for rate in rates if rate > 0]
    target_rps = median(rates) if rates else 30.0
    return _clamp(target_rps, 1.0, 1000.0), 4.0


def _predict(predict_fn: PredictFn | None, candidates: list[dict[str, Any]]) -> list[float] | None:
    if predict_fn is None or not candidates:
        return None
    try:
        values = [float(value) for value in predict_fn(candidates)]
    except Exception:
        return None
    if len(values) != len(candidates):
        return None
    return values


def _gain_percent(
    predict_fn: PredictFn | None,
    candidate: dict[str, Any] | None,
    overrides: dict[str, Any],
) -> float | None:
    if candidate is None:
        return None
    values = _predict(predict_fn, [candidate, {**candidate, **overrides}])
    if not values or values[0] <= 0:
        return None
    return max(0.0, (values[0] - values[1]) / values[0] * 100.0)


def _item(title: str, category: str, impact: float, action: str, whatif_key: str | None) -> dict[str, Any]:
    return {
        "title": title,
        "category": category,
        "impact_percent": round(float(impact), 1),
        "action": action,
        "whatif_key": whatif_key,
    }


def _champion_metrics(manifest: dict[str, Any]) -> dict[str, Any] | None:
    for model in manifest.get("models", []) or []:
        if isinstance(model, dict) and model.get("is_champion"):
            return model
    return None


def _top_drivers(manifest: dict[str, Any]) -> list[dict[str, Any]]:
    importances = [
        item for item in (manifest.get("feature_importances") or []) if isinstance(item, dict)
    ]
    importances.sort(key=lambda item: _num(item.get("importance_percent")), reverse=True)
    return [dict(item) for item in importances[:3]]


def _driver_share(manifest: dict[str, Any], feature: str) -> float | None:
    for item in manifest.get("feature_importances") or []:
        if isinstance(item, dict) and item.get("feature") == feature:
            return _num(item.get("importance_percent"))
    return None


def _project_optimizations(
    profile: dict[str, Any],
    manifest: dict[str, Any],
    nodes: list[dict[str, Any]],
    online: list[dict[str, Any]],
    gpu_gain: float | None,
) -> list[dict[str, Any]]:
    items: list[dict[str, Any]] = []

    if profile:
        for factor in _extract_factors(profile):
            category = str(_first(factor, "category", "type", "key", "id", "factor") or "general")
            normalized = category.strip().lower().replace("-", "_").replace(" ", "_")
            default_title, default_action = DEFAULT_FACTOR_TEXT.get(
                normalized, (normalized.replace("_", " ").title(), "Reduce the per-request cost of this factor and re-measure with a LOADOUT run.")
            )
            title = str(_first(factor, "title", "name", "label") or default_title)
            action = str(
                _first(factor, "recommendation", "action", "suggestion", "description", "detail")
                or default_action
            )
            items.append(
                _item(title, normalized, _factor_impact(factor), action, WHATIF_BY_CATEGORY.get(normalized))
            )

        if profile.get("requiresGpu") and nodes and not any(_node_has_gpu(node) for node in online):
            impact = gpu_gain if gpu_gain is not None else 30.0
            items.append(
                _item(
                    "Add a GPU-capable worker node",
                    "hardware",
                    impact,
                    "This project requires a GPU but no online node exposes one; join a CUDA-capable worker so GPU-bound requests stop falling back to CPU.",
                    "add-gpu-node",
                )
            )
    else:
        for driver in _top_drivers_by_category(manifest, {"project", "traffic", "hardware"}):
            feature = str(driver.get("feature"))
            label = str(driver.get("label") or feature)
            action = DRIVER_ACTIONS.get(
                feature, "This factor measurably moves latency in the trained model; test changes to it with a LOADOUT run."
            )
            items.append(_item(f"Reduce impact of {label}", str(driver.get("category")), _num(driver.get("importance_percent")), action, None))

    items.sort(key=lambda item: item["impact_percent"], reverse=True)
    return items[:5]


def _top_drivers_by_category(manifest: dict[str, Any], categories: set[str]) -> list[dict[str, Any]]:
    importances = [
        item
        for item in (manifest.get("feature_importances") or [])
        if isinstance(item, dict) and item.get("category") in categories
    ]
    importances.sort(key=lambda item: _num(item.get("importance_percent")), reverse=True)
    return importances[:3]


def _routing_stats(runs: list[dict[str, Any]]) -> dict[str, float | None]:
    buckets: dict[str, list[float]] = {"roundrobin": [], "leastconnections": [], "infrastructureaware": []}
    for run in runs:
        strategy = str(run.get("routingStrategy") or "").strip().lower()
        p95 = _num(run.get("p95LatencyMs"))
        if strategy in buckets and p95 > 0:
            buckets[strategy].append(p95)
    return {
        "rr": mean(buckets["roundrobin"]) if buckets["roundrobin"] else None,
        "lc": mean(buckets["leastconnections"]) if buckets["leastconnections"] else None,
        "ia": mean(buckets["infrastructureaware"]) if buckets["infrastructureaware"] else None,
    }


def _infra_optimizations(
    nodes: list[dict[str, Any]],
    online: list[dict[str, Any]],
    profile: dict[str, Any],
    runs: list[dict[str, Any]],
    candidates: list[dict[str, Any]],
    predictions: list[dict[str, Any]],
    names: dict[str, str],
    predict_fn: PredictFn | None,
    gain_percent: float | None,
    gpu_gain: float | None,
    routing: dict[str, float | None],
) -> list[dict[str, Any]]:
    items: list[dict[str, Any]] = []
    candidate_by_id = {candidate["node_id"]: candidate for candidate in candidates}
    total = len(nodes)

    for node in nodes:
        if _is_online(node):
            continue
        status = _node_status(node)
        share = 100.0 / total if total else 0.0
        items.append(
            _item(
                f"Restore {_node_name(node)} ({status})",
                "availability",
                share,
                "Check the worker agent heartbeat, restart the service and rejoin the node so routing regains its capacity.",
                None,
            )
        )

    for node in online:
        candidate = candidate_by_id.get(_node_id(node))
        cpu = _node_cpu(node)
        ram = _node_ram_percent(node)
        name = _node_name(node)
        if cpu >= 75.0:
            gain = _gain_percent(predict_fn, candidate, {"node_cpu_percent": 45.0})
            impact = gain if gain is not None else min(40.0, max(5.0, (cpu - 70.0) * 1.5))
            items.append(
                _item(
                    f"Relieve CPU saturation on {name} ({_fmt(cpu)}%)",
                    "capacity",
                    impact,
                    "Lower this node's routing weight or move its heaviest workloads to a cooler node; latency climbs steeply once CPU passes about 70%.",
                    None,
                )
            )
        if ram >= 85.0:
            gain = _gain_percent(predict_fn, candidate, {"node_ram_utilization": 60.0})
            impact = gain if gain is not None else min(30.0, max(4.0, (ram - 80.0) * 1.2))
            items.append(
                _item(
                    f"Relieve memory pressure on {name} ({_fmt(ram)}%)",
                    "capacity",
                    impact,
                    "Reduce per-request memory, lower concurrency on this node or rebalance workloads to avoid swapping and GC stalls.",
                    None,
                )
            )

    if profile.get("requiresGpu") and nodes:
        gpu_nodes = [node for node in online if _node_has_gpu(node)]
        if not gpu_nodes:
            items.append(
                _item(
                    "GPU-bound requests have no accelerated target",
                    "hardware",
                    gpu_gain if gpu_gain is not None else 30.0,
                    "Until a GPU worker is online, keep GPU-heavy LOADOUT runs off the cluster or treat their latency as a CPU-rendering worst case.",
                    None,
                )
            )
        elif len(gpu_nodes) == 1 and _node_cpu(gpu_nodes[0]) >= 60.0:
            only = gpu_nodes[0]
            items.append(
                _item(
                    f"The only GPU node {_node_name(only)} is at {_fmt(_node_cpu(only))}% CPU",
                    "hardware",
                    min(30.0, max(5.0, _node_cpu(only) - 50.0)),
                    "A single busy GPU node is a bottleneck for GPU-bound traffic; add a second GPU worker or shed non-GPU work from this node.",
                    None,
                )
            )

    round_robin = routing.get("rr")
    infra_aware = routing.get("ia")
    if round_robin is not None and infra_aware is not None and round_robin > 0:
        delta = (round_robin - infra_aware) / round_robin * 100.0
        if delta > 0:
            items.append(
                _item(
                    f"InfrastructureAware cuts P95 by {_fmt(delta)}% versus RoundRobin",
                    "routing",
                    delta,
                    "Make InfrastructureAware the default routing strategy and keep RoundRobin only as a baseline.",
                    None,
                )
            )
        else:
            items.append(
                _item(
                    "InfrastructureAware shows no P95 gain over RoundRobin",
                    "routing",
                    0.0,
                    "Verify node metrics are fresh before trusting InfrastructureAware, then rerun both strategies at the same RPS and concurrency.",
                    None,
                )
            )
    elif round_robin is not None and infra_aware is None:
        items.append(
            _item(
                "No InfrastructureAware run to compare against RoundRobin",
                "routing",
                5.0,
                "Run a LOADOUT test with InfrastructureAware at the same RPS and concurrency to quantify the routing gain.",
                None,
            )
        )

    if len(predictions) >= 2 and gain_percent is not None and gain_percent >= 5.0:
        fastest = predictions[0]
        items.append(
            _item(
                f"Place new workloads on {names.get(fastest['node_id'], fastest['node_id'])}",
                "placement",
                gain_percent,
                "Use Predictive placement so new deployments land on the node with the lowest predicted latency instead of the least loaded by count.",
                None,
            )
        )

    failing = [run for run in runs if _num(run.get("errorRatePercent")) >= 2.0]
    if failing:
        worst = max(failing, key=lambda run: _num(run.get("errorRatePercent")))
        rate = _num(worst.get("errorRatePercent"))
        items.append(
            _item(
                f"Investigate errors in run {worst.get('name') or 'unnamed'} ({_fmt(rate)}%)",
                "reliability",
                min(rate, 100.0),
                "Inspect worker logs and node health for the failing requests; errors inflate tail latency and waste capacity.",
                None,
            )
        )

    if not items:
        items.append(
            _item(
                "Cluster is within healthy limits",
                "health",
                0.0,
                "No infrastructure bottleneck is visible; focus on project-level optimizations.",
                None,
            )
        )

    items.sort(key=lambda item: item["impact_percent"], reverse=True)
    return items[:6]


def _gain_summary(
    predictions: list[dict[str, Any]],
    names: dict[str, str],
    manifest: dict[str, Any],
    predict_available: bool,
) -> tuple[str, float | None]:
    if not predict_available:
        return "No trained model was available, so no latency predictions were made.", None
    if not predictions:
        return "No online nodes were supplied, so no node-level latency predictions were made.", None

    champion = _champion_metrics(manifest)
    model_note = ""
    if champion:
        model_note = (
            f" (champion {champion.get('name')}, test RMSE {_fmt(_num(champion.get('rmse')))} ms,"
            f" R2 {_num(champion.get('r2')):.2f})"
        )

    fastest = predictions[0]
    fast_name = names.get(fastest["node_id"], fastest["node_id"])
    if len(predictions) == 1:
        return (
            f"Only {fast_name} is online; the model predicts {_fmt(fastest['predicted_latency_ms'])} ms for this workload{model_note}.",
            None,
        )

    slowest = predictions[-1]
    slow_name = names.get(slowest["node_id"], slowest["node_id"])
    slow_latency = slowest["predicted_latency_ms"]
    gain = (slow_latency - fastest["predicted_latency_ms"]) / slow_latency * 100.0 if slow_latency > 0 else 0.0
    return (
        f"Routing to {fast_name} ({_fmt(fastest['predicted_latency_ms'])} ms predicted) instead of {slow_name} "
        f"({_fmt(slow_latency)} ms predicted) would cut modelled latency by {_fmt(gain)}%{model_note}.",
        gain,
    )


def _detect_intent(question: str) -> str:
    text = question.lower()
    groups: list[tuple[str, tuple[str, ...]]] = [
        ("gpu", ("3d", "gpu", "graphic", "render", "texture", "mesh", "vram", "asset")),
        ("routing", ("routing", "strategy", "round robin", "roundrobin", "least connection", "infrastructureaware", "infrastructure-aware", "balanc")),
        ("runs", ("loadout", "benchmark", "load test", "last run", "recent run", "my runs", " runs")),
        ("latency", ("latency", "without adding", "no new server", "faster", "speed", "slow", "reduce", "bottleneck", "optimi")),
        ("health", ("health", "cluster", "status", "node", "offline", "degraded", "overview")),
    ]
    for intent, tokens in groups:
        if any(token in text for token in tokens):
            return intent
    return "general"


def _cluster_sentence(ctx: _Context) -> str:
    if not ctx.nodes:
        return "No cluster nodes were supplied, so the live-cluster view is empty."
    if not ctx.online:
        return f"None of the {len(ctx.nodes)} nodes is online right now."
    average_cpu = mean(_node_cpu(node) for node in ctx.online)
    hottest = max(ctx.online, key=_node_cpu)
    return (
        f"{len(ctx.online)} of {len(ctx.nodes)} nodes are online with average CPU at {_fmt(average_cpu)}%; "
        f"the hottest is {_node_name(hottest)} at {_fmt(_node_cpu(hottest))}% CPU and {_fmt(_node_ram_percent(hottest))}% RAM."
    )


def _driver_sentence(ctx: _Context) -> str:
    if not ctx.drivers:
        return ""
    parts = [f"{driver.get('label')} ({_fmt(_num(driver.get('importance_percent')))}%)" for driver in ctx.drivers]
    if len(parts) == 1:
        joined = parts[0]
    else:
        joined = ", ".join(parts[:-1]) + f" and {parts[-1]}"
    return f"The model's strongest latency drivers are {joined}."


def _top_project_sentence(ctx: _Context) -> str:
    if not ctx.project_opts:
        return ""
    top = ctx.project_opts[0]
    return f"Top project lever: {top['title']} (about {_fmt(top['impact_percent'])}% modelled impact). {top['action']}"


def _top_infra_sentence(ctx: _Context) -> str:
    if not ctx.infra_opts or ctx.infra_opts[0]["impact_percent"] <= 0:
        return ""
    top = ctx.infra_opts[0]
    return f"Top infrastructure lever: {top['title']} (about {_fmt(top['impact_percent'])}% impact). {top['action']}"


def _join(parts: list[str]) -> str:
    return " ".join(part for part in parts if part)


def _answer_gpu(ctx: _Context) -> str:
    parts: list[str] = []
    name = str(ctx.profile.get("projectName") or "The attached project")
    gpu_nodes = [node for node in ctx.online if _node_has_gpu(node)]
    if ctx.profile:
        if ctx.profile.get("requiresGpu"):
            if ctx.nodes and not gpu_nodes:
                parts.append(f"{name} needs a GPU but no online node has one, so rendering falls back to CPU and latency climbs sharply.")
            elif gpu_nodes:
                parts.append(f"{name} needs a GPU and {len(gpu_nodes)} online node(s) provide one.")
            else:
                parts.append(f"{name} needs a GPU, but no node information was supplied to confirm where it can run.")
        else:
            parts.append(f"{name} does not declare a GPU requirement, so GPU placement is a secondary lever.")
    else:
        parts.append("No project profile is attached, so the 3D and GPU view comes from the trained model alone.")

    graphics = next((item for item in ctx.project_opts if item["category"] == "gpu_graphics"), None)
    focus = graphics or (ctx.project_opts[0] if ctx.project_opts else None)
    if focus:
        parts.append(f"The largest factor is {focus['title']} at about {_fmt(focus['impact_percent'])}% modelled impact: {focus['action']}")

    share = _driver_share(ctx.manifest, "asset_pressure")
    if share is not None:
        parts.append(f"Asset and compute pressure accounts for {_fmt(share)}% of the model's latency signal.")
    if ctx.gpu_gain is not None:
        parts.append(f"The model predicts a GPU would cut latency on the fastest node by about {_fmt(ctx.gpu_gain)}%.")
    return _join(parts)


def _answer_routing(ctx: _Context) -> str:
    parts: list[str] = []
    round_robin = ctx.routing.get("rr")
    infra_aware = ctx.routing.get("ia")
    if round_robin is not None and infra_aware is not None and round_robin > 0:
        delta = (round_robin - infra_aware) / round_robin * 100.0
        direction = "lower" if delta > 0 else "higher"
        parts.append(
            f"Recent LOADOUT runs show InfrastructureAware at {_fmt(infra_aware)} ms P95 against {_fmt(round_robin)} ms for RoundRobin, {_fmt(abs(delta))}% {direction}."
        )
        if delta > 0:
            parts.append("Make InfrastructureAware the default and keep RoundRobin only as a baseline.")
        else:
            parts.append("InfrastructureAware is not paying off in these runs; check that node metrics are fresh before trusting it.")
    elif round_robin is not None:
        parts.append(f"Only RoundRobin runs exist (mean P95 {_fmt(round_robin)} ms); run InfrastructureAware at the same RPS and concurrency for a fair comparison.")
    elif infra_aware is not None:
        parts.append(f"Only InfrastructureAware runs exist (mean P95 {_fmt(infra_aware)} ms); run RoundRobin at the same RPS and concurrency to measure the gain.")
    else:
        parts.append("No recent LOADOUT runs with a known routing strategy were supplied, so there is no measured comparison yet.")

    share = _driver_share(ctx.manifest, "strategy_code")
    if share is not None:
        parts.append(f"In the trained model, routing strategy accounts for {_fmt(share)}% of the latency signal.")
    parts.append(ctx.gain_summary)
    return _join(parts)


def _answer_runs(ctx: _Context) -> str:
    valid = [run for run in ctx.runs if _num(run.get("p95LatencyMs")) > 0]
    if not valid:
        return "No recent LOADOUT runs with latency results were supplied, so there is nothing to analyse yet; run a LOADOUT test against the project and ask again."
    best = min(valid, key=lambda run: _num(run.get("p95LatencyMs")))
    worst = max(valid, key=lambda run: _num(run.get("p95LatencyMs")))
    parts = [
        f"{len(valid)} recent LOADOUT run(s) were analysed. Best P95 was {_fmt(_num(best.get('p95LatencyMs')))} ms ({best.get('name') or 'unnamed'}, {best.get('routingStrategy') or 'unknown strategy'}); worst was {_fmt(_num(worst.get('p95LatencyMs')))} ms ({worst.get('name') or 'unnamed'}, {worst.get('routingStrategy') or 'unknown strategy'})."
    ]
    errors = [run for run in valid if _num(run.get("errorRatePercent")) >= 2.0]
    if errors:
        top_error = max(errors, key=lambda run: _num(run.get("errorRatePercent")))
        parts.append(f"Run {top_error.get('name') or 'unnamed'} had a {_fmt(_num(top_error.get('errorRatePercent')))}% error rate, which inflates tail latency.")
    parts.append(_top_infra_sentence(ctx))
    parts.append(ctx.gain_summary)
    return _join(parts)


def _answer_latency(ctx: _Context) -> str:
    parts = ["You can cut latency without adding servers by fixing the largest modelled drivers first."]
    parts.append(_top_project_sentence(ctx))
    parts.append(_top_infra_sentence(ctx))
    parts.append(ctx.gain_summary)
    parts.append(_driver_sentence(ctx))
    return _join(parts)


def _answer_health(ctx: _Context) -> str:
    parts = [_cluster_sentence(ctx)]
    unhealthy = [node for node in ctx.nodes if not _is_online(node)]
    if unhealthy:
        listed = ", ".join(f"{_node_name(node)} ({_node_status(node)})" for node in unhealthy)
        parts.append(f"Not online: {listed}.")
    parts.append(_top_infra_sentence(ctx))
    parts.append(ctx.gain_summary)
    return _join(parts)


def _answer_general(ctx: _Context) -> str:
    parts = [_cluster_sentence(ctx), _top_project_sentence(ctx), _top_infra_sentence(ctx), ctx.gain_summary]
    if not ctx.nodes and not ctx.profile and not ctx.runs:
        parts.append("No cluster, project or run data was supplied, so this overview relies on the trained model alone.")
        parts.append(_driver_sentence(ctx))
    return _join(parts)


def _suggest_whatif(intent: str, project_opts: list[dict[str, Any]]) -> str | None:
    keys = [item["whatif_key"] for item in project_opts if item.get("whatif_key")]
    if not keys:
        return None
    if intent == "gpu":
        for preferred in ("compress-3d", "add-gpu-node"):
            if preferred in keys:
                return preferred
    return keys[0]


def build_advice(
    question: str,
    nodes: list[dict[str, Any]] | None = None,
    profile: dict[str, Any] | None = None,
    recent_runs: list[dict[str, Any]] | None = None,
    manifest: dict[str, Any] | None = None,
    predict_fn: PredictFn | None = None,
) -> dict[str, Any]:
    node_list = [node for node in (nodes or []) if isinstance(node, dict)]
    profile_data = profile if isinstance(profile, dict) else {}
    runs = [run for run in (recent_runs or []) if isinstance(run, dict)]
    manifest_data = manifest if isinstance(manifest, dict) else {}

    online = [node for node in node_list if _is_online(node)]
    names = {_node_id(node): _node_name(node) for node in node_list}
    pressure = _infer_asset_pressure(profile_data)
    target_rps, concurrency = _workload(runs)

    candidates = [_candidate(node, pressure, target_rps, concurrency, 2.0) for node in online]
    raw_predictions = _predict(predict_fn, candidates)
    predictions: list[dict[str, Any]] = []
    if raw_predictions:
        predictions = sorted(
            (
                {"node_id": candidate["node_id"], "predicted_latency_ms": round(value, 1)}
                for candidate, value in zip(candidates, raw_predictions)
            ),
            key=lambda item: item["predicted_latency_ms"],
        )

    gain_summary, gain_percent = _gain_summary(predictions, names, manifest_data, predict_fn is not None)

    gpu_gain: float | None = None
    if predictions and profile_data:
        best_id = predictions[0]["node_id"]
        best_candidate = next((c for c in candidates if c["node_id"] == best_id), None)
        if best_candidate is not None and best_candidate["has_gpu"] < 0.5:
            gpu_gain = _gain_percent(predict_fn, best_candidate, {"has_gpu": 1.0})

    routing = _routing_stats(runs)
    project_opts = _project_optimizations(profile_data, manifest_data, node_list, online, gpu_gain)
    infra_opts = _infra_optimizations(
        node_list,
        online,
        profile_data,
        runs,
        candidates,
        predictions,
        names,
        predict_fn,
        gain_percent,
        gpu_gain,
        routing,
    )

    context = _Context(
        question=question,
        nodes=node_list,
        online=online,
        profile=profile_data,
        runs=runs,
        manifest=manifest_data,
        names=names,
        predictions=predictions,
        gain_percent=gain_percent,
        gain_summary=gain_summary,
        gpu_gain=gpu_gain,
        project_opts=project_opts,
        infra_opts=infra_opts,
        drivers=_top_drivers(manifest_data),
        routing=routing,
    )

    intent = _detect_intent(question or "")
    handlers: dict[str, Callable[[_Context], str]] = {
        "gpu": _answer_gpu,
        "routing": _answer_routing,
        "runs": _answer_runs,
        "latency": _answer_latency,
        "health": _answer_health,
        "general": _answer_general,
    }
    answer = handlers[intent](context)

    return {
        "answer": answer,
        "predicted_gain_summary": gain_summary,
        "suggested_whatif": _suggest_whatif(intent, project_opts),
        "top_ml_drivers": context.drivers,
        "node_predictions": predictions,
        "project_optimizations": project_opts,
        "infra_optimizations": infra_opts,
    }
