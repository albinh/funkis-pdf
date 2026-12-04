"""Makes the app icon: python assets/make_icon.py assets [variant]

A geometric F on the slate tile, with the orange dimension line from the measuring tool.
Every size is drawn on its own pixel grid (at 8x, then averaged down), so edges fall on whole pixels and the
small sizes (taskbar, title bar, Explorer) stay sharp instead of being a scaled-down blur.
Variant "a": white F, orange dimension line underneath. Variant "b": the F's middle bar is the orange line.
"""
import sys
from PIL import Image, ImageDraw

out = sys.argv[1]
variant = sys.argv[2] if len(sys.argv) > 2 else "a"
BG = (35, 48, 63, 255)       # slate
FG = (255, 255, 255, 255)
DIM = (216, 90, 48, 255)     # same orange as the length measurement


def icon(s, v):
    K = 8
    im = Image.new("RGBA", (s * K, s * K), (0, 0, 0, 0))
    d = ImageDraw.Draw(im)

    def p(u):  # 24-unit design grid -> whole target pixels -> canvas
        return round(u * s / 24) * K

    def box(x0, y0, x1, y1, c):
        d.rectangle((p(x0), p(y0), p(x1) - 1, p(y1) - 1), fill=c)

    m = 0 if s <= 32 else p(1)
    d.rounded_rectangle((m, m, s * K - 1 - m, s * K - 1 - m), radius=p(5.5), fill=BG)
    if v == "a":
        box(7, 4, 11, 16.5, FG)      # stem
        box(7, 4, 18, 7.5, FG)       # top bar
        box(7, 9.5, 15.5, 12.5, FG)  # middle bar
        # dimension line with end ticks
        box(6, 18.5, 18, 20.5, DIM)
        box(6, 17, 7.5, 22, DIM)
        box(16.5, 17, 18, 22, DIM)
    else:
        box(7, 4, 11, 20, FG)        # stem
        box(7, 4, 18, 7.5, FG)       # top bar
        box(7, 10.5, 19, 13, DIM)    # middle bar = dimension line
        box(17.5, 9, 19, 14.5, DIM)  # its end tick
    return im.resize((s, s), Image.BOX)


sizes = [16, 20, 24, 32, 40, 48, 64, 128, 256]


def preview(variants, path):
    sizes = [16, 20, 24, 32, 40, 48, 64, 128]
    W = sum(sizes) + 20 * len(sizes) + 20
    rows = len(variants)
    prev = Image.new("RGBA", (W, rows * 2 * 150 + rows * 170), (243, 242, 238, 255))
    dr = ImageDraw.Draw(prev)
    y = 0
    for v in variants:
        imgs = [icon(s, v) for s in sizes]
        dr.rectangle((0, y + 150, W, y + 300), fill=(32, 32, 32, 255))
        x = 20
        for s, im in zip(sizes, imgs):
            for oy in (0, 150):
                prev.alpha_composite(im, (x, y + oy + 75 - s // 2))
            x += s + 20
        x = 20
        for s, im in zip(sizes[:4], imgs[:4]):  # small sizes enlarged 5x, to see the pixels
            prev.alpha_composite(im.resize((s * 5, s * 5), Image.NEAREST), (x, y + 305))
            x += s * 5 + 20
        y += 470
    prev.save(path)


if variant == "both":
    preview(["a", "b"], out + "/icon-variants.png")
else:
    imgs = [icon(s, variant) for s in sizes]
    imgs[-1].save(out + "/icon-256.png")
    icon(512, variant).save(out + "/icon-512.png")
    imgs[-1].save(out + "/app.ico", sizes=[(s, s) for s in sizes], append_images=imgs[:-1])
    preview([variant], out + "/icon-preview.png")
