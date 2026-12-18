"""Finds the figures on a page of a PDF from what the page is drawn with: pictures, and drawings made of lines and areas.

marker 2.2.1 leaves this to the picture channel of its layout model, which the published model does not have.
Boxes are (left, top, right, bottom) in points from the top left corner of the page as it is shown."""

import ctypes
import logging
import re

import cv2
import numpy as np
import pypdfium2
import pypdfium2.raw as c

# "Figure 2.1 Flowchart", "Figure 1-1. The", "Fig. 3: A", but not "Figure 3.5 is", "Figure 5.3, the" or "Figure 4.5(b)".
CAPTION = re.compile(
    r"^[^\w(]{0,2}(?i:figure|fig|abbildung|abb|figura|rysunek|rys)\b\.?\s*(?:[A-Z][.\-\u2010-\u2013]?|[ivxlc]+[.\-\u2010-\u2013])?\d+(?:[.\-\u2010-\u2013]\d+)*[a-z]?(?![\w(,;)]|[.\-]\d)"
    r"(?!\s+[a-z])")
# How far apart the parts of one figure may lie, and how far from it its labels.
PART_GAP, LABEL_GAP = 14, 10
# A straight line thinner than this is a rule: under a heading, above a footnote, in a fraction or a table.
RULE = 2.5
WORD = re.compile(r"[^\W\d_]{2,}")
# The widest a letter of running text is on average, as a share of the height of its line.
SPREAD = .7
# Running headers and page numbers.
MARGIN = .065


def supply_to(builder, converter, marginalia):
    """Makes marker's OcrBuilder and indra's Converter put the figures found here into the pages of a PDF.

    indra's page assembly takes picture boxes, but gets none, and the text it reads inside a screenshot or a
    drawing ends up between the paragraphs. With the figure there, that text is left out."""
    figures, current = {}, []
    convert, read_page, read_text_page = builder.convert_pdf_with_indra, converter.pdf_page, converter._text_page

    def convert_pdf_with_indra(self, document, provider):
        figures.clear()
        figures.update(find_all(provider.filepath, {number: [(tuple(l.line.polygon.bbox), l.raw_text) for l in on_page] for number, on_page in provider.page_lines.items()}))
        return convert(self, document, provider)

    def on(shape):
        return [(l * shape[1], t * shape[0], r * shape[1], b * shape[0]) for l, t, r, b in current]

    def pdf_page(self, path, document, number, *args, **options):
        current[:] = figures.get(number, [])
        if not current:
            return read_page(self, path, document, number, *args, **options)

        width, height = document[number].get_size()
        detect_all, pictures = self.ocr.detect_all, []

        # A page whose text layer is of no use is read by OCR, which comes through here.
        def detect_all_with_pictures(gray):
            lines, found = detect_all(gray)
            # Read turned, the page has other coordinates.
            if abs(gray.shape[1] / gray.shape[0] - width / height) > .01:
                return lines, found
            pictures[:] = on(gray.shape)
            return lines[[not _inside(l, pictures) for l in lines]], np.array(pictures, np.float32)

        self.ocr.detect_all = detect_all_with_pictures
        try:
            page = read_page(self, path, document, number, *args, **options)
        finally:
            del self.ocr.detect_all
        return _with_pictures(page, pictures)

    def _text_page(self, page, layer, *args, **options):
        if not current or any(layer.stats.get(key) for key in ("turn", "frame", "vertical")):
            return read_text_page(self, page, layer, *args, **options)

        ocr, pictures = self.ocr, []
        detect, assemble = ocr.detect, ocr.assemble

        def detect_outside(gray):
            pictures[:] = on(gray.shape)
            lines = detect(gray)
            return lines[[not _inside(l, pictures) for l in lines]]

        def assemble_with_pictures(size, lines, texts, *args, **options):
            keep = [i for i, l in enumerate(lines) if not _inside(l, pictures)]
            return assemble(size, lines[keep], [texts[i] for i in keep], *args, pictures=np.array(pictures, np.float32), **options)

        ocr.detect, ocr.assemble = detect_outside, assemble_with_pictures
        try:
            result = read_text_page(self, page, layer, *args, **options)
        finally:
            del ocr.detect, ocr.assemble
        return result and _with_pictures(result, pictures)

    drop_marginalia = marginalia.__call__

    def drop_marginalia_but_captions(self, document):
        # marker takes short text near the edge of a page for a running header or footer.
        drop_marginalia(self, document)
        for page in document.pages:
            for block in page.structure_blocks(document):
                if block.ignore_for_output and block.block_type in self.block_types and CAPTION.match(block.raw_text(document).strip()):
                    block.ignore_for_output = False

    marginalia.__call__ = drop_marginalia_but_captions
    builder.convert_pdf_with_indra = convert_pdf_with_indra
    converter.pdf_page, converter._text_page = pdf_page, _text_page


