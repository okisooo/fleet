"""The flyout's view model: everything the native panel draws, decided here.

The tray writes this as panel.json after every poll. The native panel only lays
it out and ticks the clocks (reset countdowns, "updated 5s ago"), so every rule
about what is shown -- which providers are live, how a quota is labelled, when a
zero-dollar fact is noise, which limits a closed section shows -- lives in tested
Python next to the collectors.

Schema 3 adds what the tokens in local agent logs would cost at API list prices
(ledger.py's snapshot, passed in as `usage`) and how fast each limit has been
filling lately (`rates`, from Fleet's own readings). Both are optional: without
them the model is schema 2's plus the closed-section meters.

Schema 5 adds `resets`, every upcoming reset and expiry across accounts, soonest
first; `tokens`, each account's waiting reset tokens; and a provider `note` for
figures that need a sentence of explanation.
"""
from __future__ import annotations

import calendar
import re
import sys
import time
from pathlib import Path

import fleet
import api_credentials
import runpod
import venice

SCHEMA = 6


def _assets_dir():
    base = Path(getattr(sys, "_MEIPASS", Path(__file__).resolve().parent))
    return base / "assets" / "providers"


ICONS = {
    "claude": "claude.png",
    "claude api": "claude.png",
    "claude api backup": "claude.png",
    "codex": "codex.png",
    "openai api": "codex.png",
    "grok": "grok.ico",
    "antigrav": "antigravity.png",
    "antigravity": "antigravity.png",
}
NAMES = {"Antigrav": "Antigravity"}
PLANS = {
    "pro": "Pro",
    "prolite": "Pro",
    "plus": "Plus",
    "max": "Max",
    "team": "Team",
    "enterprise": "Enterprise",
    "free": "Free",
    "x premium": "X Premium",
    "supergrok": "SuperGrok",
}
# Plain words, as the provider would say them: (label, window length in seconds).
WINDOWS = {
    "session": ("5-hour limit", 5 * 3600),
    "5 hours": ("5-hour limit", 5 * 3600),
    "weekly": ("Weekly limit", 7 * 86400),
    "week": ("Weekly limit", 7 * 86400),
    "claude wk": ("Weekly limit", 7 * 86400),
    "daily": ("Daily limit", 86400),
    "monthly": ("Monthly limit", 30 * 86400),
    "balance": ("Balance", None),
    "credits": ("Credits", None),
    # Readings saved before 0.4.2.6 named the reset-token row "Resets".
    "resets": (fleet.RESET_TOKENS, None),
    "extra $": ("Extra usage", None),
    "messages": ("Messages", None),
    "pay-go": ("Pay as you go", None),
}
# Antigravity names each bucket's window; older readings carry only these labels.
ANTIGRAVITY_WINDOWS = {"5h": ("5-hour limit", 5 * 3600), "weekly": ("Weekly limit", 7 * 86400),
                       "daily": ("Daily limit", 86400)}
# Readings from before Fleet kept Antigravity's own groups: two per model family.
ANTIGRAVITY_GROUPS = (
    ("Gemini", (("Weekly", "Weekly limit"), ("Session", "5-hour limit"))),
    ("Claude", (("Claude Wk", "Weekly limit"), ("Claude", "5-hour limit"))),
)
INERT = {"off", "disabled", "inactive"}


def _window(raw, scoped=False):
    """(label, window seconds) for a metric label; unknown quotas keep their name."""
    text = str(raw or "").strip()
    if text.casefold() in WINDOWS:
        return WINDOWS[text.casefold()]
    if scoped:
        # Claude's per-model weekly limits arrive named after the model ("Fable").
        return f"{text} weekly limit", 7 * 86400
    return (text[:1].upper() + text[1:]) if text else "Usage", None


def _plan(raw):
    text = str(raw or "").strip()
    return PLANS.get(text.casefold(), text)


def looks_like_money(extra):
    text = str(extra or "").strip()
    return bool(text) and (text[0] in "$¥€£" or text.upper().endswith((" USD", " EUR", " GBP", " CNY")))


def zero_money(metric, *, honor_keep_zero=True):
    if honor_keep_zero and metric.get("keep_zero"):
        return False
    if metric.get("pct") is not None or not looks_like_money(metric.get("extra")):
        return False
    digits = re.sub(r"[^0-9.+-]", "", str(metric.get("extra")).replace(",", ""))
    try:
        return float(digits) == 0
    except ValueError:
        return False


def inert_metric(metric):
    return metric.get("pct") is None and str(metric.get("extra") or "").strip().casefold() in INERT


def severity(pct):
    if pct is None:
        return "none"
    return "calm" if pct < 60 else "warn" if pct < 85 else "high"


