"""Generate the ribbon icons in src/CsdBridge.BricsCAD/Resources.

Run from the repo root:  python tools/icons/make_icons.py   (needs Pillow)

Each icon is drawn at 8x on a transparent canvas and downsampled, giving
smooth 16 px (small button) and 32 px (large button) PNGs. Colours are
mid-tones with dark outlines so they read on BricsCAD's light and dark themes.
"""

from pathlib import Path

from PIL import Image, ImageDraw

OUT = Path(__file__).resolve().parents[2] / "src" / "CsdBridge.BricsCAD" / "Resources"
S = 256  # drawing canvas; 8x the large size

BLUE = (59, 130, 246, 255)
BLUE_DARK = (29, 78, 160, 255)
ORANGE = (224, 122, 79, 255)
ORANGE_DARK = (150, 70, 40, 255)
GREEN = (34, 160, 90, 255)
GREEN_DARK = (16, 100, 55, 255)
GOLD = (230, 175, 50, 255)
GOLD_DARK = (140, 100, 20, 255)
WHITE = (255, 255, 255, 255)
GREY = (90, 100, 115, 255)
OUTLINE = 10


def canvas():
    img = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    return img, ImageDraw.Draw(img)


def bubble(d, box, fill, outline):
    x0, y0, x1, y1 = box
    d.rounded_rectangle(box, radius=40, fill=fill, outline=outline, width=OUTLINE)
    # tail at the bottom left
    tail = [(x0 + 40, y1 - 6), (x0 + 30, y1 + 46), (x0 + 95, y1 - 6)]
    d.polygon(tail, fill=fill, outline=outline)
    d.line([tail[0], tail[1], tail[2]], fill=outline, width=OUTLINE, joint="curve")
    # cover the outline where the tail joins the bubble
    d.line([(x0 + 45, y1 - 6), (x0 + 90, y1 - 6)], fill=fill, width=OUTLINE + 2)


def chat():
    img, d = canvas()
    bubble(d, (24, 34, 232, 182), BLUE, BLUE_DARK)
    for cx in (80, 128, 176):
        d.ellipse((cx - 15, 93, cx + 15, 123), fill=WHITE)
    return img


def draft():
    img, d = canvas()
    # a drawn line under the pencil
    d.line([(30, 226), (150, 226)], fill=GREY, width=14)
    # pencil body: a rotated rectangle from bottom-left to top-right
    body = [(58, 166), (170, 54), (210, 94), (98, 206)]
    d.polygon(body, fill=ORANGE, outline=ORANGE_DARK)
    d.line(body + [body[0]], fill=ORANGE_DARK, width=OUTLINE, joint="curve")
    # eraser end
    cap = [(170, 54), (190, 34), (230, 74), (210, 94)]
    d.polygon(cap, fill=GREY)
    d.line(cap + [cap[0]], fill=ORANGE_DARK, width=OUTLINE, joint="curve")
    # sharpened tip
    tip = [(58, 166), (98, 206), (36, 228)]
    d.polygon(tip, fill=(245, 215, 170, 255))
    d.line(tip + [tip[0]], fill=ORANGE_DARK, width=OUTLINE, joint="curve")
    d.polygon([(36, 228), (47, 196), (68, 217)], fill=ORANGE_DARK)
    return img


def history():
    img, d = canvas()
    d.ellipse((22, 22, 234, 234), fill=BLUE, outline=BLUE_DARK, width=OUTLINE)
    d.ellipse((52, 52, 204, 204), fill=WHITE)
    d.line([(128, 128), (128, 74)], fill=BLUE_DARK, width=18)
    d.line([(128, 128), (168, 150)], fill=BLUE_DARK, width=18)
    d.ellipse((116, 116, 140, 140), fill=BLUE_DARK)
    return img


def new_chat():
    img, d = canvas()
    bubble(d, (16, 34, 200, 170), BLUE, BLUE_DARK)
    d.ellipse((136, 120, 244, 228), fill=GREEN, outline=GREEN_DARK, width=OUTLINE)
    d.line([(190, 146), (190, 202)], fill=WHITE, width=18)
    d.line([(162, 174), (218, 174)], fill=WHITE, width=18)
    return img


def status():
    img, d = canvas()
    d.ellipse((22, 22, 234, 234), fill=BLUE, outline=BLUE_DARK, width=OUTLINE)
    d.ellipse((112, 58, 144, 90), fill=WHITE)
    d.rounded_rectangle((112, 108, 144, 196), radius=10, fill=WHITE)
    return img


def key():
    img, d = canvas()
    d.ellipse((20, 70, 136, 186), fill=GOLD, outline=GOLD_DARK, width=OUTLINE)
    d.ellipse((52, 102, 88, 138), fill=(0, 0, 0, 0), outline=GOLD_DARK, width=OUTLINE)
    d.rectangle((126, 112, 236, 144), fill=GOLD, outline=GOLD_DARK, width=OUTLINE)
    d.rectangle((182, 140, 204, 182), fill=GOLD, outline=GOLD_DARK, width=OUTLINE)
    d.rectangle((212, 140, 234, 172), fill=GOLD, outline=GOLD_DARK, width=OUTLINE)
    # tidy the joins between shaft and teeth
    d.rectangle((136, 122, 226, 136), fill=GOLD)
    # tilt so the key fills the square and stays legible at 16 px
    return img.rotate(35, resample=Image.BICUBIC, center=(128, 128)).resize((S, S))


