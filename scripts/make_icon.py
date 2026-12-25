"""Generate the Steam Page Enhancer application icon.

Requires Pillow and numpy. Run from any directory:
    python scripts/make_icon.py
"""

from __future__ import annotations

import math
from pathlib import Path

import numpy as np
from PIL import Image, ImageChops, ImageDraw, ImageFilter, ImageFont


ROOT = Path(__file__).resolve().parent.parent
ASSET_DIR = ROOT / "src" / "SteamCompanion" / "Assets"
DOCS_DIR = ROOT / "docs"
BASE = 1024
SS = 2
S = BASE * SS


def sc(value: float) -> int:
    return int(round(value * SS))


def box(x1: float, y1: float, x2: float, y2: float) -> tuple[int, int, int, int]:
    return sc(x1), sc(y1), sc(x2), sc(y2)


def rounded_mask(bounds: tuple[float, float, float, float], radius: float) -> Image.Image:
    mask = Image.new("L", (S, S), 0)
    ImageDraw.Draw(mask).rounded_rectangle(bounds, radius=sc(radius), fill=255)
    return mask


def circle_mask(cx: float, cy: float, radius: float) -> Image.Image:
    mask = Image.new("L", (S, S), 0)
    ImageDraw.Draw(mask).ellipse(box(cx - radius, cy - radius, cx + radius, cy + radius), fill=255)
    return mask


def mix_array(t: np.ndarray, stops: list[tuple[float, list[int]]]) -> np.ndarray:
    result = np.zeros(t.shape + (3,), dtype=np.float32)
    for index, (start, color_a) in enumerate(stops):
        end, color_b = stops[min(index + 1, len(stops) - 1)]
        if index == 0:
            condition = t <= end
        elif index == len(stops) - 1:
            condition = t > start
        else:
            condition = (t > start) & (t <= end)
        if end == start:
            factor = np.zeros_like(t)
        else:
            factor = np.clip((t - start) / (end - start), 0, 1)
        a = np.array(color_a, dtype=np.float32)
        b = np.array(color_b, dtype=np.float32)
        blended = a[None, None, :] * (1 - factor[..., None]) + b[None, None, :] * factor[..., None]
        result[condition] = blended[condition]
    return result


def rgba_from_array(array: np.ndarray) -> Image.Image:
    rgb = np.clip(array, 0, 255).astype(np.uint8)
    return Image.fromarray(rgb, "RGB").convert("RGBA")


def add_shadow(canvas: Image.Image, mask: Image.Image, dx: int, dy: int, blur: int, alpha: int) -> None:
    placed = Image.new("L", (S, S), 0)
    placed.paste(mask, (dx, dy))
    placed = placed.filter(ImageFilter.GaussianBlur(blur))
    placed = placed.point(lambda value: int(value * alpha / 255))
    layer = Image.new("RGBA", (S, S), (0, 8, 17, 0))
    layer.putalpha(placed)
    canvas.alpha_composite(layer)


def star_points(cx: float, cy: float, outer: float, inner: float) -> list[tuple[int, int]]:
    points: list[tuple[int, int]] = []
    for index in range(8):
        radius = outer if index % 2 == 0 else inner
        angle = -math.pi / 2 + index * math.pi / 4
        points.append((sc(cx + math.cos(angle) * radius), sc(cy + math.sin(angle) * radius)))
    return points