def _with_pictures(page, pictures):
    """The page with its pictures also where there is no layout to put them in: with one line of text or none."""
    if pictures and not any(b["label"] == "Picture" for b in page.blocks):
        blocks = page.blocks or [{"label": "Text", "bbox": l.box, "text": l.text} for l in page.lines]
        page.blocks = sorted([*blocks, *({"label": "Picture", "bbox": list(p), "text": ""} for p in pictures)], key=lambda b: b["bbox"][1])
    return page


def _inside(line, figures):
    line = tuple(line[:4])
    return any(_shared(line, f) > _area(line) * .6 for f in figures)


def find_all(path, lines):
    """The figures of the pages in lines ({page: [(box, text)]}), as shares of the page's width and height.
    A page without text is a scan, which is read as a whole."""
    document = pypdfium2.PdfDocument(path)
    try:
        figures = {}
        for number, on_page in lines.items():
            if not on_page:
                continue
            try:
                page = document[number]
                width, height = page.get_size()
                figures[number] = [(b[0] / width, b[1] / height, b[2] / width, b[3] / height) for b, _ in find(page, on_page)]
            except Exception:
                # A page without its figures is better than no book.
                logging.getLogger("marker").warning("No figures from page %d", number + 1, exc_info=True)
        return figures
    finally:
        document.close()


class Part:
    __slots__ = ("box", "kind", "busy", "plain")

    def __init__(self, box, kind, busy, plain):
        self.box, self.kind, self.busy, self.plain = box, kind, busy, plain


def find(page, lines, scale=2):
    """The figures of a page as [(box, has a caption)]. lines: [(box, text)] of the page.
    The page's text becomes invisible on the way, so the page must not be used for anything else."""
    width, height = size = page.get_size()
    ink_all = _ink(page, scale)
    parts = _parts(page)
    if not parts:
        return []
    ink = _ink(page, scale)

    words = sorted(((b, t.strip()) for b, t in lines if t.strip()), key=lambda l: (l[0][1], l[0][0]))
    captions, body = read_text(words, size)
    taken = {b for block in captions for b in block} | set(body) | {b for b, _ in words if _in_margin(b, height)}
    captions = [_union(block) for block in captions]
    labels = [(b, t) for b, t in words if b not in taken]

    strong, rules = [], []
    for p in parts:
        box = _shrink(p.box, ink, scale)
        if box is None or _in_margin(box, height) or _area(box) > width * height * .85 and (p.kind != "image" or len(words) > 12):
            continue
        p.box = box
        w, h = box[2] - box[0], box[3] - box[1]
        if p.plain and min(w, h) < RULE:
            rules.append(p)
        elif not p.plain or sum(1 for b in body if _shared(b, box) > _area(b) * .7) < 2:
            # The other plain rectangles are the ground behind a listing or a tip.
            strong.append(p)

    groups = [(_union(p.box for p in group), group) for group in _groups(strong, size)]
    found, used = [], set()

    def between(caption, up):
        """What is drawn between a caption and the running text above it, or below it."""
        band = _band(caption, up, body, captions, size)
        members = [i for i, (box, _) in enumerate(groups) if i not in used and _within(box, band)]
        lines_there = [p.box for p in rules if _within(p.box, band)]
        if not any(_captioned_drawing(*groups[i]) for i in members) and len(members) < 4 and not _is_grid(lines_there):
            return False
        box = _union([groups[i][0] for i in members] or lines_there)
        box = _union([box, *(b for b in lines_there if max(_gap(b, box)) <= PART_GAP * 2)])
        used.update(members)
        # Between the drawing and its caption stand only labels.
        near = [(b, 24 if (b[1] > box[1]) == up else LABEL_GAP) for b, _ in labels if _within(b, band)]
        found.append((_with_labels(box, near), True))
        return True

    def beside_text(caption):
        """What stands right on a caption, with running text next to it."""
        for i, (box, group) in enumerate(groups):
            if i not in used and _captioned_drawing(box, group) and _stands_on(box, caption, body) and not _is_ground(box, words, body):
                used.add(i)
                found.append((_with_labels(box, [(b, LABEL_GAP) for b, t in labels if len(t.split()) <= 6]), True))
                return True
        return False

    # Below comes last: what is under one caption is mostly the figure of the next.
    without = [k for k in captions if not between(k, up=True)]
    without = [k for k in without if not beside_text(k)]
    for caption in without:
        between(caption, up=False)
    for i, (box, group) in enumerate(groups):
        if i not in used and _worth(box, group, size) and not _is_ground(box, words, body):
            near = [(b, LABEL_GAP) for b, t in labels if len(t.split()) <= 6 and b[2] - b[0] < width * .4]
            found.append((_with_labels(box, near), False))

    result = []
    for box, captioned in _merged(found):
        # A label can reach a part of the drawing that stands apart from the rest.
        box = _union([box, *(b for b, _ in groups if _shared(b, box) > _area(b) * .5)])
        box = _shrink(_without(box, [*body, *captions], size), ink_all, scale)
        if box and min(box[2] - box[0], box[3] - box[1]) > 12:
            result.append(((max(box[0] - 2, 0), max(box[1] - 2, 0), min(box[2] + 2, width), min(box[3] + 2, height)), captioned))
    return sorted(result, key=lambda f: (f[0][1], f[0][0]))


