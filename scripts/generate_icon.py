"""Draws the NoCap icons (flat, no gradients): the capture icon (assets/NoCap.png, assets/NoCap.ico) and the
NoCap Editor icon (assets/NoCapEditor.png, assets/NoCapEditor.ico): same tile, a picture with an orange pencil, and
the NoCap Library icon (assets/NoCapLibrary.png, assets/NoCapLibrary.ico): same tile, a grid of four thumbnails.

Usage: python3 scripts/generate_icon.py
Needs Pillow. Each size is drawn at 8x and downsampled; 16-24 px use a simpler drawing.
"""
from pathlib import Path
from PIL import Image, ImageDraw

NAVY = (7, 31, 67, 255)        # tile, same navy as the other TechSavage1989 app icons
CYAN = (8, 185, 242, 255)      # border and selection
WHITE = (255, 255, 255, 255)   # viewfinder corners
ORANGE = (255, 139, 23, 255)   # annotation arrow
ROOT = Path(__file__).resolve().parents[1]


def draw(size: int) -> Image.Image:
    s = 8 * size
    u = s / 256.0
    im = Image.new("RGBA", (s, s), (0, 0, 0, 0))
    d = ImageDraw.Draw(im)
    simple = size <= 24
    # Tile with cyan border.
    border = (14 if simple else 9) * u
    d.rounded_rectangle([4 * u, 4 * u, 252 * u, 252 * u], radius=40 * u, fill=CYAN)
    d.rounded_rectangle([4 * u + border, 4 * u + border, 252 * u - border, 252 * u - border],
                        radius=40 * u - border * 0.7, fill=NAVY)
    # Viewfinder corners.
    w = (22 if simple else 14) * u
    a, b = 52 * u, 204 * u
    arm = (58 if simple else 46) * u
    for (x, y, dx, dy) in [(a, a, 1, 1), (b, a, -1, 1), (a, b, 1, -1), (b, b, -1, -1)]:
        d.rectangle([min(x, x + dx * arm), min(y, y + dy * w), max(x, x + dx * arm), max(y, y + dy * w)], fill=WHITE)
        d.rectangle([min(x, x + dx * w), min(y, y + dy * arm), max(x, x + dx * w), max(y, y + dy * arm)], fill=WHITE)
    if simple:
        d.rectangle([98 * u, 98 * u, 158 * u, 158 * u], fill=CYAN)
    else:
        # Selected region (cyan) with an orange annotation arrow pointing at it.
        d.rectangle([92 * u, 96 * u, 170 * u, 160 * u], outline=CYAN, width=int(12 * u))
        d.line([150 * u, 186 * u, 118 * u, 140 * u], fill=ORANGE, width=int(14 * u))
        d.polygon([(104 * u, 120 * u), (140 * u, 134 * u), (116 * u, 156 * u)], fill=ORANGE)
    return im.resize((size, size), Image.LANCZOS)


def draw_editor(size: int) -> Image.Image:
    """The NoCap Editor icon: the same tile, a white picture (cyan hills) and an orange pencil across it."""
    s = 8 * size
    u = s / 256.0
    im = Image.new("RGBA", (s, s), (0, 0, 0, 0))
    d = ImageDraw.Draw(im)
    simple = size <= 24
    border = (14 if simple else 9) * u
    d.rounded_rectangle([4 * u, 4 * u, 252 * u, 252 * u], radius=40 * u, fill=CYAN)
    d.rounded_rectangle([4 * u + border, 4 * u + border, 252 * u - border, 252 * u - border],
                        radius=40 * u - border * 0.7, fill=NAVY)
    # Picture: white sheet with cyan hills (and a sun when there is room).
    x0, y0, x1, y1 = (46, 58, 180, 170) if not simple else (40, 52, 176, 168)
    d.rounded_rectangle([x0 * u, y0 * u, x1 * u, y1 * u], radius=(10 if not simple else 8) * u, fill=WHITE)
    if simple:
        d.polygon([(x0 * u, y1 * u), (96 * u, 104 * u), (x1 * u, y1 * u)], fill=CYAN)
    else:
        m = 12
        d.polygon([((x0 + m) * u, (y1 - m) * u), (86 * u, 110 * u), (116 * u, 140 * u), (136 * u, 120 * u),
                   ((x1 - m) * u, (y1 - m) * u)], fill=CYAN)
        d.ellipse([134 * u, 74 * u, 160 * u, 100 * u], fill=CYAN)
    # Pencil from the bottom right towards the picture, outlined in navy so it reads over the sheet.
    import math
    ax, ay = (118, 136) if not simple else (112, 132)   # tip
    bx, by = (214, 216) if not simple else (220, 222)   # end
    ang = math.atan2(by - ay, bx - ax)
    half = (17 if not simple else 24) * u
    nx, ny = -math.sin(ang) * half, math.cos(ang) * half
    tipl = (30 if not simple else 40) * u
    cx, cy = ax * u + math.cos(ang) * tipl, ay * u + math.sin(ang) * tipl
    ex, ey = bx * u, by * u
    out = 7 * u
    onx, ony = -math.sin(ang) * (half + out), math.cos(ang) * (half + out)
    d.polygon([(ax * u - math.cos(ang) * out, ay * u - math.sin(ang) * out), (cx + onx, cy + ony),
               (ex + onx + math.cos(ang) * out, ey + ony + math.sin(ang) * out),
               (ex - onx + math.cos(ang) * out, ey - ony + math.sin(ang) * out), (cx - onx, cy - ony)], fill=NAVY)
    d.polygon([(cx + nx, cy + ny), (ex + nx, ey + ny), (ex - nx, ey - ny), (cx - nx, cy - ny)], fill=ORANGE)
    d.polygon([(ax * u, ay * u), (cx + nx, cy + ny), (cx - nx, cy - ny)], fill=WHITE)
    if not simple:
        lead = 0.4
        lx, ly = ax * u + math.cos(ang) * tipl * lead, ay * u + math.sin(ang) * tipl * lead
        d.polygon([(ax * u, ay * u), (lx + nx * lead, ly + ny * lead), (lx - nx * lead, ly - ny * lead)], fill=NAVY)
        # Eraser band.
        bandl = 22 * u
        fx, fy = ex - math.cos(ang) * bandl, ey - math.sin(ang) * bandl
        d.polygon([(fx + nx, fy + ny), (ex + nx, ey + ny), (ex - nx, ey - ny), (fx - nx, fy - ny)], fill=WHITE)
    return im.resize((size, size), Image.LANCZOS)


