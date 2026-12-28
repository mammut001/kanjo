"""Pure per-time-range aggregation for the family dashboard (no HTML).

Input is each member's merged summary (see ``aggregate.merge_member_reports``) plus
the per-device summaries; output is one plain dict per range that both the server
renderer and ``static/dashboard.js`` draw from. Daily data only reaches back
``DAY_WINDOW`` days, so day ranges are summed from ``summary.days`` and "all" uses
``all_time`` with a monthly trend.
"""

from __future__ import annotations

from datetime import date, datetime, timedelta, timezone
from typing import Any, Dict, List, Optional, Tuple
from zoneinfo import ZoneInfo

from .aggregate import TOKEN_KEYS, _as_float, _as_int

RANGE_ORDER = ("today", "this_week", "last_week", "7d", "30d", "since_reset", "cycle", "all")
RANGE_LABELS = {
    "today": "今天",
    "this_week": "本周",
    "last_week": "上周",
    "7d": "7 天",
    "30d": "30 天",
    "since_reset": "重置以来",
    "cycle": "周期",
    "all": "全部",
}
DEFAULT_RANGE = "this_week"
DAY_WINDOW = 62
OTHER_LABEL = "其他"
CHART_SERIES_LIMIT = 6

# Model / agent series in the trend chart; member colours come from the dashboard palette.
SERIES_PALETTE = ["#6366f1", "#14b8a6", "#e11d48", "#eab308", "#0ea5e9", "#a855f7"]
OTHER_COLOR = "#94a3b8"

PROVIDER_COLORS = {
    "anthropic": "#d97706",
    "google": "#3b82f6",
    "xai": "#8b5cf6",
    "openai": "#10b981",
    "deepseek": "#06b6d4",
    "minimax": "#ec4899",
    "qwen": "#6366f1",
    "moonshot": "#f59e0b",
    "kimi": "#f59e0b",
    "zhipu": "#2563eb",
    "glm": "#2563eb",
    "alibaba": "#ea580c",
    "bytedance": "#0284c7",
    "volcengine": "#0284c7",
    "mistral": "#f97316",
    "cohere": "#14b8a6",
    "meta": "#1d4ed8",
    "groq": "#dc2626",
    "perplexity": "#0d9488",
    "together": "#4f46e5",
    "openrouter": "#7c3aed",
    "github": "#1f883d",
    "cursor": "#334155",
    "trae": "#22cc00",
    "qoder": "#248bb2",
    "other": "#64748b",
}

# All 31 Kanjo agents synced with ui/Sources/KanjoCore/AgentColors.swift (light hex values).
AGENT_COLORS = {
    "claude": "#d97757",
    "codex": "#3e79d6",
    "antigravity": "#7a6ad8",
    "grok": "#0c7e86",
    "minimax": "#d63a8a",
    "qwen": "#082dff",
    "commandcode": "#2e1b9c",
    "opencode": "#b08a1e",
    "copilot": "#1f883d",
    "pi": "#c41e3a",
    "workbuddy": "#b662ca",
    "workbuddy_ai": "#005e52",
    "grok_bot": "#dc3c00",
    "qoderwork": "#823d44",
    "qodercli": "#6e7f15",
    "qodercli_cn": "#872b83",
    "zcode": "#3c5a31",
    "kimicode": "#985c26",
    "musecode": "#c77c80",
    "codebuddy": "#00a097",
    "qoder_ide": "#248bb2",
    "hermes": "#a2a600",
    "openclaw": "#a8005c",
    "devin": "#006694",
    "mimocode": "#c27c38",
    "prime_agent": "#8f32d0",
    "omp": "#005462",
    "deepseek_harness": "#0044a0",
    "qwenwork": "#00a06b",
    "trae": "#22cc00",
    "trae_cn": "#ff88cc",
}

AGENT_LABELS = {
    "claude": "Claude Code",
    "antigravity": "Antigravity",
    "codex": "Codex CLI",
    "grok": "Grok CLI",
    "qwen": "Qwen Code",
    "commandcode": "Command Code",
    "minimax": "MiniMax",
    "opencode": "OpenCode",
    "copilot": "Copilot CLI",
    "pi": "Pi",
    "workbuddy": "WorkBuddy",
    "workbuddy_ai": "WorkBuddy Intl.",
    "grok_bot": "Grok Bot",
    "qoderwork": "QoderWork",
    "qodercli": "Qoder CLI",
    "qodercli_cn": "Qoder CN",
    "zcode": "ZCode",
    "kimicode": "Kimi Code",
    "musecode": "Muse Code",
    "codebuddy": "CodeBuddy",
    "qoder_ide": "Qoder IDE",
    "hermes": "Hermes",
    "openclaw": "OpenClaw",
    "devin": "Devin",
    "mimocode": "MiMo Code",
    "prime_agent": "Prime Agent",
    "omp": "OMP",
    "deepseek_harness": "DeepSeek Harness",
    "qwenwork": "QwenWork",
    "trae": "Trae",
    "trae_cn": "Trae CN",
}


def provider_color(key: str, fallback_index: int = 0) -> str:
    """Brand color for a model provider, with palette fallback."""
    k = (key or "").strip().lower()
    if k in PROVIDER_COLORS:
        return PROVIDER_COLORS[k]
    return SERIES_PALETTE[fallback_index % len(SERIES_PALETTE)]


def agent_color(key: str, fallback_index: int = 0) -> str:
    """Brand color for a Kanjo agent, with palette fallback."""
    k = (key or "").strip().lower()
    if k in AGENT_COLORS:
        return AGENT_COLORS[k]
    return SERIES_PALETTE[fallback_index % len(SERIES_PALETTE)]


def agent_label(key: str) -> str:
    """Display label for a Kanjo agent, falling back to the raw key."""
    raw = (key or "").strip()
    if not raw:
        return ""
    return AGENT_LABELS.get(raw.lower(), raw)