def build_icon() -> Image.Image:
    # Coordinate grids (0..1) for smooth, procedural gradients.
    y, x = np.mgrid[0:S, 0:S].astype(np.float32)
    x /= S - 1
    y /= S - 1

    # Deep ocean tile with a cool top-left glow.
    t = np.clip(0.12 * x + 0.88 * y, 0, 1)
    background = mix_array(t, [(0.0, [22, 86, 111]), (0.48, [12, 72, 99]), (1.0, [6, 20, 35])])
    glow = np.exp(-(((x - 0.25) / 0.53) ** 2 + ((y - 0.06) / 0.47) ** 2)) * 0.34
    background = background * (1 - glow[..., None]) + np.array([103, 225, 246], dtype=np.float32) * glow[..., None]
    vignette = 1 - 0.20 * (((x - 0.48) ** 2 + (y - 0.44) ** 2) / 0.50)
    background *= vignette[..., None]

    canvas = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    tile_mask = rounded_mask(box(22, 22, 1002, 1002), 230)
    canvas.alpha_composite(Image.composite(rgba_from_array(background), Image.new("RGBA", (S, S)), tile_mask))

    draw = ImageDraw.Draw(canvas)
    draw.rounded_rectangle(box(26, 26, 998, 998), radius=sc(226), outline=(151, 232, 255, 62), width=sc(5))
    draw.arc(box(34, 34, 990, 990), start=196, end=275, fill=(177, 241, 255, 100), width=sc(7))

    # Sparkles in the top-right corner.
    for cx, cy, outer, inner, alpha in [(836, 226, 55, 13, 245), (910, 300, 21, 5, 220), (876, 127, 12, 3, 170)]:
        sparkle = Image.new("RGBA", (S, S), (0, 0, 0, 0))
        ImageDraw.Draw(sparkle).polygon(star_points(cx, cy, outer, inner), fill=(218, 250, 255, alpha))
        halo = sparkle.filter(ImageFilter.GaussianBlur(sc(10)))
        canvas.alpha_composite(halo)
        canvas.alpha_composite(sparkle)

    # ---------- Gallery card ----------
    card_box = box(132, 190, 698, 638)
    card_mask = rounded_mask(card_box, 74)
    add_shadow(canvas, card_mask, sc(0), sc(24), sc(30), 180)

    tc = np.clip(0.25 * (x * BASE - 132) / 566 + 0.75 * (y * BASE - 190) / 448, 0, 1)
    card_rgb = mix_array(tc, [(0.0, [255, 255, 255]), (0.55, [236, 249, 255]), (1.0, [183, 226, 244])])
    canvas.alpha_composite(Image.composite(rgba_from_array(card_rgb), Image.new("RGBA", (S, S)), card_mask))
    draw = ImageDraw.Draw(canvas)
    draw.rounded_rectangle(card_box, radius=sc(74), outline=(255, 255, 255, 230), width=sc(5))

    # Inner photo: sky, sun, layered mountains.
    inner_box = box(180, 238, 650, 592)
    inner_radius = 48
    inner_mask = rounded_mask(inner_box, inner_radius)
    sky_t = np.clip(0.18 * (x * BASE - 180) / 470 + 0.82 * (y * BASE - 238) / 354, 0, 1)
    sky = mix_array(sky_t, [(0.0, [107, 218, 249]), (0.52, [54, 177, 217]), (1.0, [20, 119, 162])])
    inner = rgba_from_array(sky)
    idraw = ImageDraw.Draw(inner)

    # Warm sun + soft halo.
    sun_cx, sun_cy, sun_r = 301, 340, 61
    idraw.ellipse(box(sun_cx - sun_r - 35, sun_cy - sun_r - 35, sun_cx + sun_r + 35, sun_cy + sun_r + 35), fill=(255, 233, 168, 28))
    idraw.ellipse(box(sun_cx - sun_r - 18, sun_cy - sun_r - 18, sun_cx + sun_r + 18, sun_cy + sun_r + 18), fill=(255, 228, 146, 55))
    idraw.ellipse(box(sun_cx - sun_r, sun_cy - sun_r, sun_cx + sun_r, sun_cy + sun_r), fill=(255, 208, 112, 255))
    idraw.ellipse(box(sun_cx - 42, sun_cy - 44, sun_cx + 8, sun_cy + 6), fill=(255, 242, 186, 180))

    # Mountains, set inside the photo frame.
    idraw.polygon([(sc(158), sc(608)), (sc(382), sc(392)), (sc(553), sc(608))], fill=(16, 104, 132, 255))
    idraw.polygon([(sc(382), sc(392)), (sc(350), sc(435)), (sc(382), sc(418)), (sc(413), sc(438))], fill=(192, 239, 252, 235))
    idraw.polygon([(sc(371), sc(608)), (sc(542), sc(424)), (sc(686), sc(608))], fill=(11, 76, 103, 255))
    idraw.polygon([(sc(542), sc(424)), (sc(513), sc(460)), (sc(540), sc(447)), (sc(565), sc(461))], fill=(169, 229, 248, 220))
    idraw.rectangle(box(158, 568, 686, 608), fill=(10, 74, 96, 255))
    idraw.line([(sc(186), sc(575)), (sc(482), sc(575))], fill=(139, 226, 247, 90), width=sc(3))
    inner.putalpha(inner_mask)
    canvas.alpha_composite(inner)
    draw = ImageDraw.Draw(canvas)
    draw.rounded_rectangle(inner_box, radius=sc(inner_radius), outline=(15, 67, 91, 72), width=sc(3))

    # Small glass-like highlight along the card's upper edge.
    draw.arc(box(170, 222, 660, 520), start=198, end=258, fill=(255, 255, 255, 175), width=sc(5))

    # ---------- Price coin ----------
    coin_x, coin_y, coin_r = 747, 716, 214
    rim_mask = circle_mask(coin_x, coin_y, 238)
    add_shadow(canvas, rim_mask, sc(0), sc(21), sc(30), 190)

    rim = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    rim_draw = ImageDraw.Draw(rim)
    rim_draw.ellipse(box(coin_x - 238, coin_y - 238, coin_x + 238, coin_y + 238), fill=(6, 19, 31, 255))
    rim_draw.ellipse(box(coin_x - 231, coin_y - 231, coin_x + 231, coin_y + 231), outline=(71, 130, 151, 115), width=sc(4))
    rim.putalpha(rim_mask)
    canvas.alpha_composite(rim)

    dx = (x * BASE - coin_x) / coin_r
    dy = (y * BASE - coin_y) / coin_r
    coin_t = np.clip(0.50 * dx + 0.50 * dy + 0.50, 0, 1)
    coin_rgb = mix_array(coin_t, [(0.0, [255, 242, 168]), (0.38, [255, 209, 92]), (0.76, [238, 160, 47]), (1.0, [190, 111, 21])])
    coin_shine = np.exp(-(((dx + 0.38) / 0.45) ** 2 + ((dy + 0.42) / 0.28) ** 2)) * 0.42
    coin_rgb = coin_rgb * (1 - coin_shine[..., None]) + np.array([255, 255, 236], dtype=np.float32) * coin_shine[..., None]
    coin_mask = circle_mask(coin_x, coin_y, coin_r)
    coin_layer = rgba_from_array(coin_rgb)
    coin_layer.putalpha(coin_mask)
    canvas.alpha_composite(coin_layer)
    draw = ImageDraw.Draw(canvas)

    draw.ellipse(box(coin_x - coin_r + 8, coin_y - coin_r + 8, coin_x + coin_r - 8, coin_y + coin_r - 8), outline=(255, 247, 198, 240), width=sc(9))
    draw.ellipse(box(coin_x - coin_r + 28, coin_y - coin_r + 28, coin_x + coin_r - 28, coin_y + coin_r - 28), outline=(132, 75, 8, 85), width=sc(4))
    draw.arc(box(coin_x - coin_r + 29, coin_y - coin_r + 29, coin_x + coin_r - 29, coin_y + coin_r - 29), start=203, end=253, fill=(255, 255, 235, 165), width=sc(8))

    # Bold yen sign, centred with a slight bottom shadow for depth.
    font_path = Path(r"C:\Windows\Fonts\msyhbd.ttc")
    if not font_path.exists():
        font_path = Path(r"C:\Windows\Fonts\arialbd.ttf")
    font = ImageFont.truetype(str(font_path), sc(304))
    text = "¥"
    bbox = draw.textbbox((0, 0), text, font=font)
    text_x = coin_x * SS - (bbox[0] + bbox[2]) / 2
    text_y = coin_y * SS - (bbox[1] + bbox[3]) / 2 - sc(4)
    draw.text((text_x + sc(3), text_y + sc(9)), text, font=font, fill=(92, 48, 4, 105))
    draw.text((text_x, text_y), text, font=font, fill=(48, 30, 8, 255))

    # Keep the rounded silhouette crisp and transparent outside.
    alpha = ImageChops.multiply(canvas.getchannel("A"), tile_mask)
    canvas.putalpha(alpha)
    return canvas.resize((BASE, BASE), Image.Resampling.LANCZOS)


