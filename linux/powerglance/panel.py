"""The panel: a tank of liquid for the selected device, and a list of rings when there are more."""
import re
import time
from datetime import datetime

import gi

gi.require_version("Gtk", "3.0")
from gi.repository import Gdk, GdkPixbuf, Gio, GLib, Gtk, Pango  # noqa: E402

from . import drawing, icons  # noqa: E402
from .core import when  # noqa: E402

WIDTH, TANK_HEIGHT, LIST_HEIGHT = 360, 208, 460
CSS = b"""
.pg-tank label, .pg-tank button { color: #fff; text-shadow: none; }
.pg-tank button { background: none; border: none; box-shadow: none; padding: 7px; }
.pg-tank button:hover, .pg-tank button:focus { background: rgba(255, 255, 255, .18); }
.pg-name { font-size: 16px; font-weight: 600; }
.pg-about { font-size: 13px; opacity: .88; }
.pg-number { font-size: 80px; font-weight: 600; }
.pg-word { font-size: 46px; font-weight: 600; }
.pg-percent { font-size: 30px; font-weight: 600; opacity: .85; }
.pg-row { padding: 7px 12px; border-radius: 7px; }
.pg-row-level { font-size: 16px; font-weight: 600; }
.pg-small { font-size: 12px; }
"""


def is_dark():
    source = Gio.SettingsSchemaSource.get_default()
    schema = source and source.lookup("org.gnome.desktop.interface", True)
    if schema and schema.has_key("color-scheme"):
        if Gio.Settings.new("org.gnome.desktop.interface").get_string("color-scheme") == "prefer-dark":
            return True
    return (Gtk.Settings.get_default().get_property("gtk-theme-name") or "").lower().endswith("-dark")


def icon_for(kind, name):
    if kind == "headphones" and re.search(r"buds?\b|pods?\b|\btws\b", name or "", re.I):
        return "earbuds"
    return kind if kind in icons.PATHS else "device"


def label(text, *classes, **options):
    w = Gtk.Label(label=text, xalign=0, **options)
    for c in classes:
        w.get_style_context().add_class(c)
    return w


