import json
import os
import tempfile
import unittest
from pathlib import Path
from unittest import mock

import alerts
import fleet
import panel_model
import runpod
import tray_glyph

NOW = 1_765_200_000.0  # 2025-12-08 13:20 UTC
KEY = "rpa_TESTKEY_should_never_leak"


def _pods(running=True):
    return [
        {"id": "a1", "name": "xo-vllm", "desiredStatus": "RUNNING" if running else "EXITED", "costPerHr": 0.69,
         "gpuCount": 1, "machine": {"gpuDisplayName": "RTX 4090"},
         "runtime": {"uptimeInSeconds": 4320} if running else None},
        {"id": "b2", "name": "old-pod", "desiredStatus": "EXITED", "costPerHr": 0.34, "gpuCount": 2,
         "machine": {"gpuDisplayName": "RTX A5000"}, "runtime": None},
    ]


def fake_http(balance=23.4, spend=0.71, running=True, status=200, billing_status=200, calls=None):
    def http(method, url, headers, body=None, timeout=10):
        if calls is not None:
            calls.append((method, url, dict(headers), body))
        query = body["query"]
        if "billing" in query:
            if billing_status != 200:
                return billing_status, {}, b""
            summary = [
                {"time": "2025-12-01T00:00:00.000Z", "gpuCloudAmount": 4.0, "storageAmount": 0.25,
                 "serverlessAmount": 0, "runpodEndpointAmount": None},
                {"time": "2025-12-08T00:00:00.000Z", "gpuCloudAmount": "1.10", "storageAmount": 0.1,
                 "serverlessAmount": 0, "runpodEndpointAmount": 0},
                {"time": "2025-11-30T00:00:00.000Z", "gpuCloudAmount": 99.0},  # last month
            ]
            return 200, {}, json.dumps({"data": {"myself": {"billing": {"summary": summary}}}}).encode()
        if status == 401:
            return 401, {}, b'{"error":{}}'
        if status != 200:
            return status, {}, b""
        payload = {"data": {"myself": {"clientBalance": balance, "currentSpendPerHr": spend,
                                       "pods": _pods(running)}}}
        return 200, {}, json.dumps(payload).encode()
    return http


class KeyTests(unittest.TestCase):
    def setUp(self):
        self.dir = tempfile.TemporaryDirectory()
        self.addCleanup(self.dir.cleanup)
        self.path = Path(self.dir.name) / "secrets" / "runpod-api-key.txt"
        env = mock.patch.dict(os.environ, {"RUNPOD_API_KEY_FILE": str(self.path)}, clear=False)
        env.start()
        self.addCleanup(env.stop)
        os.environ.pop("RUNPOD_API_KEY", None)
        registry = mock.patch("apikeys._get_registry_env", return_value=None)
        registry.start()
        self.addCleanup(registry.stop)

    def test_a_missing_or_empty_key_file_waits_for_the_key(self):
        self.assertEqual(runpod.read_key(), (None, runpod.WAITING))
        self.path.parent.mkdir()
        self.path.write_text("\n  \n", encoding="utf-8")
        self.assertEqual(runpod.read_key(), (None, runpod.WAITING))
        out = runpod.collect(fake_http(), fleet.M, now=NOW)
        self.assertEqual(out["err"], runpod.WAITING)
        self.assertEqual(out["metrics"], [])

    def test_the_first_line_is_the_key_without_bom_or_whitespace(self):
        self.path.parent.mkdir()
        self.path.write_text("﻿  " + KEY + "  \r\n", encoding="utf-8")
        self.assertEqual(runpod.read_key(), (KEY, ""))