def scale_bar():
    img, d = canvas()
    # alternating segments, like a drawing's scale bar, with ticks above
    x0, x1, y0, y1 = 20, 236, 110, 168
    seg = (x1 - x0) / 4
    for i in range(4):
        a = x0 + i * seg
        d.rectangle((a, y0, a + seg, y1), fill=BLUE if i % 2 == 0 else WHITE)
    d.rectangle((x0, y0, x1, y1), outline=BLUE_DARK, width=OUTLINE)
    for i in range(5):
        x = x0 + i * seg
        d.line([(x, y0 - (44 if i % 2 == 0 else 26)), (x, y0)], fill=BLUE_DARK, width=OUTLINE)
    return img


def routines():
    img, d = canvas()
    # a page of numbered steps...
    d.rounded_rectangle((26, 16, 186, 238), radius=22, fill=WHITE, outline=BLUE_DARK, width=OUTLINE)
    for y, end in ((66, 160), (114, 160), (162, 118)):
        d.ellipse((50, y - 13, 76, y + 13), fill=BLUE)
        d.line([(92, y), (end, y)], fill=GREY, width=14)
    # ...and a run button
    d.ellipse((132, 132, 246, 246), fill=GREEN, outline=GREEN_DARK, width=OUTLINE)
    d.polygon([(174, 160), (174, 218), (222, 189)], fill=WHITE)
    return img


def pipe_hatch():
    img, d = canvas()
    # a long section: ground line above a hatched pipe falling to the left
    d.line([(20, 96), (90, 70), (160, 58), (236, 30)], fill=GREY, width=14, joint="curve")
    pipe = [(20, 196), (236, 120), (236, 176), (20, 252 - 6)]
    d.polygon(pipe, fill=GREEN, outline=GREEN_DARK)
    d.line(pipe + [pipe[0]], fill=GREEN_DARK, width=OUTLINE, joint="curve")
    # pit walls at each end
    d.line([(20, 96), (20, 248)], fill=GREY, width=14)
    d.line([(236, 30), (236, 178)], fill=GREY, width=14)
    return img


def vp_layers():
    img, d = canvas()
    # a sheet with a grid of dots: filled = shown, hollow = frozen in that layout's viewports
    d.rounded_rectangle((16, 16, 240, 240), radius=24, fill=WHITE, outline=GREY, width=OUTLINE)
    d.line([(16, 80), (240, 80)], fill=GREY, width=8)
    d.line([(80, 16), (80, 240)], fill=GREY, width=8)
    states = [
        [True, False, True],
        [True, True, False],
        [False, True, True],
    ]
    for row, cells in enumerate(states):
        for col, shown in enumerate(cells):
            cx, cy = 112 + col * 52, 112 + row * 52
            box = (cx - 19, cy - 19, cx + 19, cy + 19)
            if shown:
                d.ellipse(box, fill=GREEN, outline=GREEN_DARK, width=6)
            else:
                d.ellipse(box, fill=WHITE, outline=GREY, width=8)
    # layer bars in the name column
    for row in range(3):
        y = 112 + row * 52
        d.line([(34, y), (62, y)], fill=BLUE, width=14)
    return img


def sheets():
    img, d = canvas()
    # two sheets behind, the front one with a title block strip and its revision table
    d.rounded_rectangle((72, 14, 244, 160), radius=14, fill=WHITE, outline=GREY, width=OUTLINE)
    d.rounded_rectangle((44, 44, 216, 190), radius=14, fill=WHITE, outline=GREY, width=OUTLINE)
    d.rounded_rectangle((14, 74, 186, 242), radius=14, fill=WHITE, outline=GREY, width=OUTLINE)
    d.rectangle((130, 88, 172, 228), fill=BLUE)
    for y in (112, 140, 168):
        d.line([(30, y), (112, y)], fill=GREY, width=10)
    # the current revision, ticked
    d.line([(138, 206), (148, 218), (166, 196)], fill=WHITE, width=10, joint="curve")
    return img


def _wheel(d, slices):
    import math
    # a ring of coloured slices round a hub
    cx = cy = 128
    n = len(slices)
    for i, colour in enumerate(slices):
        start = -90 + i * 360 / n + 4
        end = -90 + (i + 1) * 360 / n - 4
        d.pieslice((14, 14, 242, 242), start, end, fill=colour, outline=GREY, width=6)
    d.ellipse((cx - 58, cy - 58, cx + 58, cy + 58), fill=WHITE, outline=GREY, width=OUTLINE)


def layer_wheel():
    img, d = canvas()
    _wheel(d, [BLUE, GREEN, GOLD, ORANGE, (200, 70, 200, 255), (60, 190, 200, 255)])
    # a pointer in the hub
    d.polygon([(104, 96), (104, 164), (122, 148), (136, 176), (150, 169), (136, 142), (160, 142)], fill=GREY)
    return img


