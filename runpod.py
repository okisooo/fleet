"""runpod.py - RunPod GPU spend: credit left, current burn and running pods.

RunPod bills GPU pods by the second while they run, so the figure to watch is
not a monthly limit but whether a GPU is running right now and how long the
credit lasts at the current rate. One GraphQL request reads the balance, the
burn per hour and every pod; a second, cached for ten minutes, reads this
month's daily billing summary. The billing read is best effort: if it fails,
the balance and pods still show.

The key comes from RUNPOD_API_KEY, or from a one-line key file: the one named
by RUNPOD_API_KEY_FILE, else XO's server key at KEY_FILE. Fleet only reads the
file. The key never goes into logs, readings or panel.json.
"""
from __future__ import annotations

import hashlib
import json
import os
import threading
import time
from datetime import datetime, timezone
from pathlib import Path

URL = "https://api.runpod.io/graphql"
# Where XO's on-demand model server keeps its RunPod key. The row appears once
# that app folder exists, so a missing key reads "Waiting for key" instead of
# RunPod being silently absent.
KEY_FILE = Path(r"S:\Applications\XOUncensored\secrets\runpod-api-key.txt")
APP_DIR_DEPTH = 2  # secrets\runpod-api-key.txt -> XOUncensored

# Below this much credit, or this many hours at the current burn, the row turns red.
LOW_BALANCE = 5.0
LOW_HOURS = 6.0
BILLING_SECS = 600

LABEL = "RunPod"
ID = "runpod"
WAITING = "waiting for key"
REJECTED = "key rejected"

_QUERY = ("query { myself { clientBalance currentSpendPerHr "
          "pods { id name desiredStatus costPerHr gpuCount "
          "machine { gpuDisplayName } runtime { uptimeInSeconds } } } }")
_BILLING = ("query { myself { billing(input: {granularity: DAILY, startDate: \"%s\", endDate: \"%s\"}) "
            "{ summary { time gpuCloudAmount serverlessAmount storageAmount runpodEndpointAmount } } } }")
_BILLING_FIELDS = ("gpuCloudAmount", "serverlessAmount", "storageAmount", "runpodEndpointAmount")

_billing_cache = {"credential": None, "at": 0.0, "month": None, "value": None}
_billing_lock = threading.Lock()


def _env(name):
    value = os.environ.get(name)
    if not value:
        try:
            import apikeys
            value = apikeys._get_registry_env(name)
        except Exception:
            value = None
    return str(value).strip() if value and str(value).strip() else None


def key_path():
    named = _env("RUNPOD_API_KEY_FILE")
    return Path(named) if named else KEY_FILE


def configured():
    """Show RunPod only for someone who uses it: a key, a key file, or XO's folder."""
    if _env("RUNPOD_API_KEY") or _env("RUNPOD_API_KEY_FILE"):
        return True
    try:
        return KEY_FILE.exists() or KEY_FILE.parents[APP_DIR_DEPTH - 1].exists()
    except OSError:
        return False


def read_key():
    """(key, error). The error is short and safe to show; it never holds the key."""
    key = _env("RUNPOD_API_KEY")
    if key:
        return key, ""
    path = key_path()
    try:
        text = path.read_text(encoding="utf-8-sig")
    except FileNotFoundError:
        return None, WAITING
    except PermissionError:
        return None, "key file not readable"
    except (OSError, UnicodeDecodeError):
        return None, "key file not readable"
    lines = [line.strip() for line in text.splitlines() if line.strip()]
    if not lines:
        return None, WAITING
    return lines[0], ""


def _number(value):
    if isinstance(value, bool) or value is None:
        return None
    try:
        number = float(value)
    except (TypeError, ValueError):
        return None
    return number if number == number and abs(number) < 1e12 else None


def _when(value):
    """Billing bucket start as epoch seconds: ISO text or epoch (s or ms)."""
    if isinstance(value, (int, float)) and not isinstance(value, bool):
        return float(value) / (1000 if value > 1e12 else 1)
    try:
        moment = datetime.fromisoformat(str(value).replace("Z", "+00:00"))
    except (TypeError, ValueError):
        return None
    if moment.tzinfo is None:
        moment = moment.replace(tzinfo=timezone.utc)
    return moment.timestamp()


def _post(http, key, query, timeout):
    headers = {"Authorization": f"Bearer {key}", "Content-Type": "application/json",
               "Accept": "application/json"}
    status, _, body = http("POST", URL, headers, {"query": query}, timeout=timeout)
    if status in (401, 403):
        return None, REJECTED
    if status == 429:
        return None, "rate limited (http 429)"
    if status != 200:
        return None, f"http {status}" if status else "offline"
    if len(body or b"") > 1_000_000:
        return None, "payload too large"
    try:
        payload = json.loads(body)
    except (TypeError, ValueError):
        return None, "bad payload"
    if not isinstance(payload, dict):
        return None, "bad payload"
    data = payload.get("data")
    myself = data.get("myself") if isinstance(data, dict) else None
    if not isinstance(myself, dict):
        # An unauthenticated query answers 200 with myself: null.
        return None, REJECTED if not payload.get("errors") else "api error"
    return myself, ""


