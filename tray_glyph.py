"""The tray icon and tooltip: a live meter, drawn pixel-exact at the taskbar's size.

The notification area shows a 16 px icon at 100% scaling (20, 24, 32 px at
125, 150, 200%). Each frame is drawn at its own size. The legacy styles follow
the taskbar's theme. The Aetherware styles use a pale metal case and draw the
recess, indicators, and numerals directly on the target pixel grid.
"""
from __future__ import annotations

import ctypes
from pathlib import Path

from PIL import Image, ImageDraw, ImageFont

SS = 4  # draw four times larger, then reduce: smooth ends on whole pixels
FRAME_SIZES = (16, 20, 24, 32, 40, 48)
PALETTE = {
    False: {"fg": (255, 255, 255), "warn": (252, 225, 0), "high": (255, 153, 164), "ink": (24, 24, 24)},
    True: {"fg": (26, 26, 26), "warn": (157, 93, 0), "high": (196, 43, 28), "ink": (255, 255, 255)},
}
XO_STYLES = ("xo-lcd", "xo-meter")
XO_TONES = {
    # Glass, dark LCD ink, and lit meter segments.
    "calm": ("#c4ecf2", "#145667", "#38c4d8"),
    "warn": ("#fae7b2", "#68431f", "#f3bc64"),
    "high": ("#f2cbd5", "#792f4c", "#ed8da8"),
    "stale": ("#d8e4eb", "#455a68", "#9aafbe"),
    "empty": ("#e3ebf0", "#607582", "#9aafbe"),
}
LCD_DIGITS = {
    "0": ("111", "101", "101", "101", "111"),
    "1": ("01", "11", "01", "01", "01"),
    "2": ("111", "001", "111", "100", "111"),
    "3": ("111", "001", "111", "001", "111"),
    "4": ("101", "101", "111", "001", "001"),
    "5": ("111", "100", "111", "001", "111"),
    "6": ("111", "100", "111", "101", "111"),
    "7": ("111", "001", "010", "010", "010"),
    "8": ("111", "101", "111", "101", "111"),
    "9": ("111", "101", "111", "001", "111"),
}


def taskbar_is_light():
    try:
        import winreg
        with winreg.OpenKey(winreg.HKEY_CURRENT_USER,
                            r"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize") as key:
            return bool(winreg.QueryValueEx(key, "SystemUsesLightTheme")[0])
    except OSError:
        return False


def small_icon_size():
    """The taskbar's icon size in pixels; needs a DPI-aware process to be true."""
    user32 = ctypes.windll.user32
    try:
        return int(user32.GetSystemMetricsForDpi(49, user32.GetDpiForSystem()))  # SM_CXSMICON
    except AttributeError:
        return int(user32.GetSystemMetrics(49)) or 16


def _tone(ring):
    if ring is None:
        return "calm"
    if ring.get("state") in ("full", "high") or (ring.get("pct") or 0) >= 95:
        return "high"
    if ring.get("state") == "ahead" or (ring.get("pct") or 0) >= 80:
        return "warn"
    return "calm"


def _pressure(provider):
    score = 0.0
    for group in provider.get("groups") or []:
        for row in group.get("rows") or []:
            if row.get("pct") is None:
                continue
            bonus = {"full": 100, "high": 20, "ahead": 40}.get(row.get("state"), 0)
            score = max(score, row["pct"] + bonus)
    return score


def spec(model, current):
    """What the icon shows: the provider whose limits press hardest right now."""
    rings = [p for p in (model or {}).get("providers") or [] if p.get("kind") == "rings" and p.get("rings")]
    style = current.get("tray_icon", "xo-meter")
    if not rings:
        return {"style": style, "empty": True}
    provider = max(rings, key=_pressure)
    outer = provider["rings"][0]
    inner = provider["rings"][1] if len(provider["rings"]) > 1 else None
    left = current.get("units") == "left"
    shown = lambda ring: None if ring is None else (100 - ring["pct"] if left else ring["pct"])
    fullest = max(provider["rings"], key=lambda r: r["pct"])
    worst = "high" if "high" in (_tone(outer), _tone(inner)) else "warn" if "warn" in (_tone(outer), _tone(inner)) else "calm"
    return {
        "style": style, "empty": False, "provider": provider.get("name"),
        "top": shown(inner), "top_tone": _tone(inner),
        "bottom": shown(outer), "bottom_tone": _tone(outer),
        "value": shown(fullest), "tone": worst,
        "stale": bool((provider.get("freshness") or {}).get("stale")),
    }


