"""Draws the Deorbit logo, a planet with a comet winding down around it: logo.svg, logo.png and Deorbit.ico.
Needs Pillow, and Microsoft Edge (part of Windows) to turn the drawing into pictures."""
import math, os, pathlib, subprocess, tempfile
from PIL import Image
here = pathlib.Path(__file__).resolve().parent

def logo(R, wide, flat, turn, thick, gap, head, end, shine):
    c, s = math.cos(math.radians(turn)), math.sin(math.radians(turn)); P = []
    for i in range(320):                       # the comet's path: starts hidden behind the planet, ends at its head
        k = i / 319; deg = -105 + (end + 105) * k; t = math.radians(deg); x, y = wide * math.cos(t), wide * flat * math.sin(t)
        P.append((256 + x * c - y * s, 256 + x * s + y * c, 9 + (thick - 9) * k ** .7, deg))
    dots = lambda ps, g=0: "".join(f'<circle cx="{x:.1f}" cy="{y:.1f}" r="{w + g:.1f}"/>' for x, y, w, _ in ps)
    back, front = [p for p in P if p[3] < 2], [p for p in P if p[3] >= -2]; hx, hy = P[-1][:2]; a, b = 256 - R * .36, 256 - R * .50
    light = f'<ellipse cx="{a:.0f}" cy="{b:.0f}" rx="{R * .34:.0f}" ry="{R * .17:.0f}" transform="rotate(-36 {a:.0f} {b:.0f})" fill="#fff" opacity=".4"/>' if shine else ""
    return f'''<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 512 512"><defs>
<radialGradient id="g" cx=".33" cy=".26" r=".86"><stop offset="0" stop-color="#A5F1FF"/><stop offset=".34" stop-color="#35B6FF"/><stop offset=".72" stop-color="#2563FF"/><stop offset="1" stop-color="#3B1FC4"/></radialGradient>
<linearGradient id="f" x1="1" y1="0" x2="0" y2="1"><stop offset=".06" stop-color="#FF2E63"/><stop offset=".48" stop-color="#FF7A1A"/><stop offset=".9" stop-color="#FFC21F"/></linearGradient>
<radialGradient id="h" cx=".42" cy=".38" r=".62"><stop offset="0" stop-color="#FFFFFF"/><stop offset=".45" stop-color="#FFEFA8"/><stop offset="1" stop-color="#FFB800"/></radialGradient>
<mask id="cut"><rect width="512" height="512" fill="#fff"/><g fill="#000">{dots(front, gap)}<circle cx="{hx:.1f}" cy="{hy:.1f}" r="{head + gap}"/></g></mask>
<mask id="b"><g fill="#fff">{dots(back)}</g><circle cx="256" cy="256" r="{R + gap}" fill="#000"/></mask><mask id="t"><g fill="#fff">{dots(front)}</g></mask></defs>
<rect width="512" height="512" fill="url(#f)" mask="url(#b)"/><g mask="url(#cut)"><circle cx="256" cy="256" r="{R}" fill="url(#g)"/>{light}</g>
<rect width="512" height="512" fill="url(#f)" mask="url(#t)"/><circle cx="{hx:.1f}" cy="{hy:.1f}" r="{head}" fill="url(#h)"/></svg>'''

def picture(svg):
    edge = next(p for p in (pathlib.Path(os.environ[v]) / "Microsoft/Edge/Application/msedge.exe" for v in ("ProgramFiles(x86)", "ProgramFiles")) if p.exists())
    with tempfile.TemporaryDirectory(ignore_cleanup_errors=True) as t:
        t = pathlib.Path(t); (t / "a.html").write_text("<style>*{margin:0}svg{display:block;width:1024px;height:1024px}</style>" + svg)
        subprocess.run([str(edge), "--headless=new", "--disable-gpu", "--no-first-run", f"--user-data-dir={t / 'p'}", "--hide-scrollbars", "--default-background-color=00000000",
                        "--window-size=1024,1024", f"--screenshot={t / 'a.png'}", (t / "a.html").as_uri()], check=True, timeout=40, capture_output=True)
        return Image.open(t / "a.png").convert("RGBA").copy()

big = logo(196, 249, .34, -27, 34, 13, 48, 146, True)
small = logo(204, 244, .30, -27, 44, 18, 60, 143, False)      # bolder, for 24 pixels and below
(here / "logo.svg").write_text(big, encoding="utf-8")
B, S = picture(big), picture(small)
B.resize((512, 512), Image.LANCZOS).save(here / "logo.png", optimize=True)
sizes = (256, 128, 64, 48, 40, 32, 24, 20, 16)
im = [(S if n <= 24 else B).resize((n, n), Image.LANCZOS) for n in sizes]
im[0].save(here / "Deorbit.ico", sizes=[(n, n) for n in sizes], append_images=im[1:])