def range_order(antigravity_enabled: bool = True) -> Tuple[str, ...]:
    """Return ordered range keys; omits 'since_reset' when Antigravity is disabled."""
    if antigravity_enabled:
        return RANGE_ORDER
    return tuple(k for k in RANGE_ORDER if k != "since_reset")


def parse_range_key(raw: Optional[str], allowed: Optional[Tuple[str, ...]] = None) -> str:
    """Valid range key from a query value; anything else falls back to the default."""
    valid = set(allowed) if allowed is not None else RANGE_LABELS
    if isinstance(raw, str) and raw in valid:
        return raw
    return DEFAULT_RANGE


def _parse_day(value: Any) -> Optional[date]:
    if not isinstance(value, str) or len(value) != 10:
        return None
    try:
        return date.fromisoformat(value)
    except ValueError:
        return None


def weekly_window_hours(value: Any) -> float:
    """Length of the weekly quota window; a week when the report has none or an impossible one."""
    hours = _as_float(value)
    return hours if 1.0 <= hours <= 24 * 62 else 168.0


def last_reset_start(
    resets_at: Optional[datetime],
    window_hours: Any,
    now: datetime,
) -> Optional[datetime]:
    """Start of the current quota week: resets_at - window, rolled forward past stale resets."""
    if resets_at is None:
        return None
    if resets_at.tzinfo is None:
        resets_at = resets_at.replace(tzinfo=timezone.utc)
    window = timedelta(hours=weekly_window_hours(window_hours))
    start = resets_at - window
    if start > now:
        # Report claims a reset more than a window away; step back to the one containing now.
        steps = int((start - now) / window) + 1
        start -= window * steps
    elif start + window <= now:
        steps = int((now - start) / window)
        start += window * steps
    return start


def range_bounds(
    key: str,
    today: date,
    cycle: Tuple[date, date, date],
    reset_day: Optional[date] = None,
    reset_window_days: int = 7,
) -> Optional[dict]:
    """Date bounds for a range, inclusive. None when the range cannot be computed.

    ``cycle`` is (prev_start, current_start, next_start) from compute_cycle_boundaries.
    ``compare_mode`` says how ``prev`` relates to the range:
    - "full": the whole previous period of the same length (7/30 days, last week);
    - "same_elapsed": ranges still in progress (this week, cycle, since reset) are
      compared with the same number of elapsed days at the start of the previous period;
    - "reference": today shows yesterday's full total only, without a percentage.
    "all" has no comparison.
    """
    week_start = today - timedelta(days=today.weekday())
    mode = "full"
    if key == "today":
        start = end = today
        prev = (today - timedelta(days=1), today - timedelta(days=1))
        label = "昨天全天"
        mode = "reference"
    elif key == "this_week":
        start, end = week_start, week_start + timedelta(days=6)
        prev_start = start - timedelta(days=7)
        prev = (prev_start, prev_start + (today - start))
        label = "较上周同期"
        mode = "same_elapsed"
    elif key == "last_week":
        start = week_start - timedelta(days=7)
        end = start + timedelta(days=6)
        prev = (start - timedelta(days=7), start - timedelta(days=1))
        label = "较前一周"
    elif key in ("7d", "30d"):
        n = 7 if key == "7d" else 30
        start, end = today - timedelta(days=n - 1), today
        prev = (start - timedelta(days=n), start - timedelta(days=1))
        label = f"较前 {n} 天"
    elif key == "since_reset":
        if reset_day is None or reset_day > today:
            return None
        start, end = reset_day, today
        prev_start = start - timedelta(days=max(1, reset_window_days))
        prev = (prev_start, min(prev_start + (today - start), start - timedelta(days=1)))
        label = "较上次重置同期"
        mode = "same_elapsed"
    elif key == "cycle":
        prev_start, cur_start, next_start = cycle
        start, end = cur_start, next_start - timedelta(days=1)
        # A shorter previous cycle (e.g. February) caps the matching span at its end.
        prev = (prev_start, min(prev_start + (today - cur_start), cur_start - timedelta(days=1)))
        label = "较上周期同期"
        mode = "same_elapsed"
    elif key == "all":
        return {"start": None, "end": None, "prev": None, "compare_label": None, "compare_mode": None,
                "bucket": "month"}
    else:
        return None
    return {"start": start, "end": end, "prev": prev, "compare_label": label, "compare_mode": mode,
            "bucket": "day"}


# The CLI lists at most this many models per agent and period; a full list may be cut short.
AGENT_MODELS_CAP = 8


def _add_usage(usage: Dict[str, dict], model: str, tokens: int, cost: float, known: bool) -> None:
    """Add to one agent's share of ``model``; ``known`` stays False once any part could not be told apart."""
    e = usage.setdefault(model, {"tokens": 0, "cost": 0.0, "known": True})
    e["tokens"] += tokens
    e["cost"] += cost
    e["known"] = e["known"] and known


