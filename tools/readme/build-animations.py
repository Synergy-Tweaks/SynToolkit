"""Builds the animated banner and feature previews used by README.md and docs/README.*.md.

Every scene is a small SVG that acts out one feature with sample data. Its labels come from
SynToolkit/lang, so run this again after changing those texts:

    pip install pillow
    python tools/readme/build-animations.py

Pillow crops the banner and measures text, using the fonts that ship with Windows.
"""

import base64
import io
import json
import re
import sys
from functools import lru_cache
from pathlib import Path
from xml.sax.saxutils import escape

from PIL import Image, ImageFont

ROOT = Path(__file__).resolve().parents[2]
LANG_DIR = ROOT / "SynToolkit" / "lang"
OUT_DIR = ROOT / "docs" / "images" / "features"
FONT_DIR = Path("C:/Windows/Fonts")

LANGUAGES = {
    "en": "en_us", "th": "th_th", "ar": "ar_jo", "de": "de_de", "es": "es_es", "fr": "fr_fr",
    "ja": "ja_jp", "ko": "ko_kr", "pt-BR": "pt_br", "pt-PT": "pt_pt", "ru": "ru_ru",
    "sv": "sv_se", "tr": "tr_tr", "vi": "vi_vn", "zh-CN": "zh_cn",
}
FONTS = {
    "th": ("LeelawUI.ttf", "leelawdb.ttf"),
    "ja": ("YuGothM.ttc", "YuGothB.ttc"),
    "ko": ("malgun.ttf", "malgunbd.ttf"),
    "zh-CN": ("msyh.ttc", "msyhbd.ttc"),
}
FONT_STACK = (
    "'Segoe UI Variable Text','Segoe UI','Leelawadee UI','Yu Gothic UI','Malgun Gothic',"
    "'Microsoft YaHei UI','Noto Sans','Noto Sans Thai','Noto Sans CJK SC',system-ui,-apple-system,sans-serif"
)
THEMES = {
    "dark": dict(bg="#202020", page="#272727", line="#3a3a3a", card="#323232", edge="#3f3f3f", text="#ffffff",
                 sub="#b4b4b4", button="#3e3e3e", accent="#4cc2ff", on="#00263a", track="#4a4a4a",
                 good="#6ccb5f", warn="#ffc83d", dim="#000000", menu="#2f2f2f"),
    "light": dict(bg="#f0f0f0", page="#fafafa", line="#dedede", card="#ffffff", edge="#e2e2e2", text="#1b1b1b",
                  sub="#616161", button="#f6f6f6", accent="#0067c0", on="#ffffff", track="#d6d6d6",
                  good="#0f7b0f", warn="#d08700", dim="#000000", menu="#ffffff"),
}
WIDTH, HEIGHT = 440, 280
LEFT, RIGHT = 54, 424
RAIL = ["#f2a033", "#2fa8f5", "#76b900", "#33c481", "#8f98a3", "#3aa9f0", "#b07df0", "#33c481"]
# 14 x 14 line icons: attention, display, GPU, installer, cleaner, tweaks, history, power.
ICONS = [
    "M7 1.8l5.6 10.2h-11.2zM7 5.6v3M7 10.3v.1",
    "M1.5 2.5h11v7.5h-11zM4.5 12.5h5M7 10v2.5",
    "M3.5 3.5h7v7h-7zM5 3.5v-2M9 3.5v-2M5 12.5v-2M9 12.5v-2M3.5 5h-2M3.5 9h-2M12.5 5h-2M12.5 9h-2",
    "M7 1.5v7.5M4 6.2l3 3 3-3M2 12.3h10",
    "M1.5 8.5h11v4h-11zM3 8.5l1.5-6h5l1.5 6M9.8 10.5h.1",
    "M1.5 4h5.5M10.5 4h2M1.5 10h2M7 10h5.5M8.7 2.3v3.4M5.2 8.3v3.4",
    "M2 7a5 5 0 1 0 1.7-3.8M2 1.8v2.8h2.8M7 4.4v2.8l2 1.3",
    "M4 3.5h6v9h-6zM5.8 3.5v-2h2.4v2M5.5 10h3",
]
# Thai letters look smaller than Latin ones at the same size.
TEXT_SCALE = {"th": 1.14}
# Pillow measures unjoined Arabic letters and full-width kana, both wider than what browsers draw.
WIDTH_SCALE = {"ar": 0.88, "ja": 0.9}