def read_text(words, size):
    """The captions, each with all of its lines, and the lines of running text."""
    long = sorted(b[2] - b[0] for b, t in words if len(WORD.findall(t)) >= 5)
    usual = long[int(len(long) * .8)] if long else size[0]
    captions, body = [], []
    for box, text in words:
        high = box[3] - box[1]
        above = [b for b in body[-4:] if -high * .4 <= box[1] - b[3] < high * .7 and abs(box[0] - b[0]) < 24]
        if CAPTION.match(text) and not above:
            captions.append([box])
            continue
        # Under a caption, not only at its height: beside it stand the labels of its drawing, or another caption.
        caption = next((k for k in reversed(captions) if k[-1][1] + 2 < box[1] < k[-1][3] + high * .6
                        and abs(box[0] - k[0][0]) < size[0] * .25 and box[0] < k[0][2] and box[2] > k[0][0]), None)
        if caption:
            caption.append(box)
            continue
        # A row of labels has as many words as a line of text, but far apart.
        if len(text.split()) >= 7 and len(WORD.findall(text)) >= 5 and len(text) * high * SPREAD > box[2] - box[0] > max(usual * .8, size[0] * .25) or above:
            body.append(box)
    # A paragraph beside a figure is narrower than the others.
    taken = {b for block in captions for b in block} | set(body)
    block = []
    for box, text in [*(w for w in words if w[0] not in taken and len(WORD.findall(w[1])) >= 5), ((0, 0, 0, 0), "")]:
        if block and not (abs(box[0] - block[-1][0]) < 24 and 0 < box[1] - block[-1][1] < (box[3] - box[1]) * 1.8):
            body += block if len(block) >= 4 else []
            block = []
        block.append(box)
    return captions, body


def _ink(page, scale):
    """Where a page differs from its ground."""
    pixels = np.asarray(page.render(scale=scale).to_pil().convert("RGB")).astype(np.int16)
    return np.abs(pixels - np.median(pixels.reshape(-1, 3), axis=0)).max(axis=2) > 12