def _row(metric, label=None, window=None, scoped=False):
    pct = metric.get("pct")
    extra = str(metric.get("extra") or "").strip()
    if pct is not None:
        pct = max(0.0, min(100.0, float(pct)))
        value = extra if looks_like_money(extra) else f"{pct:.0f}%"
    else:
        value = extra or "—"
    named, seconds = _window(metric.get("label"), scoped and pct is not None)
    span = metric.get("window_seconds")
    row = {
        "label": label or named,
        "pct": pct,
        "value": value,
        "reset_at": fleet._epoch(metric.get("resets")),
        "window": window or (span if isinstance(span, (int, float)) and span > 0 else None) or seconds,
        "severity": severity(pct),
    }
    # A dollar meter (API credits) also carries its amounts, so the flyout can
    # print dollars used or left beside the bar instead of a percentage.
    amount, total = metric.get("amount"), metric.get("amount_total")
    if pct is not None and isinstance(amount, (int, float)) and isinstance(total, (int, float)) and total > 0:
        row.update(amount=float(amount), amount_total=float(total))
        # When the counted spend began, and what today's UTC report holds so far.
        for key in ("since", "today"):
            if isinstance(metric.get(key), (int, float)):
                row[key] = float(metric[key])
    # Reset tokens: how many, how many could be redeemed now, and when each expires.
    count = metric.get("count")
    if row["label"] == fleet.RESET_TOKENS and isinstance(count, int) and count > 0:
        tokens = [{"expires": float(t["expires"]), "count": int(t.get("count") or 1),
                   **({"kind": t["kind"][:24]} if isinstance(t.get("kind"), str) and t["kind"] else {})}
                  for t in metric.get("tokens") or []
                  if isinstance(t, dict) and isinstance(t.get("expires"), (int, float))]
        usable = metric.get("usable")
        row.update(count=count, usable=usable if isinstance(usable, int) and usable > 0 else 0,
                   tokens=sorted(tokens, key=lambda t: t["expires"]))
    return row


def _icon(raw_name):
    name = str(raw_name).casefold()
    # Another Claude sign-in is named after its account ("Claude OXO").
    path = _assets_dir() / ICONS.get(name, "claude.png" if name.startswith("claude") else f"{name}.png")
    return str(path) if path.exists() else None


def _mark(name):
    words = re.findall(r"[A-Z]+(?=[A-Z][a-z]|$)|[A-Z]?[a-z]+|\d+", str(name))
    if len(words) > 1:
        return "".join(word[0] for word in words[:2]).upper()
    letters = [char for char in str(name) if char.isalnum()]
    return "".join(letters[:2]).upper() or "?"


def _groups(name, metrics, scoped=False):
    if name == "Antigravity" and any(metric.get("group") for metric in metrics):
        groups, by_title = [], {}
        for metric in metrics:
            title = str(metric.get("group") or "Other")
            window = ANTIGRAVITY_WINDOWS.get(str(metric.get("window") or "").casefold()) or _window(metric.get("label"))
            if title not in by_title:
                by_title[title] = {"title": title, "rows": []}
                groups.append(by_title[title])
            by_title[title]["rows"].append(_row(metric, window[0], window[1]))
        return groups
    if name == "Antigravity":
        by_label = {str(metric.get("label")): metric for metric in metrics}
        groups = []
        for title, windows in ANTIGRAVITY_GROUPS:
            rows = [_row(by_label[key], label, _window(key)[1]) for key, label in windows if key in by_label]
            if rows:
                groups.append({"title": title, "rows": rows})
        if groups:
            return groups
    scoped = scoped or name == "Claude"
    return [{"title": None, "rows": [_row(metric, scoped=scoped) for metric in metrics]}]


SOFT_CACHE = "soft cache"
# A forecast this early in a window is noise; so is one for a limit barely used.
PACE_MIN_ELAPSED = 0.05
PACE_MIN_PCT = 10
RUNOUT_MARGIN = 600
# A forecast only warns when the run-out comes a tenth of the window early: a
# weekly limit "running out" 12 hours before it resets is noise, a 5-hour one
# running dry 40 minutes early is not.
RUNOUT_SHARE = 0.1
# A cached reading is only dimmed once it is this old; a few minutes is still true.
STALE_AFTER = 900


def _short(label):
    """ "5-hour limit" -> "5-hour", "Fable weekly limit" -> "Fable weekly". """
    text = str(label or "").strip()
    return text[:-len(" limit")] if text.endswith(" limit") else text


def _pace(row, now):
    """How a limit is tracking against an even burn rate, as JSON-ready fields.

    elapsed: share of the window gone (0-1). reserve: percentage points under
    an even pace (negative when ahead of it). runout_at: when it hits 100% at
    the current rate, set only if that comes before the reset. state: full,
    high (90%+), ahead (runs out before the reset) or calm.
    """
    pct, reset, window = row.get("pct"), row.get("reset_at"), row.get("window")
    out = {"elapsed": None, "reserve": None, "runout_at": None,
           "state": "calm" if pct is None or pct < 90 else "full" if pct >= 100 else "high"}
    if pct is None or not reset or not window:
        return out
    elapsed = max(0.0, min(1.0, 1 - (reset - now) / window))
    out["elapsed"] = round(elapsed, 4)
    if elapsed < PACE_MIN_ELAPSED:
        return out
    out["reserve"] = round(elapsed * 100 - pct, 1)
    if PACE_MIN_PCT <= pct < 100:
        rate = pct / (elapsed * window)
        full_at = now + (100 - pct) / rate
        if full_at < reset - max(RUNOUT_MARGIN, RUNOUT_SHARE * window):
            out["runout_at"] = round(full_at)
            if out["state"] == "calm":
                out["state"] = "ahead"
    return out