@lru_cache(None)
def font(lang, size, bold):
    regular, heavy = FONTS.get(lang, ("segoeui.ttf", "segoeuib.ttf"))
    return ImageFont.truetype(str(FONT_DIR / (heavy if bold else regular)), round(size * 10))


class Scene:
    def __init__(self, lang, theme, texts, seconds, poster):
        self.poster = poster  # The moment shown to readers who turned animations off.
        self.lang, self.c, self.texts, self.seconds = lang, THEMES[theme], texts, seconds
        self.css, self.body, self.count = [], [], 0

    # Text -------------------------------------------------------------------------------------

    def t(self, key, *values):
        text = self.texts[key]
        for index, value in enumerate(values):
            text = text.replace("{%d}" % index, str(value))
        return text

    def width(self, text, size, bold=False):
        # Readers may see another font, so leave some room.
        return font(self.lang, size, bold).getlength(text) / 10 * 1.06 * TEXT_SCALE.get(self.lang, 1) * WIDTH_SCALE.get(self.lang, 1)

    def fit(self, text, size, bold, limit):
        if self.width(text, size, bold) <= limit:
            return text
        while text and self.width(text + "…", size, bold) > limit:
            text = text[:-1]
        return text.rstrip() + "…"

    # Animation --------------------------------------------------------------------------------

    def animate(self, prop, points, ease=0.28):
        """Returns a style that holds each value until the next time, then eases to it.

        The value returns to the first one at the end, so every scene loops without a jump.
        """
        points = [(0, points[0][1])] + list(points[1:])
        if points[-1][1] != points[0][1]:
            points.append((self.seconds - 0.45, points[0][1]))
        frames = [(0, points[0][1])]
        for index in range(1, len(points)):
            time, value = points[index][:2]
            duration = points[index][2] if len(points[index]) > 2 else ease
            frames.append((time, points[index - 1][1]))
            frames.append((min(time + duration, self.seconds), value))
        frames.append((self.seconds, frames[-1][1]))
        name = f"k{self.count}"
        self.count += 1
        steps = "".join(f"{time / self.seconds * 100:.2f}%{{{prop}:{value}}}" for time, value in frames)
        self.css.append(f"@keyframes {name}{{{steps}}}")
        return f"{prop}:{points[0][1]};animation:{name} {self.seconds}s cubic-bezier(.3,0,.2,1) infinite"

    def show(self, *switches):
        """Opacity that starts at 0 (or 1 when the first switch is None) and flips at each time."""
        visible = 0
        if switches and switches[0] is None:
            visible, switches = 1, switches[1:]
        points = [(0, visible)]
        for time in switches:
            visible = 1 - visible
            points.append((time, visible))
        return self.animate("opacity", points)

    def move(self, *points, ease=0.5):
        return self.animate("transform", [(p[0], f"translate({p[1]}px,{p[2]}px)", *p[3:]) for p in points], ease)

    # Shapes -----------------------------------------------------------------------------------

    def add(self, *parts):
        self.body.extend(parts)

    def group(self, style, *parts):
        return f'<g style="{style}">{"".join(parts)}</g>'

    def rect(self, x, y, w, h, fill, r=4, stroke=None, style=None):
        extra = f' stroke="{stroke}"' if stroke else ""
        extra += f' style="{style}"' if style else ""
        return f'<rect x="{x:g}" y="{y:g}" width="{w:g}" height="{h:g}" rx="{r}" fill="{fill}"{extra}/>'

    def text(self, x, y, text, size=11, bold=False, fill=None, limit=None, anchor=None):
        if limit:
            # Long translations get slightly smaller before they are cut.
            while size > 9.5 and self.width(text, size, bold) > limit:
                size -= 0.5
            text = self.fit(text, size, bold, limit)
        if re.search("[\u0600-\u06ff]", text):
            # Right-to-left embedding keeps punctuation and numbers in the right order.
            text = f"\u202b{text}\u202c"
        extra = ' font-weight="600"' if bold else ""
        extra += f' text-anchor="{anchor}"' if anchor else ""
        return f'<text x="{x:g}" y="{y:g}" font-size="{size * TEXT_SCALE.get(self.lang, 1):g}" fill="{fill or self.c["text"]}"{extra}>{escape(text)}</text>'

    def card(self, y, h, x=LEFT, w=RIGHT - LEFT):
        return self.rect(x, y, w, h, self.c["card"], 5, self.c["edge"])

    def button(self, right, y, label, primary=False, limit=150):
        """Returns the shape, its left edge, and its centre."""
        label = self.fit(label, 10, False, limit)
        w = self.width(label, 10) + 18
        x = right - w
        fill, ink = (self.c["accent"], self.c["on"]) if primary else (self.c["button"], self.c["text"])
        shape = self.rect(x, y, w, 22, fill, 4, None if primary else self.c["edge"])
        return shape + self.text(x + w / 2, y + 14.7, label, 10, fill=ink, anchor="middle"), x, (x + w / 2, y + 12)

    def toggle(self, y, *switches):
        x = RIGHT - 44
        c = self.c
        start_on = bool(switches) and switches[0] is None
        times = switches[1:] if start_on else switches
        knob, on = [(0, 16 if start_on else 0, 0)], start_on
        for time in times:
            on = not on
            knob.append((time, 16 if on else 0, 0, 0.2))
        return (
            self.rect(x, y, 32, 16, "none", 8, c["sub"])
            + self.group(self.show(*switches), self.rect(x, y, 32, 16, c["accent"], 8), f'<circle cx="{x + 24}" cy="{y + 8}" r="5.5" fill="{c["on"]}"/>')
            + self.group(self.show(*((*times,) if start_on else (None, *times))), self.group(self.move(*knob), f'<circle cx="{x + 8}" cy="{y + 8}" r="4.5" fill="{c["sub"]}"/>'))
        )

    def bar(self, x, y, w, h, fill, points, r=3):
        style = self.animate("transform", [(p[0], f"scaleX({p[1]})", *p[2:]) for p in points])
        return self.rect(x, y, w, h, fill, r, style=style + ";transform-box:fill-box;transform-origin:0 50%")

    def icon(self, index, x, y):
        return (f'<path transform="translate({x} {y})" d="{ICONS[index]}" fill="none" stroke="{RAIL[index]}" '
                'stroke-width="1.5" stroke-linecap="round" stroke-linejoin="round"/>')

    def tick(self, x, y, color):
        return f'<path d="M{x} {y}l3 3.2 6-6.4" fill="none" stroke="{color}" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round"/>'

    def warning(self, x, y):
        c = self.c["warn"]
        return (f'<path d="M{x} {y}l7 12.4h-14z" fill="none" stroke="{c}" stroke-width="1.5" stroke-linejoin="round"/>'
                f'<path d="M{x} {y + 4.6}v3.8M{x} {y + 10.1}v.1" stroke="{c}" stroke-width="1.5" stroke-linecap="round"/>')

    def dialog(self, title, label, start, end):
        """A confirmation over the page. Returns the button centre."""
        w, h, x, y = 280, 84, 99, 98
        button, _, centre = self.button(x + w - 14, y + h - 34, label, True, 200)
        self.add(self.group(
            self.show(start, end),
            self.rect(0, 0, WIDTH, HEIGHT, self.c["dim"], 10).replace("/>", ' opacity=".45"/>'),
            self.rect(x, y, w, h, self.c["menu"], 8, self.c["edge"]),
            self.text(x + 14, y + 27, title, 12, True, limit=w - 28), button))
        return centre

    def cursor(self, stops):
        """stops: (arrival time, x, y, click). The pointer leaves for a stop 0.6 s before arriving."""
        points = [(0, 392, 262)] + [(max(time - 0.6, 0.05), x, y) for time, x, y, _ in stops]
        rings = [(0, 0)]
        for time, _, _, click in stops:
            if click:
                rings += [(time, 0.55, 0.08), (time + 0.1, 0, 0.35)]
        c = self.c
        self.add(self.group(
            self.move(*points, ease=0.55),
            f'<circle r="11" fill="{c["accent"]}" style="{self.animate("opacity", rings)}"/>',
            '<path d="M0 0v14.6l3.6-3.3 2.3 5.3 2.5-1.1-2.3-5.2h4.9z" fill="#fff" stroke="#1b1b1b" stroke-width="1.1" stroke-linejoin="round"/>'))

    def render(self, title, selected):
        c = self.c
        rail = "".join(self.icon(i, 13, 42 + i * 27) for i in range(len(ICONS)))
        frame = (
            self.rect(0.5, 0.5, WIDTH - 1, HEIGHT - 1, c["bg"], 10, c["line"])
            + f'<path d="M40 279V33a5 5 0 0 1 5-5h394.5v241a10 10 0 0 1-10 10z" fill="{c["page"]}"/>'
            + self.text(14, 18.5, "SynToolkit", 10, fill=c["sub"])
            + f'<path d="M378 14.5h8M398 10.5h8v8h-8zM418 10.5l8 8M426 10.5l-8 8" fill="none" stroke="{c["sub"]}"/>'
            + self.rect(5, 38 + selected * 27, 30, 22, c["card"], 5)
            + self.rect(5, 43 + selected * 27, 2.5, 12, c["accent"], 1) + rail
            + self.text(LEFT, 57, title, 17, True, limit=RIGHT - LEFT))
        label = escape("SynToolkit · " + title, {'"': "&quot;"})
        style = (f"text{{font-family:{FONT_STACK}}}" + "".join(self.css)
                 + f"@media (prefers-reduced-motion:reduce){{*{{animation-play-state:paused!important;animation-delay:-{self.poster}s!important}}}}")
        return (f'<svg xmlns="http://www.w3.org/2000/svg" width="{WIDTH}" height="{HEIGHT}" viewBox="0 0 {WIDTH} {HEIGHT}" '
                f'role="img" aria-label="{label}"><title>{label}</title><style>{style}</style>'
                f'<clipPath id="w"><rect width="{WIDTH}" height="{HEIGHT}" rx="10"/></clipPath>'
                f'<g clip-path="url(#w)">{frame}{"".join(self.body)}</g></svg>\n')