def draw_library(size: int) -> Image.Image:
    """The NoCap Library icon: the same tile, a 2 x 2 grid of white thumbnails (cyan hills), the newest one orange-edged."""
    s = 8 * size
    u = s / 256.0
    im = Image.new("RGBA", (s, s), (0, 0, 0, 0))
    d = ImageDraw.Draw(im)
    simple = size <= 24
    border = (14 if simple else 9) * u
    d.rounded_rectangle([4 * u, 4 * u, 252 * u, 252 * u], radius=40 * u, fill=CYAN)
    d.rounded_rectangle([4 * u + border, 4 * u + border, 252 * u - border, 252 * u - border],
                        radius=40 * u - border * 0.7, fill=NAVY)
    gap = 16 if not simple else 20
    lo, hi = (50, 206) if not simple else (44, 212)
    cell = (hi - lo - gap) / 2
    for row in range(2):
        for col in range(2):
            x0 = lo + col * (cell + gap)
            y0 = lo + row * (cell + gap)
            x1, y1 = x0 + cell, y0 + cell
            newest = row == 0 and col == 0
            if newest and not simple:
                o = 7
                d.rounded_rectangle([(x0 - o) * u, (y0 - o) * u, (x1 + o) * u, (y1 + o) * u], radius=12 * u, fill=ORANGE)
            d.rounded_rectangle([x0 * u, y0 * u, x1 * u, y1 * u], radius=(8 if not simple else 6) * u,
                                fill=ORANGE if (newest and simple) else WHITE)
            if not simple:
                m = 9
                d.polygon([((x0 + m) * u, (y1 - m) * u), ((x0 + cell * 0.38) * u, (y0 + cell * 0.45) * u),
                           ((x0 + cell * 0.62) * u, (y0 + cell * 0.68) * u), ((x0 + cell * 0.74) * u, (y0 + cell * 0.56) * u),
                           ((x1 - m) * u, (y1 - m) * u)], fill=CYAN)
    return im.resize((size, size), Image.LANCZOS)


def draw_capture_widget(size: int) -> Image.Image:
    """A capture window with a distinct orange shutter button."""
    s = 8 * size
    u = s / 256.0
    im = Image.new("RGBA", (s, s), (0, 0, 0, 0))
    d = ImageDraw.Draw(im)
    d.rounded_rectangle([4*u, 4*u, 252*u, 252*u], radius=40*u, fill=CYAN)
    d.rounded_rectangle([18*u, 18*u, 238*u, 238*u], radius=30*u, fill=NAVY)
    d.rounded_rectangle([47*u, 55*u, 209*u, 201*u], radius=20*u, fill=WHITE)
    d.rounded_rectangle([64*u, 89*u, 192*u, 185*u], radius=8*u, fill=NAVY)
    d.ellipse([98*u, 107*u, 158*u, 167*u], fill=ORANGE)
    return im.resize((size, size), Image.LANCZOS)


SIZES = [16, 20, 24, 32, 40, 48, 64, 128, 256]


def write(name: str, painter, png: bool = True) -> None:
    images = [painter(n) for n in SIZES]
    (ROOT / "assets").mkdir(exist_ok=True)
    if png:
        images[-1].save(ROOT / "assets" / f"{name}.png")
    images[-1].save(ROOT / "assets" / f"{name}.ico", sizes=[(n, n) for n in SIZES], append_images=images[:-1])
    print(f"wrote assets/{name}.ico", SIZES)


def main() -> None:
    write("NoCap", draw)
    write("NoCapEditor", draw_editor)
    write("NoCapLibrary", draw_library)
    write("NoCapCaptureWidget", draw_capture_widget, png=False)


if __name__ == "__main__":
    main()
