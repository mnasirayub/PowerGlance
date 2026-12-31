"""Models and pure logic (no device I/O, no UI). Follows src/Core.cs, so both versions behave the same."""
import csv
import json
import os
import tempfile
from dataclasses import dataclass, field
from datetime import datetime, timedelta

COARSE_FILL = {"Empty": 0.05, "Low": 0.2, "Medium": 0.6, "Full": 1.0}
KINDS = ("other", "mouse", "keyboard", "headphones", "gamepad", "pen", "phone")


@dataclass
class Reading:
    """What a reader reports about one device during one scan."""
    id: str
    name: str = None
    kind: str = "other"
    percent: int = None
    coarse: str = None  # "Low", "Medium"... for devices that only report steps
    charging: bool = False
    source: str = ""
    may_stick: bool = False  # this firmware is known to freeze its level

    @property
    def has_level(self):
        return self.percent is not None or self.coarse is not None


def severity(fill, alert_at):
    """0 = fine, 1 = low, 2 = critical."""
    percent = round(fill * 100)
    return 2 if percent <= alert_at // 2 else 1 if percent <= alert_at else 0


# ---------------------------------------------------------------- forecast

def current_run(points):
    """Points since the battery was last charged or replaced."""
    start = 0
    for i in range(1, len(points)):
        if points[i][1] > points[i - 1][1] + 4:
            start = i
    return points[start:]


def time_left(points, now):
    """Time left at the observed rate, or None while there is too little evidence."""
    run = current_run(points)
    if len(run) < 2:
        return None
    drop = run[0][1] - run[-1][1]
    hours = (now - run[0][0]).total_seconds() / 3600
    if drop < 3 or hours < 2:
        return None
    return timedelta(hours=min(run[-1][1] / (drop / hours), 24 * 730))


def describe_left(left):
    hours = left.total_seconds() / 3600
    if hours < 1:
        return "Less than an hour left"
    value, unit = (hours, "hour") if hours < 36 else (hours / 24, "day") if hours < 24 * 60 else (hours / 720, "month")
    n = round(value)
    return f"About {n} {unit}{'' if n == 1 else 's'} left"


def when(time, now):
    return time.strftime("%H:%M") if time.date() == now.date() else f"{time.day} {time.strftime('%b')}"


