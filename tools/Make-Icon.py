"""Generate the ARC app/installer icon (src/ApexRig.App/Resources/ApexRig.ico).

Requires Python 3 + Pillow. Run from anywhere:  python tools/Make-Icon.py
Each size is drawn separately at 8x and downsampled (LANCZOS), so small sizes stay crisp.
Sizes >= 64 px show "ARC" plus the "ApexRig Control" name; smaller sizes show "ARC" only.
Also writes artifacts/icon-preview.png (not committed) for eyeballing.
"""
import os
from PIL import Image, ImageChops, ImageDraw, ImageFont

SIZES = [16, 20, 24, 32, 40, 48, 64, 96, 128, 256]
NAME_MIN_SIZE = 64
SS = 8  # supersampling factor

NAVY_T, NAVY_B = (0x0A, 0x0E, 0x27), (0x12, 0x0F, 0x33)
BLUE, CYAN = (0x3B, 0x82, 0xF6), (0x22, 0xD3, 0xEE)
NAME_COLOR = (0xE6, 0xE8, 0xF5)
FONT_ARC = r"C:\Windows\Fonts\seguibl.ttf"
FONT_NAME = r"C:\Windows\Fonts\segoeuisl.ttf"

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
ICO_PATH = os.path.join(ROOT, "src", "ApexRig.App", "Resources", "ApexRig.ico")
PREVIEW_PATH = os.path.join(ROOT, "artifacts", "icon-preview.png")


def ramp(s, diagonal):
    v = Image.linear_gradient("L").resize((s, s), Image.BILINEAR)  # top -> bottom
    if not diagonal:
        return v
    h = v.transpose(Image.ROTATE_90).transpose(Image.FLIP_LEFT_RIGHT)  # left -> right
    return ImageChops.add(h, v, scale=2)


def gradient(s, c1, c2, diagonal):
    return Image.composite(Image.new("RGB", (s, s), c2), Image.new("RGB", (s, s), c1), ramp(s, diagonal))


def rounded_mask(s, inset=0):
    m = Image.new("L", (s, s), 0)
    ImageDraw.Draw(m).rounded_rectangle([inset, inset, s - 1 - inset, s - 1 - inset], int(s * 0.22), fill=255)
    return m


def centered_text(s, text, font_path, px, y_center=None, y_top=None):
    m = Image.new("L", (s, s), 0)
    d = ImageDraw.Draw(m)
    f = ImageFont.truetype(font_path, px)
    l, t, r, b = d.textbbox((0, 0), text, font=f)
    x = (s - (r - l)) / 2 - l
    y = (y_center - (b - t) / 2 - t) if y_center is not None else (y_top - t)
    d.text((x, y), text, font=f, fill=255)
    return m


def draw_icon(size):
    s = size * SS
    bg = gradient(s, NAVY_T, NAVY_B, diagonal=False)
    accent = gradient(s, BLUE, CYAN, diagonal=True)
    outer = rounded_mask(s)
    rim = max(0.022 * size, 1) * SS
    bg.paste(accent, (0, 0), ImageChops.subtract(outer, rounded_mask(s, inset=round(rim))))
    named = size >= NAME_MIN_SIZE
    arc_center = s * (0.5 - 0.09) if named else s * 0.5
    bg.paste(accent, (0, 0), centered_text(s, "ARC", FONT_ARC, round(0.39 * s), y_center=arc_center))
    if named:
        name = centered_text(s, "ApexRig Control", FONT_NAME, round(0.075 * s), y_top=s * 0.68)
        bg.paste(Image.new("RGB", (s, s), NAME_COLOR), (0, 0), name)
    out = Image.new("RGBA", (s, s), (0, 0, 0, 0))
    out.paste(bg, (0, 0), outer)
    return out.resize((size, size), Image.LANCZOS)


def main():
    images = {sz: draw_icon(sz) for sz in SIZES}
    os.makedirs(os.path.dirname(ICO_PATH), exist_ok=True)
    # Pillow's ICO writer resamples the base image per size; append_images carries our hand-drawn ones.
    images[256].save(ICO_PATH, format="ICO", sizes=[(sz, sz) for sz in SIZES],
                     append_images=[images[sz] for sz in SIZES if sz != 256])

    os.makedirs(os.path.dirname(PREVIEW_PATH), exist_ok=True)
    sheet = Image.new("RGB", (900, 330), (0x16, 0x18, 0x2E))
    sheet.paste(images[256], (20, 20), images[256])
    x = 300
    for sz in (128, 96, 64, 48, 40, 32, 24, 20, 16):
        sheet.paste(images[sz], (x, 20 + 128 - sz), images[sz])
        x += sz + 16
    # nearest-neighbour 4x zoom of the small sizes to judge legibility
    x = 300
    for sz in (48, 32, 16):
        z = images[sz].resize((sz * 4, sz * 4), Image.NEAREST)
        sheet.paste(z, (x, 160), z)
        x += sz * 4 + 16
    sheet.save(PREVIEW_PATH)
    print("wrote", ICO_PATH)
    print("wrote", PREVIEW_PATH)


if __name__ == "__main__":
    main()
