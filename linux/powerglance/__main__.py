"""Entry point of the powerglance command."""
import argparse
import signal
import sys
from datetime import datetime


def main():
    parser = argparse.ArgumentParser(prog="powerglance", description="Battery levels of your wireless devices in the system tray.")
    parser.add_argument("--quiet", action="store_true", help="start without opening the panel")
    parser.add_argument("--scan", action="store_true", help="print what every reader finds, then exit")
    parser.add_argument("--version", action="store_true", help="print the version, then exit")
    parser.add_argument("--render-sample", metavar="FILE", help=argparse.SUPPRESS)
    args = parser.parse_args()

    if args.scan:
        from .devices import scan
        for r in scan(print):
            level = f"{r.percent}%" if r.percent is not None else r.coarse or "no level"
            print(f"  {r.name} [{r.kind}, {r.source}, {r.id}]: {level}{', charging' if r.charging else ''}")
        return 0

    from gi import require_version
    require_version("Gtk", "3.0")
    from gi.repository import GLib, Gtk

    from .app import APP_ID, App, version
    if args.version:
        print("PowerGlance", version())
        return 0
    if not Gtk.init_check(None)[0]:
        print("PowerGlance needs a desktop session.", file=sys.stderr)
        return 1
    if args.render_sample:
        from .core import sample_store
        from .panel import render_sample
        now = datetime(2026, 12, 28, 16, 0)
        render_sample(args.render_sample, sample_store(now), now)
        return 0

    GLib.set_prgname(APP_ID)  # ties the window to its launcher and icon
    app = App(args.quiet)
    app.register(None)
    if app.get_is_remote() and args.quiet:
        return 0  # already running, and nobody asked for the panel
    for s in (signal.SIGINT, signal.SIGTERM):
        GLib.unix_signal_add(GLib.PRIORITY_DEFAULT, s, app.quit)
    return app.run(None)


if __name__ == "__main__":
    sys.exit(main())