def layer_wheel_setup():
    img, d = canvas()
    _wheel(d, [BLUE, GREEN, GOLD, ORANGE, (200, 70, 200, 255), (60, 190, 200, 255)])
    # a tick in the hub
    d.line([(96, 130), (120, 154), (162, 104)], fill=GREEN_DARK, width=20, joint="curve")
    return img


def command_wheel():
    img, d = canvas()
    _wheel(d, [BLUE, ORANGE, GREEN, (150, 100, 210, 255), BLUE, ORANGE])
    # a "run" triangle in the hub
    d.polygon([(110, 98), (110, 158), (160, 128)], fill=GREY)
    return img


def command_wheel_setup():
    img, d = canvas()
    _wheel(d, [BLUE, ORANGE, GREEN, (150, 100, 210, 255), BLUE, ORANGE])
    # a list in the hub
    for y in (106, 128, 150):
        d.line([(102, y), (154, y)], fill=GREY, width=12)
def byda():
    img, d = canvas()
    # ground with a buried pipe, and a checklist tick over it
    d.rounded_rectangle((16, 150, 240, 240), radius=20, fill=ORANGE, outline=ORANGE_DARK, width=OUTLINE)
    d.ellipse((52, 168, 104, 220), fill=WHITE, outline=GREY, width=10)
    d.line([(104, 194), (226, 194)], fill=GREY, width=12)
    d.ellipse((60, 10, 196, 146), fill=GREEN, outline=GREEN_DARK, width=OUTLINE)
    d.line([(92, 80), (118, 106), (164, 54)], fill=WHITE, width=20, joint="curve")
    return img


def _slope_ground(d):
    # strata under a cut slope: brown over grey, with the ground line on top
    ground = [(10, 80), (90, 80), (170, 190), (246, 190)]
    d.polygon(ground + [(246, 246), (10, 246)], fill=GOLD)
    d.polygon([(10, 160), (246, 205), (246, 246), (10, 246)], fill=GREY)
    d.line(ground, fill=ORANGE_DARK, width=OUTLINE + 4, joint="curve")


def slope():
    img, d = canvas()
    _slope_ground(d)
    # the critical slip circle through the slope
    d.arc((20, -185, 390, 185), start=90, end=156, fill=(220, 40, 40, 255), width=18)
    return img


def borehole():
    img, d = canvas()
    # a borehole log: bands of soil down a hole, ground line on top
    for y0, y1, fill in ((70, 120, GOLD), (120, 180, ORANGE), (180, 240, GREY)):
        d.rectangle((96, y0, 160, y1), fill=fill)
    d.rectangle((96, 70, 160, 240), outline=GOLD_DARK, width=OUTLINE)
    d.line([(10, 70), (246, 70)], fill=GREEN_DARK, width=14)
    d.polygon([(128, 10), (100, 50), (156, 50)], fill=BLUE, outline=BLUE_DARK)
    return img


def slope_setup():
    img, d = canvas()
    _slope_ground(d)
    # a settings cog in the corner
    d.ellipse((126, 6, 246, 126), fill=BLUE, outline=BLUE_DARK, width=OUTLINE)
    d.ellipse((162, 42, 210, 90), fill=WHITE)
    return img


def _parking_bays(d):
    # a row of three bays with a line running through them
    for x0 in (16, 96, 176):
        d.rectangle((x0, 40, x0 + 64, 200), outline=GREY, width=OUTLINE)
    d.line([(6, 120), (250, 120)], fill=BLUE, width=12)


def park_num():
    img, d = canvas()
    _parking_bays(d)
    for x, n in ((48, 1), (128, 2), (208, 3)):
        d.ellipse((x - 26, 94, x + 26, 146), fill=GOLD, outline=GOLD_DARK, width=8)
    return img


def park_setup():
    img, d = canvas()
    _parking_bays(d)
    d.ellipse((126, 6, 246, 126), fill=BLUE, outline=BLUE_DARK, width=OUTLINE)
    d.ellipse((162, 42, 210, 90), fill=WHITE)
    return img


ICONS = {
    "chat": chat,
    "draft": draft,
    "history": history,
    "routines": routines,
    "newchat": new_chat,
    "status": status,
    "key": key,
    "scalebar": scale_bar,
    "pipehatch": pipe_hatch,
    "vplayers": vp_layers,
    "sheets": sheets,
    "byda": byda,
    "layerwheel": layer_wheel,
    "layerwheelsetup": layer_wheel_setup,
    "commandwheel": command_wheel,
    "commandwheelsetup": command_wheel_setup,
    "slope": slope,
    "borehole": borehole,
    "slopesetup": slope_setup,
    "parknum": park_num,
    "parksetup": park_setup,
}


def main():
    OUT.mkdir(parents=True, exist_ok=True)
    for name, draw in ICONS.items():
        big = draw()
        for size in (16, 32):
            big.resize((size, size), Image.LANCZOS).save(OUT / f"{name}_{size}.png")
    print(f"wrote {len(ICONS) * 2} icons to {OUT}")


if __name__ == "__main__":
    main()
