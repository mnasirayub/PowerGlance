import os
import tempfile
import unittest
from datetime import datetime, timedelta

from powerglance.core import AlertTracker, Reading, Store, describe_left, severity, time_left

NOW = datetime(2026, 12, 28, 19, 40)


class Logic(unittest.TestCase):
    def test_alerts_once_per_threshold(self):
        a = AlertTracker()
        self.assertEqual([a.update(p, False, 20) for p in (56, 20, 18, 9, 5, 3)], [False, True, False, True, True, False])
        self.assertFalse(a.update(6, True, 20))
        self.assertTrue(a.update(15, False, 20))

    def test_severity(self):
        self.assertEqual([severity(f, 20) for f in (0.21, 0.2, 0.1)], [0, 1, 2])

    def test_forecast_ignores_old_battery(self):
        points = [(NOW - timedelta(days=d), p) for d, p in ((20, 10), (10, 100), (5, 90), (0, 80))]
        self.assertAlmostEqual(time_left(points, NOW).total_seconds() / 86400, 40, places=2)
        self.assertIsNone(time_left(points[1:2], NOW))
        self.assertIsNone(time_left([], NOW))

    def test_forecast_words(self):
        self.assertEqual(describe_left(timedelta(days=12)), "About 12 days left")
        self.assertEqual(describe_left(timedelta(hours=1)), "About 1 hour left")


class Storage(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.folder = os.path.join(temp.name, "data")

    @staticmethod
    def mouse(level):
        return Reading("m", "Mouse", "mouse", level, source="USB receiver")

    def write_state(self, text):
        os.makedirs(self.folder, exist_ok=True)
        with open(os.path.join(self.folder, "state.json"), "w", encoding="utf-8") as f:
            f.write(text)

    def test_round_trip(self):
        s = Store(self.folder)
        self.assertEqual(s.apply([self.mouse(50)], NOW - timedelta(days=2)), [])
        self.assertEqual(len(s.apply([self.mouse(15)], NOW)), 1)
        s.devices[0].custom_name = "Desk"
        s.alert_at = 30
        s.save()
        with open(s.history_file, "a", encoding="utf-8") as f:
            f.write("broken line\n")
        s = Store(self.folder)
        d, = s.devices
        self.assertEqual((d.display_name, d.percent, d.kind, len(d.history), d.last_seen, s.alert_at), ("Desk", 15, "mouse", 2, NOW, 30))
        s.apply([self.mouse(None)], NOW + timedelta(minutes=5))
        self.assertEqual((d.online, d.percent, s.silent), (False, 15, []))
        self.assertEqual(d.describe(NOW), "Asleep or off, last read 19:40")
        s.apply([], NOW + timedelta(days=31))
        self.assertEqual(s.devices, [])
        self.assertEqual(sorted(os.listdir(self.folder)), ["history.csv", "state.json"])

    def test_damaged_files_are_survived(self):
        for text in ("{not json", "[]", '{"devices": 5, "alert_at": "x"}', '{"devices": [{"id": "x"}, 3, null]}',
                     '{"devices": [{"id": "x", "percent": "9", "last_seen": "2026-01-01"}]}'):
            with self.subTest(text):
                self.write_state(text)
                s = Store(self.folder)
                self.assertEqual((s.devices, s.alert_at), ([], 20))

    def test_order(self):
        s = Store(self.folder)
        s.apply([Reading("a", "A", percent=80), Reading("b", "B", coarse="Low"), Reading("c", "C", percent=50), Reading("d", "D")], NOW)
        self.assertEqual([d.id for d in s.sorted()], ["b", "c", "a"])
        self.assertEqual([r.id for r in s.silent], ["d"])


if __name__ == "__main__":
    unittest.main()