class CollectTests(unittest.TestCase):
    def setUp(self):
        patch = mock.patch("runpod.read_key", return_value=(KEY, ""))
        patch.start()
        self.addCleanup(patch.stop)
        runpod._billing_cache.update(credential=None, at=0.0, month=None, value=None)

    def test_balance_burn_pods_and_billing(self):
        calls = []
        out = runpod.collect(fake_http(calls=calls), fleet.M, now=NOW)
        self.assertEqual(out["err"], "")
        info = out["runpod"]
        self.assertEqual((info["balance"], info["spend_hr"], info["running"]), (23.4, 0.71, 1))
        self.assertEqual(info["pods"][0]["gpu"], "RTX 4090")
        self.assertTrue(info["pods"][0]["running"])
        self.assertEqual(info["pods"][0]["uptime"], 4320)
        self.assertEqual(info["hours_left"], 33.0)
        self.assertFalse(info["low"])
        # This month's daily buckets only; today's is the one stamped today (UTC).
        self.assertEqual((info["today"], info["month"]), (1.2, 5.45))
        self.assertEqual(calls[0][2]["Authorization"], "Bearer " + KEY)
        self.assertEqual(calls[0][1], runpod.URL)
        # The key goes in the header only, never into the reading.
        self.assertNotIn(KEY, json.dumps(out))

    def test_a_rejected_key_reads_key_rejected(self):
        out = runpod.collect(fake_http(status=401), fleet.M, now=NOW)
        self.assertEqual(out["err"], runpod.REJECTED)
        self.assertNotIn("runpod", out)

        def anonymous(method, url, headers, body=None, timeout=10):
            return 200, {}, b'{"data":{"myself":null}}'
        self.assertEqual(runpod.collect(anonymous, fleet.M, now=NOW)["err"], runpod.REJECTED)

    def test_billing_failure_keeps_balance_and_pods(self):
        out = runpod.collect(fake_http(billing_status=500), fleet.M, now=NOW)
        self.assertEqual(out["err"], "")
        self.assertNotIn("today", out["runpod"])
        self.assertEqual(out["runpod"]["balance"], 23.4)

    def test_an_empty_billing_summary_shows_no_spend_rather_than_zero(self):
        self.assertIsNone(runpod.parse_billing({"billing": {"summary": []}}, NOW))
        older = [{"time": "2025-12-03T00:00:00.000Z", "gpuCloudAmount": 2.0}]
        self.assertEqual(runpod.parse_billing({"billing": {"summary": older}}, NOW), (None, 2.0))

    def test_low_balance_by_amount_or_by_hours_left(self):
        self.assertTrue(runpod.summarize(3.0, 0.0, [])["low"])
        self.assertTrue(runpod.summarize(4.0 * 6 - 1, 4.0, [])["low"])
        self.assertFalse(runpod.summarize(40.0, 0.69, [])["low"])


class FallbackTests(unittest.TestCase):
    def setUp(self):
        self.dir = tempfile.TemporaryDirectory()
        self.addCleanup(self.dir.cleanup)
        for patch in (mock.patch("runpod.read_key", return_value=(KEY, "")),
                      mock.patch.object(fleet, "CACHE", Path(self.dir.name))):
            patch.start()
            self.addCleanup(patch.stop)
        runpod._billing_cache.update(credential=None, at=0.0, month=None, value=None)

    def poll(self, http):
        with mock.patch.object(fleet, "_http", http):
            return fleet.api_runpod()

    def test_offline_shows_the_last_reading_but_a_rejected_key_does_not(self):
        self.assertEqual(self.poll(fake_http())["err"], "")
        self.assertNotIn(KEY, (Path(self.dir.name) / "api_runpod_last.json").read_text())
        cached = self.poll(fake_http(status=0))
        self.assertTrue(cached["cached_at"])
        self.assertEqual(cached["runpod"]["balance"], 23.4)
        self.assertIn("offline", cached["err"])
        rejected = self.poll(fake_http(status=401))
        self.assertEqual((rejected["err"], rejected["metrics"]), (runpod.REJECTED, []))


