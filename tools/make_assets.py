"""Generates the AF.SCREENRECORDER / AF.DVR artwork:
   * Assets/AppIcon.ico   (16 … 256 px, multi-resolution)
   * Assets/AppLogo.png   (256 px, used in the app toolbar)
   * installer/Images/*.png (Inno Setup wizard images, 100 / 150 / 200 %)
   * Assets/ReadmeHero.png (hero graphic at the top of the README, 1600 × 560)
Run:  python tools/make_assets.py   (needs Pillow)"""
import math, os, sys
from PIL import Image, ImageDraw, ImageFilter, ImageFont

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
ASSETS = os.path.join(ROOT, "src", "AF.ScreenRecorder", "Assets")
WIZ = os.path.join(ROOT, "installer", "Images")
os.makedirs(ASSETS, exist_ok=True)
os.makedirs(WIZ, exist_ok=True)

FONT_DIR = "/usr/share/fonts/opentype/inter/"
def font(weight, size):
    for f in (FONT_DIR + f"Inter-{weight}.otf", "C:/Windows/Fonts/segoeuib.ttf"):
        if os.path.exists(f):
            return ImageFont.truetype(f, size)
    return ImageFont.load_default()

RED_TOP, RED_BOTTOM = (255, 112, 124), (224, 40, 58)
BG_TOP, BG_BOTTOM = (38, 45, 62), (13, 16, 22)
BRACKET = (231, 233, 238)
CLICK_COLORS = [(79, 140, 255), (255, 176, 32), (255, 77, 184)]


def vgradient(w, h, top, bottom):
    g = Image.new("RGBA", (w, h))
    px = g.load()
    for y in range(h):
        t = y / max(1, h - 1)
        c = tuple(int(top[i] + (bottom[i] - top[i]) * t) for i in range(3)) + (255,)
        for x in range(w):
            px[x, y] = c
    return g


def radial_dot(size, r, top, bottom):
    """Record button: vertical gradient disc with a soft highlight."""
    d = vgradient(size, size, top, bottom)
    mask = Image.new("L", (size, size), 0)
    ImageDraw.Draw(mask).ellipse((size / 2 - r, size / 2 - r, size / 2 + r, size / 2 + r), fill=255)
    d.putalpha(mask)
    hl = Image.new("RGBA", (size, size), (0, 0, 0, 0))
    hd = ImageDraw.Draw(hl)
    hd.ellipse((size / 2 - r * 0.62, size / 2 - r * 0.78, size / 2 + r * 0.22, size / 2 - r * 0.08), fill=(255, 255, 255, 70))
    hl = hl.filter(ImageFilter.GaussianBlur(r * 0.12))
    return Image.alpha_composite(d, Image.composite(hl, Image.new("RGBA", (size, size)), mask))


def icon_master(small=False):
    """1024 px master. 'small' uses heavier shapes so 16–32 px stay crisp."""
    S = 1024
    img = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    inset, radius = (24, 200) if small else (44, 224)
    bg = vgradient(S, S, BG_TOP, BG_BOTTOM)
    mask = Image.new("L", (S, S), 0)
    ImageDraw.Draw(mask).rounded_rectangle((inset, inset, S - inset, S - inset), radius, fill=255)
    img.paste(bg, (0, 0), mask)
    d = ImageDraw.Draw(img)
    # thin top highlight border
    d.rounded_rectangle((inset, inset, S - inset, S - inset), radius, outline=(255, 255, 255, 38), width=6)

    # selection brackets (the "area" you record)
    b_in = 190 if small else 214
    b_len = 210 if small else 176
    b_w = 92 if small else 50
    for cx, cy, sx, sy in ((b_in, b_in, 1, 1), (S - b_in, b_in, -1, 1), (b_in, S - b_in, 1, -1), (S - b_in, S - b_in, -1, -1)):
        d.line((cx, cy, cx + sx * b_len, cy), fill=BRACKET, width=b_w)
        d.line((cx, cy, cx, cy + sy * b_len), fill=BRACKET, width=b_w)
        d.ellipse((cx - b_w / 2, cy - b_w / 2, cx + b_w / 2, cy + b_w / 2), fill=BRACKET)
        for ex, ey in ((cx + sx * b_len, cy), (cx, cy + sy * b_len)):
            d.ellipse((ex - b_w / 2, ey - b_w / 2, ex + b_w / 2, ey + b_w / 2), fill=BRACKET)

    r = 210 if small else 176
    if not small:
        # click ring around the record dot – the click-effect motif
        ring = Image.new("RGBA", (S, S), (0, 0, 0, 0))
        ImageDraw.Draw(ring).ellipse((S / 2 - r - 58, S / 2 - r - 58, S / 2 + r + 58, S / 2 + r + 58),
                                     outline=(255, 90, 105, 120), width=16)
        img = Image.alpha_composite(img, ring)
    glow = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    ImageDraw.Draw(glow).ellipse((S / 2 - r * 1.15, S / 2 - r * 1.15, S / 2 + r * 1.15, S / 2 + r * 1.15), fill=(255, 60, 80, 120))
    img = Image.alpha_composite(img, glow.filter(ImageFilter.GaussianBlur(40)))
    img = Image.alpha_composite(img, radial_dot(S, r, RED_TOP, RED_BOTTOM))
    return img


