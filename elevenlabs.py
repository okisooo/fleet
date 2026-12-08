"""elevenlabs.py - ElevenLabs subscription characters: used, limit and reset.

ElevenLabs sells text-to-speech by the character, with a monthly allowance per
plan (plus any rollover). One request a few minutes to /v1/user/subscription
reads characters used this period, the limit and when the count resets. One
account total is what matters: several projects share the same key.

The key comes from ELEVENLABS_API_KEY (process or user environment), else the
Windows Credential Manager entry `Fleet/api/elevenlabs-verity`. Fleet never
stores, logs or writes the key to panel.json. The key needs the `user_read`
permission; a scoped key without it reads "key lacks user_read".
"""
from __future__ import annotations

import hashlib
import json
import os

URL = "https://api.elevenlabs.io/v1/user/subscription"
CREDENTIAL = "Fleet/api/elevenlabs-verity"
ENV = "ELEVENLABS_API_KEY"

LABEL = "ElevenLabs"
ID = "elevenlabs"
REJECTED = "key rejected"
NO_PERMISSION = "key lacks user_read"


def read_key():
    key = os.environ.get(ENV)
    if not key:
        try:
            import apikeys
            key = apikeys._get_registry_env(ENV)
        except Exception:
            key = None
    if not key:
        try:
            import api_credentials
            key = api_credentials._read_target(CREDENTIAL)
        except Exception:
            key = None
    return str(key).strip() if key and str(key).strip() else None


def configured():
    return read_key() is not None


def _int(value):
    if isinstance(value, bool) or not isinstance(value, (int, float)):
        return None
    return int(value) if value == value and 0 <= value < 1e12 else None


def _chars(count):
    """124,500 -> "124.5k", 1,200,000 -> "1.2M": short enough for one row."""
    if count >= 1_000_000:
        return f"{count / 1_000_000:.1f}".rstrip("0").rstrip(".") + "M"
    if count >= 1000:
        return f"{count / 1000:.1f}".rstrip("0").rstrip(".") + "k"
    return str(count)


def collect(http, M, timeout=10):
    """Fleet's provider dict: a monthly limit row (percent and reset) and the
    character count behind it."""
    out = dict(agent=LABEL, api_id=ID, plan="", metrics=[], err="", compact=False)
    key = read_key()
    if not key:
        out["err"] = "no key"
        return out
    out["credential_id"] = hashlib.sha256(key.encode()).hexdigest()
    status, _, body = http("GET", URL, {"xi-api-key": key, "Accept": "application/json"}, timeout=timeout)
    if status in (401, 403):
        out["err"] = NO_PERMISSION if b"missing_permissions" in (body or b"") else REJECTED
        return out
    if status == 429:
        out["err"] = "rate limited (http 429)"
        return out
    if status != 200:
        out["err"] = f"http {status}" if status else "offline"
        return out
    try:
        sub = json.loads(body)
    except (TypeError, ValueError):
        sub = None
    if not isinstance(sub, dict):
        out["err"] = "bad payload"
        return out
    used, limit = _int(sub.get("character_count")), _int(sub.get("character_limit"))
    if used is None or not limit:
        out["err"] = "no character fields"
        return out
    reset = _int(sub.get("next_character_count_reset_unix"))
    out["metrics"] = [
        M("Monthly", round(100 * used / limit, 1), reset),
        M("Characters", extra=f"{_chars(used)} / {_chars(limit)}"),
    ]
    out["plan"] = str(sub.get("tier") or "").replace("_", " ").title()[:24]
    return out