class _Acc:
    """Running sum of Period dicts: tokens, cost, models, providers and agents."""

    def __init__(self) -> None:
        self.tokens = {k: 0 for k in TOKEN_KEYS}
        self.cost = 0.0
        self.models: Dict[str, dict] = {}
        self.providers: Dict[str, dict] = {}
        self.agents: Dict[str, dict] = {}

    def add(self, period: dict) -> None:
        tok = period.get("tokens")
        if isinstance(tok, dict):
            for k in TOKEN_KEYS:
                self.tokens[k] += _as_int(tok.get(k))
        self.cost += _as_float(period.get("cost_usd"))
        period_model_tokens: Dict[str, int] = {}
        period_model_costs: Dict[str, float] = {}
        for tm in period.get("top_models") or ():
            if not isinstance(tm, dict) or not isinstance(tm.get("model"), str) or not tm["model"]:
                continue
            mname = tm["model"]
            mtok = _as_int(tm.get("tokens_total"))
            e = self.models.setdefault(mname, {"tokens": 0, "cost": 0.0, "provider": ""})
            e["tokens"] += mtok
            e["cost"] += _as_float(tm.get("cost_usd"))
            if not e["provider"] and isinstance(tm.get("provider"), str):
                e["provider"] = tm["provider"]
            period_model_tokens[mname] = max(period_model_tokens.get(mname, 0), mtok)
            period_model_costs[mname] = max(period_model_costs.get(mname, 0.0), _as_float(tm.get("cost_usd")))
        for p in period.get("by_provider") or ():
            if not isinstance(p, dict) or not isinstance(p.get("provider"), str) or not p["provider"]:
                continue
            pkey = p["provider"]
            label = p.get("label") if isinstance(p.get("label"), str) and p.get("label") else pkey
            e = self.providers.setdefault(
                pkey,
                {"label": label, "tokens": 0, "cost": 0.0, "models": {}, "model_costs": {}},
            )
            e["tokens"] += _as_int((p.get("tokens") or {}).get("total") if isinstance(p.get("tokens"), dict) else 0)
            e["cost"] += _as_float(p.get("cost_usd"))
            for pm in p.get("models") or ():
                if not isinstance(pm, dict) or not isinstance(pm.get("model"), str) or not pm["model"]:
                    continue
                mname = pm["model"]
                mtok = _as_int(pm.get("tokens_total"))
                mcost = _as_float(pm.get("cost_usd"))
                e["models"][mname] = e["models"].get(mname, 0) + mtok
                e["model_costs"][mname] = e["model_costs"].get(mname, 0.0) + mcost
                period_model_tokens[mname] = max(period_model_tokens.get(mname, 0), mtok)
                period_model_costs[mname] = max(period_model_costs.get(mname, 0.0), mcost)
                if mname in self.models and not self.models[mname].get("provider"):
                    self.models[mname]["provider"] = pkey
        period_agents: List[Tuple[str, bool, int, float]] = []
        listed: Dict[str, List[str]] = {}
        for a in period.get("by_agent") or ():
            if not isinstance(a, dict) or not isinstance(a.get("agent"), str) or not a["agent"]:
                continue
            akey = a["agent"]
            label = a.get("label") if isinstance(a.get("label"), str) and a.get("label") else agent_label(akey)
            e = self.agents.setdefault(akey, {"label": label, "tokens": 0, "cost": 0.0, "models": {}, "usage": {}})
            atok = _as_int(a.get("tokens_total"))
            acost = _as_float(a.get("cost_usd"))
            e["tokens"] += atok
            e["cost"] += acost
            explicit_models = False
            if isinstance(a.get("models"), list):
                for mname in a["models"]:
                    if isinstance(mname, str) and mname:
                        explicit_models = True
                        e["models"][mname] = e["models"].get(mname, 0) + period_model_tokens.get(mname, 0)
                        if mname not in listed.setdefault(akey, []):
                            listed[akey].append(mname)
            period_agents.append((akey, explicit_models, atok, acost))
        active_period_agents = [item for item in period_agents if item[2] > 0 or item[3] > 0]
        if len(active_period_agents) == 1 and not active_period_agents[0][1] and period_model_tokens:
            sole_key = active_period_agents[0][0]
            sole_models = self.agents[sole_key]["models"]
            for mname, mtok in period_model_tokens.items():
                sole_models[mname] = sole_models.get(mname, 0) + mtok
            listed[sole_key] = list(period_model_tokens)
        # A report names each agent's models without amounts. The period's amount is that agent's
        # only when no other agent used, or may have used, the model.
        for akey, names in listed.items():
            others = [item[0] for item in active_period_agents if item[0] != akey]
            may_share = any(not 0 < len(listed.get(o, ())) < AGENT_MODELS_CAP for o in others)
            for mname in names:
                shared = may_share or any(mname in listed[o] for o in others)
                _add_usage(self.agents[akey]["usage"], mname, period_model_tokens.get(mname, 0),
                           period_model_costs.get(mname, 0.0), mname in period_model_tokens and not shared)

    def merge(self, other: "_Acc") -> None:
        for k in TOKEN_KEYS:
            self.tokens[k] += other.tokens[k]
        self.cost += other.cost
        for name, src in (("models", other.models), ("providers", other.providers), ("agents", other.agents)):
            dst = getattr(self, name)
            for key, e in src.items():
                if key not in dst:
                    d = {k: v for k, v in e.items() if k not in ("tokens", "cost", "models", "model_costs", "usage")}
                    d["tokens"] = 0
                    d["cost"] = 0.0
                    if name in ("providers", "agents"):
                        d["models"] = {}
                    if name == "agents":
                        d["usage"] = {}
                    if name == "providers":
                        d["model_costs"] = {}
                    dst[key] = d
                else:
                    d = dst[key]
                d["tokens"] += e["tokens"]
                d["cost"] += e["cost"]
                if name == "models" and not d.get("provider") and e.get("provider"):
                    d["provider"] = e["provider"]
                if name in ("providers", "agents") and e.get("models"):
                    dm = d.setdefault("models", {})
                    for mname, mtok in e["models"].items():
                        dm[mname] = dm.get(mname, 0) + mtok
                if name == "agents":
                    for mname, u in e["usage"].items():
                        _add_usage(d["usage"], mname, u["tokens"], u["cost"], u["known"])
                if name == "providers" and e.get("model_costs"):
                    dc = d.setdefault("model_costs", {})
                    for mname, mcost in e["model_costs"].items():
                        dc[mname] = dc.get(mname, 0.0) + mcost


def _sorted_items(entries: Dict[str, dict]) -> List[Tuple[str, dict]]:
    return sorted(entries.items(), key=lambda kv: (-kv[1]["tokens"], -kv[1]["cost"], kv[0]))


