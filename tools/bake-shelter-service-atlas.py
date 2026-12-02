"""Bake the private yard's service finishes. Run with Python 3 and Pillow."""
from pathlib import Path
import math
import random
from PIL import Image, ImageDraw, ImageFilter

OUT = Path(__file__).resolve().parents[1] / "unity-client/Assets/Art/Kromka/ShelterService"
CELL = 256
PALETTE = [(85, 83, 72), (156, 130, 65), (149, 137, 116), (137, 100, 65),
           (96, 85, 72), (80, 93, 80), (119, 92, 65), (153, 142, 124)]


def weather(image, index, rng):
    """Layer patina at sheet, hand and aggregate scales before painting seams and fittings."""
    def field(size):
        noise = Image.new("L", (size, size))
        noise.putdata([rng.randrange(256) for _ in range(size * size)])
        return noise.resize(image.size, Image.Resampling.BICUBIC)

    large, fleck = field(9), field(73)
    surface = Image.blend(large, fleck, .28)
    mask = Image.new("L", image.size)
    px, s = mask.load(), surface.load()
    for y in range(CELL):
        for x in range(CELL):
            edge = min(x, y, 255-x, 255-y)
            if index == 4:
                joint = y % 85
                run = 31 * math.exp(-joint / 9) + 16 * math.exp(-abs(x % 51 - 4) / 4)
                px[x,y] = int(max(0,min(211,(s[x,y] + run - 151)*3.3)))
            elif index in (0, 5):
                worn = 36 * math.exp(-edge / 10) + 10 * y / CELL
                px[x,y] = int(max(0,min(177,(s[x,y] + worn - 162)*3.4)))
            else:
                px[x,y] = int(max(0,min(138,(s[x,y]-94)*1.14)))
    tint = (127,76,43) if index in (0,4,5) else (102,95,79)
    image.paste(tint, (0,0,CELL,CELL), mask)
    pen = ImageDraw.Draw(image)
    if index in (2,7):
        # Exposed mineral grains and chips in the concrete, plus a few dark oil marks.
        for _ in range(1350):
            x,y = rng.randrange(CELL),rng.randrange(CELL)
            if rng.randrange(7):
                pen.point((x,y), fill=rng.choice([(164,154,133),(109,102,88),(134,124,107)]))
            else:
                pen.line((x,y,x+2,y+1), fill=(153,146,129))
        if index == 7:
            stain = Image.new("L", image.size)
            marks = ImageDraw.Draw(stain)
            for _ in range(12):
                x,y = round(rng.gauss(98,12)),round(rng.gauss(133,7))
                r = rng.randrange(2,6)
                marks.ellipse((x-r,y-r*.66,x+r,y+r*.66),fill=rng.randrange(48,95))
            image.paste((77,72,63),(0,0,CELL,CELL),stain.filter(ImageFilter.GaussianBlur(.85)))
    return image


def finish(index):
    rng = random.Random(737 + index)
    image = Image.new("RGB", (CELL, CELL))
    base = PALETTE[index]
    grain = index in (3, 6)
    pixels = image.load()
    for y in range(CELL):
        for x in range(CELL):
            grain_line = 3 * math.sin(y * 0.59 + math.sin(x * 0.047)) if grain else 0
            rolling = 3 * math.sin(x * .049 + y * .016) + 2 * math.cos(y * .071 - x * .023)
            zinc = 3 * math.cos(2 * math.pi * x / 16) if index == 4 else 0
            edge = min(x, y, 255-x, 255-y)
            delta = rolling + grain_line + zinc + rng.uniform(-4, 4) - max(0, 6-edge)
            if index == 4:
                # Galvanized sheets were salvaged in different states of wear.
                seam = y % 85
                oxide = max(0.0, .47 * math.sin(x * .071 + y * .018) + .31 * math.cos(y * .046)
                            + .55 * math.exp(-seam / 16))
                sheet = (9, -3, 3, -8, 6, 0, -5, 5)[x // 32]
                pixels[x, y] = tuple(round(c + delta + sheet + t * oxide)
                                     for c, t in zip(base, (15, -5, -13)))
            else:
                pixels[x, y] = tuple(round(c + delta) for c in base)
    if index in (0, 2, 4, 5, 7):
        weather(image,index,random.Random(949+index))
    pen = ImageDraw.Draw(image)
    for i in range(95 if index in (2, 7) else 35):
        x, y = rng.randrange(256), rng.randrange(256)
        delta = rng.randrange(-20, 16)
        colour = tuple(c + delta for c in base)
        pen.line((x, y, x+rng.randint(2, 11), y + (0 if grain else rng.randint(-2, 2))), fill=colour)
    if index in (0, 5):
        pen.rectangle((4, 4, 251, 251), outline=(61, 61, 54), width=2)
        pen.line((6, 248, 6, 6, 248, 6), fill=(113, 110, 95))
    if index == 1:
        for x in range(-270, 260, 88):
            pen.polygon([(x, 0), (x+34, 0), (x+184, 255), (x+150, 255)], fill=(70, 68, 58))
        for _ in range(530):
            x, y = rng.randrange(256), rng.randrange(256)
            pen.line((x, y, x+rng.randint(1, 5), y), fill=rng.choice([(138, 125, 87), (110, 97, 72)]))
    if grain:
        for y in (50, 101, 152, 204):
            pen.line((0,y,255,y), fill=(68,54,43), width=2)
            pen.line((0,y+2,255,y+2), fill=(160,125,83))
        if index == 3:
            for x in (24, 220):
                pen.rectangle((x, 0, x+10, 255), fill=(68,69,61))
                pen.line((x, 0, x, 255), fill=(113,111,96))
                for y in (15, 112, 239):
                    pen.ellipse((x+2,y,x+6,y+4), fill=(140,133,111))
    if index == 4:
        for y in (80, 166):
            pen.line((0,y,255,y), fill=(67,63,53), width=2)
            pen.line((0,y+2,255,y+2), fill=(115,105,91))
            for x in range(8, 256, 32):
                pen.line((x,y-3,x,y+rng.randrange(2,9)), fill=(110,76,51))
                pen.ellipse((x-1,y-5,x+1,y-3), fill=(149,140,118))
    if index == 5:
        for y in range(47, 130, 12):
            pen.rounded_rectangle((53,y,196,y+4), radius=2, fill=(45,49,43))
    if index == 7:
        pen.rectangle((3,3,252,252),outline=(111,103,90),width=2)
        pen.line((6,248,6,6,247,6),fill=(169,157,134))
        pen.line((11,0,9,87,32,111,26,145), fill=(104,99,87), width=2)
        pen.line((9,87,0,93), fill=(113,106,91))
        pen.line((255,180,211,189,205,201), fill=(120,111,97))
    if index in (0, 1, 5):
        for x, y in ((14, 14), (242, 14), (14, 242), (242, 242)):
            pen.ellipse((x-4,y-3,x+4,y+4), fill=(59,56,48))
            pen.line((x-2,y-2,x+2,y-2), fill=(153,145,121))
    return image


if __name__ == "__main__":
    OUT.mkdir(parents=True, exist_ok=True)
    atlas = Image.new("RGB", (CELL * 4, CELL * 2))
    for index in range(len(PALETTE)):
        atlas.paste(finish(index), ((index % 4)*CELL, (index // 4)*CELL))
    atlas.save(OUT / "ServiceFinish.png", optimize=True)