def _rings(name, groups):
    """(outer, inner) rows for the ring gauge: longest window outside, shortest
    inside. Antigravity shows its busiest model family; the rest is in rows."""
    usable = [g for g in groups if any(r.get("pct") is not None for r in g["rows"])]
    if not usable:
        return []
    group = max(usable, key=lambda g: max(r["pct"] for r in g["rows"] if r.get("pct") is not None))
    rows = [r for r in group["rows"] if r.get("pct") is not None and not str(r.get("value", "")).startswith("$")]
    if not rows:
        return []
    timed = [r for r in rows if r.get("window")]
    # A model-scoped weekly (Claude "Fable weekly") is a detail, not a ring, when
    # the all-model weekly exists.
    plain = [r for r in timed if r["label"] in ("Weekly limit", "5-hour limit", "Daily limit", "Monthly limit")]
    pool = plain or timed or rows
    outer = max(pool, key=lambda r: (r.get("window") or 0, r["pct"]))
    inner = min(pool, key=lambda r: (r.get("window") or 0, -r["pct"]))
    return [outer] if inner is outer else [outer, inner]


# Providers whose tokens can be priced from local logs: panel id -> ledger provider.
LEDGER = {"claude": "claude", "codex": "codex"}
PLAIN = ("5-hour limit", "Weekly limit", "Daily limit", "Monthly limit")
RESETS = fleet.RESET_TOKENS
CREDITS = fleet.API_CREDITS
OPENAI_API = "OpenAI API"


def _split_api_credits(data):
    """A ChatGPT plan's API credits belong to the OpenAI API organization linked to
    it, not to Codex's limits, so they get a row of their own beside the other API
    accounts. Codex's sign-in still reads them (fleet._codex_api_credits), and
    they share its reading's age."""
    out = []
    for agent in data or []:
        metrics = agent.get("metrics") or []
        credits = [metric for metric in metrics if metric.get("label") == CREDITS]
        if not credits:
            out.append(agent)
            continue
        if _stale_reason(agent.get("err")) == "Sign-in expired":
            # Codex's own row offers the fix; credits read with that sign-in wait for it.
            credits = []
        out.append(dict(agent, metrics=[metric for metric in metrics if metric.get("label") != CREDITS]))
        if credits:
            out.append(dict(
                {"agent": OPENAI_API, "api_id": "openai-api", "plan": "", "metrics": credits,
                 "err": agent.get("err") or "", "known": agent.get("known", True)},
                **{key: agent[key] for key in ("cached_at", "source") if key in agent}))
    return out


def _meter_label(label):
    """ "5-hour limit" -> "5-hour", "Fable weekly limit" -> "Fable wk". """
    text = _short(label)
    return text[: -len(" weekly")] + " wk" if text.endswith(" weekly") else text


def _meters(groups):
    """The limits a closed section shows, shortest window first.

    A model family (Antigravity's Gemini, Claude) shows its weekly limit under
    the family's name, else its busiest window. Otherwise the all-model limits, at most two; a scoped one
    (Claude's "Fable weekly") joins only while it is the fullest of all.
    """
    titled = [g for g in groups if g.get("title")]
    if titled:
        out = []
        for group in titled:
            timed = [r for r in group["rows"] if r.get("pct") is not None]
            if timed:
                weekly = [r for r in timed if r["label"] == "Weekly limit"]
                row = max(weekly or timed, key=lambda r: (r["pct"], -(r.get("window") or 0)))
                out.append(dict(row, short=group["title"]))
        return out
    rows = [r for g in groups for r in g["rows"]
            if r.get("pct") is not None and not str(r.get("value", "")).startswith("$")]
    plain = [r for r in rows if r["label"] in PLAIN]
    chosen = sorted(plain or rows, key=lambda r: r.get("window") or float("inf"))[:2]
    rest = [r for r in rows if r not in chosen]
    if rest and chosen:
        fullest = max(rest, key=lambda r: r["pct"])
        if fullest["pct"] > max(r["pct"] for r in chosen):
            chosen.append(fullest)
    # Waiting reset tokens are worth seeing without opening the section, and so
    # are a subscription's API credits.
    chosen += [r for g in groups for r in g["rows"] if r["label"] == RESETS and r.get("pct") is None]
    chosen += [r for g in groups for r in g["rows"] if r["label"] == CREDITS]
    return [dict(r, short=_meter_label(r["label"])) for r in chosen]


def _expiring(count, kind=""):
    """'1 reset token expires', '2 reset tokens expire'; with a kind,
    'Fable reset expires', '2 weekly resets expire'."""
    if kind:
        noun = kind if kind.startswith("Fable") else kind[:1].lower() + kind[1:]
        return f"{kind} expires" if count == 1 else f"{count} {noun}s expire"
    if count == 1:
        return "1 reset token expires"
    return f"{count} reset tokens expire" if count else "Reset tokens expire"