# Scenes -----------------------------------------------------------------------------------------

def tweaks(s):
    rows = [("InstantMenus", (1.3,)), ("Hags", (None,)), ("SearchIndexing", (None, 2.9)), ("SuperFetch", (4.5,))]
    for index, (key, switches) in enumerate(rows):
        y = 72 + index * 49
        s.add(s.card(y, 42), s.icon((5, 2, 4, 3)[index], LEFT + 13, y + 14),
              s.text(LEFT + 40, y + 25.5, s.t(key), 12, limit=260), s.toggle(y + 13, *switches))
    s.cursor([(1.2, 396, 95, 1), (2.8, 396, 193, 1), (4.4, 396, 242, 1), (5.6, 300, 262, 0)])
    return s.render(s.t("Tweaks") + " › " + s.t("TweaksPerformanceSubMenu"), 5)


def history(s):
    c, shift = s.c, s.move((0, 0, 0), (2.9, 0, 56), ease=0.4)
    undo, left, centre = s.button(RIGHT - 12, 90, s.t("TweakHistory_UndoButton"))
    first = s.group(
        shift, s.card(74, 48), s.text(LEFT + 14, 94, s.t("SearchIndexing"), 12, True, limit=left - LEFT - 24),
        s.group(s.show(None, 2.9), s.text(LEFT + 14, 111, s.t("TweakHistory_TurnedOff") + " · 10:48", 10, fill=c["sub"], limit=left - LEFT - 24), undo),
        s.group(s.show(2.9), s.text(LEFT + 14, 111, s.t("TweakHistory_AlreadyUndone"), 10, fill=c["sub"], limit=300)))
    others = ""
    for index, (key, state) in enumerate([("InstantMenus", "TweakHistory_TurnedOn"), ("SuperFetch", "TweakHistory_TurnedOff")]):
        y = 130 + index * 56
        button, edge, _ = s.button(RIGHT - 12, y + 13, s.t("TweakHistory_UndoButton"))
        others += (s.card(y, 48) + s.text(LEFT + 14, y + 20, s.t(key), 12, True, limit=edge - LEFT - 24)
                   + s.text(LEFT + 14, y + 37, s.t(state) + f" · 10:{31 - index * 9}", 10, fill=c["sub"], limit=edge - LEFT - 24) + button)
    new = s.group(
        s.show(3.1), s.card(74, 48), s.rect(LEFT, 80, 3, 36, c["accent"], 1),
        s.text(LEFT + 14, 94, s.t("SearchIndexing"), 12, True, limit=330),
        s.text(LEFT + 14, 111, s.t("TweakHistory_Undo") + " · 10:49", 10, fill=c["sub"], limit=330))
    s.add(first, s.group(shift, others), new)
    x, y = s.dialog(s.t("TweakHistory_UndoConfirmTitle"), s.t("TweakHistory_UndoButton"), 1.4, 2.6)
    s.cursor([(1.3, centre[0], centre[1], 1), (2.5, x, y, 1), (3.8, 330, 258, 0)])
    return s.render(s.t("TweakHistory_Title"), 6)