def draw(glyph, size, light=False):
    """One frame of the icon, `size` pixels square, RGBA."""
    if glyph["style"] in XO_STYLES:
        return _draw_xo(glyph, size, light)
    colors = PALETTE[bool(light)]
    big = size * SS
    img = Image.new("RGBA", (big, big), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)
    fg = colors["fg"]
    track = fg + (92,)
    unit = size / 16

    def tone(name):
        return colors.get(name, fg) if name in ("warn", "high") else fg

    if glyph.get("empty"):
        r = round(3 * unit) * SS
        d.rounded_rectangle((SS, round(3 * unit) * SS, big - SS - 1, big - round(3 * unit) * SS - 1),
                            radius=r, outline=track, width=max(SS, round(1.2 * unit * SS)))
    elif glyph["style"] == "ring":
        stroke = max(2, round(2.5 * unit)) * SS
        inset = SS // 2 + stroke // 2
        box = (inset, inset, big - inset - 1, big - inset - 1)
        d.ellipse(box, outline=track, width=stroke)
        value = max(0.0, min(100.0, glyph.get("value") or 0))
        if value > 0:
            d.arc(box, -90, -90 + 360 * value / 100, fill=tone(glyph["tone"]) + (255,), width=stroke)
    elif glyph["style"] == "number":
        top = round(1.5 * unit) * SS
        fill = tone(glyph["tone"]) if glyph["tone"] != "calm" else fg
        d.rounded_rectangle((0, top, big - 1, big - top - 1), radius=round(3.5 * unit) * SS, fill=fill + (255,))
        value = glyph.get("value") or 0
        text = "!" if value >= 100 else f"{round(value):d}"
        ink = colors["ink"] if fill == fg else (24, 24, 24)
        font = _font(round((9 if len(text) > 1 else 10) * unit * SS))
        d.text((big / 2, big / 2 + SS * unit * 0.4), text, fill=ink + (255,), font=font, anchor="mm")
    else:
        margin = max(1, round(unit))
        height = max(2, round(4 * unit))
        gap = max(1, round(2 * unit))
        width = size - 2 * margin
        bars = [(glyph.get("top"), glyph.get("top_tone")), (glyph.get("bottom"), glyph.get("bottom_tone"))]
        bars = [bar for bar in bars if bar[0] is not None]
        if len(bars) == 1:
            height = max(3, round(6 * unit))
        total = len(bars) * height + (len(bars) - 1) * gap
        y = (size - total) // 2
        for value, name in bars:
            x0, y0, x1, y1 = margin * SS, y * SS, (margin + width) * SS - 1, (y + height) * SS - 1
            radius = height * SS // 2
            d.rounded_rectangle((x0, y0, x1, y1), radius=radius, fill=track)
            value = max(0.0, min(100.0, value))
            if value > 0:
                fill = max(height, round(width * value / 100)) * SS
                d.rounded_rectangle((x0, y0, x0 + fill - 1, y1), radius=min(radius, fill // 2),
                                    fill=tone(name) + (255,))
            y += height + gap
    frame = img.resize((size, size), Image.LANCZOS)
    if glyph.get("stale"):
        alpha = frame.getchannel("A").point(lambda a: int(a * 0.55))
        frame.putalpha(alpha)
    return frame


def _draw_xo(glyph, size, light):
    frame = Image.new("RGBA", (size, size))
    d = ImageDraw.Draw(frame)
    lcd = glyph["style"] == "xo-lcd"
    empty = glyph.get("empty")
    stale = glyph.get("stale") and not empty
    state = "empty" if empty else "stale" if stale else glyph.get("tone", "calm")
    glass, ink, led = XO_TONES[state]
    value = max(0.0, min(100.0, glyph.get("value") or 0))
    rim = "#526876" if light else "#9eb0be"
    y = max(1, round(size * (2 if lcd else 1) / 16))
    bottom = size - 1 - y
    radius = max(2, size // 5)
    d.rounded_rectangle((0, y, size - 1, bottom), radius, fill="#e7eff4", outline=rim)
    d.line((radius, y + 1, size - 1 - radius, y + 1), fill="#fdfeff")
    d.line((radius, bottom - 1, size - 1 - radius, bottom - 1), fill="#acb8c2")

    x = max(1, size // 16)
    top = y + x + 1
    floor = bottom - x - 1
    right = size - 1 - x
    d.rounded_rectangle((x, top, right, floor), max(2, radius - 1),
                        fill=glass if lcd else "#173740", outline="#6e8b99")
    if lcd:
        if empty:
            middle = (top + floor) // 2
            d.line((size // 2 - 2, middle, size // 2 + 1, middle), fill=ink, width=x)
        else:
            _draw_lcd_digits(d, str(round(value)), size, x, top, floor, ink)
    else:
        _draw_meter_segments(d, value, x + 1, right - 1, top + 2, floor - 2, led, empty)
    if stale:
        # The two short marks distinguish cached readings without relying on colour.
        for dx in (-2, 1):
            d.line((size // 2 + dx, bottom - 1, size // 2 + dx + 1, bottom - 1), fill="#455a68")
    return frame


def _draw_lcd_digits(d, value, size, inset, top, floor, ink):
    digits = [LCD_DIGITS[c] for c in value]
    width = sum(len(digit[0]) for digit in digits) + len(digits) - 1
    # Fit "100" at a consistent weight across readings on each taskbar.
    scale_x = max(1, (size - 2 * inset - 2) // 10)
    scale_y = max(1, (floor - top - 1) // 5)
    x = (size - width * scale_x) // 2
    y = top + (floor - top + 1 - 5 * scale_y) // 2
    for digit in digits:
        for row, pixels in enumerate(digit):
            for col, pixel in enumerate(pixels):
                if pixel == "1":
                    left, upper = x + col * scale_x, y + row * scale_y
                    d.rectangle((left, upper, left + scale_x - 1, upper + scale_y - 1), fill=ink)
        x += (len(digit[0]) + 1) * scale_x


def _draw_meter_segments(d, value, left, right, top, bottom, led, empty):
    span = right - left + 1
    if empty:
        middle = (top + bottom) // 2
        d.line((left + span // 3, middle, right - span // 3, middle), fill="#9aafbe")
        return
    count = max(1, (span + 1) // 3)
    lit = count if value == 100 else min(count - 1, max(int(value > 0), round(count * value / 100)))
    width = (span + 1) // count - 1
    left += (span - (count * (width + 1) - 1)) // 2
    for i in range(count):
        start = left + i * (width + 1)
        d.rectangle((start, top, start + width - 1, bottom), fill=led if i < lit else "#385661")


def write_ico(glyph, path, light=False, sizes=FRAME_SIZES):
    """An .ico with every frame drawn at its own size; returns the path."""
    frames = [draw(glyph, size, light) for size in sorted(set(sizes))]
    path = Path(path)
    largest = frames[-1]
    largest.save(path, format="ICO", sizes=[f.size for f in frames], append_images=frames[:-1])
    return path


_FONTS = {}


def _font(px):
    if px not in _FONTS:
        for name in (r"C:\Windows\Fonts\segoeuib.ttf", r"C:\Windows\Fonts\arialbd.ttf"):
            try:
                _FONTS[px] = ImageFont.truetype(name, px)
                break
            except OSError:
                continue
        else:
            _FONTS[px] = ImageFont.load_default()
    return _FONTS[px]


def tooltip(model, current):
    """One line per provider, inside the 127 characters Windows allows."""
    left = current.get("units") == "left"
    lines = []
    for provider in (model or {}).get("providers") or []:
        gpu = provider.get("gpu") or {}
        if gpu.get("alert") == "running" and not gpu.get("stale"):
            pod = next(p for p in gpu.get("pods") or [] if p.get("running"))
            more = f" +{gpu['running'] - 1}" if gpu.get("running", 0) > 1 else ""
            burn = f" · ${gpu['spend_hr']:,.2f}/h" if gpu.get("spend_hr") is not None else ""
            lines.append(f"{provider['name']}  {pod.get('gpu')}{more} on{burn}")
            continue
        if provider.get("kind") == "rings" and provider.get("rings"):
            parts = [f"{(100 - r['pct']) if left else r['pct']:.0f}% {r['label'].lower()}" for r in reversed(provider["rings"])]
            lines.append(f"{provider['name']}  " + " · ".join(parts) + (" left" if left else ""))
        elif provider.get("balance"):
            low = " low" if gpu.get("alert") == "low" else ""
            lines.append(f"{provider['name']}  {provider['balance']['value']}{low}")
    for item in (model or {}).get("inactive") or []:
        lines.append(f"{item['name']}  {item['label'].lower()}")
    text = "\n".join(lines) or "Fleet"
    return text if len(text) <= 127 else text[:126] + "…"
