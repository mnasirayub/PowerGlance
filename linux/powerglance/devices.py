"""Device access: finds wireless devices and reads their battery level. Nothing here changes device settings.

Most devices are read by the Linux kernel and UPower. The two receiver families those do not know
(A4Tech/Inphic and Razer) are asked directly through hidraw, with the same requests as src/Devices.cs.
"""
import errno
import glob
import os
import re
import select
import time

from .core import Reading

RAZER_LENGTH = 91
FFB5_KNOWN = {(0x09DA, 0x0025): "A4Tech wireless mouse", (0x1EA7, 0x0064): "Inphic wireless mouse"}
RAZER_MODELS = {pid: transaction for transaction, pids in {
    0x3F: (0x59, 0x5A, 0x72, 0x73, 0x7C, 0x7D, 0x25A),
    0x1F: (0x8F, 0x90, 0x88, 0x86, 0x6F, 0x70, 0x62, 0x94, 0xE0, 0x77, 0x80, 0x9C, 0xA6, 0xA5, 0x9E, 0x9F, 0xDB, 0xDA, 0xB0, 0xAF,
           0xB7, 0xB6, 0xC3, 0xC2, 0xC4, 0xC5, 0xB3, 0xAA, 0xAB, 0xCB, 0xCC, 0xCD, 0xD6, 0xD7, 0x9A, 0xA7, 0xA8, 0xB4, 0xB8, 0xB9, 0xD4, 0xD3,
           0xBE, 0xBF, 0xE5, 0xE6, 0xC0, 0xC1, 0xDE, 0xDF, 0xC8, 0xC7, 0xD0, 0xD1, 0x258, 0x2B9, 0x2CD, 0x292, 0x298, 0x2D7, 0x2D4),
    0x9F: (0x25C, 0x271, 0x2BA, 0x290, 0x296, 0x2D5, 0x2D2),
    0xFF: (0x1F, 0x24, 0x25, 0x32, 0x3E, 0x3F, 0x44, 0x45, 0x7A, 0x7B, 0x83)}.items() for pid in pids}


# ---------------------------------------------------------------- byte formats

def parse_ffb5(r):
    if len(r) < 4 or r[0] != 0xB5 or r[1] != 1 or r[2] != 1 or r[3] > 100:
        return None
    return r[3]


def razer_checksum(b):
    crc = 0
    for x in b[3:89]:
        crc ^= x
    return crc


def razer_request(transaction, command):
    b = bytearray(RAZER_LENGTH)
    b[2], b[6], b[7], b[8] = transaction, 2, 0x07, command
    b[89] = razer_checksum(b)
    return b


def razer_ok(b, command):
    return b[1] == 0x02 and b[7] == 0x07 and b[8] == command and b[89] == razer_checksum(b)


def kind_from_bluetooth_class(cod):
    major, minor = (cod >> 8) & 0x1F, (cod >> 2) & 0x3F
    if major in (2, 4):
        return "phone" if major == 2 else "headphones"
    if major != 5:
        return "other"
    if minor & 0x20:
        return "mouse"
    if minor & 0x10:
        return "keyboard"
    return {1: "gamepad", 2: "gamepad", 5: "pen", 7: "pen"}.get(minor & 0x0F, "other")


def top_level_usages(descriptor):
    """The (usage page, usage) of every top-level collection in a HID report descriptor."""
    found, page, usage, depth, i = [], 0, 0, 0, 0
    while i < len(descriptor):
        tag = descriptor[i]
        if tag == 0xFE:  # long item
            i += 3 + (descriptor[i + 1] if i + 1 < len(descriptor) else 0)
            continue
        size = (0, 1, 2, 4)[tag & 3]
        value = int.from_bytes(descriptor[i + 1:i + 1 + size], "little")
        kind = tag & 0xFC
        if kind == 0x04:
            page = value
        elif kind == 0x08 and usage == 0:
            usage = value
        elif kind == 0xA0:
            if depth == 0:
                found.append((value_page(usage, page), usage & 0xFFFF))
            depth, usage = depth + 1, 0
        elif kind == 0xC0:
            depth, usage = depth - 1, 0
        elif kind in (0x80, 0x90, 0xB0):
            usage = 0
        i += 1 + size
    return found


def value_page(usage, page):
    return usage >> 16 if usage > 0xFFFF else page  # a 4-byte usage carries its own page


def kind_of(usages):
    if (0x0D, 2) in usages:
        return "pen"
    if any(page == 0x0B for page, _ in usages):
        return "headphones"
    # Many mouse receivers also expose a keyboard for their extra buttons, so mouse wins.
    for usage, kind in ((4, "gamepad"), (5, "gamepad"), (2, "mouse"), (6, "keyboard")):
        if (1, usage) in usages:
            return kind
    return "other"


# ---------------------------------------------------------------- UPower and BlueZ, over D-Bus

UPOWER_KINDS = {5: "mouse", 6: "keyboard", 7: "phone", 8: "phone", 12: "gamepad", 13: "pen", 14: "mouse", 17: "headphones", 18: "headphones", 19: "headphones"}
UPOWER_LEVELS = {3: "Low", 4: "Empty", 6: "Medium", 7: "Full", 8: "Full"}
MAC = re.compile(r"(?:[0-9a-f]{2}[:_-]){5}[0-9a-f]{2}", re.I)