def _model_provider_color(provider: str) -> str:
    """Brand color for a model's provider, or OTHER_COLOR for empty/'其他'."""
    prov = (provider or "").strip()
    if not prov or prov == OTHER_LABEL:
        return OTHER_COLOR
    return provider_color(prov)


def model_rows(acc: _Acc, users: Optional[Dict[str, int]] = None) -> List[dict]:
    """Model ranking with an "其他" row so the token sum always equals the total."""
    total = acc.tokens["total"]
    rows = []
    listed_tokens = 0
    listed_cost = 0.0
    for name, e in _sorted_items(acc.models):
        if e["tokens"] <= 0 and e["cost"] <= 0:
            continue
        listed_tokens += e["tokens"]
        listed_cost += e["cost"]
        prov = e.get("provider") or ""
        row = {
            "model": name,
            "provider": prov,
            "provider_color": _model_provider_color(prov),
            "tokens": e["tokens"],
            "cost": round(e["cost"], 2),
            "share": (e["tokens"] / total * 100.0) if total > 0 else 0.0,
        }
        if users is not None:
            row["users"] = users.get(name, 0)
        rows.append(row)
    rest = total - listed_tokens
    if rest > 0:
        row = {
            "model": OTHER_LABEL,
            "provider": "",
            "provider_color": OTHER_COLOR,
            "tokens": rest,
            "cost": round(max(0.0, acc.cost - listed_cost), 2),
            "share": rest / total * 100.0,
            "other": True,
        }
        if users is not None:
            row["users"] = None
        rows.append(row)
    return rows


def _member_provider_models(acc: _Acc, pkey: str, pe: dict) -> List[dict]:
    """Member's models for a single provider, sorted by tokens desc."""
    model_stats: Dict[str, Tuple[int, float]] = {}
    pm_costs = pe.get("model_costs") or {}
    for mname, mtok in (pe.get("models") or {}).items():
        model_stats[mname] = (mtok, pm_costs.get(mname, 0.0))
    pkey_lower = pkey.lower()
    for mname, me in acc.models.items():
        if (me.get("provider") or "").lower() != pkey_lower:
            continue
        if me["tokens"] <= 0 and me["cost"] <= 0:
            continue
        if mname in model_stats:
            prev_tok, prev_cost = model_stats[mname]
            model_stats[mname] = (max(prev_tok, me["tokens"]), max(prev_cost, me["cost"]))
        else:
            model_stats[mname] = (me["tokens"], me["cost"])

    total = pe["tokens"]
    pcolor = _model_provider_color(pkey)
    ranked = sorted(
        ((mname, tok, cost) for mname, (tok, cost) in model_stats.items() if tok > 0 or cost > 0),
        key=lambda item: (-item[1], -item[2], item[0]),
    )
    return [
        {
            "model": mname,
            "provider": pkey,
            "provider_color": pcolor,
            "tokens": tok,
            "cost": round(cost, 2),
            "share": (tok / total * 100.0) if total > 0 else 0.0,
        }
        for mname, tok, cost in ranked
    ]


def _member_by_provider(
    acc: _Acc,
    series_map: Dict[str, _Acc],
    buckets: List[str],
) -> Dict[str, dict]:
    out: Dict[str, dict] = {}
    for pkey, pe in _sorted_items(acc.providers):
        if pe["tokens"] <= 0 and pe["cost"] <= 0:
            continue
        out[pkey] = {
            "tokens": pe["tokens"],
            "cost": round(pe["cost"], 2),
            "models": _member_provider_models(acc, pkey, pe),
            "series": [
                series_map[b].providers[pkey]["tokens"]
                if b in series_map and pkey in series_map[b].providers
                else 0
                for b in buckets
            ],
        }
    return out


def _member_agent_models(acc: _Acc, ae: dict, sole_agent: bool) -> List[str]:
    """Member's model names for an agent (explicit or sole-agent inferred), sorted by tokens desc."""
    amap: Dict[str, int] = dict(ae.get("models") or {})
    if sole_agent:
        for mname, me in acc.models.items():
            if me["tokens"] > 0 or me["cost"] > 0:
                amap[mname] = max(amap.get(mname, 0), me["tokens"])
    return [
        m
        for m, _ in sorted(
            amap.items(),
            key=lambda kv: (-max(kv[1], acc.models.get(kv[0], {}).get("tokens", 0)), kv[0]),
        )
    ]


def _agent_model_usage(ae: dict, names: List[str], users: Optional[Dict[str, int]] = None) -> List[dict]:
    """One agent's own tokens and cost per model; None where the reports cannot tell agents apart."""
    rows = []
    for name in names:
        u = ae["usage"].get(name)
        known = u is not None and u["known"]
        row = {"model": name, "tokens": u["tokens"] if known else None,
               "cost": round(u["cost"], 2) if known else None}
        if users is not None:
            row["users"] = users.get(name, 0)
        rows.append(row)
    rows.sort(key=lambda r: (r["tokens"] is None, -(r["tokens"] or 0)))
    return rows


def _member_by_agent(
    acc: _Acc,
    series_map: Dict[str, _Acc],
    buckets: List[str],
) -> Dict[str, dict]:
    active_keys = [akey for akey, ae in acc.agents.items() if ae["tokens"] > 0 or ae["cost"] > 0]
    sole = len(active_keys) == 1
    out: Dict[str, dict] = {}
    for akey, ae in _sorted_items(acc.agents):
        if ae["tokens"] <= 0 and ae["cost"] <= 0:
            continue
        names = _member_agent_models(acc, ae, sole_agent=sole)
        out[akey] = {
            "tokens": ae["tokens"],
            "cost": round(ae["cost"], 2),
            "models": names,
            "model_usage": _agent_model_usage(ae, names),
            "series": [
                series_map[b].agents[akey]["tokens"]
                if b in series_map and akey in series_map[b].agents
                else 0
                for b in buckets
            ],
        }
    return out