def installer(s):
    c = s.c
    s.add(s.rect(LEFT, 70, RIGHT - LEFT, 28, c["card"], 5, c["edge"]), s.rect(LEFT, 96, RIGHT - LEFT, 2, c["accent"], 1),
          s.group(s.show(None, 1.2), s.text(LEFT + 12, 88, s.t("AppFetchPageContent13F898CC2532"), 11, fill=c["sub"])))
    typed = "vlc"
    for index in range(len(typed)):
        start = 1.3 + index * 0.25
        ends = (start + 0.25,) if index < len(typed) - 1 else ()
        s.add(s.group(s.animate("opacity", [(0, 0), (start, 1, 0.02), *((e, 0, 0.02) for e in ends)]), s.text(LEFT + 12, 88, typed[:index + 1], 11)))
    apps = [("Firefox", "Mozilla", "#ff7139"), ("Git", "The Git Development Community", "#f05032"), ("VLC media player", "VideoLAN", "#ff8800")]
    install = s.t("InstallOpenShellDescription")
    for index, (name, publisher, color) in enumerate(apps):
        y = 108 + index * 55
        button, left, centre = s.button(RIGHT - 12, y + 13, install, index == 2)
        head = (s.card(y, 47) + s.rect(LEFT + 12, y + 11, 25, 25, color, 6) + s.text(LEFT + 24.5, y + 28.5, name[0], 13, True, "#ffffff", anchor="middle")
                + s.text(LEFT + 48, y + 20, name, 12, True) + s.text(LEFT + 48, y + 36, publisher, 10, fill=c["sub"], limit=left - LEFT - 60))
        if index < 2:
            s.add(s.group(s.show(None, 1.9), head, button))
            continue
        s.add(s.group(
            s.move((0, 0, 0), (2.05, 0, -110), ease=0.4), head,
            s.group(s.show(None, 3.4), button),
            s.group(s.show(3.4, 5.3), s.rect(RIGHT - 112, y + 22, 100, 4, c["track"], 2),
                    s.bar(RIGHT - 112, y + 22, 100, 4, c["accent"], [(0, 0), (3.5, 0.35, 0.6), (4.2, 0.6, 0.4), (4.7, 1, 0.5)], 2)),
            s.group(s.show(5.4), f'<circle cx="{RIGHT - 24}" cy="{y + 24}" r="10" fill="{c["good"]}"/>', s.tick(RIGHT - 28.5, y + 24, c["card"]))))
    s.cursor([(0.9, 150, 86, 1), (3.3, centre[0], centre[1] - 110, 1), (4.4, 300, 220, 0)])
    return s.render(s.t("Installer"), 3)


