"""Tray icon, scheduling, notifications and settings."""
import hashlib
import os
import sys
import threading
from datetime import datetime

import gi

gi.require_version("Gtk", "3.0")
from gi.repository import Gio, GLib, Gtk  # noqa: E402

from . import devices, drawing  # noqa: E402
from .core import Store  # noqa: E402
from .panel import Panel  # noqa: E402

APP_ID = "io.github.mnasirayub.PowerGlance"
WEBSITE = "https://github.com/mnasirayub/PowerGlance"
AUTOSTART = f"""[Desktop Entry]
Type=Application
Name=PowerGlance
Comment=Battery levels of your wireless devices
Exec=powerglance --quiet
Icon={APP_ID}
X-GNOME-Autostart-enabled=true
"""


def version():
    for file in ("/usr/share/powerglance/VERSION", os.path.join(os.path.dirname(__file__), "..", "..", "VERSION")):
        if os.path.exists(file):
            with open(file, encoding="utf-8") as f:
                return f.read().strip()
    return "unknown"


class Tray:
    """The icon in the top bar. Its menu always shows the levels, because the top bar opens the menu on any click."""

    def __init__(self, menu):
        gi.require_version("AyatanaAppIndicator3", "0.1")
        from gi.repository import AyatanaAppIndicator3 as Indicator
        self.folder = os.path.join(GLib.get_user_runtime_dir(), "powerglance")
        self.file = None
        self.indicator = Indicator.Indicator.new("powerglance", APP_ID, Indicator.IndicatorCategory.HARDWARE)
        self.indicator.set_title("PowerGlance")
        self.indicator.set_menu(menu)
        self.indicator.set_status(Indicator.IndicatorStatus.ACTIVE)

    def update(self, menu, svg, description):
        self.indicator.set_menu(menu)
        # The top bar caches icons by path, so every drawing gets a name of its own.
        file = os.path.join(self.folder, hashlib.sha256(svg.encode()).hexdigest()[:16] + ".svg")
        if file == self.file:
            return
        try:
            os.makedirs(self.folder, mode=0o700, exist_ok=True)
            with open(file, "w", encoding="utf-8") as f:
                f.write(svg)
        except OSError as e:
            print("PowerGlance: could not write the tray icon:", e, file=sys.stderr)
            return
        self.indicator.set_icon_full(file, description)
        if self.file:
            GLib.timeout_add_seconds(5, self._forget, self.file)  # the top bar may still be reading it
        self.file = file

    def _forget(self, file):
        if file != self.file and os.path.exists(file):
            os.remove(file)
        return GLib.SOURCE_REMOVE


