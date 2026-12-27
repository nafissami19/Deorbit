"""Prepares the planet maps, and the small planets in the side bar. Needs Pillow and numpy.
Usage: python make-art.py <folder with the 2k_*.jpg maps from solarsystemscope.com/textures>"""
import sys, pathlib
import numpy as np
from PIL import Image, ImageDraw
src, here = pathlib.Path(sys.argv[1]), pathlib.Path(__file__).parent
out = here / "worlds"; out.mkdir(exist_ok=True)
SIZE = (1024, 512)
def load(n): return Image.open(src / f"2k_{n}.jpg").convert("RGB").resize(SIZE, Image.LANCZOS)
def save(im, n, gain=1.0): im.point(lambda v: min(255, int(v * gain))).save(out / f"{n}.jpg", quality=86, optimize=True)
day, cloud = np.asarray(load("earth_daymap"), float), np.asarray(load("earth_clouds").convert("L"), float)[..., None] / 255
save(Image.fromarray(np.clip(day * 1.08 * (1 - cloud * .82) + 245 * cloud * .82, 0, 255).astype("uint8")), "earth")
for n, gain in (("sun", 1.0), ("jupiter", 1.0), ("saturn", 1.0), ("neptune", 1.15), ("mars", 1.05), ("uranus", .82), ("venus_atmosphere", .92), ("moon", 1.05)):
    save(load(n), n.split("_")[0], gain)
Image.open(src / "2k_saturn_ring_alpha.png").convert("RGBA").resize((512, 4), Image.LANCZOS).save(out / "ring.png")

def ball(tex, n, lon=0.5, glow=False):
    N = n * 4; y, x = np.mgrid[0:N, 0:N]; x = (x + .5) / N * 2 - 1; y = 1 - (y + .5) / N * 2
    r = np.sqrt(x * x + y * y); z = np.sqrt(np.clip(1 - r * r, 0, 1))
    t = np.asarray(tex, float) / 255; h, w = t.shape[:2]
    c = t[np.clip(((.5 - np.arcsin(np.clip(y, -1, 1)) / np.pi) * h).astype(int), 0, h - 1), (((np.arctan2(x, z) / (2 * np.pi) + lon) % 1) * w).astype(int) % w]
    l = 1.15 if glow else np.clip((x * -.5 + y * .42 + z * .757) * 1.15 + .15, 0.07, 1.2)[..., None]
    a = np.clip((1 - r) * N / 2, 0, 1)
    return Image.fromarray((np.dstack([np.clip(c * l, 0, 1), a]) * 255).astype("uint8"), "RGBA").resize((n, n), Image.LANCZOS)
def ringed(b, n, colour, w, k=.98, sq=.30):
    big = n * 4; im = Image.new("RGBA", (big, big)); d = ImageDraw.Draw(im); rx, ry = big * k / 2, big * k / 2 * sq
    d.ellipse((big/2 - rx, big/2 - ry, big/2 + rx, big/2 + ry), outline=colour, width=int(w * 4)); im = im.rotate(20, Image.BICUBIC).resize((n, n), Image.LANCZOS)
    m = Image.new("L", (big, big)); ImageDraw.Draw(m).rectangle((0, big/2, big, big), fill=255); m = m.rotate(20, Image.BICUBIC).resize((n, n))
    c = Image.new("RGBA", (n, n)); c.alpha_composite(im); o = (n - b.width) // 2; c.alpha_composite(b, (o, o))
    front = im.copy(); front.putalpha(Image.fromarray((np.asarray(im)[..., 3] / 255. * np.asarray(m)).astype("uint8"))); c.alpha_composite(front); return c
order = ["earth", "sun", "jupiter", "saturn", "neptune", "mars", "uranus", "venus", "moon"]
S = 72; strip = Image.new("RGBA", (S * 9, S))
def small(n): return Image.open(out / f"{n}.jpg").convert("RGB").resize((512, 256), Image.LANCZOS)
for i, n in enumerate(order):
    b = ringed(ball(small(n), 45), S, (226, 205, 160, 235), 5) if n == "saturn" else ball(small(n), S, .72 if n == "earth" else .5, n == "sun")
    strip.alpha_composite(b, (i * S, 0))
strip.save(out / "rail.png", optimize=True)