def _build_member_rows(entries: List[dict], row_total_tokens: int) -> List[dict]:
    ordered = sorted(entries, key=lambda item: (-item["tokens"], -item["_raw_cost"], item["name"]))
    return [
        {
            "id": item["id"],
            "name": item["name"],
            "color": item["color"],
            "tokens": item["tokens"],
            "cost": item["cost"],
            "share": round(item["tokens"] / row_total_tokens * 100.0, 1) if row_total_tokens > 0 else 0.0,
            "models": item["models"],
        }
        for item in ordered
    ]


def _provider_rows(
    entries: Dict[str, dict],
    family_models: Dict[str, dict],
    provider_members: Dict[str, List[dict]],
    total: int,
) -> List[dict]:
    rows = []
    for idx, (key, e) in enumerate(_sorted_items(entries)):
        if e["tokens"] <= 0 and e["cost"] <= 0:
            continue
        pmap: Dict[str, int] = dict(e.get("models") or {})
        key_lower = key.lower()
        for mname, me in family_models.items():
            if (me.get("provider") or "").lower() == key_lower and (me["tokens"] > 0 or me["cost"] > 0):
                pmap[mname] = max(pmap.get(mname, 0), me["tokens"])
        sorted_models = [m for m, _ in sorted(pmap.items(), key=lambda kv: (-kv[1], kv[0]))]
        m_rows = _build_member_rows(provider_members.get(key, []), e["tokens"])
        member_names = [mr["name"] for mr in m_rows]
        rows.append(
            {
                "key": key,
                "label": e["label"],
                "tokens": e["tokens"],
                "cost": round(e["cost"], 2),
                "share": (e["tokens"] / total * 100.0) if total > 0 else 0.0,
                "color": provider_color(key, idx),
                "models": sorted_models,
                "models_total": len(sorted_models),
                "members": member_names,
                "users": len(member_names),
                "member_rows": m_rows,
            }
        )
    return rows


def _agent_rows(
    entries: Dict[str, dict],
    family_models: Dict[str, dict],
    agent_members: Dict[str, List[dict]],
    total: int,
) -> List[dict]:
    rows = []
    for idx, (key, e) in enumerate(_sorted_items(entries)):
        if e["tokens"] <= 0 and e["cost"] <= 0:
            continue
        amap: Dict[str, int] = dict(e.get("models") or {})
        sorted_models = [
            m
            for m, _ in sorted(
                amap.items(),
                key=lambda kv: (-max(kv[1], family_models.get(kv[0], {}).get("tokens", 0)), kv[0]),
            )
        ]
        m_rows = _build_member_rows(agent_members.get(key, []), e["tokens"])
        member_names = [mr["name"] for mr in m_rows]
        users: Dict[str, int] = {}
        for am in agent_members.get(key, []):
            for name in am["_all_models"]:
                users[name] = users.get(name, 0) + 1
        rows.append(
            {
                "key": key,
                "label": e["label"],
                "tokens": e["tokens"],
                "cost": round(e["cost"], 2),
                "share": (e["tokens"] / total * 100.0) if total > 0 else 0.0,
                "color": agent_color(key, idx),
                "models": sorted_models,
                "model_usage": _agent_model_usage(e, sorted_models, users),
                "models_total": len(sorted_models),
                "members": member_names,
                "users": len(member_names),
                "member_rows": m_rows,
            }
        )
    return rows


def _valid_days(summary: Optional[dict], tracking_start: Optional[date]) -> Dict[date, dict]:
    out: Dict[date, dict] = {}
    if not isinstance(summary, dict):
        return out
    for p in summary.get("days") or ():
        if not isinstance(p, dict):
            continue
        d = _parse_day(p.get("period"))
        if d is None or (tracking_start is not None and d < tracking_start):
            continue
        out[d] = p
    return out


def _valid_months(summary: Optional[dict]) -> Dict[str, dict]:
    out: Dict[str, dict] = {}
    if not isinstance(summary, dict):
        return out
    for p in summary.get("months") or ():
        if not isinstance(p, dict):
            continue
        key = p.get("period")
        if isinstance(key, str) and len(key) == 7 and _parse_day(key + "-01") is not None:
            out[key] = p
    return out


def _all_time_periods(
    summary: Optional[dict],
    tracking_start: Optional[date],
    window_start: date,
) -> Tuple[List[Tuple[str, dict]], Optional[dict]]:
    """(bucketed periods for the monthly trend, period for the totals or None to sum buckets)."""
    months = _valid_months(summary)
    if tracking_start is None:
        all_time = summary.get("all_time") if isinstance(summary, dict) else None
        return sorted(months.items()), all_time if isinstance(all_time, dict) else None
    ts_month = tracking_start.isoformat()[:7]
    periods = [(k, p) for k, p in sorted(months.items()) if k > ts_month]
    if tracking_start >= window_start:
        # The daily window reaches back to tracking_start: count that month exactly.
        days = _valid_days(summary, tracking_start)
        first = [(d.isoformat()[:7], p) for d, p in sorted(days.items()) if d.isoformat()[:7] == ts_month]
        periods = first + periods
    elif ts_month in months:
        periods = [(ts_month, months[ts_month])] + periods
    return periods, None


def _sum_days(days: Dict[date, dict], start: date, end: date) -> _Acc:
    acc = _Acc()
    for d, p in days.items():
        if start <= d <= end:
            acc.add(p)
    return acc


def _change_pct(cur: int, prev: Optional[int]) -> Optional[float]:
    if prev is None or prev <= 0:
        return None
    return (cur - prev) / prev * 100.0