def make_icon():
    big, small = icon_master(False), icon_master(True)
    sizes = [16, 20, 24, 32, 40, 48, 64, 128, 256]
    frames = [(small if s <= 32 else big).resize((s, s), Image.LANCZOS) for s in sizes]
    frames[-1].save(os.path.join(ASSETS, "AppIcon.ico"), format="ICO", sizes=[(s, s) for s in sizes], append_images=frames[:-1])
    big.resize((256, 256), Image.LANCZOS).save(os.path.join(ASSETS, "AppLogo.png"))
    big.resize((512, 512), Image.LANCZOS).save(os.path.join(ROOT, "installer", "Images", "AppIcon-512.png"))
    return big, small


def wizard_large(scale, master):
    """Left-hand wizard image, 164 × 314 at 100 %."""
    W, H = int(164 * scale), int(314 * scale)
    img = vgradient(W, H, (30, 36, 52), (11, 13, 18))
    # concentric click rings in the three click colours as background motif
    rings = Image.new("RGBA", (W, H), (0, 0, 0, 0))
    rd = ImageDraw.Draw(rings)
    cx, cy = W * 0.5, H * 0.33
    for i, col in enumerate(CLICK_COLORS):
        rr = W * (0.48 + i * 0.17)
        rd.ellipse((cx - rr, cy - rr, cx + rr, cy + rr), outline=col + (70 - i * 15,), width=max(2, int(3 * scale)))
    img = Image.alpha_composite(img, rings.filter(ImageFilter.GaussianBlur(0.6 * scale)))
    ic = master.resize((int(96 * scale), int(96 * scale)), Image.LANCZOS)
    img.alpha_composite(ic, (int(cx - ic.width / 2), int(cy - ic.height / 2)))

    d = ImageDraw.Draw(img)
    def centered(text, y, f, fill):
        w = d.textlength(text, font=f)
        d.text(((W - w) / 2, y), text, font=f, fill=fill)
    centered("AF.SCREEN", H * 0.62, font("ExtraBold", int(19 * scale)), (240, 242, 246))
    centered("RECORDER", H * 0.62 + 21 * scale, font("ExtraBold", int(19 * scale)), (240, 242, 246))
    centered("AF.DVR", H * 0.62 + 49 * scale, font("Bold", int(13 * scale)), RED_TOP)
    centered("Record · Edit · Export", H * 0.62 + 72 * scale, font("Medium", int(9.5 * scale)), (152, 160, 174))
    return img.convert("RGB")