def _token_lines(provider, row, now):
    """One line per reset-token expiry (tokens sharing a minute share a line)."""
    lines = {}
    for token in row.get("tokens") or []:
        if token["expires"] <= now:
            continue
        key = (round(token["expires"] / 60), token.get("kind") or "")
        line = lines.setdefault(key, {"id": provider["id"], "name": provider["name"], "icon": provider["icon"],
                                      "mark": provider["mark"], "kind": "expiry", "labels": [],
                                      "at": token["expires"], "state": "calm", "value": row.get("value"),
                                      "count": 0})
        line["count"] += token["count"]
    for (_, kind), line in lines.items():
        line["labels"] = [_expiring(line["count"], kind)]
    return list(lines.values())


def _token_summary(providers, now):
    """Each account's waiting reset tokens, the soonest to expire first: the pinned
    "Reset tokens" line of the resets card."""
    out = []
    for provider in providers:
        for group in provider["all_groups"]:
            for row in group["rows"]:
                if row["label"] != RESETS or not row.get("count"):
                    continue
                tokens = [t for t in row.get("tokens") or [] if t["expires"] > now]
                out.append({"id": provider["id"], "name": provider["name"], "icon": provider["icon"],
                            "mark": provider["mark"], "count": row["count"], "usable": row.get("usable") or 0,
                            "next": tokens[0]["expires"] if tokens else None, "tokens": tokens})
    out.sort(key=lambda t: (t["next"] is None, t["next"] or 0, t["name"]))
    return out


def _upcoming(providers, now):
    """Every reset and expiry across accounts, soonest first: the flyout's
    "Next resets" list. Limits on one account that reset in the same minute
    share a line ("Weekly, Fable wk"), kept apart from any that are used up,
    so a "full" line names only the limits that block. Each reset token's
    expiry is a line of its own."""
    out = []
    for provider in providers:
        lines = {}
        for group in provider["all_groups"]:
            for row in group["rows"]:
                if row["label"] == RESETS and row.get("tokens"):
                    out.extend(_token_lines(provider, row, now))
                    continue
                at = row.get("reset_at")
                if not isinstance(at, (int, float)) or at <= now:
                    continue
                if row["label"] == RESETS:
                    # A reading saved before tokens were listed one by one.
                    kind, label = "expiry", "Reset tokens expire"
                elif row["label"] == CREDITS:
                    kind, label = "credits", "Credits renew"
                elif row.get("pct") is not None:
                    kind, label = "limit", _meter_label(row["label"])
                    if group.get("title"):
                        label = f"{group['title']} {label[:1].lower()}{label[1:]}"
                else:
                    continue
                full = row.get("state") == "full"
                key = (kind, round(at / 60), full)
                if key in lines:
                    if label not in lines[key]["labels"]:
                        lines[key]["labels"].append(label)
                    continue
                lines[key] = {"id": provider["id"], "name": provider["name"], "icon": provider["icon"],
                              "mark": provider["mark"], "kind": kind, "labels": [label], "at": at,
                              "state": "full" if full else "calm",
                              "value": row.get("value") if kind != "limit" else ""}
        out.extend(lines.values())
    out.sort(key=lambda line: (line["at"], line["name"]))
    return out


def _span_row(metrics):
    """The shortest all-model window among a provider's raw metrics: (label, start, seconds)."""
    best = None
    for metric in metrics or []:
        if metric.get("pct") is None:
            continue
        label, seconds = _window(metric.get("label"))
        reset = fleet._epoch(metric.get("resets"))
        if seconds and reset and label in PLAIN and (best is None or seconds < best[2]):
            best = (_short(label), reset - seconds, seconds)
    return best


def window_spans(data):
    """{ledger provider: {"5-hour": window start}}: the spans the ledger totals for
    each provider's current shortest window, so its spend can sit beside its meter."""
    spans = {}
    for agent in data or []:
        pid = str(agent.get("api_id") or agent.get("agent") or "").casefold()
        source = LEDGER.get(pid)
        best = _span_row(agent.get("metrics")) if source else None
        if best:
            spans.setdefault(source, {})[best[0]] = best[1]
    return spans


# Codex desktop chats run in folders named after their ChatGPT project's id.
_CHATGPT_PROJECT = re.compile(r"^g-p-[0-9a-f]{16,}$")


def _projects(projects):
    """Readable project names, merged where several share one (a ChatGPT project id)."""
    merged = {}
    for project in projects or []:
        name = str(project.get("name") or "").strip() or "Other"
        if _CHATGPT_PROJECT.match(name):
            name = "ChatGPT project"
        entry = merged.setdefault(name, {"name": name, "cost": 0.0})
        entry["cost"] += float(project.get("cost") or 0.0)
    return sorted(merged.values(), key=lambda p: -p["cost"])