class Panel(Gtk.Window):
    def __init__(self, store, on_refresh, build_menu, now=None):
        super().__init__(title="PowerGlance", resizable=False)
        self.store, self.on_refresh, self.build_menu, self.fixed_now = store, on_refresh, build_menu, now
        self.selected = self.settings_menu = None
        self.scanning = self.renaming = False
        self.device, self.phase, self.last_frame = None, 0.0, None

        css = Gtk.CssProvider()
        css.load_from_data(CSS)
        Gtk.StyleContext.add_provider_for_screen(Gdk.Screen.get_default(), css, Gtk.STYLE_PROVIDER_PRIORITY_APPLICATION)
        self.connect("delete-event", lambda *_: self.hide() or True)
        self.connect("key-press-event", self._on_key)
        self.root = self._build()
        self.add(self.root)

    # ---------------------------------------------------------------- layout

    def _build(self):
        self.tank = Gtk.DrawingArea()
        self.tank.set_size_request(WIDTH, TANK_HEIGHT)
        self.tank.connect("draw", self._draw_tank)
        self.tank.connect("map", lambda w: w.add_tick_callback(self._tick))

        self.title_box = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=2, halign=Gtk.Align.START, valign=Gtk.Align.START,
                                 margin_start=12, margin_top=10)
        self.number, self.percent = label(""), label("%", "pg-percent", valign=Gtk.Align.END, margin_bottom=14)
        level = Gtk.Box(spacing=4, halign=Gtk.Align.START, valign=Gtk.Align.END, margin_start=18)
        level.add(self.number)
        level.add(self.percent)
        buttons = Gtk.Box(halign=Gtk.Align.END, valign=Gtk.Align.START, margin_top=10, margin_end=10)
        buttons.add(self._button("refresh", "Refresh", lambda _: self.on_refresh()))
        buttons.add(self._button("settings", "Settings", self._open_menu))

        hero = Gtk.Overlay()
        hero.get_style_context().add_class("pg-tank")
        hero.add(self.tank)
        for w in (self.title_box, level, buttons):
            hero.add_overlay(w)

        self.trend = label("", wrap=True, max_width_chars=1, hexpand=True, margin_start=20, margin_end=20, margin_top=14)
        self.list = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=2, margin_start=8, margin_end=8, margin_top=10)
        self.status = label("", "pg-small", "dim-label", margin_start=20, margin_end=20, margin_top=8, margin_bottom=14)
        self.below = Gtk.Box(orientation=Gtk.Orientation.VERTICAL)
        for w in (self.trend, self.list, self.status):
            self.below.add(w)
        self.scroll = Gtk.ScrolledWindow(hscrollbar_policy=Gtk.PolicyType.NEVER)
        self.scroll.add(self.below)

        root = Gtk.Box(orientation=Gtk.Orientation.VERTICAL)
        root.set_size_request(WIDTH, -1)
        root.add(hero)
        root.add(self.scroll)
        return root

    def _icon(self, name, size, color):
        """A sharp icon on any display scale."""
        scale = self.get_scale_factor()
        loader = GdkPixbuf.PixbufLoader.new_with_type("svg")
        loader.write(icons.svg(name, color, size * scale).encode())
        loader.close()
        return Gtk.Image.new_from_surface(Gdk.cairo_surface_create_from_pixbuf(loader.get_pixbuf(), scale, None))

    def _button(self, icon, name, click):
        b = Gtk.Button(relief=Gtk.ReliefStyle.NONE, tooltip_text=name)
        b.add(self._icon(icon, 18, "#FFFFFF"))
        b.get_accessible().set_name(name)
        b.connect("clicked", click)
        return b

    def _open_menu(self, button):
        self.settings_menu = self.build_menu()  # kept, or Python would free it while it is open
        self.settings_menu.attach_to_widget(button)
        self.settings_menu.popup_at_widget(button, Gdk.Gravity.SOUTH_EAST, Gdk.Gravity.NORTH_EAST, None)

    def _on_key(self, _, event):
        if event.keyval == Gdk.KEY_Escape and not self.renaming:
            self.hide()
            return True
        return False

    # ---------------------------------------------------------------- drawing

    def _draw_tank(self, widget, cr):
        drawing.draw_tank(cr, widget.get_allocated_width(), widget.get_allocated_height(), self.device.fill if self.device else 0,
                          drawing.colors_for(self.device, self.store.alert_at), self.phase)

    def _tick(self, widget, clock):
        """Moves the waves while the panel is on screen; stops by itself when it is hidden."""
        if not widget.get_mapped() or not Gtk.Settings.get_default().get_property("gtk-enable-animations"):
            self.last_frame = None
            return GLib.SOURCE_REMOVE
        now = clock.get_frame_time() / 1e6
        if self.last_frame is None or now - self.last_frame >= 1 / 31:  # 30 frames a second are enough for slow waves
            self.phase += min(now - (self.last_frame or now), 0.1) * 1.4
            self.last_frame = now
            widget.queue_draw()
        return GLib.SOURCE_CONTINUE

    # ---------------------------------------------------------------- content

    def open(self, select=None):
        self.selected = select  # otherwise start with the device that needs charging first
        self.renaming = False
        Gtk.Settings.get_default().set_property("gtk-application-prefer-dark-theme", is_dark())
        self.rebuild()
        self.root.show_all()
        self.rebuild()  # show_all also shows the parts that are hidden for this device
        self.present_with_time(Gtk.get_current_event_time() or int(time.monotonic() * 1000) & 0xFFFFFFFF)

    def set_scanning(self, value):
        self.scanning = value
        self.rebuild()

    def rebuild(self):
        """Puts the latest readings into the panel."""
        if self.renaming:
            return
        now, store = self.fixed_now or datetime.now(), self.store
        devices = store.sorted()
        d = self.device = next((x for x in devices if x.id == self.selected), devices[0] if devices else None)
        self.selected = d.id if d else None

        self._fill_title(d, now)
        exact = d is not None and d.percent is not None
        self.number.set_text("" if d is None else str(d.percent) if exact else d.coarse)
        context = self.number.get_style_context()
        context.remove_class("pg-word" if exact else "pg-number")
        context.add_class("pg-number" if exact else "pg-word")
        self.percent.set_visible(exact)
        trend = d.trend(now) if d else ""
        self.trend.set_text(trend)
        self.trend.set_visible(bool(trend))
        self.status.set_text("Reading levels..." if self.scanning or not store.last_scan else "Updated " + when(store.last_scan, now))

        focused = next((w.device_id for w in self.list.get_children() if getattr(w, "device_id", None) and w.has_focus()), None)
        for w in self.list.get_children():
            w.destroy()
        for x in devices if len(devices) > 1 else ():
            row = self._row(x, now)
            self.list.add(row)
            if x.id == focused:
                row.show_all()
                row.grab_focus()
        if store.silent:
            self.list.add(label("Connected, but no battery level available", "pg-small", "dim-label", margin_start=12, margin_top=8))
            for r in store.silent:
                line = Gtk.Box(spacing=10, margin_start=12, margin_top=6)
                line.add(self._icon(icon_for(r.kind, r.name), 18, self._text_color()))
                line.add(label(r.name, ellipsize=Pango.EllipsizeMode.END))
                self.list.add(line)
        self.list.show_all()
        # A fixed-size window gives a scrolled area only its minimum, so ask for the height of the content.
        self.scroll.set_min_content_height(min(self.below.get_preferred_height_for_width(WIDTH)[1], LIST_HEIGHT))
        self.tank.queue_draw()

    def _text_color(self):
        c = self.get_style_context().get_color(Gtk.StateFlags.NORMAL)
        return "#%02X%02X%02X" % tuple(round(x * 255) for x in (c.red, c.green, c.blue))

    def _fill_title(self, d, now):
        for w in self.title_box.get_children():
            w.destroy()
        ready = self.store.last_scan is not None
        name = d.display_name if d else "No wireless devices yet" if ready else "Looking for devices"
        about = d.describe(now) if d else "Connect a Bluetooth device or plug in a USB receiver. It appears here by itself." if ready else ""
        line = Gtk.Box(spacing=8)
        head = label(name, "pg-name", ellipsize=Pango.EllipsizeMode.END, max_width_chars=19)
        if d:
            line.add(self._icon(icon_for(d.kind, d.name), 20, "#FFFFFF"))
            line.add(head)
            line.add(self._icon("pen", 13, "#B8BDC2"))
            rename = Gtk.Button(relief=Gtk.ReliefStyle.NONE, tooltip_text="Rename", halign=Gtk.Align.START)
            rename.add(line)
            rename.get_accessible().set_name("Rename " + name)
            rename.connect("clicked", lambda _: self._start_rename(d))
            self.title_box.add(rename)
        else:
            head.set_margin_top(7)
            head.set_margin_start(7)
            line.add(head)
            self.title_box.add(line)
        self.title_box.add(label(about, "pg-about", margin_start=8, wrap=True, max_width_chars=34))
        self.title_box.show_all()

    def _start_rename(self, d):
        self.renaming = True
        for w in self.title_box.get_children():
            w.destroy()
        entry = Gtk.Entry(text=d.display_name, max_length=40, width_chars=24, margin_start=7)
        entry.get_accessible().set_name("Device name")

        def finish(save):
            if not self.renaming:
                return False
            self.renaming = False
            text = entry.get_text().strip()
            if save:
                d.custom_name = None if text in ("", d.name) else text
                self.store.save()
            GLib.idle_add(self.rebuild)  # not here: the entry must outlive its own signal
            return False

        def on_key(_, event):
            if event.keyval != Gdk.KEY_Escape:
                return False
            finish(False)
            return True

        entry.connect("activate", lambda _: finish(True))
        entry.connect("focus-out-event", lambda *_: finish(True))
        entry.connect("key-press-event", on_key)
        self.title_box.add(entry)
        entry.show()
        entry.grab_focus()

    def _row(self, d, now):
        dark = is_dark()
        colors, text = drawing.colors_for(d, self.store.alert_at), self._text_color()
        ring = Gtk.DrawingArea()
        ring.set_size_request(40, 40)
        track = (1, 1, 1, 0.15) if dark else (0, 0, 0, 0.12)
        ring.connect("draw", lambda _, cr: drawing.draw_ring(cr, 40, d.fill, colors[3 if dark else 4], track))
        gauge = Gtk.Overlay(valign=Gtk.Align.CENTER)
        gauge.add(ring)
        icon = self._icon(icon_for(d.kind, d.name), 18, text)
        icon.set_halign(Gtk.Align.CENTER)
        icon.set_valign(Gtk.Align.CENTER)
        gauge.add_overlay(icon)

        words = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, valign=Gtk.Align.CENTER)
        words.add(label(d.display_name, ellipsize=Pango.EllipsizeMode.END))
        words.add(label(d.describe(now), "pg-small", "dim-label", ellipsize=Pango.EllipsizeMode.END))
        line = Gtk.Box(spacing=12)
        line.pack_start(gauge, False, False, 0)
        line.pack_start(words, True, True, 0)
        line.pack_end(label(d.level_text, "pg-row-level"), False, False, 0)
        if not d.online:
            line.set_opacity(0.65)

        row = Gtk.ToggleButton(relief=Gtk.ReliefStyle.NONE, active=d.id == self.selected)
        row.device_id = d.id
        row.get_style_context().add_class("pg-row")
        row.get_accessible().set_name(f"{d.display_name}, {d.level_text}, {d.describe(now)}")
        row.add(line)

        def choose(_):
            self.selected = d.id
            GLib.idle_add(self.rebuild)

        row.connect("clicked", choose)
        return row


def render_sample(file, store, now):
    """Saves a picture of the panel filled with sample devices."""
    panel = Panel(store, lambda: None, Gtk.Menu, now)
    panel.remove(panel.root)
    window = Gtk.OffscreenWindow()
    window.add(panel.root)
    window.show_all()
    panel.rebuild()
    for _ in range(50):
        while Gtk.events_pending():
            Gtk.main_iteration()
        time.sleep(0.01)
    window.get_pixbuf().savev(file, "png", [], [])