def about_side(scale, master):
    """Left part of the About window: 200 × 500 DIP (rendered at 3× for crisp high-DPI display)."""
    W, H = int(200 * scale), int(500 * scale)
    img = vgradient(W, H, (30, 36, 52), (11, 13, 18))
    rings = Image.new("RGBA", (W, H), (0, 0, 0, 0))
    rd = ImageDraw.Draw(rings)
    cx, cy = W * 0.5, H * 0.34
    for i, col in enumerate(CLICK_COLORS):
        rr = W * (0.42 + i * 0.16)
        rd.ellipse((cx - rr, cy - rr, cx + rr, cy + rr), outline=col + (70 - i * 15,), width=max(2, int(2.2 * scale)))
    img = Image.alpha_composite(img, rings.filter(ImageFilter.GaussianBlur(0.6 * scale)))
    ic = master.resize((int(108 * scale), int(108 * scale)), Image.LANCZOS)
    img.alpha_composite(ic, (int(cx - ic.width / 2), int(cy - ic.height / 2)))

    d = ImageDraw.Draw(img)
    def centered(text, y, f, fill):
        w = d.textlength(text, font=f)
        d.text(((W - w) / 2, y), text, font=f, fill=fill)
    y0 = H * 0.60
    centered("AF.SCREEN", y0, font("ExtraBold", int(22 * scale)), (240, 242, 246))
    centered("RECORDER", y0 + 25 * scale, font("ExtraBold", int(22 * scale)), (240, 242, 246))
    centered("AF.DVR", y0 + 58 * scale, font("Bold", int(15 * scale)), RED_TOP)
    centered("Record · Edit · Explain", y0 + 86 * scale, font("Medium", int(10.5 * scale)), (152, 160, 174))
    # thin accent line at the right edge separates the picture from the text column
    d.rectangle((W - max(1, int(scale)), 0, W, H), fill=(51, 57, 71))
    return img.convert("RGB")