def main() -> None:
    icon = build_icon()
    ASSET_DIR.mkdir(parents=True, exist_ok=True)
    DOCS_DIR.mkdir(parents=True, exist_ok=True)
    icon.save(ASSET_DIR / "app.ico", sizes=[(256, 256), (128, 128), (64, 64), (48, 48), (40, 40), (32, 32), (24, 24), (16, 16)])
    icon.resize((512, 512), Image.Resampling.LANCZOS).save(DOCS_DIR / "icon.png")

    # Preview sheet for manual inspection (ignored by Git).
    preview_dir = ROOT / ".artifacts"
    preview_dir.mkdir(parents=True, exist_ok=True)
    preview = Image.new("RGB", (680, 360), (12, 18, 25))
    pdraw = ImageDraw.Draw(preview)
    for index, size in enumerate((256, 128, 64, 32, 16)):
        small = icon.resize((size, size), Image.Resampling.LANCZOS)
        px = 24 + sum((256, 128, 64, 32, 16)[:index]) + 18 * index
        preview.paste(small, (px, 40), small)
        pdraw.text((px, 310), f"{size}px", fill=(190, 210, 225))
    preview.save(preview_dir / "icon-preview.png")
    print("Icon written:", ASSET_DIR / "app.ico")


if __name__ == "__main__":
    main()
