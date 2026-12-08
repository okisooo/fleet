import json
import unittest
from unittest import mock

import elevenlabs
import fleet
import panel_model

KEY = "sk_TESTKEY_should_never_leak"


def fake_http(status=200, payload=None, body=None):
    def http(method, url, headers, body_=None, timeout=10):
        assert headers["xi-api-key"] == KEY
        data = body if body is not None else json.dumps(payload or {
            "tier": "creator", "character_count": 12_345, "character_limit": 100_000,
            "next_character_count_reset_unix": 1_797_672_089}).encode()
        return status, {}, data
    return http


class ElevenLabsTest(unittest.TestCase):
    def setUp(self):
        patcher = mock.patch.object(elevenlabs, "read_key", return_value=KEY)
        patcher.start()
        self.addCleanup(patcher.stop)

    def test_reads_characters_percent_and_reset(self):
        out = elevenlabs.collect(fake_http(), fleet.M)
        self.assertEqual(out["plan"], "Creator")
        monthly, chars = out["metrics"]
        self.assertEqual(monthly["pct"], 12.3)
        self.assertEqual(monthly["resets"], 1_797_672_089)
        self.assertEqual(chars["extra"], "12.3k / 100k")
        provider = panel_model.build([out], 1_797_000_000)["providers"][0]
        self.assertEqual(provider["kind"], "rings")
        self.assertEqual(provider["rings"][0]["reset_at"], 1_797_672_089)
        self.assertNotIn(KEY, json.dumps(out))

    def test_scoped_key_without_user_read_says_so(self):
        body = b'{"detail":{"status":"missing_permissions","message":"needs user_read"}}'
        out = elevenlabs.collect(fake_http(401, body=body), fleet.M)
        self.assertEqual(out["err"], elevenlabs.NO_PERMISSION)
        self.assertEqual(elevenlabs.collect(fake_http(401, body=b"{}"), fleet.M)["err"], elevenlabs.REJECTED)

    def test_missing_limit_is_an_error_not_zero(self):
        out = elevenlabs.collect(fake_http(payload={"character_count": 5, "character_limit": 0}), fleet.M)
        self.assertEqual(out["metrics"], [])
        self.assertTrue(out["err"])


if __name__ == "__main__":
    unittest.main()