def readme_hero(master):
    """Hero graphic for the README: logo, claim and features on the left, a stylised editor on the right."""
    S = 2                                   # drawn at 2× and scaled down for smooth edges
    W, H = 1600, 560
    img = vgradient(W * S, H * S, (30, 36, 52), (11, 13, 18))
    d = ImageDraw.Draw(img)

    def X(v): return int(v * S)
    def f(weight, size): return font(weight, int(size * S))

    # click rings behind the logo
    rings = Image.new("RGBA", img.size, (0, 0, 0, 0))
    rd = ImageDraw.Draw(rings)
    cx, cy = X(140), X(150)
    for i, col in enumerate(CLICK_COLORS):
        rr = X(110 + i * 70)
        rd.ellipse((cx - rr, cy - rr, cx + rr, cy + rr), outline=col + (60 - i * 14,), width=X(3))
    img = Image.alpha_composite(img, rings.filter(ImageFilter.GaussianBlur(X(1))))
    ic = master.resize((X(124), X(124)), Image.LANCZOS)
    img.alpha_composite(ic, (cx - ic.width // 2, cy - ic.height // 2))
    d = ImageDraw.Draw(img)

    white, dim = (240, 242, 246), (152, 160, 174)
    d.text((X(226), X(108)), "AF.SCREENRECORDER", font=f("ExtraBold", 42), fill=white)
    d.text((X(228), X(162)), "AF.DVR", font=f("Bold", 24), fill=RED_TOP)
    d.text((X(80), X(250)), "Record your screen.", font=f("Bold", 34), fill=white)
    d.text((X(80), X(294)), "Explain it clearly. Share it.", font=f("Bold", 34), fill=white)
    d.text((X(80), X(352)), "Free, open-source screen recorder and video editor", font=f("Medium", 19), fill=dim)
    d.text((X(80), X(378)), "for tutorials – Windows 10 / 11, English & German", font=f("Medium", 19), fill=dim)

    # feature chips
    chips = [("Camera & AI background", (46, 196, 182)), ("Clicks, keys & cursor", (79, 140, 255)),
             ("Auto zoom", (38, 198, 218)), ("Voice enhancer", (255, 107, 155)),
             ("Timeline editor", (242, 169, 59)), ("MP4 with chapters", (155, 107, 255))]
    x, y, right = 80, 430, 700
    def blend(col, a, base=(22, 26, 36)):   # translucent look on the dark background
        return tuple(int(base[i] + (col[i] - base[i]) * a) for i in range(3))
    cf = f("SemiBold", 16)
    for text, col in chips:
        w = d.textlength(text, font=cf) / S + 40
        if x + w > right:
            x, y = 80, y + 44
        d.rounded_rectangle((X(x), X(y), X(x + w), X(y + 34)), X(17), fill=blend(col, 0.22), outline=blend(col, 0.85), width=X(1.5))
        d.ellipse((X(x + 14), X(y + 14), X(x + 20), X(y + 20)), fill=col)
        d.text((X(x + 28), X(y + 7)), text, font=cf, fill=white)
        x += w + 10

    # stylised editor window
    wx, wy, ww, wh = 760, 56, 784, 452
    shadow = Image.new("RGBA", img.size, (0, 0, 0, 0))
    ImageDraw.Draw(shadow).rounded_rectangle((X(wx + 6), X(wy + 14), X(wx + ww + 6), X(wy + wh + 14)), X(16), fill=(0, 0, 0, 150))
    img = Image.alpha_composite(img, shadow.filter(ImageFilter.GaussianBlur(X(14))))
    d = ImageDraw.Draw(img)
    d.rounded_rectangle((X(wx), X(wy), X(wx + ww), X(wy + wh)), X(14), fill=(26, 29, 36), outline=(51, 57, 71), width=X(1.5))
    # title bar: icon, title, language switch, window buttons
    d.rounded_rectangle((X(wx), X(wy), X(wx + ww), X(wy + 30)), X(14), fill=(18, 20, 25))
    d.rectangle((X(wx), X(wy + 16), X(wx + ww), X(wy + 30)), fill=(18, 20, 25))
    ti = master.resize((X(14), X(14)), Image.LANCZOS)
    img.alpha_composite(ti, (X(wx + 12), X(wy + 8)))
    d = ImageDraw.Draw(img)
    d.text((X(wx + 34), X(wy + 8)), "My tutorial – AF.SCREENRECORDER · AF.DVR", font=f("Medium", 11), fill=dim)
    d.text((X(wx + ww - 150), X(wy + 8)), "EN", font=f("SemiBold", 11), fill=white)
    for i in range(3):
        bx = wx + ww - 100 + i * 32
        if i == 0: d.line((X(bx), X(wy + 15), X(bx + 10), X(wy + 15)), fill=dim, width=X(1.2))
        if i == 1: d.rectangle((X(bx), X(wy + 10), X(bx + 10), X(wy + 20)), outline=dim, width=X(1.2))
        if i == 2:
            d.line((X(bx), X(wy + 10), X(bx + 10), X(wy + 20)), fill=dim, width=X(1.2))
            d.line((X(bx), X(wy + 20), X(bx + 10), X(wy + 10)), fill=dim, width=X(1.2))

    # preview with a recorded "application"
    px, py, pw, ph = wx + 16, wy + 44, 520, 262
    d.rectangle((X(px), X(py), X(px + pw), X(py + ph)), fill=(236, 239, 244))
    d.rectangle((X(px), X(py), X(px + pw), X(py + 26)), fill=(214, 220, 230))
    for i, wdt in enumerate((60, 48, 70, 52)):
        d.rounded_rectangle((X(px + 12 + i * 80), X(py + 8), X(px + 12 + i * 80 + wdt), X(py + 18)), X(3), fill=(170, 178, 192))
    d.rectangle((X(px), X(py + 26), X(px + 110), X(py + ph)), fill=(224, 229, 237))
    for i in range(7):
        d.rounded_rectangle((X(px + 14), X(py + 44 + i * 26), X(px + 92 - (i % 3) * 14), X(py + 54 + i * 26)), X(3), fill=(180, 188, 202))
    for i in range(8):
        d.rounded_rectangle((X(px + 132), X(py + 46 + i * 22), X(px + 132 + (300 - (i * 37) % 140)), X(py + 54 + i * 22)), X(3), fill=(196, 203, 215))
    # highlighted button with a click ring
    bxx, byy = px + 300, py + 214
    d.rounded_rectangle((X(bxx), X(byy), X(bxx + 120), X(byy + 30)), X(6), fill=(79, 140, 255))
    d.text((X(bxx + 16), X(byy + 7)), "Save", font=f("SemiBold", 13), fill=(255, 255, 255))
    ccx, ccy = bxx + 96, byy + 15
    for rr, col in ((18, (79, 140, 255)), (30, (160, 192, 255))):
        d.ellipse((X(ccx - rr), X(ccy - rr), X(ccx + rr), X(ccy + rr)), outline=col, width=X(3))
    # enlarged cursor
    cur = [(0, 0), (0, 26), (7, 20), (12, 31), (17, 29), (12, 18), (21, 18)]
    pts = [(X(ccx + 2 + x), X(ccy + 2 + y)) for x, y in cur]
    d.polygon(pts, fill=(255, 255, 255), outline=(20, 20, 20))
    # key caps
    kx, ky = px + 150, py + ph - 44
    for text in ("Ctrl", "S"):
        w = d.textlength(text, font=f("SemiBold", 13)) / S + 22
        d.rounded_rectangle((X(kx), X(ky), X(kx + w), X(ky + 26)), X(6), fill=(30, 33, 40, 235), outline=(90, 96, 110), width=X(1))
        d.text((X(kx + 11), X(ky + 5)), text, font=f("SemiBold", 13), fill=white)
        kx += w + 8
        if text == "Ctrl":
            d.text((X(kx - 2), X(ky + 4)), "+", font=f("SemiBold", 13), fill=(60, 64, 74)); kx += 12
    # camera bubble
    bcx, bcy, br = px + pw - 58, py + 66, 42
    d.ellipse((X(bcx - br), X(bcy - br), X(bcx + br), X(bcy + br)), fill=(64, 92, 110), outline=(255, 255, 255), width=X(3))
    d.ellipse((X(bcx - 14), X(bcy - 22), X(bcx + 14), X(bcy + 6)), fill=(230, 196, 170))
    d.pieslice((X(bcx - 30), X(bcy + 8), X(bcx + 30), X(bcy + 60)), 180, 360, fill=(46, 196, 182))

    # properties panel
    qx = px + pw + 14
    d.rounded_rectangle((X(qx), X(py), X(wx + ww - 16), X(py + ph)), X(8), fill=(35, 39, 49))
    d.text((X(qx + 14), X(py + 12)), "Camera", font=f("SemiBold", 14), fill=white)
    for i in range(6):
        yy = py + 44 + i * 34
        d.rounded_rectangle((X(qx + 14), X(yy), X(qx + 70), X(yy + 8)), X(3), fill=(90, 98, 114))
        d.rounded_rectangle((X(qx + 90), X(yy - 6), X(wx + ww - 32), X(yy + 16)), X(5), fill=(15, 17, 21), outline=(51, 57, 71), width=X(1))

    # timeline
    tx, ty = wx + 16, py + ph + 14
    tracks = [((79, 140, 255), [(0, 210), (216, 470)]), ((46, 196, 182), [(0, 210), (216, 470)]),
              ((38, 198, 218), [(150, 230), (330, 400)]), ((242, 169, 59), [(20, 140), (300, 420)]),
              ((155, 107, 255), [(250, 330)]), ((255, 107, 155), [(0, 200), (216, 460)]),
              ((47, 191, 159), [(0, 600)])]
    rowh = 15
    for i, (col, spans) in enumerate(tracks):
        yy = ty + i * (rowh + 2)
        d.rounded_rectangle((X(tx), X(yy), X(tx + 56), X(yy + rowh)), X(3), fill=(35, 39, 49))
        d.rectangle((X(tx + 2), X(yy + 3), X(tx + 5), X(yy + rowh - 3)), fill=col)
        for a, b in spans:
            d.rounded_rectangle((X(tx + 64 + a), X(yy + 2), X(tx + 64 + b), X(yy + rowh - 2)), X(3),
                                fill=tuple(int(26 + (c - 26) * 0.45) for c in col), outline=col, width=X(1))
    # yellow automation line over the music track and the playhead
    my = ty + 6 * (rowh + 2)
    d.line([(X(tx + 64), X(my + 4)), (X(tx + 200), X(my + 4)), (X(tx + 240), X(my + 11)), (X(tx + 420), X(my + 11)),
            (X(tx + 460), X(my + 4)), (X(tx + 664), X(my + 4))], fill=(255, 214, 10), width=X(1.5))
    phx = tx + 64 + 330
    d.line((X(phx), X(ty - 6), X(phx), X(ty + 7 * (rowh + 2))), fill=RED_BOTTOM, width=X(2))
    d.polygon([(X(phx - 6), X(ty - 10)), (X(phx + 6), X(ty - 10)), (X(phx), X(ty - 3))], fill=RED_BOTTOM)

    return img.resize((W, H), Image.LANCZOS).convert("RGB")


def main():
    big, _ = make_icon()
    for pct, sc in ((100, 1), (150, 1.5), (200, 2)):
        wizard_large(sc, big).save(os.path.join(WIZ, f"WizardLarge-{pct}.png"))
        s = int(55 * sc)
        big.resize((s, s), Image.LANCZOS).save(os.path.join(WIZ, f"WizardSmall-{pct}.png"))
    about_side(3, big).save(os.path.join(ASSETS, "AboutSide.png"))
    readme_hero(big).save(os.path.join(ASSETS, "ReadmeHero.png"), optimize=True)
    print("assets written to", ASSETS, "and", WIZ)


if __name__ == "__main__":
    main()
