"""Generates the AF.SCREENRECORDER / AF.DVR - 1 artwork:
   * Assets/AppIcon.ico   (16 … 256 px, multi-resolution)
   * Assets/AppLogo.png   (256 px, used in the app toolbar)
   * installer/Images/*.png (Inno Setup wizard images, 100 / 150 / 200 %)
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
    centered("AF.DVR - 1", H * 0.62 + 49 * scale, font("Bold", int(13 * scale)), RED_TOP)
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
    centered("AF.DVR - 1", y0 + 58 * scale, font("Bold", int(15 * scale)), RED_TOP)
    centered("Record · Edit · Explain", y0 + 86 * scale, font("Medium", int(10.5 * scale)), (152, 160, 174))
    # thin accent line at the right edge separates the picture from the text column
    d.rectangle((W - max(1, int(scale)), 0, W, H), fill=(51, 57, 71))
    return img.convert("RGB")


def main():
    big, _ = make_icon()
    for pct, sc in ((100, 1), (150, 1.5), (200, 2)):
        wizard_large(sc, big).save(os.path.join(WIZ, f"WizardLarge-{pct}.png"))
        s = int(55 * sc)
        big.resize((s, s), Image.LANCZOS).save(os.path.join(WIZ, f"WizardSmall-{pct}.png"))
    about_side(3, big).save(os.path.join(ASSETS, "AboutSide.png"))
    print("assets written to", ASSETS, "and", WIZ)


if __name__ == "__main__":
    main()