def parse_pods(raw):
    pods = []
    for pod in raw if isinstance(raw, list) else []:
        if not isinstance(pod, dict):
            continue
        status = str(pod.get("desiredStatus") or "").upper()
        machine = pod.get("machine") if isinstance(pod.get("machine"), dict) else {}
        runtime = pod.get("runtime") if isinstance(pod.get("runtime"), dict) else {}
        count = _number(pod.get("gpuCount"))
        pods.append({
            "name": str(pod.get("name") or pod.get("id") or "Pod")[:40],
            "gpu": str(machine.get("gpuDisplayName") or "GPU")[:40],
            "count": int(count) if count else 0,
            "cost_hr": _number(pod.get("costPerHr")),
            "running": status == "RUNNING",
            "status": status.title() if status else "Unknown",
            "uptime": _number(runtime.get("uptimeInSeconds")),
        })
    # Running pods first, the costliest first.
    pods.sort(key=lambda p: (not p["running"], -(p["cost_hr"] or 0)))
    return pods


def parse_billing(myself, now):
    """(today, month) in dollars from a DAILY summary, UTC days. None without a
    bucket this month; today is None without a bucket for today."""
    billing = myself.get("billing") if isinstance(myself, dict) else None
    rows = billing.get("summary") if isinstance(billing, dict) else None
    if not isinstance(rows, list):
        return None
    moment = datetime.fromtimestamp(now, timezone.utc)
    today = moment.replace(hour=0, minute=0, second=0, microsecond=0).timestamp()
    month = moment.replace(day=1, hour=0, minute=0, second=0, microsecond=0).timestamp()
    # Buckets are stamped at the start of their day. Half a day of slack keeps
    # the right buckets if the API stamps them at a local rather than UTC midnight.
    slack = 43200
    spent_today = spent_month = None
    for row in rows:
        if not isinstance(row, dict):
            continue
        at = _when(row.get("time"))
        if at is None or at < month - slack:
            continue
        amount = sum(_number(row.get(field)) or 0.0 for field in _BILLING_FIELDS)
        spent_month = (spent_month or 0.0) + amount
        if at >= today - slack:
            spent_today = (spent_today or 0.0) + amount
    # No bucket means RunPod has not billed that span yet, not that it cost $0:
    # a new account answers with an empty summary while its balance already falls.
    if spent_month is None:
        return None
    return (round(spent_today, 4) if spent_today is not None else None), round(spent_month, 4)


def _billing(http, key, credential, now, timeout):
    month = time.gmtime(now)[:2]
    with _billing_lock:
        cache = dict(_billing_cache)
    if (cache["credential"] == credential and cache["month"] == month
            and now - cache["at"] < BILLING_SECS):
        return cache["value"]
    moment = datetime.fromtimestamp(now, timezone.utc)
    start = moment.replace(day=1, hour=0, minute=0, second=0, microsecond=0)
    query = _BILLING % (start.strftime("%Y-%m-%dT%H:%M:%S.000Z"), moment.strftime("%Y-%m-%dT%H:%M:%S.000Z"))
    try:
        myself, err = _post(http, key, query, timeout)
    except Exception:
        myself, err = None, "crash"
    value = parse_billing(myself, now) if myself else None
    if value is None and cache["credential"] == credential and cache["month"] == month:
        value = cache["value"]  # keep the last good month on a passing failure
    with _billing_lock:
        _billing_cache.update(credential=credential, at=now, month=month, value=value)
    return value


def _money(amount):
    return f"${amount:,.2f}"


def summarize(balance, spend_hr, pods, billing=None):
    """The `runpod` block panel_model passes through to the panel."""
    running = [p for p in pods if p["running"]]
    hours = balance / spend_hr if balance is not None and spend_hr and spend_hr > 0 else None
    low = balance is not None and (balance < LOW_BALANCE or (hours is not None and hours < LOW_HOURS))
    out = {"balance": balance, "spend_hr": spend_hr, "hours_left": round(hours, 1) if hours is not None else None,
           "low": bool(low), "running": len(running), "pods": pods[:6]}
    if billing:
        out["today"], out["month"] = billing
    return out


def collect(http, M, timeout=10, now=None):
    """Fleet's provider dict for RunPod (metrics for the generic parts, plus `runpod`)."""
    now = time.time() if now is None else now
    out = dict(agent=LABEL, api_id=ID, plan="", metrics=[], err="", compact=False)
    key, err = read_key()
    if not key:
        out["err"] = err
        return out
    credential = hashlib.sha256(key.encode()).hexdigest()
    out["credential_id"] = credential
    myself, err = _post(http, key, _QUERY, timeout)
    if err:
        out["err"] = err
        return out
    balance = _number(myself.get("clientBalance"))
    spend_hr = _number(myself.get("currentSpendPerHr"))
    pods = parse_pods(myself.get("pods"))
    if balance is None and spend_hr is None:
        out["err"] = "no balance fields"
        return out
    billing = _billing(http, key, credential, now, timeout)
    info = summarize(balance, spend_hr, pods, billing)
    metrics = []
    if balance is not None:
        metrics.append(dict(M("Balance", extra=_money(balance)), keep_zero=True))
    if spend_hr is not None:
        metrics.append(dict(M("Burn rate", extra=_money(spend_hr) + "/h"), keep_zero=True))
    if billing:
        if billing[0] is not None:
            metrics.append(dict(M("Today", extra=_money(billing[0])), keep_zero=True))
        metrics.append(dict(M("This month", extra=_money(billing[1])), keep_zero=True))
    out["metrics"] = metrics
    out["runpod"] = info
    out["plan"] = "GPU running" if info["running"] else ""
    return out