def _series_block(
    keys: List[str],
    per_bucket: Dict[str, Dict[str, int]],
    bucket_totals: List[int],
    labels: Dict[str, str],
    color_fn=None,
) -> List[dict]:
    """Top series by total plus an "其他" series holding each bucket's remainder."""
    totals: Dict[str, int] = {}
    for vals in per_bucket.values():
        for k, v in vals.items():
            totals[k] = totals.get(k, 0) + v
    ranked = [k for k, v in sorted(totals.items(), key=lambda kv: (-kv[1], kv[0])) if v > 0]
    top = ranked[:CHART_SERIES_LIMIT]
    series = []
    for i, k in enumerate(top):
        series.append({
            "key": k,
            "label": labels.get(k, k),
            "color": color_fn(k, i) if color_fn else SERIES_PALETTE[i % len(SERIES_PALETTE)],
            "values": [per_bucket.get(b, {}).get(k, 0) for b in keys],
        })
    rest = []
    for idx, b in enumerate(keys):
        listed = sum(per_bucket.get(b, {}).get(k, 0) for k in top)
        rest.append(max(0, bucket_totals[idx] - listed))
    if any(rest):
        series.append({"key": "__other__", "label": OTHER_LABEL, "color": OTHER_COLOR, "values": rest})
    return series


def build_ranges(
    members: List[dict],
    today: date,
    now: datetime,
    cycle: Tuple[date, date, date],
    tracking_start: Optional[date] = None,
    pool: Optional[dict] = None,
    tz: Optional[ZoneInfo] = None,
    antigravity_enabled: bool = True,
) -> dict:
    """Aggregate every range for the dashboard.

    ``members`` items: {"id", "name", "color", "summary": merged summary or None,
    "devices": [summary or None, ...]} (devices in display order).
    ``pool`` (optional): {"reset_start": aware datetime, "window_hours": float,
    "weekly_pct": float or None} for the Google AI Ultra pool.
    Returns {"ranges": {key: range dict or None}, "heatmap": {...}}.
    """
    effective_pool = pool if antigravity_enabled else None
    window_start = today - timedelta(days=DAY_WINDOW - 1)
    reset_day = None
    reset_window_days = 7
    if effective_pool and effective_pool.get("reset_start") is not None:
        rs = effective_pool["reset_start"]
        reset_day = (rs.astimezone(tz) if tz is not None else rs).date()
        reset_window_days = max(1, int(round((_as_float(effective_pool.get("window_hours")) or 168.0) / 24.0)))

    member_days = [_valid_days(m.get("summary"), tracking_start) for m in members]
    device_days = [[_valid_days(s, tracking_start) for s in (m.get("devices") or [])] for m in members]

    ranges: Dict[str, Optional[dict]] = {}
    for key in range_order(antigravity_enabled):
        bounds = range_bounds(key, today, cycle, reset_day, reset_window_days)
        if bounds is None:
            ranges[key] = None
            continue
        if bounds["bucket"] == "day":
            ranges[key] = _build_day_range(
                key, bounds, members, member_days, device_days, today, window_start, tracking_start, effective_pool, now)
        else:
            ranges[key] = _build_all_range(members, today, window_start, tracking_start)

    heat_days = []
    for i in range(DAY_WINDOW):
        d = window_start + timedelta(days=i)
        tok = 0
        cost = 0.0
        for days in member_days:
            p = days.get(d)
            if p is not None:
                tok += _as_int((p.get("tokens") or {}).get("total") if isinstance(p.get("tokens"), dict) else 0)
                cost += _as_float(p.get("cost_usd"))
        heat_days.append({"date": d.isoformat(), "tokens": tok, "cost": round(cost, 2)})
    heatmap = {"days": heat_days, "max": max((h["tokens"] for h in heat_days), default=0)}
    return {"ranges": ranges, "heatmap": heatmap}


