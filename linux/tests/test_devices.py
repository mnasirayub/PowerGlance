import re
import unittest
from pathlib import Path

from powerglance import devices as dv
from powerglance.core import Reading

ROOT = Path(__file__).resolve().parents[2]


class Wire(unittest.TestCase):
    def test_ffb5(self):
        self.assertEqual(dv.parse_ffb5(bytes((0xB5, 1, 1, 0x38, 0xD4, 0x58, 9, 0x10))), 56)  # a real reply from 09DA:0025
        for bad in ((0xB5, 0x67, 0x83, 0xC6), (0xB5, 1, 1, 101), (0xB5, 1, 1)):
            self.assertIsNone(dv.parse_ffb5(bytes(bad)))

    def test_razer(self):
        b = dv.razer_request(0x1F, 0x80)
        self.assertEqual((len(b), b[2], b[6], b[7], b[8], b[89]), (91, 0x1F, 2, 7, 0x80, 2 ^ 7 ^ 0x80))
        self.assertFalse(dv.razer_ok(b, 0x80))
        b[1], b[10] = 2, 128
        self.assertFalse(dv.razer_ok(b, 0x80))
        b[89] = dv.razer_checksum(b)
        self.assertTrue(dv.razer_ok(b, 0x80))

    def test_bluetooth_class(self):
        self.assertEqual([dv.kind_from_bluetooth_class(c) for c in (0x240404, 0x002580, 0x002540, 0x5A020C)], ["headphones", "mouse", "keyboard", "phone"])

    def test_descriptor(self):
        mouse = bytes.fromhex("05010902A1010901A100050919012903C0C0")
        vendor = bytes.fromhex("06B5FF0901A10185B50902950781 02C0".replace(" ", ""))
        self.assertEqual(dv.top_level_usages(mouse + vendor), [(1, 2), (0xFFB5, 1)])
        self.assertEqual(dv.top_level_usages(b"\xfe"), [])
        self.assertEqual(dv.kind_of([(1, 6), (1, 2)]), "mouse")

    def test_same_models_as_windows(self):
        source = (ROOT / "src/Devices.cs").read_text(encoding="utf-8")
        models = {int(p, 16): int(t, 16) for t, pids in re.findall(r"add\((0x\w+), new\[\] \{([^}]*)\}", source) for p in re.findall(r"0x(\w+)", pids)}
        self.assertEqual(dv.RAZER_MODELS, models)

    def test_udev_rules_cover_every_queried_device(self):
        rules = (ROOT / "packaging/linux/60-powerglance.rules").read_text(encoding="utf-8")
        allowed = {(int(v, 16), int(p, 16)) for v, pids in re.findall(r'idVendor\}=="(\w+)", ATTRS\{idProduct\}=="([\w|]+)"', rules) for p in pids.split("|")}
        self.assertEqual(allowed, set(dv.FFB5_KNOWN) | {(0x1532, p) for p in dv.RAZER_MODELS})


class System(unittest.TestCase):
    def test_upower(self):
        base = {"PowerSupply": False, "IsPresent": True, "Type": 5, "Model": "MX Master", "Serial": "ab-cd", "NativePath": "hidpp_battery_0", "State": 2, "BatteryLevel": 1}
        r = dv.upower_reading({**base, "Percentage": 55.0})
        self.assertEqual((r.id, r.kind, r.percent, r.source), ("up-ab-cd", "mouse", 55, "USB receiver"))
        r = dv.upower_reading({**base, "Percentage": 55.0, "BatteryLevel": 6})
        self.assertEqual((r.percent, r.coarse), (None, "Medium"))
        self.assertFalse(dv.upower_reading({**base, "Percentage": 0.0, "State": 0}).has_level)
        self.assertTrue(dv.upower_reading({**base, "Percentage": 40.0, "State": 1}).charging)
        self.assertIsNone(dv.upower_reading({**base, "Type": 2, "PowerSupply": True}))  # the laptop's own battery

    def test_bluetooth_device_is_listed_once(self):
        up = dv.upower_reading({"Type": 17, "Model": "", "Serial": "AA:BB:CC:DD:EE:0F", "NativePath": "/org/bluez/hci0/dev_AA_BB_CC_DD_EE_0F", "Percentage": 70.0, "State": 2})
        bz = dv.bluez_reading("/org/bluez/hci0/dev_AA_BB_CC_DD_EE_0F", {"org.bluez.Device1": {"Connected": True, "Alias": "Buds", "Class": 0x240404}})
        r, = dv.merge([up, bz])
        self.assertEqual((r.id, r.name, r.percent), ("bt-AABBCCDDEE0F", "Buds", 70))

    def test_bluez(self):
        device = {"org.bluez.Device1": {"Connected": True, "Name": "Pad", "Icon": "input-gaming"}, "org.bluez.Battery1": {"Percentage": 33}}
        r = dv.bluez_reading("/org/bluez/hci0/dev_AA_BB_CC_DD_EE_0F", device)
        self.assertEqual((r.kind, r.percent), ("gamepad", 33))
        device["org.bluez.Device1"]["Connected"] = False
        self.assertIsNone(dv.bluez_reading("/x", device))

    def test_one_failing_reader_does_not_hide_the_others(self):
        saved = dv.read_upower, dv.read_bluez, dv.hid_nodes, dv.kernel_claimed
        def restore():
            dv.read_upower, dv.read_bluez, dv.hid_nodes, dv.kernel_claimed = saved
        self.addCleanup(restore)
        def broken():
            raise OSError("no service")
        dv.read_upower, dv.read_bluez, dv.hid_nodes, dv.kernel_claimed = broken, lambda: [Reading("x", percent=5)], list, set
        log = []
        self.assertEqual([r.name for r in dv.scan(log.append)], ["Wireless device"])
        self.assertTrue(any("OSError: no service" in line for line in log))


if __name__ == "__main__":
    unittest.main()