def _spend(pid, metrics, usage):
    """What this provider's logged tokens came to at API prices, or None."""
    source = LEDGER.get(pid)
    snap = (usage or {}).get(source) if source else None
    if not snap or not usage.get("complete"):
        return None
    best = _span_row(metrics)
    label = best[0] if best else ""
    return {
        "today": snap.get("today"),
        "window": (snap.get("spans") or {}).get(label) if label else None,
        "window_label": label,
        "week": snap.get("week"),
        "month": snap.get("month"),
        "rate": snap.get("rate"),
        "hourly": list(snap.get("hourly") or []),
        "daily": list(snap.get("daily") or [])[-14:],
        "models": list(snap.get("models") or [])[:20],
        "projects": _projects(snap.get("projects"))[:20],
        "estimated": bool(snap.get("estimated")),
        "unpriced": snap.get("unpriced") or 0,
    }


def _summary(usage, settings):
    """The totals band: today, 7 and 30 days at API prices, across providers."""
    if settings.get("cost") is False:
        return {"state": "off"}
    if not usage:
        return None
    if not usage.get("complete"):
        return {"state": "indexing"}
    providers = [usage[source] for source in sorted(set(LEDGER.values())) if usage.get(source)]
    if not providers:
        return None
    total = usage.get("total") or {}

    def cost(span):
        return round(float((total.get(span) or {}).get("cost") or 0.0), 2)

    return {
        "state": "ready",
        "today": cost("today"),
        "week": cost("week"),
        "month": cost("month"),
        "tokens_today": (total.get("today") or {}).get("tokens") or 0,
        "estimated": any(p.get("estimated") for p in providers),
    }


def _caption(rows, rings, groups):
    """The one line under a tile: the most urgent thing, else when it resets."""
    timed = [r for r in rows if r.get("pct") is not None]
    full = [r for r in timed if r["state"] == "full"]
    if full:
        r = min(full, key=lambda r: r.get("reset_at") or 0)
        return {"kind": "full", "label": _short(r["label"]), "at": r.get("reset_at"), "tone": "high"}
    soon = [r for r in timed if r.get("runout_at")]
    if soon:
        r = min(soon, key=lambda r: r["runout_at"])
        return {"kind": "runout", "label": _short(r["label"]), "at": r["runout_at"], "tone": "warn"}
    high = [r for r in timed if r["state"] == "high"]
    if high:
        r = max(high, key=lambda r: r["pct"])
        return {"kind": "reset", "label": _short(r["label"]), "at": r.get("reset_at"), "tone": "high"}
    if timed and all(r["pct"] == 0 for r in timed):
        return {"kind": "text", "text": "All limits unused", "tone": "calm"}
    if rings:
        r = max(rings, key=lambda r: r["pct"])
        quiet = [g["title"] for g in groups if g.get("title") and g["rows"]
                 and all((x.get("pct") or 0) == 0 for x in g["rows"]) and r not in g["rows"]]
        if quiet:
            return {"kind": "text", "text": " · ".join(quiet) + " unused", "tone": "calm"}
        return {"kind": "reset", "label": _short(r["label"]), "at": r.get("reset_at"), "tone": "calm"}
    return None


ALERT_ORDER = {"full": 0, "high": 1, "runout": 2}


def _glance(groups):
    """What a closed account shows: the one limit that stops it first, and only
    what needs attention besides it.

    A used-up all-model window (5-hour, weekly) means the account waits for it.
    Model families (Antigravity's Gemini, Claude & GPT) are separate pools: the
    account waits only once every family is used up. A model-scoped limit
    (Claude's "Fable weekly") never blocks the account; used up or nearly so it
    is an alert, and so is any limit on course to run out before it resets.
    Reset tokens and API credits are not limits; the resets card and the open
    section show them. None for an account without limits.
    """
    timed = [(group, row) for group in groups for row in group["rows"]
             if row.get("pct") is not None and row["label"] not in (RESETS, CREDITS)
             and not str(row.get("value", "")).startswith("$")]
    if not timed:
        return None

    def name(group, row):
        label = _short(row["label"])
        return f"{group['title']} {label[:1].lower()}{label[1:]}" if group.get("title") else label

    def until(pair):
        reset = pair[1].get("reset_at")
        return reset if isinstance(reset, (int, float)) else float("inf")

    def blocker(unit):
        """A used-up pool waits for the last of its used-up windows."""
        full = [pair for pair in unit if pair[1]["state"] == "full"]
        return max(full, key=until) if full else None

    def alert(kind, pair, at=None):
        return {"kind": kind, "label": name(*pair), "at": at if at is not None else pair[1].get("reset_at")}

    general = [(g, r) for g, r in timed if not g.get("title") and r["label"] in PLAIN]
    if general:
        units = [general]
    elif any(g.get("title") for g, _ in timed):
        units = [unit for unit in ([(g, r) for g, r in timed if g is group] for group in groups if group.get("title")) if unit]
    else:
        units = [timed]
    pooled = {id(r) for unit in units for _, r in unit}
    blockers = [blocker(unit) for unit in units]
    alerts = []
    blocked = all(blockers)
    open_rows = [pair for unit, block in zip(units, blockers) if not block for pair in unit]
    if blocked:
        binding = min(blockers, key=until)
    else:
        # The bar is the weekly limit wherever there is one, as every provider
        # shows it; the 5-hour window is in the open section (and an alert when
        # it nearly runs out).
        weekly = [pair for pair in open_rows if pair[1]["label"] == "Weekly limit"]
        binding = max(weekly or open_rows, key=lambda p: (p[1]["pct"], p[1].get("window") or 0, -until(p)))
    # A run-out says more than "almost used up": it says when.
    running = [pair for pair in timed if pair[1].get("runout_at") and pair[1]["state"] != "full"]
    soonest = None if blocked or not running else min(running, key=lambda p: p[1]["runout_at"])
    quiet = soonest[1] if soonest else None
    if soonest:
        alerts.append(alert("runout", soonest, soonest[1]["runout_at"]))
    if not blocked:
        alerts += [alert("full", block) for block in blockers if block]
        alerts += [alert("high", pair) for pair in open_rows
                   if pair[1] is not binding[1] and pair[1] is not quiet and pair[1]["state"] == "high"]
    for pair in timed:
        if id(pair[1]) in pooled:
            continue
        if pair[1]["state"] == "full":
            # Back no later than the account itself: nothing more to say.
            if not blocked or until(pair) > until(binding) + 60:
                alerts.append(alert("full", pair))
        elif pair[1]["state"] == "high" and not blocked and pair[1] is not quiet:
            alerts.append(alert("high", pair))
    alerts.sort(key=lambda a: (ALERT_ORDER[a["kind"]], a["at"] if a["at"] is not None else float("inf")))
    return {"row": dict(binding[1], short=name(*binding)), "blocked": blocked, "alerts": alerts[:2]}