def _finish_range(
    key: str,
    bucket: str,
    buckets: List[str],
    member_accs: List[_Acc],
    member_series: List[Dict[str, _Acc]],
    device_accs: List[List[_Acc]],
    prev_tokens: Optional[List[int]],
    prev_costs: Optional[List[float]],
    members: List[dict],
    elapsed_days: int,
    meta: dict,
) -> dict:
    family = _Acc()
    model_users: Dict[str, int] = {}
    for i, acc in enumerate(member_accs):
        active = [ae for ae in acc.agents.values() if ae["tokens"] > 0 or ae["cost"] > 0]
        if len(active) == 1:  # one agent all along: every model amount is that agent's
            active[0]["usage"] = {name: {"tokens": e["tokens"], "cost": e["cost"], "known": True}
                                  for name, e in acc.models.items() if e["tokens"] > 0 or e["cost"] > 0}
        family.merge(acc)
        for name, e in acc.models.items():
            if e["tokens"] > 0:
                model_users[name] = model_users.get(name, 0) + 1
        active_member_agents = [
            akey for akey, ae in acc.agents.items() if ae["tokens"] > 0 or ae["cost"] > 0
        ]
        if len(active_member_agents) == 1:
            sole_agent = active_member_agents[0]
            sole_models = family.agents[sole_agent].setdefault("models", {})
            for mname, me in acc.models.items():
                if me["tokens"] > 0 or me["cost"] > 0:
                    sole_models[mname] = max(sole_models.get(mname, 0), me["tokens"])
    total_tokens = family.tokens["total"]
    reference = meta.get("compare_mode") == "reference"

    member_rows = []
    provider_members: Dict[str, List[dict]] = {}
    agent_members: Dict[str, List[dict]] = {}
    for i, m in enumerate(members):
        acc = member_accs[i]
        tok = acc.tokens["total"]
        m_color = m.get("color") or SERIES_PALETTE[i % len(SERIES_PALETTE)]
        models = model_rows(acc)
        top_model = next((r["model"] for r in models if not r.get("other")), None)
        by_prov = _member_by_provider(acc, member_series[i], buckets)
        by_ag = _member_by_agent(acc, member_series[i], buckets)
        for pkey, bp in by_prov.items():
            provider_members.setdefault(pkey, []).append({
                "id": m["id"],
                "name": m["name"],
                "color": m_color,
                "tokens": bp["tokens"],
                "cost": bp["cost"],
                "_raw_cost": acc.providers[pkey]["cost"],
                "models": [item["model"] for item in bp["models"][:6]],
            })
        for akey, ba in by_ag.items():
            agent_members.setdefault(akey, []).append({
                "id": m["id"],
                "name": m["name"],
                "color": m_color,
                "tokens": ba["tokens"],
                "cost": ba["cost"],
                "_raw_cost": acc.agents[akey]["cost"],
                "models": list(ba["models"][:6]),
                "_all_models": ba["models"],
            })
        # "reference" (today vs all of yesterday) is not a like-for-like comparison: no row %.
        prev = prev_tokens[i] if prev_tokens is not None and not reference else None
        member_rows.append({
            "id": m["id"],
            "tokens": tok,
            "cost": round(acc.cost, 2),
            "share": (tok / total_tokens * 100.0) if total_tokens > 0 else 0.0,
            "prev_tokens": prev,
            "change_pct": _change_pct(tok, prev),
            "top_model": top_model,
            "models": models,
            "by_provider": by_prov,
            "by_agent": by_ag,
            "devices": [{"tokens": d.tokens["total"], "cost": round(d.cost, 2)} for d in device_accs[i]],
            "series": [member_series[i][b].tokens["total"] if b in member_series[i] else 0 for b in buckets],
        })
    member_rows.sort(key=lambda r: (-r["tokens"], -r["cost"], r["id"]))

    bucket_totals = []
    by_member: Dict[str, Dict[str, int]] = {}
    by_model: Dict[str, Dict[str, int]] = {}
    by_agent: Dict[str, Dict[str, int]] = {}
    agent_labels: Dict[str, str] = {}
    for b in buckets:
        t = 0
        bm: Dict[str, int] = {}
        bmod: Dict[str, int] = {}
        bag: Dict[str, int] = {}
        for i, m in enumerate(members):
            acc = member_series[i].get(b)
            if acc is None:
                continue
            t += acc.tokens["total"]
            bm[str(m["id"])] = acc.tokens["total"]
            for name, e in acc.models.items():
                bmod[name] = bmod.get(name, 0) + e["tokens"]
            for name, e in acc.agents.items():
                bag[name] = bag.get(name, 0) + e["tokens"]
                agent_labels.setdefault(name, e["label"])
        bucket_totals.append(t)
        by_member[b] = bm
        by_model[b] = bmod
        by_agent[b] = bag

    person_series = [
        {
            "key": str(m["id"]),
            "label": m["name"],
            "color": m.get("color") or SERIES_PALETTE[i % len(SERIES_PALETTE)],
            "values": [by_member[b].get(str(m["id"]), 0) for b in buckets],
        }
        for i, m in enumerate(members)
    ]
    chart = {
        "buckets": buckets,
        "totals": bucket_totals,
        "person": [s for s in person_series if any(s["values"])],
        "model": _series_block(buckets, by_model, bucket_totals, {}),
        "agent": _series_block(buckets, by_agent, bucket_totals, agent_labels, color_fn=agent_color),
    }

    prev_total = sum(prev_tokens) if prev_tokens is not None else None
    peak = None
    for b, t in zip(buckets, bucket_totals):
        if t > 0 and (peak is None or t > peak["tokens"]):
            peak = {"key": b, "tokens": t}
    active = sum(1 for r in member_rows if r["tokens"] > 0)

    models = model_rows(family, model_users)
    meta = dict(meta, elapsed_days=elapsed_days)
    insights = _insights(key, bucket, family, models, member_rows, members, peak, meta)
    return {
        "key": key,
        "label": RANGE_LABELS[key],
        "bucket": bucket,
        "start": meta.get("start"),
        "end": meta.get("end"),
        "note": meta.get("note"),
        "compare_label": meta.get("compare_label") if prev_tokens is not None else None,
        "compare_mode": meta.get("compare_mode") if prev_tokens is not None else None,
        "elapsed_days": elapsed_days,
        "total": {
            "tokens": family.tokens,
            "cost": round(family.cost, 2),
            "prev_tokens": prev_total,
            "prev_cost": round(sum(prev_costs), 2) if prev_costs is not None else None,
            "change_pct": None if reference else _change_pct(total_tokens, prev_total),
        },
        "active_members": active,
        "member_count": len(members),
        "daily_avg": int(round(total_tokens / elapsed_days)) if elapsed_days > 0 else 0,
        "peak": peak,
        "members": member_rows,
        "chart": chart,
        "models": models,
        "providers": _provider_rows(family.providers, family.models, provider_members, total_tokens),
        "agents": _agent_rows(family.agents, family.models, agent_members, total_tokens),
        "insights": insights,
    }