def _parts(page):
    """Everything drawn on the page that is not text, with boxes as shown."""
    width, height = page.get_size()
    x_out, y_out = ctypes.c_int(), ctypes.c_int()
    parts = []

    def visit(count, get, matrix, depth):
        for i in range(count):
            item = get(i)
            kind = c.FPDFPageObj_GetType(item)
            if kind == c.FPDF_PAGEOBJ_TEXT:
                c.FPDFTextObj_SetTextRenderMode(item, c.FPDF_TEXTRENDERMODE_INVISIBLE)
            elif kind == c.FPDF_PAGEOBJ_FORM:
                m = c.FS_MATRIX()
                if depth < 8 and c.FPDFPageObj_GetMatrix(item, m):
                    visit(c.FPDFFormObj_CountObjects(item), lambda k, form=item: c.FPDFFormObj_GetObject(form, k), _combine((m.a, m.b, m.c, m.d, m.e, m.f), matrix), depth + 1)
            else:
                edges = [ctypes.c_float() for _ in range(4)]
                if not c.FPDFPageObj_GetBounds(item, *map(ctypes.byref, edges)):
                    continue
                left, bottom, right, top = (e.value for e in edges)
                xs, ys = [], []
                for x, y in ((left, bottom), (left, top), (right, bottom), (right, top)):
                    x, y = matrix[0] * x + matrix[2] * y + matrix[4], matrix[1] * x + matrix[3] * y + matrix[5]
                    c.FPDF_PageToDevice(page, 0, 0, round(width * 20), round(height * 20), 0, x, y, x_out, y_out)
                    xs.append(x_out.value / 20)
                    ys.append(y_out.value / 20)
                box = max(min(xs), 0), max(min(ys), 0), min(max(xs), width), min(max(ys), height)
                if box[0] <= box[2] and box[1] <= box[3]:
                    busy, plain = _shape(item) if kind == c.FPDF_PAGEOBJ_PATH else (0, False)
                    parts.append(Part(box, "image" if kind == c.FPDF_PAGEOBJ_IMAGE else "drawing", busy, plain))

    visit(c.FPDFPage_CountObjects(page), lambda k: c.FPDFPage_GetObject(page, k), (1, 0, 0, 1, 0, 0), 0)
    return parts


def _combine(a, b):
    return (a[0] * b[0] + a[1] * b[2], a[0] * b[1] + a[1] * b[3], a[2] * b[0] + a[3] * b[2], a[2] * b[1] + a[3] * b[3],
            a[4] * b[0] + a[5] * b[2] + b[4], a[4] * b[1] + a[5] * b[3] + b[5])


def _shape(path):
    """How many slanted or curved strokes a path has, and whether it is nothing but a line or a rectangle."""
    count = min(c.FPDFPath_CountSegments(path), 400)
    busy, last = 0, None
    x, y = ctypes.c_float(), ctypes.c_float()
    for i in range(count):
        segment = c.FPDFPath_GetPathSegment(path, i)
        kind = c.FPDFPathSegment_GetType(segment)
        c.FPDFPathSegment_GetPoint(segment, x, y)
        point = x.value, y.value
        if kind == c.FPDF_SEGMENT_BEZIERTO or kind == c.FPDF_SEGMENT_LINETO and last and min(abs(point[0] - last[0]), abs(point[1] - last[1])) > .3:
            busy += 1
        last = point
    return busy, busy == 0 and count <= 6


def _groups(parts, size):
    """Parts that touch or nearly do: painted a little larger, they hang together."""
    if not parts:
        return []
    w, h = int(size[0]) + 2, int(size[1]) + 2
    mask = np.zeros((h, w), np.uint8)
    half = PART_GAP / 2
    for p in parts:
        cv2.rectangle(mask, (int(p.box[0] - half), int(p.box[1] - half)), (int(p.box[2] + half), int(p.box[3] + half)), 1, -1)
    _, marks = cv2.connectedComponents(mask, connectivity=8)
    groups = {}
    for p in parts:
        groups.setdefault(marks[int((p.box[1] + p.box[3]) / 2), int((p.box[0] + p.box[2]) / 2)], []).append(p)
    return list(groups.values())


def _band(caption, up, body, captions, size):
    """The space from a caption to the next running text or caption above it, or below it."""
    others = [b for b in [*body, *(k for k in captions if k != caption)] if b[0] - 20 < caption[2] and b[2] + 20 > caption[0]]
    if up:
        top, bottom = max((b[3] for b in others if b[3] <= caption[1] + 3), default=0) - 2, caption[1] + 3
    else:
        top, bottom = caption[3] - 3, min((b[1] for b in others if b[1] >= caption[3] - 3), default=size[1]) + 2
    # In two columns a figure is as wide as its caption's column.
    half = size[0] / 2
    left, right = 0, size[0]
    if caption[2] < half + 12 and any(b[0] > half - 12 for b in body):
        right = half + 12
    elif caption[0] > half - 12 and any(b[2] < half + 12 for b in body):
        left = half - 12
    # Captions side by side share the space above them.
    for k in captions:
        if k[1] < caption[3] and k[3] > caption[1]:
            if k[0] >= caption[2]:
                right = min(right, (caption[2] + k[0]) / 2)
            elif k[2] <= caption[0]:
                left = max(left, (k[2] + caption[0]) / 2)
    return left, top, right, bottom