def power_plans(s):
    c, activate, active = s.c, s.t("PowerPlansPageContentD405C33784A6"), s.t("PowerPlansPageText92340695899B")
    limit = max(s.width(active, 10) + 18, 40)
    stops = []
    for index, (name, key) in enumerate([
            (s.t("PowerPlansPageHeader9C530FD0F4A6"), "a"), ("SOS.pow", "b"), ("Gaming.pow", "c")]):
        y = 74 + index * 64
        button, left, centre = s.button(RIGHT - 12, y + 17, activate, limit=130)
        badge = s.rect(RIGHT - 12 - limit, y + 18, limit, 20, c["accent"], 10) + s.text(RIGHT - 12 - limit / 2, y + 31.7, active, 10, fill=c["on"], anchor="middle")
        on, off = {"a": ((None, 1.7), (1.7,)), "b": ((1.7, 4.3), (None, 1.7, 4.3)), "c": ((4.3,), (None, 4.3))}[key]
        inner = min(left, RIGHT - 12 - limit) - LEFT - 54
        s.add(s.card(y, 56),
              s.group(s.show(*on), s.rect(LEFT, y, RIGHT - LEFT, 56, "none", 5, c["accent"])),
              f'<path d="M{LEFT + 24} {y + 17}l-8 13h6l-2 10 9-14h-6l3-9z" fill="{c["good"]}"/>',
              s.text(LEFT + 42, y + 25, name, 12, True, limit=inner),
              s.text(LEFT + 42, y + 41, s.t("PowerPlanSettingsDialogHeader25B2290D4BB7"), 10, fill=c["sub"], limit=inner),
              s.group(s.show(*on), badge), s.group(s.show(*off), button))
        if key != "a":
            stops.append((1.6 if key == "b" else 4.2, *centre, 1))
    s.cursor(stops + [(5.4, 260, 264, 0)])
    return s.render(s.t("PowerPlans"), 7)


