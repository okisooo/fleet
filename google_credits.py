"""Google Cloud promotional credits from the Billing > Credits CSV export."""
import csv
from collections import defaultdict
from datetime import date
from decimal import Decimal, InvalidOperation


def collect(path, metric, today=None):
    today = today or date.today()
    result = dict(agent="Google Cloud", api_id="google-cloud", plan="", metrics=[], err="")
    expiries = defaultdict(Decimal)
    seen = set()
    currency = None
    try:
        with path.open(encoding="utf-8-sig", newline="") as stream:
            exported = date.fromtimestamp(path.stat().st_mtime)
            rows = csv.DictReader(stream)
            required = {"Status", "Currency", "Remaining value", "Credit ID", "Start date", "End date"}
            if not required.issubset(rows.fieldnames or []):
                raise ValueError
            for row in rows:
                if row["Status"] in ("Expired", "Used", "Exhausted", "Fully used"):
                    continue
                if row["Status"] != "Available":
                    raise ValueError
                start = date.fromisoformat(row["Start date"])
                end = date.fromisoformat(row["End date"])
                if start > end:
                    raise ValueError
                unit = row["Currency"].strip()
                amount = Decimal(row["Remaining value"])
                credit_id = row["Credit ID"]
                if not unit or currency not in (None, unit) or not credit_id or credit_id in seen:
                    raise ValueError
                if not amount.is_finite() or amount < 0:
                    raise ValueError
                currency = unit
                seen.add(credit_id)
                if amount and start <= today <= end:
                    expiries[end] += amount
            if rows.line_num <= 1:
                raise ValueError
    except (OSError, csv.Error, ValueError, InvalidOperation, TypeError, AttributeError):
        return dict(result, err="Check the Google Cloud credits CSV")

    total = sum(expiries.values())
    prefix = currency or ""
    if prefix.isalpha():
        prefix += " "
    value = f"{prefix}{total:,.2f}"
    result["metrics"] = [
        dict(metric(f"CSV {exported.isoformat()}", extra=value), keep_zero=True),
        *[metric(f"Expires {end.isoformat()}", extra=f"{prefix}{amount:,.2f}")
          for end, amount in sorted(expiries.items())],
    ]
    return result