def _balance(rows):
    money = [r for r in rows if r.get("pct") is None and r["label"] != RESETS
             and r.get("value") not in (None, "", "—")]
    if not money:
        return None
    r = money[0]
    label = {"Balance": "Credit balance"}.get(r["label"], r["label"])
    return {"value": r["value"], "label": label}


def _stale_reason(err):
    """Why a reading is old, in a word or two; the full error stays in the tooltip."""
    text = str(err or "").casefold()
    if any(term in text for term in ("expired", "signed out", "run grok", "run codex")):
        return "Sign-in expired"
    if "auth retry" in text or "auth temporarily" in text:
        return "Reconnecting"
    if "429" in text or "retry in" in text or "rate limit" in text:
        return "Rate limited"
    if "http 0" in text or "offline" in text or "timed out" in text:
        return "Offline"
    return ""


def _freshness(agent, ts, now=None):
    now = ts if now is None else now
    fresh = _freshness_kind(agent, ts)
    if fresh is not None:
        fresh["stale"] = now - float(fresh["at"] or now) > STALE_AFTER
    return fresh


def _freshness_kind(agent, ts):
    err = str(agent.get("err") or "")
    if agent.get("source") and not err:
        return {"kind": agent["source"], "at": agent.get("cached_at") or ts}
    # Grok's three-minute soft cache spares its login; the reading is healthy.
    if err == SOFT_CACHE:
        return None
    if err or agent.get("cached_at"):
        fresh = {"kind": "cached", "at": agent.get("cached_at") or ts}
        reason = _stale_reason(err)
        if reason:
            fresh["reason"] = reason
        return fresh
    return None


def _needs_sign_in(agent):
    reason = str(agent.get("err") or "").casefold()
    return agent.get("agent") == "Claude" and not agent.get("cached_at") and any(
        term in reason for term in ("signed out", "sign-in expired", "access token")
    )


def _inactive(agent):
    raw = agent.get("agent") or "Unknown"
    name = NAMES.get(raw, raw)
    reason = str(agent.get("err") or agent.get("_inert") or "not active").strip()
    if agent.get("api_id") in api_credentials.TARGETS:
        label, tooltip, action = reason[:1].upper() + reason[1:], reason, "api-settings"
    elif agent.get("api_id") == "runpod":
        label = reason[:1].upper() + reason[1:]
        tooltip = {
            "waiting for key": "Fleet reads the RunPod API key from " + str(runpod.key_path())
            + " (or RUNPOD_API_KEY). It appears there once XO's server has a working key.",
            "key rejected": "RunPod answered 401 Unauthorized: the key in " + str(runpod.key_path())
            + " is not valid. Replace it with a working key; Fleet picks it up on the next poll.",
        }.get(reason, "RunPod: " + reason)
        action = None
    elif agent.get("api_id") == venice.ID:
        label = reason[:1].upper() + reason[1:]
        tooltip = {
            "waiting for key": "Set VENICE_API_KEY, configure VENICE_API_KEY_FILE, or save a key in Windows Credential Manager.",
            "key rejected": "Venice rejected the API key. Replace it with a valid key.",
        }.get(reason, "Venice: " + reason)
        action = None
    elif _needs_sign_in(agent):
        label, tooltip, action = (
            "Signed out",
            "Claude Code is signed out, so there is no Claude usage to read. "
            "Sign in opens a console running claude auth login.",
            "claude-sign-in",
        )
    elif raw == "Grok" and any(t in reason.casefold() for t in ("run grok", "signed out", "expired")):
        label, tooltip, action = (
            "Sign-in expired" if "expired" in reason.casefold() else "Signed out",
            "Grok's own sign-in has lapsed; Fleet only reads it. "
            "Renew opens a console running grok, which signs in again.",
            "grok-renew",
        )
    else:
        lowered = reason.casefold()
        first = reason.split(" · ", 1)[0]
        label = (
            "Signed out" if "signed out" in lowered
            else "Not connected" if "credentials" in lowered
            else "Sign-in expired" if "expired" in lowered
            else "Not running" if "not running" in lowered or "closed" in lowered
            else "Off" if lowered in INERT
            else _stale_reason(reason)
            or first[:1].upper() + first[1:]
        )
        tooltip, action = reason, None
    return {"id": agent.get("api_id"), "name": name, "icon": _icon(raw), "mark": _mark(name), "label": label,
            "tooltip": tooltip, "action": action}


