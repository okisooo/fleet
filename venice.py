"""Venice prepaid credits and estimated USD spend from balance readings."""
from __future__ import annotations

import hashlib
import json
import time
from datetime import datetime, timezone
from pathlib import Path

import api_credentials
import apikeys

URL = "https://api.venice.ai/api/v1/api_keys/rate_limits"
LABEL = "Venice"
ID = "venice"
LOW_BALANCE = 1.0
REJECTED = "key rejected"


def configured():
    _, value = apikeys._first_env(("VENICE_API_KEY", "VENICE_API_KEY_FILE"))
    return bool(value or api_credentials.read(ID))


def read_key():
    _, key = apikeys._first_env(("VENICE_API_KEY",))
    if key:
        return key, ""
    _, path = apikeys._first_env(("VENICE_API_KEY_FILE",))
    if path:
        return apikeys.read_key_file(Path(path))
    key = api_credentials.read(ID)
    return (key, "") if key else (None, "waiting for key")


def _number(value):
    if isinstance(value, (int, float)) and not isinstance(value, bool) and abs(value) < 1e12:
        return float(value)
    return None


def parse_balances(payload):
    data = payload.get("data") if isinstance(payload, dict) else None
    balances = data.get("balances") if isinstance(data, dict) else None
    if not isinstance(balances, dict) or _number(balances.get("USD")) is None:
        return None
    return {
        "USD": _number(balances["USD"]),
        "DIEM": _number(balances.get("DIEM")) or 0.0,
        "Bundled credits": _number(balances.get("BUNDLED_CREDITS")) or 0.0,
    }


def snapshot(previous, balance, now):
    """Attribute observed drops to the UTC period of the newer reading."""
    day = datetime.fromtimestamp(now, timezone.utc).date().isoformat()
    if now <= previous.get("at", 0):
        return previous
    old_balance = _number(previous.get("balance"))
    spent = max(0.0, old_balance - balance) if old_balance is not None else 0.0
    old_day = previous.get("day", "")
    today = (_number(previous.get("today")) or 0.0) if old_day == day else 0.0
    month = (_number(previous.get("month")) or 0.0) if old_day[:7] == day[:7] else 0.0
    return dict(at=now, day=day, balance=balance, today=round(today + spent, 8),
                month=round(month + spent, 8))


def _record(path, credential, balance, now):
    # Keep an account's snapshot and its totals together across restarts.
    try:
        previous = json.loads(path.read_text(encoding="utf-8"))
    except (OSError, ValueError):
        previous = {}
    if (not isinstance(previous, dict) or previous.get("credential_id") != credential
            or not isinstance(previous.get("day"), str) or _number(previous.get("at")) is None):
        previous = {}
    current = snapshot(previous, balance, now)
    if current is not previous:
        staging = path.with_suffix(".tmp")
        try:
            staging.write_text(json.dumps(dict(current, credential_id=credential)), encoding="utf-8")
            staging.replace(path)
        except OSError:
            pass  # Credit remains available even if the cache cannot be written.
    return current


def collect(http, M, cache_path, timeout=10, now=None):
    out = dict(agent=LABEL, api_id=ID, plan="", metrics=[], err="", compact=False)
    key, err = read_key()
    if not key:
        return dict(out, err=err)
    headers = {"Authorization": f"Bearer {key}", "Accept": "application/json"}
    status, _, body = http("GET", URL, headers, timeout=timeout)
    if status in (401, 403):
        return dict(out, err=REJECTED)
    if status != 200:
        return dict(out, err=f"http {status}" if status else "offline")
    try:
        balances = parse_balances(json.loads(body))
    except (TypeError, ValueError):
        balances = None
    if balances is None:
        return dict(out, err="no balance fields")

    balance = balances["USD"]
    now = time.time() if now is None else now
    totals = _record(cache_path, hashlib.sha256(key.encode()).hexdigest(), balance, now)
    metrics = [
        dict(M("Balance", extra=f"${balance:,.2f}"), keep_zero=True),
        dict(M("Today", extra=f"${totals['today']:,.2f}"), keep_zero=True),
        dict(M("This month", extra=f"${totals['month']:,.2f}"), keep_zero=True),
    ]
    for label in ("DIEM", "Bundled credits"):
        if balances[label] > 0:
            metrics.append(M(label, extra=f"{balances[label]:,.6f}".rstrip("0").rstrip(".")))
    return dict(out, metrics=metrics, venice_balance=balance)
