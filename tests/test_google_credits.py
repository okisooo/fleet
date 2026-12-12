import tempfile
import unittest
from datetime import date
from pathlib import Path

import fleet
import google_credits
import panel_model


class GoogleCreditsTest(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.path = Path(folder.name) / "credits.csv"

    def read(self, rows):
        self.path.write_text(
            "Credit ID,Status,Currency,Remaining value,Start date,End date\n" + rows,
            encoding="utf-8-sig",
        )
        return google_credits.collect(self.path, fleet.M, date(2026, 12, 13))

    def test_expired_welcome_credit_and_past_grants_do_not_inflate_balance(self):
        result = self.read(
            "trial,Expired,€,256.75,2025-10-29,2025-10-30\n"
            "old,Available,€,19.00,2026-01-01,2026-12-12\n"
            "a,Available,€,9.11,2026-12-12,2027-07-23\n"
            "b,Available,€,9.11,2026-12-12,2027-07-23\n"
            "c,Available,€,1.03,2026-12-12,2027-02-23\n"
        )
        card = panel_model.build([result], 1)["providers"][0]
        self.assertIsNone(card["glance"])
        self.assertEqual(card["balance"]["value"], "€19.25")
        rows = card["groups"][0]["rows"]
        self.assertEqual([(r["label"], r["value"]) for r in rows[1:]],
                         [("Expires 2027-02-23", "€1.03"), ("Expires 2027-07-23", "€18.22")])

    def test_ambiguous_exports_never_show_a_partial_total(self):
        first = "a,Available,€,9.11,2026-12-12,2027-07-23\n"
        for bad in (first, first.replace("a,", "b,").replace("€", "$"), "b,Available,€"):
            with self.subTest(bad=bad):
                result = self.read(first + bad)
                self.assertTrue(result["err"])
                self.assertFalse(result["metrics"])