def _build_day_range(
    key: str,
    bounds: dict,
    members: List[dict],
    member_days: List[Dict[date, dict]],
    device_days: List[List[Dict[date, dict]]],
    today: date,
    window_start: date,
    tracking_start: Optional[date],
    pool: Optional[dict],
    now: datetime,
) -> dict:
    start: date = bounds["start"]
    end: date = bounds["end"]
    buckets = []
    d = start
    while d <= end:
        buckets.append(d.isoformat())
        d += timedelta(days=1)

    member_accs = []
    member_series = []
    for days in member_days:
        acc = _Acc()
        series: Dict[str, _Acc] = {}
        for day, p in days.items():
            if start <= day <= end:
                acc.add(p)
                series.setdefault(day.isoformat(), _Acc()).add(p)
        member_accs.append(acc)
        member_series.append(series)
    device_accs = [[_sum_days(dd, start, end) for dd in devs] for devs in device_days]

    prev_tokens = prev_costs = None
    prev_start, prev_end = bounds["prev"]
    if prev_start >= window_start and (tracking_start is None or prev_start >= tracking_start):
        prev_accs = [_sum_days(days, prev_start, prev_end) for days in member_days]
        prev_tokens = [a.tokens["total"] for a in prev_accs]
        prev_costs = [a.cost for a in prev_accs]

    effective_start = max(start, tracking_start) if tracking_start is not None else start
    elapsed = (min(end, today) - effective_start).days + 1
    note = "按天近似：重置当天整天计入" if key == "since_reset" else None
    meta = {
        "start": start.isoformat(),
        "end": end.isoformat(),
        "note": note,
        "compare_label": bounds["compare_label"],
        "compare_mode": bounds["compare_mode"],
        "pool": pool,
        "now": now,
    }
    return _finish_range(key, "day", buckets, member_accs, member_series, device_accs,
                         prev_tokens, prev_costs, members, max(1, elapsed), meta)


def _build_all_range(
    members: List[dict],
    today: date,
    window_start: date,
    tracking_start: Optional[date],
) -> dict:
    member_accs = []
    member_series = []
    device_accs = []
    bucket_set = set()
    first_days: List[date] = []
    # Reports carry about two months of days. Once the start day has left that window, its month
    # only exists as a whole: say so, and average over the days that are really counted.
    whole_month = tracking_start is not None and tracking_start < window_start and tracking_start.day > 1
    counted_from = tracking_start.replace(day=1) if whole_month else tracking_start
    for m in members:
        periods, totals_period = _all_time_periods(m.get("summary"), tracking_start, window_start)
        series: Dict[str, _Acc] = {}
        summed = _Acc()
        for k, p in periods:
            series.setdefault(k, _Acc()).add(p)
            summed.add(p)
            bucket_set.add(k)
        if totals_period is not None:
            acc = _Acc()
            acc.add(totals_period)
            fd = _parse_day(totals_period.get("first_day"))
            if fd is not None and acc.tokens["total"] > 0:
                first_days.append(fd)
        else:
            acc = summed
            for k, p in periods:
                fd = _parse_day(p.get("first_day")) or _parse_day(p.get("period")) or _parse_day(k + "-01")
                if fd is not None:
                    first_days.append(max(fd, counted_from) if counted_from else fd)
        member_accs.append(acc)
        member_series.append(series)
        devs = []
        for s in m.get("devices") or []:
            dp, dt = _all_time_periods(s, tracking_start, window_start)
            dacc = _Acc()
            if dt is not None:
                dacc.add(dt)
            else:
                for _, p in dp:
                    dacc.add(p)
            devs.append(dacc)
        device_accs.append(devs)

    buckets = sorted(bucket_set)
    first = min(first_days) if first_days else today
    elapsed = max(1, (today - first).days + 1)
    note = f"自统计起始日 {tracking_start.isoformat()} 起" if tracking_start else None
    if whole_month and tracking_start.isoformat()[:7] in bucket_set:
        note += f"（{tracking_start.year} 年 {tracking_start.month} 月只有整月数据，按整月计入）"
    meta = {"start": first.isoformat() if first_days else None, "end": None, "note": note,
            "compare_label": None}
    return _finish_range("all", "month", buckets, member_accs, member_series, device_accs,
                         None, None, members, elapsed, meta)


def _insights(
    key: str,
    bucket: str,
    family: _Acc,
    models: List[dict],
    member_rows: List[dict],
    members: List[dict],
    peak: Optional[dict],
    meta: dict,
) -> List[dict]:
    """Insight cards; each appears only when its inputs exist."""
    out: List[dict] = []
    t = family.tokens
    denom = t["input"] + t["cache_read"]
    if denom > 0 and t["cache_read"] > 0:
        out.append({"key": "cache", "label": "缓存命中率", "value": f"{t['cache_read'] / denom * 100:.1f}%",
                    "detail": "缓存读取 ÷（输入 + 缓存读取）"})
    if t["total"] > 0 and t["output"] > 0:
        out.append({"key": "output", "label": "输出占比", "value": f"{t['output'] / t['total'] * 100:.1f}%",
                    "detail": "输出 token ÷ 总 token"})
    priced = [r for r in models if not r.get("other") and r["cost"] > 0]
    if priced:
        top = max(priced, key=lambda r: (r["cost"], r["tokens"]))
        out.append({"key": "priciest", "label": "最贵的模型", "value": top["model"],
                    "detail": f"${top['cost']:,.2f}", "cost": top["cost"]})
    if peak is not None and meta.get("elapsed_days", 0) > 1:
        out.append({"key": "peak", "label": "用量最多的一天" if bucket == "day" else "用量最多的月份",
                    "value": peak["key"], "tokens": peak["tokens"]})
    if member_rows and member_rows[0]["tokens"] > 0:
        top = member_rows[0]
        name = next((m["name"] for m in members if m["id"] == top["id"]), "")
        out.append({"key": "top_member", "label": "用量最多的人", "value": name,
                    "detail": f"占 {top['share']:.1f}%", "member_id": top["id"]})
    pool = meta.get("pool")
    now = meta.get("now")
    if key in ("since_reset", "this_week") and pool and now is not None:
        pct = pool.get("weekly_pct")
        rs = pool.get("reset_start")
        hours = _as_float(pool.get("window_hours")) or 168.0
        if pct is not None and rs is not None:
            elapsed_h = (now - rs).total_seconds() / 3600.0
            if 1.0 <= elapsed_h < hours:
                projected = pct / elapsed_h * hours
                detail = "按当前速度，重置前会用完" if projected >= 100.0 else "按当前速度，到额度重置时"
                out.append({"key": "projection", "label": "额度池预计用量", "value": f"{projected:.0f}%",
                            "detail": detail})
    return out