def bluetooth_id(*texts):
    """The same id for a Bluetooth device, whether UPower or BlueZ reports it."""
    for text in texts:
        m = MAC.search(text or "")
        if m:
            return "bt-" + re.sub("[:_-]", "", m.group()).upper()
    return None


def upower_reading(p):
    """Turns the properties of a UPower device into a reading; None for anything that is not a wireless device."""
    if p.get("PowerSupply") or p.get("Type") in (0, 1, 2, 3) or not p.get("IsPresent", True):
        return None
    model, serial, path = p.get("Model") or "", p.get("Serial") or "", p.get("NativePath") or ""
    bluetooth = bluetooth_id(path, serial)
    state = p.get("State", 0)
    r = Reading(bluetooth or "up-" + (serial or model or path), model or None, UPOWER_KINDS.get(p.get("Type"), "other"),
                charging=state == 1, source="Bluetooth" if bluetooth else "USB receiver")
    level = p.get("BatteryLevel", 1)
    percent = round(p.get("Percentage", 0))
    if level in UPOWER_LEVELS:
        r.coarse = UPOWER_LEVELS[level]
    elif 0 <= percent <= 100 and (percent > 0 or state != 0):  # 0% in an unknown state means nothing was reported yet
        r.percent = percent
    return r


def bluez_reading(path, interfaces):
    """Turns a BlueZ object into a reading; None when it is not a connected device."""
    device = interfaces.get("org.bluez.Device1")
    if not device or not device.get("Connected"):
        return None
    level = interfaces.get("org.bluez.Battery1", {}).get("Percentage")
    kind = kind_from_bluetooth_class(device.get("Class", 0))
    if kind == "other":  # Bluetooth LE devices have no class, only an icon name
        icon = device.get("Icon", "")
        kind = next((k for word, k in (("mouse", "mouse"), ("keyboard", "keyboard"), ("audio", "headphones"), ("gaming", "gamepad"),
                                       ("tablet", "pen"), ("phone", "phone")) if word in icon), "other")
    return Reading(bluetooth_id(path) or "bt-" + path, device.get("Alias") or device.get("Name") or "Bluetooth device", kind,
                   percent=level if level is not None and level <= 100 else None, source="Bluetooth")


def _call(name, path, interface, method, args=None):
    from gi.repository import Gio
    bus = Gio.bus_get_sync(Gio.BusType.SYSTEM, None)
    return bus.call_sync(name, path, interface, method, args, None, Gio.DBusCallFlags.NONE, 5000, None).unpack()


def read_upower():
    from gi.repository import GLib
    result = []
    for path in _call("org.freedesktop.UPower", "/org/freedesktop/UPower", "org.freedesktop.UPower", "EnumerateDevices")[0]:
        try:
            p = _call("org.freedesktop.UPower", path, "org.freedesktop.DBus.Properties", "GetAll",
                      GLib.Variant("(s)", ("org.freedesktop.UPower.Device",)))[0]
        except GLib.Error:  # unplugged since the list was made
            continue
        r = upower_reading(p)
        if r:
            result.append(r)
    return result


def read_bluez():
    from gi.repository import GLib
    try:
        objects = _call("org.bluez", "/", "org.freedesktop.DBus.ObjectManager", "GetManagedObjects")[0]
    except GLib.Error as e:
        if e.matches(GLib.quark_from_string("g-dbus-error-quark"), 2):  # no Bluetooth service on this computer
            return []
        raise
    return [r for r in (bluez_reading(p, i) for p, i in objects.items()) if r]


# ---------------------------------------------------------------- hidraw

class HidNode:
    def __init__(self, folder):
        self.dev = "/dev/" + os.path.basename(folder)
        with open(os.path.join(folder, "device", "uevent"), encoding="utf-8", errors="replace") as f:
            info = dict(line.rstrip("\n").split("=", 1) for line in f if "=" in line)
        bus, vid, pid = (int(x, 16) for x in info["HID_ID"].split(":"))
        self.usb, self.key, self.name = bus == 3, (vid, pid), info.get("HID_NAME", "").strip()
        with open(os.path.join(folder, "device", "report_descriptor"), "rb") as f:
            self.usages = top_level_usages(f.read())


def hid_nodes(root="/sys/class/hidraw"):
    nodes = []
    for folder in sorted(glob.glob(os.path.join(root, "hidraw*"))):
        try:
            nodes.append(HidNode(folder))
        except (OSError, KeyError, ValueError):
            continue
    return [n for n in nodes if n.usb]


def kernel_claimed(root="/sys/class/power_supply"):
    """USB ids whose battery the kernel already reports, so their receiver is not listed again."""
    found = set()
    for folder in glob.glob(os.path.join(root, "*")):
        for vid, pid in re.findall(r"0003:([0-9A-F]{4}):([0-9A-F]{4})\.", os.path.realpath(folder)):
            found.add((int(vid, 16), int(pid, 16)))
    return found


