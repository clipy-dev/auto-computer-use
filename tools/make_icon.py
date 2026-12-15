"""Renders assets/icon.ico (+ icon.png) with anti-aliased vector drawing.

Every size is drawn natively at that size (not downscaled from 256 px),
so small icons in the taskbar / Explorer stay crisp with smooth edges.

    pip install cairocffi pillow
    python tools/make_icon.py
"""
import io
import math
import os
import struct

import cairocffi as cairo
from PIL import Image

SIZES = [16, 20, 24, 32, 40, 48, 64, 96, 128, 256]
ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))


def squircle(ctx, x, y, s, n=5.0, steps=256):
    """Superellipse (iOS/Win11-like continuous corners)."""
    cx, cy, r = x + s / 2, y + s / 2, s / 2
    for i in range(steps + 1):
        t = 2 * math.pi * i / steps
        ct, st = math.cos(t), math.sin(t)
        px = cx + r * math.copysign(abs(ct) ** (2 / n), ct)
        py = cy + r * math.copysign(abs(st) ** (2 / n), st)
        (ctx.move_to if i == 0 else ctx.line_to)(px, py)
    ctx.close_path()


def pointer(ctx, x, y, k):
    """Classic arrow pointer, tip at (x, y), unit size k."""
    pts = [(0, 0), (0, 15.5), (4.1, 11.9), (6.9, 18.2), (9.6, 17.0), (6.9, 10.9), (12.2, 10.9)]
    for i, (px, py) in enumerate(pts):
        (ctx.move_to if i == 0 else ctx.line_to)(x + px * k, y + py * k)
    ctx.close_path()


def render(size):
    surf = cairo.ImageSurface(cairo.FORMAT_ARGB32, size, size)
    ctx = cairo.Context(surf)
    ctx.set_antialias(cairo.ANTIALIAS_BEST)
    s = float(size)
    pad = s * (0.04 if size >= 32 else 0.0)
    box = s - 2 * pad

    # Body: deep blue -> violet gradient squircle
    squircle(ctx, pad, pad, box)
    g = cairo.LinearGradient(0, pad, s, s - pad)
    g.add_color_stop_rgb(0.0, 0x25 / 255, 0x63 / 255, 0xEB / 255)
    g.add_color_stop_rgb(1.0, 0x7C / 255, 0x3A / 255, 0xED / 255)
    ctx.set_source(g)
    ctx.fill_preserve()
    # soft top light
    hl = cairo.LinearGradient(0, pad, 0, s * 0.6)
    hl.add_color_stop_rgba(0, 1, 1, 1, 0.22)
    hl.add_color_stop_rgba(1, 1, 1, 1, 0.0)
    ctx.set_source(hl)
    ctx.fill()

    # Ripple rings around the click point (skipped at tiny sizes for clarity)
    tip_x, tip_y = s * 0.40, s * 0.36
    if size >= 24:
        for rr, a in ((0.17, 0.55), (0.27, 0.28)):
            ctx.arc(tip_x, tip_y, s * rr, math.radians(110), math.radians(340))
            ctx.set_source_rgba(1, 1, 1, a)
            ctx.set_line_width(max(1.0, s * 0.035))
            ctx.set_line_cap(cairo.LINE_CAP_ROUND)
            ctx.stroke()

    # Pointer with a subtle shadow
    k = s / 32.0 * (1.0 if size >= 24 else 1.15)
    ctx.save()
    ctx.translate(s * 0.012, s * 0.03)
    pointer(ctx, tip_x, tip_y, k)
    ctx.set_source_rgba(0.05, 0.03, 0.25, 0.35)
    ctx.fill()
    ctx.restore()
    pointer(ctx, tip_x, tip_y, k)
    ctx.set_source_rgb(1, 1, 1)
    ctx.fill_preserve()
    ctx.set_line_join(cairo.LINE_JOIN_ROUND)
    ctx.set_line_width(max(0.6, s * 0.018))
    ctx.set_source_rgba(0.12, 0.10, 0.35, 0.55)
    ctx.stroke()

    buf = io.BytesIO()
    surf.write_to_png(buf)
    return buf.getvalue()


def main():
    pngs = {sz: render(sz) for sz in SIZES}
    # ICO with PNG-compressed entries (supported since Windows Vista)
    out = io.BytesIO()
    out.write(struct.pack("<HHH", 0, 1, len(SIZES)))
    offset = 6 + 16 * len(SIZES)
    for sz in SIZES:
        data = pngs[sz]
        d = 0 if sz >= 256 else sz
        out.write(struct.pack("<BBBBHHII", d, d, 0, 0, 1, 32, len(data), offset))
        offset += len(data)
    for sz in SIZES:
        out.write(pngs[sz])
    os.makedirs(os.path.join(ROOT, "assets"), exist_ok=True)
    with open(os.path.join(ROOT, "assets", "icon.ico"), "wb") as f:
        f.write(out.getvalue())
    with open(os.path.join(ROOT, "assets", "icon.png"), "wb") as f:
        f.write(render(512))
    # preview strip
    strip = Image.new("RGBA", (sum(SIZES) + 10 * len(SIZES), 256), (240, 242, 246, 255))
    x = 0
    for sz in SIZES:
        strip.alpha_composite(Image.open(io.BytesIO(pngs[sz])), (x, 0))
        x += sz + 10
    strip.save("/tmp/icon_preview.png")
    print("wrote assets/icon.ico, assets/icon.png")


if __name__ == "__main__":
    main()
