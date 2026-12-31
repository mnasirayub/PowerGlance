"""Drives the real app through its main actions. Needs a display:  xvfb-run dbus-run-session python3 linux/tests/ui_smoke.py"""
import os
import sys
import tempfile
import traceback
from datetime import datetime

os.environ["XDG_DATA_HOME"] = os.environ["XDG_CONFIG_HOME"] = tempfile.mkdtemp()

from powerglance import app as module  # noqa: E402
from powerglance.core import Reading  # noqa: E402
from gi.repository import GLib, Gtk  # noqa: E402

errors = []
sys.excepthook = lambda *e: errors.append("".join(traceback.format_exception(*e)))
module.devices.scan = lambda: [Reading("a", "Mouse", "mouse", 15, source="USB receiver"), Reading("b", "Buds", "headphones", 80, source="Bluetooth"),
                               Reading("c", "2.4G Receiver", source="USB receiver")]
app = module.App(quiet=True)
notes = []
app.send_notification = lambda name, note: notes.append(name)


def check(ok, what):
    print("ok  " if ok else "FAIL", what)
    if not ok:
        errors.append(what)


def item(menu, text):
    return next(i for i in menu.get_children() if i.get_label() == text)


def steps():
    check(not app.panel.get_visible(), "quiet start keeps the panel closed")
    check(notes == ["low-battery"], "low battery is reported once")
    check(app.tray is not None and os.path.exists(app.tray.file), "tray icon is drawn")
    app.activate()
    yield
    check(app.panel.get_visible() and app.panel.number.get_text() == "15", "second start opens the panel on the lowest device")
    rows = [w for w in app.panel.list.get_children() if hasattr(w, "device_id")]
    check(len(rows) == 2, "both devices are listed")
    check(app.panel.scroll.get_allocated_height() >= app.panel.below.get_preferred_height_for_width(360)[0], "the whole list is visible")
    rows[1].clicked()
    yield
    check(app.panel.number.get_text() == "80", "choosing a row shows that device")
    app.panel._start_rename(app.panel.device)
    entry = app.panel.title_box.get_children()[0]
    entry.set_text("My buds")
    entry.emit("activate")
    yield
    check(app.store.sorted()[1].display_name == "My buds", "rename is saved")
    item(app.menu, "Start at login").activate()
    yield
    check(os.path.exists(app.autostart_file()) and item(app.menu, "Start at login").get_active(), "start at login is switched on")
    item(app.menu, "Start at login").activate()
    yield
    check(not os.path.exists(app.autostart_file()), "start at login is switched off")
    item(item(app.menu, "Low battery alert").get_submenu(), "At 10%").activate()
    yield
    check(app.store.alert_at == 10, "alert level is changed")
    app.panel._open_menu(app.panel.title_box)
    app.about()
    yield
    app.panel.settings_menu.popdown()  # an open menu holds back the close request
    yield
    app.panel.close()
    yield
    check(not app.panel.get_visible(), "closing the window keeps the app in the tray")


def drive(run):
    try:
        next(run)
        return True
    except StopIteration:
        pass
    except Exception:
        errors.append(traceback.format_exc())
    app.quit()
    return False


GLib.timeout_add(700, drive, steps())
GLib.timeout_add_seconds(40, lambda: errors.append("timed out") or app.quit())
app.run(None)
print("\n".join(errors) or f"UI checks passed at {datetime.now():%H:%M:%S} with GTK 3.{Gtk.get_minor_version()}")
sys.exit(bool(errors))