def _ioctl(fd, number, buffer):
    import fcntl
    # _IOC(_IOC_WRITE | _IOC_READ, 'H', number, length)
    fcntl.ioctl(fd, (3 << 30) | (len(buffer) << 16) | (ord("H") << 8) | number, buffer, True)


def _open(node):
    return os.open(node.dev, os.O_RDWR | os.O_NONBLOCK | os.O_CLOEXEC)


def _ask_ffb5(node):
    fd = _open(node)
    try:
        for _ in range(3):
            _ioctl(fd, 0x0B, bytearray((0xB5, 1, 0, 0, 0, 0, 0, 0)))  # HIDIOCSOUTPUT: this firmware only listens on the control endpoint
            end = time.monotonic() + 1.5
            while (left := end - time.monotonic()) > 0 and select.select([fd], [], [], left)[0]:
                percent = parse_ffb5(os.read(fd, 64))
                if percent is not None:
                    return percent
            time.sleep(0.12)
        return None
    finally:
        os.close(fd)


def _ask_razer(node, transaction, command):
    fd = _open(node)
    try:
        _ioctl(fd, 0x06, razer_request(transaction, command))  # HIDIOCSFEATURE
        for _ in range(8):
            time.sleep(0.06)
            reply = bytearray(RAZER_LENGTH)
            _ioctl(fd, 0x07, reply)  # HIDIOCGFEATURE
            if razer_ok(reply, command):
                return reply[10]
            if reply[1] > 2:  # failed, timed out or not supported
                return None
        return None
    finally:
        os.close(fd)


def read_ffb5(nodes, claimed):
    result = []
    for n in nodes:
        if n.key in FFB5_KNOWN and any(page == 0xFFB5 for page, _ in n.usages):
            claimed.add(n.key)
            result.append(Reading("usb-%04X:%04X" % n.key, FFB5_KNOWN[n.key], "mouse", _ask_ffb5(n), source="USB receiver", may_stick=True))
    return result


def read_razer(nodes, claimed):
    result, problem = [], None
    for key in sorted({n.key for n in nodes if n.key[0] == 0x1532 and n.key[1] in RAZER_MODELS} - claimed):
        group, transaction = [n for n in nodes if n.key == key], RAZER_MODELS[key[1]]
        r = Reading("razer-%04X" % key[1], next((n.name for n in group if n.name), "Razer device"),
                    "keyboard" if key[1] >= 0x200 else "mouse", source="USB receiver")
        claimed.add(key)
        for n in group:
            try:
                level = _ask_razer(n, transaction, 0x80)
                if not level:  # 0 is what a sleeping device returns
                    continue
                r.percent = round(level * 100 / 255)
                r.charging = _ask_razer(n, transaction, 0x84) == 1
                break
            except OSError as e:  # the other interfaces of the device refuse this request
                if e.errno in (errno.EACCES, errno.EPERM):
                    problem = e
        result.append(r)
    if problem and not any(r.has_level for r in result):
        raise problem
    return result


def read_unknown(nodes, claimed):
    """Receivers that are plugged in but whose battery protocol is unknown. Listed, never queried."""
    result = []
    for key in sorted({n.key for n in nodes} - claimed):
        group = [n for n in nodes if n.key == key]
        name = next((n.name for n in group if re.search(r"2\.4\s?G|wireless|receiver|dongle", n.name, re.I)), None)
        if name:
            result.append(Reading("usb-%04X:%04X" % key, name, kind_of([u for n in group for u in n.usages]), source="USB receiver"))
    return result


# ---------------------------------------------------------------- all readers together

def merge(found):
    """One reading per id: the one with a level wins, and gaps are filled from the other."""
    best = {}
    for r in found:
        old = best.get(r.id)
        if old is None:
            best[r.id] = r
            continue
        keep, other = (r, old) if r.has_level and not old.has_level else (old, r)
        keep.name = keep.name or other.name
        if keep.kind == "other":
            keep.kind = other.kind
        best[r.id] = keep
    for r in best.values():
        r.name = r.name or "Wireless device"
    return list(best.values())


def scan(log=None):
    """Reads every device it can. One failing reader never hides the others."""
    found, nodes, claimed = [], [], set()

    def attempt(name, work):
        start, result = time.monotonic(), "ok"
        try:
            work()
        except Exception as e:  # noqa: BLE001 - any reader may fail in its own way, and the others must go on
            result = f"{type(e).__name__}: {e}"
        if log:
            log(f"{name}: {result} ({(time.monotonic() - start) * 1000:.0f} ms)")

    attempt("hid list", lambda: nodes.extend(hid_nodes()))
    attempt("kernel batteries", lambda: claimed.update(kernel_claimed()))
    attempt("upower", lambda: found.extend(read_upower()))
    attempt("bluetooth", lambda: found.extend(read_bluez()))
    attempt("receiver FFB5", lambda: found.extend(read_ffb5(nodes, claimed)))
    attempt("razer", lambda: found.extend(read_razer(nodes, claimed)))
    attempt("other receivers", lambda: found.extend(read_unknown(nodes, claimed)))
    return merge(found)