# Monthly API allowance that comes with each Claude plan, the plan's own price:
# Max 20x ($200) includes $200 of API usage, and so on.
CLAUDE_API_GRANTS = {"max 20x": 200, "max 5x": 100, "max": 100, "pro": 20}


def _money_value(text):
    try:
        return float(str(text or "").replace("$", "").replace(",", "").strip())
    except ValueError:
        return None


def _claude_api_credits(metrics, plan, now):
    """Turn the Claude API organization's month of spend into a dollar meter.

    Anthropic reports spend only, never a balance, so the allowance is the one
    that comes with the Claude plan. Spend is reported per UTC calendar month,
    so the meter resets on the 1st at 00:00 UTC.
    """
    grant = CLAUDE_API_GRANTS.get(str(plan or "").strip().casefold())
    month = next((m for m in metrics if m.get("label") == "This month"), None)
    spent = _money_value(month.get("extra")) if month else None
    if not grant or spent is None:
        return metrics
    today = next((m for m in metrics if str(m.get("label", "")).startswith("Today")), None)
    start = time.gmtime(now)
    begin = calendar.timegm((start.tm_year, start.tm_mon, 1, 0, 0, 0))
    year, mon = (start.tm_year + 1, 1) if start.tm_mon == 12 else (start.tm_year, start.tm_mon + 1)
    end = calendar.timegm((year, mon, 1, 0, 0, 0))
    used = min(max(spent, 0.0), grant)
    credits = {"label": fleet.API_CREDITS, "pct": round(used / grant * 100, 1), "resets": end,
               "extra": f"${grant - used:,.2f} of ${grant:,.0f} left", "window_seconds": end - begin,
               "amount": round(used, 2), "amount_total": float(grant), "since": float(begin)}
    spent_today = _money_value(today.get("extra")) if today else None
    if spent_today is not None:
        credits["today"] = spent_today
    return [credits] + [m for m in metrics if m is not month and m is not today]


def _gpu(info, fresh):
    """RunPod's balance, burn and pods for the panel; only the fields it draws.

    `alert` is the line the closed row shows: a running GPU, since that is the
    money leak, else a low balance. A cached reading never claims a GPU is
    running now; it says when it was last seen.
    """
    if not isinstance(info, dict):
        return None
    pods = [{key: pod.get(key) for key in ("name", "gpu", "count", "cost_hr", "running", "status", "uptime")}
            for pod in info.get("pods") or [] if isinstance(pod, dict)]
    running = [pod for pod in pods if pod.get("running")]
    out = {key: info.get(key) for key in ("balance", "spend_hr", "hours_left", "low", "today", "month")}
    out["pods"] = pods
    out["running"] = len(running)
    out["alert"] = "running" if running else "low" if info.get("low") else None
    out["stale"] = bool(fresh)
    return out