class App(Gtk.Application):
    def __init__(self, quiet):
        super().__init__(application_id=APP_ID)
        self.quiet = quiet
        self.panel = self.tray = self.settle = self.monitor = self.bus = self.menu = None
        self.busy = self.again = False

    def do_startup(self):
        Gtk.Application.do_startup(self)
        Gtk.Window.set_default_icon_name(APP_ID)
        self.store = Store(os.path.join(GLib.get_user_data_dir(), "powerglance"))
        self.panel = Panel(self.store, self.refresh, self.build_menu)
        self.add_window(self.panel)
        self.hold()  # keeps running while the panel is closed

        action = Gio.SimpleAction.new("open", None)
        action.connect("activate", lambda *_: self.open())
        self.add_action(action)
        try:
            self.tray = Tray(self.build_menu())
        except (ImportError, ValueError) as e:
            print("PowerGlance: no tray icon:", e, file=sys.stderr)
        self.update_tray()
        self._watch()
        GLib.timeout_add_seconds(300, lambda: self.refresh() or GLib.SOURCE_CONTINUE)

    def do_activate(self):
        quiet, self.quiet = self.quiet, False  # only the first start can be quiet
        if quiet:
            self.refresh()
        else:
            self.open()

    def open(self, select=None):
        self.panel.open(select)
        self.refresh()

    def _watch(self):
        """Refreshes when a device comes or goes, and after sleep."""
        def soon(*_):
            if self.settle:
                GLib.source_remove(self.settle)
            self.settle = GLib.timeout_add_seconds(3, settled)  # wait until plugging in has settled

        def settled():
            self.settle = None
            self.refresh()
            return GLib.SOURCE_REMOVE

        def bluetooth(*args):
            if "Connected" in args[5].unpack()[1]:
                soon()

        def slept(*args):
            if not args[5].unpack()[0]:
                soon()

        def plugged(_monitor, file, *_):
            if (file.get_basename() or "").startswith("hidraw"):
                soon()

        try:
            self.bus = Gio.bus_get_sync(Gio.BusType.SYSTEM, None)
            listen = self.bus.signal_subscribe
            listen("org.freedesktop.UPower", "org.freedesktop.UPower", None, None, None, Gio.DBusSignalFlags.NONE, soon)
            listen("org.bluez", "org.freedesktop.DBus.Properties", "PropertiesChanged", None, "org.bluez.Device1", Gio.DBusSignalFlags.NONE, bluetooth)
            listen("org.freedesktop.login1", "org.freedesktop.login1.Manager", "PrepareForSleep", None, None, Gio.DBusSignalFlags.NONE, slept)
            self.monitor = Gio.File.new_for_path("/dev").monitor_directory(Gio.FileMonitorFlags.NONE, None)
            self.monitor.connect("changed", plugged)
        except GLib.Error as e:
            print("PowerGlance: devices are only checked every 5 minutes:", e.message, file=sys.stderr)

    # ---------------------------------------------------------------- scanning

    def refresh(self):
        if self.busy:
            self.again = True
            return
        self.busy = True
        self.panel.set_scanning(True)
        threading.Thread(target=lambda: GLib.idle_add(self._finish, devices.scan()), daemon=True).start()

    def _finish(self, readings):
        self.busy = False
        due = self.store.apply(readings, datetime.now())
        self.panel.set_scanning(False)
        self.update_tray()
        if due:
            title = due[0].display_name + " is low" if len(due) == 1 else f"{len(due)} devices are low"
            note = Gio.Notification.new(title)
            note.set_body("\n".join(f"{d.display_name}: {d.level_text}" for d in due))
            note.set_priority(Gio.NotificationPriority.HIGH)
            note.set_default_action("app.open")
            self.send_notification("low-battery", note)
        if self.again:
            self.again = False
            self.refresh()
        return GLib.SOURCE_REMOVE

    def update_tray(self):
        if not self.tray:
            return
        online = [d for d in self.store.sorted() if d.online]
        text = ", ".join(f"{d.display_name}: {d.level_text}" for d in online) or "PowerGlance"
        self.menu = self.build_menu(True)
        self.tray.update(self.menu, drawing.tray_svg(next(iter(self.store.sorted()), None), self.store.alert_at), text)

    # ---------------------------------------------------------------- menu

    def build_menu(self, with_devices=False):
        menu = Gtk.Menu()

        def add(text, action, parent=menu, item=None):
            item = item or Gtk.MenuItem(label=text)
            item.connect("activate", action)
            parent.append(item)

        def check(text, active, action, parent=menu):
            item = Gtk.CheckMenuItem(label=text, active=active)
            add(text, action, parent, item)
            return item

        if with_devices:
            add("Open PowerGlance", lambda _: self.open())
            menu.append(Gtk.SeparatorMenuItem())
            shown = self.store.sorted()
            for d in shown:
                add(f"{d.display_name}: {d.level_text}{'' if d.online else ' (off)'}", lambda _, i=d.id: self.open(i))
            if shown:
                menu.append(Gtk.SeparatorMenuItem())
        add("Refresh", lambda _: self.refresh())
        alert = Gtk.MenuItem(label="Low battery alert")
        levels = Gtk.Menu()
        for level in (10, 20, 30):
            check(f"At {level}%", level == self.store.alert_at, lambda _, v=level: self.set_alert(v), levels).set_draw_as_radio(True)
        alert.set_submenu(levels)
        menu.append(alert)
        check("Start at login", os.path.exists(self.autostart_file()), lambda item: self.set_autostart(item.get_active()))
        add("Open history", lambda _: self.open_history())
        add("About", lambda _: self.about())
        menu.append(Gtk.SeparatorMenuItem())
        add("Exit", lambda _: self.quit())
        menu.show_all()
        return menu

    def set_alert(self, level):
        self.store.alert_at = level
        self.store.save()
        self.panel.rebuild()
        GLib.idle_add(self.update_tray)  # not here: this replaces the menu that is being used

    @staticmethod
    def autostart_file():
        return os.path.join(GLib.get_user_config_dir(), "autostart", APP_ID + ".desktop")

    def set_autostart(self, on):
        file = self.autostart_file()
        try:
            if on:
                os.makedirs(os.path.dirname(file), exist_ok=True)
                with open(file, "w", encoding="utf-8") as f:
                    f.write(AUTOSTART)
            elif os.path.exists(file):
                os.remove(file)
        except OSError as e:
            print("PowerGlance: could not change the login setting:", e, file=sys.stderr)
        GLib.idle_add(self.update_tray)

    def open_history(self):
        if os.path.exists(self.store.history_file):
            try:
                Gio.AppInfo.launch_default_for_uri(Gio.File.new_for_path(self.store.history_file).get_uri(), None)
            except GLib.Error as e:
                print("PowerGlance: could not open the history:", e.message, file=sys.stderr)

    def about(self):
        dialog = Gtk.AboutDialog(program_name="PowerGlance", version=version(), logo_icon_name=APP_ID, website=WEBSITE, license_type=Gtk.License.GPL_3_0,
                                 comments="Battery levels for your wireless devices, at a glance.\nDevice icons: Solar by 480 Design, CC BY 4.0.")
        dialog.connect("response", lambda d, _: d.destroy())
        dialog.present()
