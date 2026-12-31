"""Everything drawn by hand: the tray icon, the liquid tank and the rings. Colours follow src/Liquid.cs."""
import math
from html import escape

import cairo

from .core import severity

# shine, top, deep, ring on a dark theme, ring on a light theme
GOOD = ("#7DF5CF", "#12806A", "#06403F", "#35CFA2", "#0B8767")
LOW = ("#FFD58A", "#A8620C", "#57290A", "#F2A940", "#AD6200")
CRITICAL = ("#FFB0A1", "#B83A2C", "#5C1420", "#F56B58", "#C43626")
CHARGING = ("#9CD8FF", "#1F6FC2", "#10296B", "#57B0FF", "#1A6FCB")
OFF = ("#9AA5AF", "#4A545D", "#2A3138", "#828D97", "#7C8791")


def colors_for(device, alert_at):
    if device is None or not device.online:
        return OFF
    if device.charging:
        return CHARGING
    return (GOOD, LOW, CRITICAL)[severity(device.fill, alert_at)]


def rgb(color):
    return tuple(int(color[i:i + 2], 16) / 255 for i in (1, 3, 5))


def tray_svg(device, alert_at):
    """A battery filled to the level, with the number on top; the same drawing as the Windows tray icon."""
    _, top, deep, edge, _ = colors_for(device, alert_at)
    if device is None:  # nothing read yet: a plain bolt
        fill, mark = 0, '<path fill="#FFF" d="M17 7 8 18H14L12 25 21 14H15Z"/>'
    else:
        text = device.level_text.rstrip("%") if device.percent is not None else device.coarse[0]
        size, y = (15, 21.5) if len(text) > 2 else (20, 23)
        fill = device.fill
        mark = (f'<text x="14.5" y="{y}" font-family="Ubuntu Sans, Ubuntu, sans-serif" font-weight="bold" font-size="{size}" '
                f'text-anchor="middle" fill="#FFF">{escape(text)}</text>')
    return (f'<svg xmlns="http://www.w3.org/2000/svg" width="32" height="32" viewBox="0 0 32 32">'
            f'<defs><clipPath id="body"><rect x="1" y="4.5" width="27" height="23" rx="6"/></clipPath></defs>'
            f'<rect x="27" y="11" width="5" height="10" rx="2" fill="{edge}"/>'
            f'<rect x="1" y="4.5" width="27" height="23" rx="6" fill="{deep}"/>'
            f'<rect y="4" width="{29 * fill:.2f}" height="24" fill="{top}" clip-path="url(#body)"/>'
            f'<rect x="1" y="4.5" width="27" height="23" rx="6" fill="none" stroke="{edge}" stroke-width="1.5"/>{mark}</svg>')


def draw_tank(cr, width, height, fill, colors, phase):
    """Dark glass with liquid up to the level. The phase moves the waves."""
    shine, top, deep = (rgb(c) for c in colors[:3])
    glass = cairo.LinearGradient(0, 0, 0, height)
    glass.add_color_stop_rgb(0, 0.21, 0.23, 0.25)
    glass.add_color_stop_rgb(0.5, 0.10, 0.12, 0.14)
    glass.add_color_stop_rgb(1, 0.08, 0.10, 0.12)
    cr.set_source(glass)
    cr.paint()
    surface = height * (1 - 0.92 * fill) if fill > 0 else height + 10

    glow = cairo.RadialGradient(width / 2, surface, 0, width / 2, surface, width * 0.6)
    glow.add_color_stop_rgba(0, *top, 0.45)
    glow.add_color_stop_rgba(1, *top, 0)
    cr.set_source(glow)
    cr.paint()

    def wave(shift, size):
        for x in range(0, width + 4, 4):
            cr.line_to(x, surface + size * math.sin(x / width * 2 * math.pi * 1.3 + phase + shift))

    def body(shift, size):
        cr.new_path()
        wave(shift, size)
        cr.line_to(width + 4, height + 1)
        cr.line_to(0, height + 1)
        cr.close_path()

    body(2.2, 5)
    cr.set_source_rgba(*shine, 0.22)
    cr.fill()
    body(0, 3.5)
    liquid = cairo.LinearGradient(0, surface, 0, max(height, surface + 1))
    liquid.add_color_stop_rgb(0, *top)
    liquid.add_color_stop_rgb(1, *deep)
    cr.set_source(liquid)
    cr.fill()
    cr.new_path()
    wave(0, 3.5)
    cr.set_source_rgb(*shine)
    cr.set_line_width(1.5)
    cr.stroke()


def draw_ring(cr, size, fill, color, track):
    cr.set_line_width(3)
    cr.set_source_rgba(*track)
    cr.arc(size / 2, size / 2, size / 2 - 2, 0, 2 * math.pi)
    cr.stroke()
    if fill > 0:
        cr.set_line_cap(cairo.LINE_CAP_ROUND)
        cr.set_source_rgb(*rgb(color))
        cr.arc(size / 2, size / 2, size / 2 - 2, -math.pi / 2, -math.pi / 2 + 2 * math.pi * fill)
        cr.stroke()
