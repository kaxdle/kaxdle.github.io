"""Draws the program icon and writes src/SuaPDF.ico (needs Pillow)."""
import io
import os
import struct

from PIL import Image, ImageDraw

BLUE, FOLD, WHITE, PEN, TIP = (29, 78, 216, 255), (147, 180, 255, 255), (255, 255, 255, 255), (255, 159, 28, 255), (40, 40, 60, 255)
SIZES = (16, 20, 24, 32, 40, 48, 64, 128, 256)


def draw(size):
    """A blue page with a folded corner, lines of text on it and a pencil across."""
    k = 8 if size <= 64 else 4
    n = size * k
    im = Image.new("RGBA", (n, n), (0, 0, 0, 0))
    d = ImageDraw.Draw(im)

    def p(*xy):
        return [(x * n / 32.0, y * n / 32.0) for x, y in xy]

    # Page.
    r = 2.6 * n / 32
    x0, y0, x1, y1 = 4 * n / 32, 1 * n / 32, 26 * n / 32, 31 * n / 32
    page = Image.new("L", (n, n), 0)
    m = ImageDraw.Draw(page)
    m.rounded_rectangle((x0, y0, x1, y1), r, fill=255)
    m.polygon(p((18, 0), (27, 0), (27, 9)), fill=0)
    im.paste(BLUE, (0, 0), page)
    d.polygon(p((18, 1), (18, 9), (26, 9)), fill=FOLD)

    # Text; small sizes have no room for details.
    lines = ((8, 12.5, 14), (8, 17.5, 18), (8, 22.5, 13)) if size >= 32 else ((8, 13, 15), (8, 19, 14))
    h = 1.15 if size >= 32 else 1.5
    for x, y, e in lines:
        d.rounded_rectangle((x * n / 32, (y - h) * n / 32, e * n / 32, (y + h) * n / 32), h * n / 32, fill=WHITE)

    # Pencil from the upper right down to the text, with a gap around it.
    def pencil(wide, colour, tip, grow=0.0):
        # Direction of the pencil and across it.
        ux, uy = -0.7071, 0.7071
        vx, vy = 0.7071, 0.7071
        bx, by = 28.4 - ux * grow, 9.7 - uy * grow
        length, point = 14.5 + 2 * grow, 4.6 + grow * 0.6
        w = wide / 2 + grow
        a = (bx + vx * w, by + vy * w)
        b = (bx - vx * w, by - vy * w)
        c = (b[0] + ux * length, b[1] + uy * length)
        e = (a[0] + ux * length, a[1] + uy * length)
        t = (bx + ux * (length + point), by + uy * (length + point))
        d.polygon(p(a, b, c, t, e), fill=colour)
        if tip:
            q = 0.45
            d.polygon(p((t[0] + (c[0] - t[0]) * q, t[1] + (c[1] - t[1]) * q), t, (t[0] + (e[0] - t[0]) * q, t[1] + (e[1] - t[1]) * q)), fill=tip)

    wide = 5.6 if size >= 32 else 6.4
    pencil(wide, WHITE, None, 1.1)
    pencil(wide, PEN, TIP)
    return im.resize((size, size), Image.LANCZOS)


def bitmap(im):
    """32 bit DIB with an empty mask, the form every Windows version reads."""
    w, h = im.size
    px = im.convert("RGBA").tobytes("raw", "BGRA", 0, -1)
    mask = bytes((((w + 31) // 32) * 4) * h)
    return struct.pack("<IiiHHIIiiII", 40, w, h * 2, 1, 32, 0, len(px) + len(mask), 0, 0, 0, 0) + px + mask


def main():
    parts = []
    for s in SIZES:
        im = draw(s)
        if s >= 128:
            b = io.BytesIO()
            im.save(b, "PNG", optimize=True)
            parts.append((s, b.getvalue()))
        else:
            parts.append((s, bitmap(im)))
    out = struct.pack("<HHH", 0, 1, len(parts))
    at = 6 + 16 * len(parts)
    for s, data in parts:
        out += struct.pack("<BBBBHHII", s % 256, s % 256, 0, 0, 1, 32, len(data), at)
        at += len(data)
    out += b"".join(data for _, data in parts)
    path = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "src", "SuaPDF.ico")
    with open(path, "wb") as f:
        f.write(out)
    print(os.path.normpath(path), len(out))


if __name__ == "__main__":
    main()
