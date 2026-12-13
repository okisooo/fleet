import json
import os
import tempfile
import unittest
from datetime import datetime
from pathlib import Path
from unittest.mock import Mock, patch

import alerts
import fleet
import panel_model
import venice

FIXTURE_CREDENTIAL = "venice-fixture"


def at(value):
    return datetime.fromisoformat(value + "+00:00").timestamp()


def reply(usd, diem=0, bundled=0):
    return 200, {}, json.dumps({
        "data": {"balances": {"USD": usd, "DIEM": diem, "BUNDLED_CREDITS": bundled},
                 "rateLimits": [{"ignore": "this"}]},
    })


class VeniceTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        root = Path(temp.name)
        self.cache = root / "balance.json"
        self.key_path = root / "key.txt"
        env = patch.dict(os.environ, {"VENICE_API_KEY_FILE": str(self.key_path)}, clear=True)
        self.addCleanup(env.stop)
        env.start()
        registry = patch("apikeys._get_registry_env", return_value=None)
        self.addCleanup(registry.stop)
        registry.start()

    def test_balance_parsing_and_nonzero_extra_credits(self):
        self.key_path.write_text("test-file-key\n")
        http = Mock(return_value=reply(4.933, 1.25))
        out = venice.collect(http, fleet.M, self.cache)
        http.assert_called_once_with("GET", venice.URL,
                                     {"Authorization": "Bearer test-file-key", "Accept": "application/json"},
                                     timeout=10)
        self.assertEqual([(m["label"], m["extra"]) for m in out["metrics"]],
                         [("Balance", "$4.93"), ("Today", "$0.00"), ("This month", "$0.00"), ("DIEM", "1.25")])
        self.assertNotIn("test-file-key", self.cache.read_text())
        self.assertIsNone(venice.parse_balances({"data": {"balances": {"USD": True}}}))

    def test_saved_key_with_no_explicit_environment_or_file(self):
        with patch("api_credentials.read", return_value=FIXTURE_CREDENTIAL) as read:
            with patch.dict(os.environ, {}, clear=True):
                self.assertTrue(venice.configured())
                self.assertEqual(venice.read_key(), (FIXTURE_CREDENTIAL, ""))
                read.assert_called_with("venice")
            self.key_path.write_text("explicit-fixture")
            self.assertEqual(venice.read_key(), ("explicit-fixture", ""))

    def test_unconfigured_machine_does_not_use_an_implicit_key_file(self):
        with patch.dict(os.environ, {}, clear=True), patch("api_credentials.read", return_value=None):
            self.assertFalse(venice.configured())
            self.assertEqual(venice.read_key(), (None, "waiting for key"))

    def test_top_up_advances_baseline_and_utc_periods_roll_over(self):
        with patch.dict(os.environ, {"VENICE_API_KEY": FIXTURE_CREDENTIAL}):
            http = Mock(side_effect=[reply(5), reply(4), reply(10), reply(8), reply(7), reply(6)])
            for balance_time, expected in (
                ("2026-12-30T12:00", ("$0.00", "$0.00")),
                ("2026-12-30T12:01", ("$1.00", "$1.00")),
                ("2026-12-30T12:02", ("$1.00", "$1.00")),
                ("2026-12-30T12:03", ("$3.00", "$3.00")),
                ("2026-12-31T00:00", ("$1.00", "$4.00")),
                ("2027-01-01T00:00", ("$1.00", "$1.00")),
            ):
                result = venice.collect(http, fleet.M, self.cache, now=at(balance_time))
                self.assertEqual(tuple(m["extra"] for m in result["metrics"][1:3]), expected)

    def test_missing_and_rejected_key_show_status(self):
        http = Mock(return_value=(401, {}, b'{"message":"test-file-key"}'))
        missing = venice.collect(http, fleet.M, self.cache)
        http.assert_not_called()
        self.key_path.write_text("test-file-key")
        rejected = venice.collect(http, fleet.M, self.cache)
        for result, status in ((missing, "Waiting for key"), (rejected, "Key rejected")):
            row = panel_model._inactive(result)
            self.assertEqual((row["id"], row["label"]), ("venice", status))
            self.assertNotIn("test-file-key", json.dumps(row))
        self.assertFalse(self.cache.exists())

    def test_pacing_includes_failures_and_manual_refresh(self):
        fetch = Mock(return_value={"metrics": [], "err": "key rejected"})
        with patch.object(fleet, "_LIVE", {}), patch("fleet.time.monotonic", side_effect=[0, 59, 60]):
            for _ in range(3):
                fleet._paced("api_venice", fetch, force=True)
        self.assertEqual(fetch.call_count, 2)

    def test_low_balance_alert_uses_exact_threshold_and_rearms(self):
        self.key_path.write_text("test-file-key")
        state = {}
        for balance, count in ((1.0, 0), (0.999, 1), (0.50, 0), (1.0, 0), (0.75, 1)):
            reading = venice.collect(Mock(return_value=reply(balance)), fleet.M, self.cache)
            model = panel_model.build([reading], ts=at("2026-12-10T00:00"))
            self.assertEqual(model["providers"][0]["balance"]["low"], balance < 1.0)
            sent, state = alerts.evaluate(model, {}, state)
            self.assertEqual([title for title, _ in sent], ["Venice balance is low"] * count)