class PanelTests(unittest.TestCase):
    def setUp(self):
        patch = mock.patch("runpod.read_key", return_value=(KEY, ""))
        patch.start()
        self.addCleanup(patch.stop)
        runpod._billing_cache.update(credential=None, at=0.0, month=None, value=None)

    def model(self, out, others=()):
        model = panel_model.build(list(others) + [out], NOW, now=NOW)
        json.dumps(model)
        return model

    def test_a_running_gpu_leads_the_money_card_and_the_tooltip(self):
        openrouter = {"agent": "OpenRouter", "api_id": "openrouter", "plan": "", "err": "", "compact": True,
                      "metrics": [fleet.M("Balance", extra="$9.00")]}
        model = self.model(runpod.collect(fake_http(), fleet.M, now=NOW), [openrouter])
        provider = model["providers"][0]
        self.assertEqual(provider["id"], "runpod")
        self.assertIsNone(provider["glance"])  # the money card, not Accounts
        self.assertEqual(provider["gpu"]["alert"], "running")
        self.assertEqual(provider["gpu"]["running"], 1)
        self.assertFalse(provider["gpu"]["stale"])
        tip = tray_glyph.tooltip(model, {})
        self.assertTrue(tip.startswith("RunPod  RTX 4090 on · $0.71/h"), tip)

    def test_idle_low_balance_warns(self):
        model = self.model(runpod.collect(fake_http(balance=2.5, spend=0.01, running=False), fleet.M, now=NOW))
        gpu = model["providers"][0]["gpu"]
        self.assertEqual((gpu["alert"], gpu["running"], gpu["low"]), ("low", 0, True))
        self.assertIn("RunPod  $2.50 low", tray_glyph.tooltip(model, {}))

    def test_missing_and_rejected_keys_are_inactive_rows(self):
        for err, label in ((runpod.WAITING, "Waiting for key"), (runpod.REJECTED, "Key rejected")):
            out = dict(agent="RunPod", api_id="runpod", plan="", metrics=[], err=err)
            model = self.model(out)
            self.assertEqual(model["providers"], [])
            row = model["inactive"][0]
            self.assertEqual((row["name"], row["label"]), ("RunPod", label))
            self.assertIn("runpod-api-key", row["tooltip"])


class AlertTests(unittest.TestCase):
    def model(self, balance=23.4, running=True, uptime=4320, stale=False):
        pods = [{"name": "xo-vllm", "gpu": "RTX 4090", "count": 1, "cost_hr": 0.69, "running": running,
                 "status": "Running", "uptime": uptime if running else None}]
        info = runpod.summarize(balance, 0.71 if running else 0.01, pods)
        gpu = panel_model._gpu(info, {"kind": "cached"} if stale else None)
        return {"providers": [{"id": "runpod", "name": "RunPod", "groups": [], "gpu": gpu}]}

    def test_low_balance_alerts_once_until_it_recovers(self):
        current = {"alerts": True}
        found, state = alerts.evaluate(self.model(balance=3.0, running=False), current, {}, now=NOW)
        self.assertEqual([title for title, _ in found], ["RunPod balance is low"])
        found, state = alerts.evaluate(self.model(balance=2.0, running=False), current, state, now=NOW + 60)
        self.assertEqual(found, [])
        _, state = alerts.evaluate(self.model(balance=50.0, running=False), current, state, now=NOW + 120)
        found, _ = alerts.evaluate(self.model(balance=3.0, running=False), current, state, now=NOW + 180)
        self.assertEqual(len(found), 1)

    def test_a_long_run_alerts_once_per_run(self):
        current = {"alerts": True}
        found, state = alerts.evaluate(self.model(uptime=3600), current, {}, now=NOW)
        self.assertEqual(found, [])
        found, state = alerts.evaluate(self.model(uptime=7300), current, state, now=NOW + 3700)
        self.assertEqual(len(found), 1)
        self.assertIn("RTX 4090 has run for 2 h", found[0][0])
        found, state = alerts.evaluate(self.model(uptime=7900), current, state, now=NOW + 4300)
        self.assertEqual(found, [])
        # Stopped, then started again: a new run.
        _, state = alerts.evaluate(self.model(running=False), current, state, now=NOW + 5000)
        found, _ = alerts.evaluate(self.model(uptime=7300), current, state, now=NOW + 20000)
        self.assertEqual(len(found), 1)

    def test_a_cached_reading_never_alerts(self):
        found, _ = alerts.evaluate(self.model(balance=1.0, uptime=9000, stale=True), {"alerts": True}, {}, now=NOW)
        self.assertEqual(found, [])


if __name__ == "__main__":
    unittest.main()