def graphics(s):
    c, x = s.c, LEFT
    s.add(s.card(70, 48))
    levels = [(0, 0), (1.2, 25), (1.7, 60), (2.2, 100)]
    for index, (time, percent) in enumerate(levels):
        ends = (levels[index + 1][0],) if index < 3 else ()
        style = s.animate("opacity", [(0, 1), (ends[0], 0, 0.02)]) if index == 0 else s.animate("opacity", [(0, 0), (time, 1, 0.02), *((e, 0, 0.02) for e in ends)])
        s.add(s.group(style, s.text(x + 14, 90, s.t("GpuPage_DownloadingPackageFormat", percent), 11, limit=340)))
    s.add(s.rect(x + 14, 102, 342, 5, c["track"], 2),
          s.bar(x + 14, 102, 342, 5, c["accent"], [(0, 0), (1.2, 0.25, 0.4), (1.7, 0.6, 0.4), (2.2, 1, 0.4)], 2))
    s.add(s.text(x, 137, s.t("GpuPageContentDFB2D4C80949"), 11, True, limit=RIGHT - LEFT))
    parts = [("Display Driver", None), ("PhysX", 3.5), ("HD Audio", None), ("NVIDIA App", 4.6)]
    for index, (name, drop) in enumerate(parts):
        px, py = x + (index % 2) * 189, 146 + (index // 2) * 38
        checked = s.rect(px + 12, py + 9, 14, 14, c["accent"], 3) + s.tick(px + 14.5, py + 16, c["on"])
        row = s.card(py, 32, px, 181) + s.rect(px + 12, py + 9, 14, 14, "none", 3, c["sub"]) + s.text(px + 36, py + 20.5, name, 11)
        if drop:
            row += s.group(s.show(None, drop), checked)
            row = s.group(s.animate("opacity", [(0, 1), (drop, 0.5)]), row)
        else:
            row += checked
        s.add(row)
    stock, slim = s.t("GpuPage_DebloatStock"), s.t("GpuPage_TabDebloat")
    column = max(s.width(stock, 10), s.width(slim, 10), 30) + 12
    for index, (label, fill, points) in enumerate([(stock, c["sub"], None), (slim, c["good"], [(0, 1), (3.5, 0.78, 0.5), (4.6, 0.52, 0.5)])]):
        y = 232 + index * 19
        w = RIGHT - LEFT - column
        s.add(s.text(x, y + 8, label, 10, fill=c["sub"]), s.rect(x + column, y, w, 9, c["track"], 4))
        s.add(s.bar(x + column, y, w, 9, fill, points, 4) if points else s.rect(x + column, y, w, 9, fill, 4))
    s.cursor([(3.4, x + 208, 163, 1), (4.5, x + 208, 201, 1), (5.6, 330, 222, 0)])
    return s.render(s.t("Gpu"), 2)


def display(s):
    c = s.c

    def monitor(number, color):
        return (s.rect(0, 0, 96, 60, c["button"], 5, c["sub"]) + s.rect(4, 4, 88, 52, color, 3)
                + s.text(48, 37, str(number), 18, True, "#ffffff", anchor="middle"))

    s.add(s.rect(LEFT, 70, RIGHT - LEFT, 92, c["card"], 5, c["edge"]))
    s.add(s.group(s.move((0, 143, 86), (2.0, 241, 86), ease=0.6), monitor(1, "#0f6cbd")))
    s.add(s.group(s.move((0, 241, 86), (1.4, 143, 78, 0.8), (2.4, 143, 86, 0.2)), monitor(2, "#7a5cd6")))
    s.add(s.card(170, 40), s.text(LEFT + 14, 194.5, s.t("DisplayPageText1C04EBFF4651"), 12, limit=210),
          s.rect(RIGHT - 104, 178, 92, 24, c["button"], 4, c["edge"]), f'<path d="M{RIGHT - 28} 188l4 4 4-4" fill="none" stroke="{c["sub"]}" stroke-width="1.4"/>',
          s.group(s.show(None, 4.5), s.text(RIGHT - 94, 194, "60 Hz", 11)), s.group(s.show(4.5), s.text(RIGHT - 94, 194, "144 Hz", 11, True)))
    s.add(s.card(218, 40), s.text(LEFT + 14, 242.5, s.t("DisplayPageTextF102986B39EF"), 12, limit=210), s.text(RIGHT - 14, 242.5, "100%", 11, fill=c["sub"], anchor="end"))
    s.add(s.group(s.show(3.6, 4.6), s.rect(RIGHT - 104, 178, 92, 78, c["menu"], 6, c["edge"]), s.rect(RIGHT - 100, 230, 84, 22, c["button"], 4),
                  *(s.text(RIGHT - 94, 194 + i * 25.5, f"{hz} Hz", 11) for i, hz in enumerate((60, 120, 144)))))
    s.cursor([(1.3, 292, 118, 1), (2.0, 194, 112, 0), (3.5, RIGHT - 40, 191, 1), (4.5, RIGHT - 60, 242, 1), (5.6, 240, 266, 0)])
    return s.render(s.t("Display"), 1)


def attention(s):
    c = s.c
    again, _, centre = s.button(RIGHT, 70, s.t("Drivers_CheckAgain"))
    s.add(s.text(LEFT, 85.5, s.t("Drivers_Title"), 13, True), again, s.rect(LEFT, 98, RIGHT - LEFT, 3, c["track"], 1),
          s.group(s.show(1.3, 2.6), s.bar(LEFT, 98, RIGHT - LEFT, 3, c["accent"], [(0, 0), (1.3, 1, 1.2)], 1)))
    find = s.t("Drivers_Find")
    rows = [(s.t("Drivers_MissingTitle", s.t("Drivers_Kind_WiFi")), r"MediaTek · PCI\VEN_14C3&DEV_7922", 2.5),
            (s.t("Drivers_MissingTitle", s.t("Drivers_Kind_Ethernet")), r"Realtek · PCI\VEN_10EC&DEV_8168", 2.75)]
    for index, (title, detail, time) in enumerate(rows):
        y = 110 + index * 58
        button, left, target = s.button(RIGHT - 12, y + 14, find, limit=130)
        s.add(s.group(s.show(time), s.group(
            s.move((0, 0, 8), (time, 0, 0), ease=0.35), s.card(y, 50), s.warning(LEFT + 20, y + 18),
            s.text(LEFT + 40, y + 21, title, 12, True, limit=left - LEFT - 48),
            s.text(LEFT + 40, y + 37, detail, 9, fill=c["sub"], limit=left - LEFT - 48), button)))
        if index == 0:
            aim = target
    items = [s.t("Drivers_OpenWindowsUpdate"), s.t("Drivers_CopyId"), s.t("NeedsAttention_OpenDeviceManager")]
    w = min(max(s.width(item, 11) for item in items) + 28, 260)
    s.add(s.group(s.show(4.1), s.rect(RIGHT - 12 - w, 150, w, 88, c["menu"], 7, c["edge"]),
                  s.group(s.show(4.9), s.rect(RIGHT - 8 - w, 154, w - 8, 26, c["button"], 4)),
                  *(s.text(RIGHT + 2 - w, 171 + i * 27, item, 11, limit=w - 24) for i, item in enumerate(items))))
    s.cursor([(1.2, *centre, 1), (4.0, *aim, 1), (5.0, RIGHT - w / 2, 168, 1)])
    return s.render(s.t("NeedsAttention"), 0)


def cleaner(s):
    c = s.c
    rows = [("DrivesCleaner_CatTemp", "1.8 GB", 0.72, 1.3), ("DrivesCleaner_CatBrowser", "1.1 GB", 0.44, 1.7), ("DrivesCleaner_CatShaders", "2.5 GB", 1, 2.1)]
    for index, (key, size, level, time) in enumerate(rows):
        y = 72 + index * 47
        s.add(s.card(y, 40), s.rect(LEFT + 12, y + 13, 14, 14, "none", 3, c["sub"]),
              s.group(s.show(time + 0.3), s.rect(LEFT + 12, y + 13, 14, 14, c["accent"], 3), s.tick(LEFT + 14.5, y + 20, c["on"])),
              s.text(LEFT + 38, y + 18, s.t(key), 11, limit=250), s.rect(LEFT + 38, y + 26, 250, 5, c["track"], 2),
              s.bar(LEFT + 38, y + 26, 250, 5, RAIL[index + 1], [(0, 0), (time, level, 0.6), (5.0 + index * 0.25, 0, 0.5)], 2),
              s.group(s.show(time, 5.2 + index * 0.25), s.text(RIGHT - 14, y + 24, size, 11, True, anchor="end")))
    clean, left, centre = s.button(RIGHT - 12, 226, s.t("DrivesCleaner_CleanSelected"), True)
    room = left - LEFT - 26
    s.add(s.card(215, 44),
          s.group(s.animate("opacity", [(0, 1), (2.8, 0)]), s.text(LEFT + 14, 241, s.t("DrivesCleaner_StatusScanning"), 11, limit=room)),
          s.group(s.show(2.9, 5.9), s.text(LEFT + 14, 241, "5.4 GB", 13, True)),
          s.group(s.show(6.0), s.text(LEFT + 14, 241, s.t("DrivesCleaner_StatusDone", "5.4 GB", "1,284"), 11, True, c["good"], limit=room)), clean)
    x, y = s.dialog(s.t("DrivesCleaner_ConfirmTitle"), s.t("DrivesCleaner_ConfirmPrimary"), 3.8, 4.9)
    s.cursor([(3.7, *centre, 1), (4.8, x, y, 1), (5.8, 300, 266, 0)])
    return s.render(s.t("DrivesCleaner"), 4)


# Builder, length in seconds, and the moment to freeze when animations are off.
SCENES = {
    "tweaks": (tweaks, 7, 6), "history": (history, 7, 5), "installer": (installer, 8, 6.5),
    "power-plans": (power_plans, 7.5, 3), "gpu": (graphics, 8, 6.5), "display": (display, 8, 6.5),
    "attention": (attention, 8, 6), "cleaner": (cleaner, 9, 3.4),
}


# Curves that follow the metal ribbons in SynToolkit-Home-Banner.png, with the glint's start and width.
GLINTS = [
    ("M0 62C180 190 420 292 800 338C980 340 1150 300 1528 128", 0, 5),
    ("M0 214C260 320 560 425 950 462C1130 462 1260 440 1390 402", 2.6, 3),
    ("M560 905C760 760 930 660 1130 572C1290 500 1400 420 1528 336", 1.4, 3),
    ("M0 598C220 650 480 662 800 622", 4.4, 4),
]


def banner():
    """The app's Home artwork with light running along the ribbons."""
    top, width, height, seconds = 267, 1528, 500, 8
    image = Image.open(ROOT / "SynToolkit" / "Assets" / "SynToolkit-Home-Banner.png").convert("RGB")
    image = image.resize((width, round(image.height * width / image.width))).crop((0, top, width, top + height))
    data = io.BytesIO()
    image.save(data, "WEBP", quality=86, method=6)
    # Each glint is several strokes, from a wide faint glow to a thin bright core.
    glints = "".join(
        f'<path d="{path}" pathLength="100" stroke-width="{size * scale:g}" opacity="{opacity}" stroke-dasharray="{length} 300" '
        f'style="--a:{length}px;--b:{-100 - (26 - length) / 2:g}px;animation-delay:{delay - seconds:g}s"/>'
        for path, delay, size in GLINTS
        for scale, opacity, length in ((4.4, 0.05, 20), (3.7, 0.06, 21), (3, 0.08, 22), (2.3, 0.11, 23), (1.6, 0.16, 24), (1, 0.4, 25), (0.6, 0.9, 26)))
    return (
        f'<svg xmlns="http://www.w3.org/2000/svg" width="{width}" height="{height}" viewBox="0 {top} {width} {height}" '
        'role="img" aria-label="SynToolkit"><title>SynToolkit</title><style>'
        f'path{{fill:none;stroke:#d9efff;stroke-linecap:round;animation:run {seconds}s linear infinite}}'
        '@keyframes run{0%{stroke-dashoffset:calc(var(--a) + 2px)}55%,100%{stroke-dashoffset:var(--b)}}'
        '@media (prefers-reduced-motion:reduce){path{display:none}}</style>'
        f'<defs><clipPath id="c"><rect y="{top}" width="{width}" height="{height}" rx="26"/></clipPath></defs>'
        f'<g clip-path="url(#c)"><image y="{top}" width="{width}" height="{height}" href="data:image/webp;base64,{base64.b64encode(data.getvalue()).decode()}"/>'
        f'{glints}</g></svg>\n')


def main():
    OUT_DIR.mkdir(parents=True, exist_ok=True)
    english = json.loads((LANG_DIR / "en_us.json").read_text("utf-8-sig"))
    total = 0
    (OUT_DIR.parent / "banner.svg").write_text(banner(), "utf-8", newline="\n")
    for lang, name in LANGUAGES.items():
        texts = {**english, **json.loads((LANG_DIR / f"{name}.json").read_text("utf-8-sig"))}
        for scene, (build, seconds, poster) in SCENES.items():
            for theme in THEMES:
                svg = build(Scene(lang, theme, texts, seconds, poster))
                (OUT_DIR / f"{scene}-{lang}-{theme}.svg").write_text(svg, "utf-8", newline="\n")
                total += len(svg.encode())
    print(f"{len(LANGUAGES) * len(SCENES) * len(THEMES)} files, {total / 1024:.0f} KB")


if __name__ == "__main__":
    sys.exit(main())