def build(data, ts, now=None, settings=None, usage=None, rates=None, accounts=None):
    """Turn collector output into the panel model (plain JSON-serialisable dict).

    usage: ledger.snapshot() for the API-equivalent figures; rates: {panel id:
    {limit label: percentage points per hour}} from Fleet's own readings.
    """
    now = time.time() if now is None else now
    settings = settings or {}
    rates = rates or {}
    data = _split_api_credits(data)
    cost_on = settings.get("cost") is not False
    hidden = {str(item).casefold() for item in settings.get("hidden") or []}
    providers, inactive, known = [], [], []
    claude_plan = next((a.get("plan") for a in data or [] if a.get("agent") == "Claude"), None)
    for agent in data or []:
        raw = agent.get("agent") or "Unknown"
        if agent.get("api_id") == "anthropic-admin":
            agent = dict(agent, metrics=_claude_api_credits(agent.get("metrics") or [], claude_plan, now))
        name = NAMES.get(raw, raw)
        pid = str(agent.get("api_id") or raw).casefold()
        if agent.get("known", True) and (agent.get("metrics") or agent.get("err")):
            known.append({"id": pid, "name": name, "hidden": pid in hidden})
        if pid in hidden:
            continue
        metrics = agent.get("metrics") or []
        inert = [metric for metric in metrics if inert_metric(metric)]
        shown = [metric for metric in metrics if not inert_metric(metric) and not zero_money(metric)]
        if shown and agent.get("configured") is not False:
            all_shown = shown
            if agent.get("compact") and name != "Antigravity":
                scored = [metric for metric in shown if metric.get("pct") is not None]
                shown = [max(scored, key=lambda m: m["pct"])] if scored else shown[:1]
            if name == "Antigravity":
                # Gemini is what Antigravity is used for: the closed card shows its
                # quota alone, like any single account. Claude & GPT and other
                # pools stay in the open section and the resets list.
                gemini = [metric for metric in shown if metric.get("group") == "Gemini"]
                if gemini and len(gemini) < len(shown):
                    shown = gemini
            fresh = _freshness(agent, ts, now)
            if fresh and fresh.get("reason") == "Sign-in expired":
                # Old numbers behind a dead login help nobody: offer the fix instead.
                inactive.append(_inactive(dict(agent, cached_at=None)))
                continue
            claude = agent.get("family") == "claude"
            groups = _groups(name, shown, claude)
            for group in groups:
                for row in group["rows"]:
                    row.update(_pace(row, now))
                    # Unique within the provider: Antigravity's families share labels.
                    row["key"] = (group["title"] + " " if group.get("title") else "") + row["label"]
                    # A rate from readings that stopped is history, not a pace.
                    rate = None if fresh else (rates.get(pid) or {}).get(row["key"])
                    row["rate"] = round(rate, 1) if isinstance(rate, (int, float)) and rate > 0 else None
            rows = [row for group in groups for row in group["rows"]]
            rings = _rings(name, groups)
            balance = None if rings else _balance(rows)
            if pid == venice.ID and balance and agent.get("venice_balance") is not None:
                balance["low"] = agent["venice_balance"] < venice.LOW_BALANCE
            all_groups = groups if all_shown is shown else _groups(name, all_shown, claude)
            if all_groups is not groups:
                for group in all_groups:
                    for row in group["rows"]:
                        row.update(_pace(row, now))
            providers.append({
                "id": pid,
                "name": name,
                "icon": _icon(raw),
                "mark": _mark(name),
                "plan": _plan(agent.get("plan")),
                "freshness": fresh,
                "detail": "" if agent.get("err") == SOFT_CACHE else str(agent.get("err") or ""),
                "groups": groups,
                "all_groups": all_groups,
                "kind": "rings" if rings else "balance" if balance else "rows",
                "rings": [{"label": _short(r["label"]), "pct": r["pct"], "reset_at": r["reset_at"],
                           "window": r["window"], "elapsed": r["elapsed"], "state": r["state"]} for r in rings],
                "headline": max((r["pct"] for r in rings), default=None),
                "caption": _caption(rows, rings, groups),
                "balance": balance,
                "meters": _meters(groups),
                "glance": _glance(groups),
                "note": next((str(m["note"]) for m in all_shown if m.get("note")), ""),
                "spend": _spend(pid, shown, usage) if cost_on else None,
                "gpu": _gpu(agent.get("runpod"), fresh),
                "account": {"mode": agent["account"]["mode"]}
                if pid in api_credentials.TARGETS and isinstance(agent.get("account"), dict)
                and agent["account"].get("mode") in ("spend", "connection") else None,
            })
        elif (agent.get("err") or inert) and agent.get("known", True):
            entry = dict(agent)
            if not entry.get("err") and inert:
                entry["_inert"] = str(inert[0].get("extra") or "off")
            inactive.append(_inactive(entry))
    # A running GPU is money leaving now: its row leads the money card and the tooltip.
    providers.sort(key=lambda provider: not (provider.get("gpu") or {}).get("alert"))
    fresh = sum(1 for provider in providers if provider["freshness"] is None)
    return {
        "schema": SCHEMA,
        "ts": ts,
        "built": now,
        "live": fresh,
        "cached": len(providers) - fresh,
        "providers": providers,
        "resets": _upcoming(providers, now),
        "tokens": _token_summary(providers, now),
        "inactive": inactive,
        "known": known,
        # Local history remains useful when a client is signed out. Never put
        # credentials or raw account payloads into this read-only dashboard data.
        "history": [{"id": pid, "name": "Claude Code" if pid == "claude" else "Codex",
                     "icon": _icon(pid), "mark": _mark(pid), "spend": spend}
                    for pid in LEDGER if pid not in hidden
                    for spend in [_spend(pid, [], usage) if cost_on else None] if spend],
        "coverage": {key: (usage.get("coverage") or {}).get(key)
                     for key in ("files", "pending_files", "skipped_zst", "updated", "since")}
                    if cost_on and usage else None,
        "api_accounts": [{"id": item["id"], "source": item.get("source", ""), "enabled": item.get("enabled") is not False}
                         for item in (accounts or []) if item.get("id") in api_credentials.SLOTS
                         and item.get("source", "") in ("", "windows", "environment")],
        "summary": _summary(usage, settings),
        "settings": {key: settings[key] for key in ("units", "tray_icon", "alerts", "cost") if key in settings},
    }