class AlertTracker:
    """Decides when a low-battery notification is due: once per threshold, re-armed by charging."""

    def __init__(self):
        self.last = 1000

    def update(self, percent, charging, alert_at):
        if charging or percent > alert_at + 5:
            self.last = 1000
            return False
        crossed = min((t for t in (alert_at, alert_at // 2, 5) if percent <= t), default=1000)
        if crossed >= self.last:
            return False
        self.last = crossed
        return True


# ---------------------------------------------------------------- records

@dataclass
class Device:
    """A device as the app remembers it between scans and restarts."""
    id: str
    name: str = "Wireless device"
    custom_name: str = None
    kind: str = "other"
    percent: int = None
    coarse: str = None
    charging: bool = False
    source: str = ""
    may_stick: bool = False
    last_seen: datetime = datetime.min
    online: bool = False
    history: list = field(default_factory=list)
    alerts: AlertTracker = field(default_factory=AlertTracker)

    SAVED = ("id", "name", "custom_name", "kind", "percent", "coarse", "charging", "source", "may_stick")

    @property
    def display_name(self):
        return self.custom_name or self.name

    @property
    def fill(self):
        return self.percent / 100 if self.percent is not None else COARSE_FILL.get(self.coarse, 0)

    @property
    def level_text(self):
        return f"{self.percent}%" if self.percent is not None else self.coarse

    def describe(self, now):
        if not self.online:
            return "Asleep or off, last read " + when(self.last_seen, now)
        if self.charging:
            return "Charging"
        left = time_left(self.history, now) if self.percent is not None else None
        return describe_left(left) if left else self.source

    def trend(self, now):
        """One sentence on how the level has moved."""
        if self.percent is None:
            return "This device only reports empty, low, medium or full."
        run = current_run(self.history)
        if not run:
            return ""
        first, last = run[0], run[-1]
        if self.may_stick and now - last[0] > timedelta(days=14):
            return (f"Level hasn't changed since {when(last[0], now)}. This receiver can get stuck on one value, "
                    "so check it with a fresh battery.")
        if first[1] > last[1]:
            return f"Down from {first[1]}% since {when(first[0], now)}."
        return f"Tracking since {when(first[0], now)}. Time left appears once the level drops by 3%."

    def to_json(self):
        return {**{k: getattr(self, k) for k in self.SAVED}, "last_seen": self.last_seen.isoformat()}

    @classmethod
    def from_json(cls, data):
        """Rebuilds a saved device, or raises ValueError, KeyError or TypeError when the entry is unusable."""
        d = cls(**{k: data[k] for k in cls.SAVED if k in data}, last_seen=datetime.fromisoformat(data["last_seen"]))
        exact = isinstance(d.percent, int) and 0 <= d.percent <= 100
        if not isinstance(d.id, str) or not (exact or (d.percent is None and d.coarse in COARSE_FILL)):
            raise ValueError("incomplete entry")
        if d.kind not in KINDS:
            d.kind = "other"
        return d


class Store:
    """Known devices, settings and history, kept in one folder on this computer."""
    FORGET_AFTER = timedelta(days=30)

    def __init__(self, folder):
        self.folder = folder
        self.state_file = os.path.join(folder, "state.json")
        self.history_file = os.path.join(folder, "history.csv")
        self.alert_at = 20
        self.devices = []
        self.silent = []  # connected, but no battery level available
        self.last_scan = None
        self._load()

    def sorted(self):
        """Lowest battery first; devices that are off go last."""
        return sorted(self.devices, key=lambda d: (not d.online, d.fill, d.display_name))

    def apply(self, readings, now):
        """Merges a scan into the records and returns the devices that need a low-battery alert."""
        due = []
        for d in self.devices:
            d.online = False
        for r in readings:
            if not r.has_level:
                continue
            d = next((x for x in self.devices if x.id == r.id), None)
            if d is None:
                d = Device(r.id)
                self.devices.append(d)
            d.name = r.name or d.name
            d.kind, d.percent, d.coarse, d.charging = r.kind, r.percent, r.coarse, r.charging
            d.source, d.may_stick, d.last_seen, d.online = r.source, r.may_stick, now, True
            if r.percent is not None and (not d.history or d.history[-1][1] != r.percent):
                d.history.append((now, r.percent))
                self._append_history(d.id, now, r.percent)
            if d.alerts.update(round(d.fill * 100), d.charging, self.alert_at):
                due.append(d)
        # A sleeping device that is already on the list does not need a second "no level" line.
        known = {d.id for d in self.devices}
        self.silent = [r for r in readings if not r.has_level and r.id not in known]
        self.devices = [d for d in self.devices if now - d.last_seen <= self.FORGET_AFTER]
        self.last_scan = now
        self.save()
        return due

    def save(self):
        temp = None
        try:
            os.makedirs(self.folder, mode=0o700, exist_ok=True)
            handle, temp = tempfile.mkstemp(dir=self.folder, prefix="state-")
            with os.fdopen(handle, "w", encoding="utf-8") as f:
                json.dump({"alert_at": self.alert_at, "devices": [d.to_json() for d in self.devices]}, f, indent=1)
            os.replace(temp, self.state_file)
        except OSError:
            if temp and os.path.exists(temp):
                os.remove(temp)

    def _load(self):
        try:
            with open(self.state_file, encoding="utf-8") as f:
                state = json.load(f)
        except (OSError, ValueError):
            state = {}
        if not isinstance(state, dict):
            state = {}
        level = state.get("alert_at")
        if isinstance(level, int) and 5 <= level <= 50:
            self.alert_at = level
        entries = state.get("devices")
        for entry in entries if isinstance(entries, list) else []:
            try:
                self.devices.append(Device.from_json(entry))
            except (ValueError, KeyError, TypeError):
                pass
        by_id = {d.id: d for d in self.devices}
        try:
            with open(self.history_file, encoding="utf-8", newline="") as f:
                for row in csv.reader(f):
                    try:
                        time, device, percent = datetime.strptime(row[0], "%Y-%m-%d %H:%M:%S"), row[1], int(row[2])
                    except (ValueError, IndexError):
                        continue
                    if device in by_id and 0 <= percent <= 100:
                        by_id[device].history.append((time, percent))
        except (OSError, ValueError, csv.Error):
            pass

    def _append_history(self, device, now, percent):
        try:
            os.makedirs(self.folder, mode=0o700, exist_ok=True)
            is_new = not os.path.exists(self.history_file)
            with open(self.history_file, "a", encoding="utf-8", newline="") as f:
                w = csv.writer(f)
                if is_new:
                    w.writerow(("time", "device", "percent"))
                w.writerow((now.strftime("%Y-%m-%d %H:%M:%S"), device, percent))
        except OSError:
            pass


def sample_store(now):
    """Made-up devices for previews; nothing is written to disk."""
    s = Store(os.path.join(tempfile.gettempdir(), "powerglance-sample-none"))
    s.last_scan = now
    for name, kind, percent, coarse, charging, start in (
            ("Work mouse", "mouse", 18, None, False, 50), ("Xbox controller", "gamepad", None, "Medium", False, 0),
            ("Keyboard", "keyboard", 64, None, False, 71), ("Earbuds", "headphones", 82, None, True, 82)):
        d = Device(name, name, kind=kind, percent=percent, coarse=coarse, charging=charging, source="Bluetooth", last_seen=now, online=True)
        if percent is not None:
            d.history = [(now - timedelta(days=6), start), (now, percent)]
        s.devices.append(d)
    return s
