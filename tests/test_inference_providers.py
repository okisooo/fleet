"""Read-only billing and GPU telemetry, with no live service calls."""
import json
import unittest
from unittest import mock
from urllib.parse import parse_qs, urlparse

import apikeys
import fleet
import panel_model


KEY = "mock-credential"


def response(payload, status=200):
    return status, {}, json.dumps(payload).encode()


class InferenceProviderTests(unittest.TestCase):
    def collect(self, provider, http):
        with mock.patch.object(apikeys, "_first_env", return_value=(None, None)), \
                mock.patch.object(apikeys.api_credentials, "read", return_value=KEY):
            spec = next(spec for spec in apikeys.enabled_specs({}) if spec["id"] == provider)
            return apikeys.collect(spec, http, fleet._header, fleet.M)

    def test_vast_prefers_credit_and_totals_running_instances_across_pages(self):
        http = mock.Mock(side_effect=[
            response({"credit": 0, "balance": 80}),
            response({"instances": [{"actual_status": "running", "dph_total": "0.1245"},
                                    {"actual_status": "stopped", "dph_total": 2}],
                      "next_token": "next+/="}),
            response({"instances": [{"actual_status": "running", "dph_total": 0.21}],
                      "next_token": None}),
        ])
        result = self.collect("vast", http)
        calls = [call.args for call in http.call_args_list]
        self.assertEqual([call[0] for call in calls], ["GET", "GET", "GET"])
        self.assertEqual(calls[0][1], "https://console.vast.ai/api/v0/users/current/")
        instance_url = urlparse(calls[1][1])
        self.assertEqual((instance_url.netloc, instance_url.path), ("console.vast.ai", "/api/v1/instances"))
        self.assertEqual(parse_qs(instance_url.query), {"select_filters": ['{"actual_status":{"eq":"running"}}']})
        self.assertEqual(parse_qs(urlparse(calls[2][1]).query)["after_token"], ["next+/="])
        self.assertEqual(result["err"], "")
        self.assertEqual([(m["label"], m["extra"]) for m in result["metrics"]],
                         [("Balance", "$0.00"), ("Running instances", "2"), ("Running spend", "$0.3345/h")])

    def test_vast_keeps_balance_when_instance_page_fails(self):
        http = mock.Mock(side_effect=[response({"balance": 10}),
                                     response({"instances": [], "next_token": "next"}),
                                     response({}, status=403)])
        result = self.collect("vast", http)
        self.assertEqual([(m["label"], m["extra"]) for m in result["metrics"]], [("Balance", "$10.00")])
        self.assertEqual(result["err"], "Instances: http 403")

    def test_vast_empty_instances_shows_zero_count_and_spend(self):
        http = mock.Mock(side_effect=[response({"balance": 10}), response({"instances": []})])
        result = self.collect("vast", http)
        self.assertEqual([m["extra"] for m in result["metrics"]], ["$10.00", "0", "$0.0000/h"])
        panel = panel_model.build([result], ts=100, now=100)
        row = panel["providers"][0]
        self.assertEqual(row["balance"]["value"], "$10.00")
        self.assertEqual([(m["label"], m["value"]) for g in row["all_groups"] for m in g["rows"]],
                         [("Balance", "$10.00"), ("Running instances", "0"), ("Running spend", "$0.0000/h")])

    def test_vast_missing_price_keeps_count_without_a_false_zero(self):
        http = mock.Mock(side_effect=[response({"balance": 10}),
                                     response({"instances": [{"actual_status": "running"}]})])
        result = self.collect("vast", http)
        self.assertEqual([m["extra"] for m in result["metrics"]], ["$10.00", "1"])
        self.assertEqual(result["err"], "Instances: missing hourly price")