def _stands_on(box, caption, body):
    """Whether a drawing is right above a caption, with no running text between the two."""
    return (-3 <= caption[1] - box[3] < 60 and box[0] < caption[2] and box[2] > caption[0]
            and not any(b[0] < box[2] and b[2] > box[0] and box[3] - 3 <= b[1] and b[3] <= caption[1] + 3 for b in body))


def _captioned_drawing(box, group):
    return box[2] - box[0] > 30 and box[3] - box[1] > 16 and (len(group) >= 2 or not group[0].plain)


def _is_grid(rules):
    """Whether straight lines alone make a drawing: the bars of fractions do not, they are all level."""
    return len(rules) >= 4 and any(b[3] - b[1] > 20 for b in rules) and any(b[2] - b[0] > 20 for b in rules)


def _worth(box, group, size):
    """Whether something without a caption is a figure, not an icon, a letter or a frame."""
    w, h = box[2] - box[0], box[3] - box[1]
    page = size[0] * size[1]
    pictures = sum(_area(p.box) for p in group if p.kind == "image")
    return min(w, h) > 24 and pictures > page * .012 or min(w, h) > 30 and w * h > page * .012 and len(group) >= 5 and sum(p.busy for p in group) >= 6


def _is_ground(box, words, body):
    """Whether text is printed over it."""
    return sum(1 for b in body if _shared(b, box) > _area(b) * .6) >= 3 or sum(1 for b, t in words if len(t.split()) >= 4 and _shared(b, box) > _area(b) * .6) >= 5


def _with_labels(box, lines):
    for _ in range(6):
        grown = _union([box, *(b for b, gap in lines if max(_gap(b, box)) <= gap)])
        if grown == box:
            break
        box = grown
    return box


def _without(box, text, size):
    """The box cut back where running text reaches into it from above or below; a cover keeps its own text."""
    left, top, right, bottom = box
    if _area(box) > size[0] * size[1] * .5:
        return box
    for b in text:
        if _shared(b, box) > _area(b) * .3:
            middle = (b[1] + b[3]) / 2
            if middle < box[1] + (box[3] - box[1]) * .3:
                top = max(top, b[3])
            elif middle > box[3] - (box[3] - box[1]) * .3:
                bottom = min(bottom, b[1])
    return left, top, right, bottom


def _merged(figures):
    figures = list(figures)
    i = 0
    while i < len(figures):
        j = next((j for j in range(len(figures)) if j != i and _shared(figures[i][0], figures[j][0]) > min(_area(figures[i][0]), _area(figures[j][0])) * .1), None)
        if j is None:
            i += 1
        else:
            a, b = figures[i], figures[j]
            figures = [f for k, f in enumerate(figures) if k not in (i, j)] + [(_union([a[0], b[0]]), a[1] or b[1])]
            i = 0
    return figures


def _shrink(box, ink, scale):
    """The box cut to what can be seen in it: bounds ignore clipping and white borders."""
    x, y = max(int(box[0] * scale), 0), max(int(box[1] * scale), 0)
    seen = ink[y:int(box[3] * scale) + 2, x:int(box[2] * scale) + 2]
    rows, columns = np.flatnonzero(seen.any(axis=1)), np.flatnonzero(seen.any(axis=0))
    if not len(rows):
        return None
    return (x + columns[0]) / scale, (y + rows[0]) / scale, (x + columns[-1] + 1) / scale, (y + rows[-1] + 1) / scale


def _in_margin(box, height):
    return box[3] < height * MARGIN or box[1] > height * (1 - MARGIN)


def _within(box, band):
    fat = box[0] - .5, box[1] - .5, box[2] + .5, box[3] + .5
    return _shared(fat, band) > _area(fat) * .8


def _area(b):
    return max(b[2] - b[0], 0) * max(b[3] - b[1], 0)


def _shared(a, b):
    return _area((max(a[0], b[0]), max(a[1], b[1]), min(a[2], b[2]), min(a[3], b[3])))


def _union(boxes):
    left, top, right, bottom = zip(*boxes)
    return min(left), min(top), max(right), max(bottom)


def _gap(a, b):
    return max(a[0] - b[2], b[0] - a[2], 0), max(a[1] - b[3], b[1] - a[3], 0)
