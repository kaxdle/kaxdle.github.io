#!/usr/bin/env python3
"""Creates the small PDFs in tests/samples. Needs reportlab, fontTools, the qpdf CLI and the Liberation fonts.
The results are committed, so this only has to run again when a sample changes."""
import io
import os
import subprocess
import sys
import zlib

from PIL import Image, ImageDraw
from reportlab.lib.colors import Color, black, blue, red, white
from reportlab.lib.utils import ImageReader
from reportlab.pdfbase import pdfmetrics
from reportlab.pdfbase.ttfonts import TTFont
from reportlab.pdfgen import canvas

HERE = os.path.dirname(os.path.abspath(__file__))
OUT = os.path.join(HERE, "samples")
LIB = "/usr/share/fonts/truetype/liberation/"
os.makedirs(OUT, exist_ok=True)
pdfmetrics.registerFont(TTFont("Sans", LIB + "LiberationSans-Regular.ttf"))
pdfmetrics.registerFont(TTFont("SansB", LIB + "LiberationSans-Bold.ttf"))
pdfmetrics.registerFont(TTFont("Serif", LIB + "LiberationSerif-Regular.ttf"))


def new(name, size=(420, 595)):
    c = canvas.Canvas(os.path.join(OUT, name), pagesize=size, invariant=1)
    c.setTitle(name)
    return c


def picture(w=160, h=60):
    im = Image.new("RGB", (w, h), (30, 90, 160))
    d = ImageDraw.Draw(im)
    for x in range(0, w, 16):
        d.line([(x, 0), (x + 30, h)], fill=(240, 200, 60), width=3)
    return ImageReader(im)


def rotated():
    c = new("chu-cheo.pdf")
    c.setFont("Sans", 14)
    c.drawString(40, 550, "Chữ ngang bình thường")
    for i, a in enumerate((15, 30, 45, 90, 135, 180, 270, 333)):
        c.saveState()
        c.translate(110 + (i % 3) * 110, 440 - (i // 3) * 150)
        c.rotate(a)
        c.setFont("SansB" if i % 2 else "Serif", 12 + i)
        c.setFillColor([black, blue, red][i % 3])
        c.drawString(0, 0, "Góc %d độ" % a)
        c.restoreState()
    # slanted by the text matrix itself
    t = c.beginText()
    t.setTextTransform(1, 0, 0.35, 1, 40, 40)
    t.setFont("Sans", 16)
    t.textOut("Chữ nghiêng bằng ma trận")
    c.drawText(t)
    c.save()


def overlays():
    c = new("duoi-overlay.pdf")
    c.setFont("Sans", 14)
    c.drawString(40, 540, "Dòng này không bị che")
    c.drawString(40, 500, "Số tiền: 1.250.000 đồng")
    c.setFillColor(white)
    c.rect(35, 494, 220, 20, stroke=0, fill=1)
    c.setFillColor(black)
    c.drawString(40, 500, "Số tiền: 9.999.000 đồng")
    c.drawString(40, 440, "Chữ nằm dưới một tấm ảnh")
    c.drawImage(picture(), 30, 425, 220, 40)
    c.drawString(40, 380, "Chữ dưới lớp phủ trong suốt")
    c.setFillColor(Color(1, 0.8, 0, alpha=0.4))
    c.rect(30, 370, 240, 30, stroke=0, fill=1)
    c.setFillColor(black)
    c.saveState()
    c.translate(60, 180)
    c.rotate(40)
    c.setFont("SansB", 20)
    c.drawString(0, 0, "Chữ chéo bị che kín")
    c.restoreState()
    c.setFillColor(Color(0.2, 0.5, 0.3))
    c.rect(50, 170, 220, 170, stroke=0, fill=1)
    c.setFillColor(black)
    c.setFont("Sans", 11)
    c.drawString(40, 100, "Dòng cuối trang")
    c.save()


def watermark():
    c = new("watermark-chung.pdf")
    c.beginForm("wm", 0, 0, 420, 595)
    c.saveState()
    c.translate(90, 160)
    c.rotate(50)
    c.setFont("SansB", 44)
    c.setFillColor(Color(0.85, 0.2, 0.2, alpha=0.35))
    c.drawString(0, 0, "BẢN NHÁP")
    c.restoreState()
    c.endForm()
    for p in range(3):
        c.setFont("Serif", 13)
        c.setFillColor(black)
        for i in range(22):
            c.drawString(50, 540 - i * 22, "Trang %d, dòng %d: nội dung nằm dưới watermark." % (p + 1, i + 1))
        c.doForm("wm")
        c.showPage()
    c.save()


def pictures():
    """Pictures in every form that a page can have them, all with an F that shows which side is up, and frames to stretch."""
    import colorsys

    def scene(w, h, mode="RGB"):
        im = Image.new("RGB", (w, h))
        for y in range(h):
            for x in range(w):
                r, g, b = colorsys.hsv_to_rgb(x / w, 1 - 0.8 * y / h, 0.95)
                im.putpixel((x, y), (round(r * 255), round(g * 255), round(b * 255)))
        d, u = ImageDraw.Draw(im), h // 8
        for box in ((2, 1, 3, 7), (2, 1, 6, 2), (2, 3, 5, 4)):
            d.rectangle([box[0] * u, box[1] * u, box[2] * u - 1, box[3] * u - 1], fill=(40, 40, 40))
        return im.convert(mode)

    def jpeg(im):
        o = io.BytesIO()
        im.save(o, "JPEG", quality=88)
        return o.getvalue()

    stream = lambda d, b: b"<<" + d + b"/Length %d>>\nstream\n" % len(b) + b + b"\nendstream"
    image = lambda im, space, more, b: stream(b"/Type/XObject/Subtype/Image/Width %d/Height %d/ColorSpace%s/BitsPerComponent 8%s" % (im.size + (space, more)), b)
    flat = lambda im, space, more=b"": image(im, space, b"/Filter/FlateDecode" + more, zlib.compress(im.tobytes(), 9))
    photo, plain, cmyk, gray = scene(160, 100), scene(64, 40), scene(80, 50, "CMYK"), scene(64, 40, "L")
    round_mask = Image.new("L", (64, 40), 0)
    ImageDraw.Draw(round_mask).ellipse([4, 4, 59, 35], fill=255)
    few = plain.quantize(32)
    palette = bytes(few.getpalette()[:96])
    stencil = scene(64, 40, "L").point(lambda v: 255 if v > 60 else 0).convert("1")
    form = lambda d, b: stream(b"/Type/XObject/Subtype/Form/BBox[0 0 80 50]" + d, b)
    extra = [
        image(photo, b"/DeviceRGB", b"/Filter/DCTDecode", jpeg(photo)),
        flat(plain, b"/DeviceRGB", b"/SMask 7 0 R"),
        flat(round_mask, b"/DeviceGray"),
        image(cmyk, b"/DeviceCMYK", b"/Filter/DCTDecode/Decode[1 0 1 0 1 0 1 0]", jpeg(cmyk)),
        flat(few, b"[/Indexed/DeviceRGB 31<" + palette.hex().encode() + b">]"),
        flat(gray, b"/DeviceGray"),
        flat(plain, b"/DeviceRGB", b"/Mask[35 45 35 45 35 45]"),
        stream(b"/Type/XObject/Subtype/Image/Width 64/Height 40/ImageMask true/BitsPerComponent 1", stencil.tobytes()),
        form(b"/Resources<</XObject<</In 5 0 R>>>>", b"0.9 g 0 0 80 50 re f q 70 0 0 40 5 5 cm /In Do Q"),
        # no resources of its own: it uses those of the page
        form(b"", b"q 80 0 0 50 0 0 cm /Ro Do Q"),
    ]
    use = b"<</XObject<</Ph 5 0 R/So 6 0 R/Cm 8 0 R/Ix 9 0 R/Gy 10 0 R/Ke 11 0 R/St 12 0 R/Fo 13 0 R/Bo 14 0 R/Ro 6 0 R/Ph2 5 0 R>>" + HELV[2:]
    small = plain.resize((16, 10))
    content = b"""0.93 0.96 1 rg 0 0 420 595 re f 0 g
BT /F1 11 Tf 20 570 Td (Photo, transparent, printing colours, few colours) Tj 0 -100 Td (Grey, one colour left out, painted with a colour, inside of a form) Tj
0 -100 Td (Turned, mirrored, standing on its side, written into the page) Tj 0 -110 Td (Cropped by a box, by a circle, by a turned box, in a borrowed form) Tj 0 -110 Td (Frames) Tj ET
q 80 0 0 50 20 510 cm /Ph Do Q
q 80 0 0 50 120 510 cm /So Do Q
q 80 0 0 50 220 510 cm /Cm Do Q
q 80 0 0 50 320 510 cm /Ix Do Q
q 80 0 0 50 20 410 cm /Gy Do Q
q 80 0 0 50 120 410 cm /Ke Do Q
q 0.1 0.4 0.7 rg 80 0 0 50 220 410 cm /St Do Q
q 1 0 0 1 320 410 cm /Fo Do Q
q 69.28 40 -25 43.3 45 290 cm /Ph2 Do Q
q -80 0 0 50 200 300 cm /Ph2 Do Q
q 0 80 -50 0 290 290 cm /Ph2 Do Q
q 80 0 0 50 320 300 cm
BI /W 16 /H 10 /CS /RGB /BPC 8 ID """ + small.tobytes() + b""" EI Q
q 40 205 40 30 re W n 80 0 0 50 20 190 cm /Ph2 Do Q
q 185 215 m 185 228.8 173.8 240 160 240 c 146.2 240 135 228.8 135 215 c 135 201.2 146.2 190 160 190 c 173.8 190 185 201.2 185 215 c W n 80 0 0 50 120 190 cm /Ph2 Do Q
q 260 185 m 300 215 l 260 245 l 220 215 l h W n 80 0 0 50 220 190 cm /Ph2 Do Q
q 1 0 0 1 320 190 cm /Bo Do Q
0.7 0.1 0.1 RG 4 w 24 84 72 42 re S
q 0.866 0.5 -0.5 0.866 150 80 cm 0 0.5 0 RG 3 w 1 0.95 0.7 rg 0 0 70 30 re B Q
0 0 0.6 RG 1.5 w [6 3] 0 d 230 90 m 300 90 l S [] 0 d
0.3 w 2 J 320 80 m 340 130 360 60 390 120 c S
"""
    raw_pdf("anh.pdf", content, use, extra, box=b"[0 0 420 595]")


def raw_pdf(name, content, resources, extra=(), page_extra=b"", box=b"[0 0 400 300]"):
    """Hand written file for operators that generators rarely emit."""
    objs = [
        b"<</Type/Catalog/Pages 2 0 R>>",
        b"<</Type/Pages/Kids[3 0 R]/Count 1>>",
        b"<</Type/Page/Parent 2 0 R/MediaBox" + box + b"/Resources" + resources + b"/Contents 4 0 R" + page_extra + b">>",
        b"<</Length %d>>\nstream\n" % len(content) + content + b"\nendstream",
    ] + list(extra)
    out = io.BytesIO()
    out.write(b"%PDF-1.4\n%\xe2\xe3\xcf\xd3\n")
    offs = []
    for i, o in enumerate(objs):
        offs.append(out.tell())
        out.write(b"%d 0 obj\n" % (i + 1) + o + b"\nendobj\n")
    x = out.tell()
    out.write(b"xref\n0 %d\n0000000000 65535 f \n" % (len(objs) + 1))
    for o in offs:
        out.write(b"%010d 00000 n \n" % o)
    out.write(b"trailer\n<</Size %d/Root 1 0 R>>\nstartxref\n%d\n%%%%EOF\n" % (len(objs) + 1, x))
    with open(os.path.join(OUT, name), "wb") as f:
        f.write(out.getvalue())


HELV = b"<</Font<</F1<</Type/Font/Subtype/Type1/BaseFont/Helvetica/Encoding/WinAnsiEncoding>>/F2<</Type/Font/Subtype/Type1/BaseFont/Times-Bold/Encoding/WinAnsiEncoding>>>>>>"


def operators():
    content = b"""q 0.5 0 0 0.5 0 0 cm
BT /F1 24 Tf 60 520 Td 26 TL (First line) Tj (Second line) ' 2 1 (Third line spaced) " 0 Tc 0 Tw T* [(Ta) 80 (ble) -3000 (Column B) -3000 (Column C)] TJ ET
Q
BT /F2 1 Tf 14 0 0 14 30 170 Tm (Scaled ) Tj 1 0 0 rg (by matrix) Tj 0 g ( tail) Tj ET
BT /F1 12 Tf 60 Tz 30 140 Td (Condensed text) Tj 100 Tz 5 Ts ( raised) Tj 0 Ts ( normal) Tj ET
BT /F1 12 Tf 1 0 0 1 30 110 Tm (H) Tj 8.67 0 Td (e) Tj 6.67 0 Td (l) Tj 2.67 0 Td (l) Tj 2.67 0 Td (o) Tj 10 0 Td (letters) Tj ET
BT 3 Tr /F1 12 Tf 30 80 Td (Invisible OCR layer) Tj 0 Tr ET
BT /F1 12 Tf 30 50 Td (Twice) Tj ET BT /F1 12 Tf 30.3 50 Td (Twice) Tj ET
/Span <</ActualText (Real text)>> BDC BT /F1 12 Tf 200 50 Td (Shown text) Tj ET EMC
BI /W 2 /H 2 /CS /G /BPC 8 ID \x00\xff\xff\x00 EI
q 200 80 60 14 re W n BT /F1 12 Tf 202 83 Td (Cell text) Tj ET Q
"""
    raw_pdf("toan-tu.pdf", content, HELV)


def annotations():
    ap = b"q 1 1 0.6 rg 0 0 180 30 re f Q BT /F1 14 Tf 0 0 0.8 rg 6 10 Td (Note in a text box) Tj ET"
    stamp = b"q 0.8 0 0 RG 3 w 2 2 116 36 re S Q BT /F1 18 Tf 0.8 0 0 rg 12 13 Td (APPROVED) Tj ET"
    form = lambda b, w, h, m=b"": b"<</Type/XObject/Subtype/Form/BBox[0 0 %d %d]%s/Resources%s/Length %d>>\nstream\n" % (w, h, m, HELV, len(b)) + b + b"\nendstream"
    extra = [
        b"<</Type/Annot/Subtype/FreeText/Rect[40 200 220 230]/F 4/Contents(Note in a text box)/DA(/F1 14 Tf 0 0 0.8 rg)/AP<</N 8 0 R>>/P 3 0 R>>",
        b"<</Type/Annot/Subtype/Stamp/Rect[150 90 270 190]/F 4/AP<</N 9 0 R>>/P 3 0 R>>",
        b"<</Type/Annot/Subtype/Highlight/Rect[40 250 160 266]/F 4/C[1 1 0]/QuadPoints[40 266 160 266 40 250 160 250]/P 3 0 R>>",
        form(ap, 180, 30),
        form(stamp, 120, 40, b"/Matrix[0.866 0.5 -0.5 0.866 0 0]"),
    ]
    content = b"BT /F1 12 Tf 42 254 Td (Text below a highlight) Tj 0 -44 Td (Hidden below the text box) Tj 0 -70 Td (Text below the rotated stamp goes here) Tj ET"
    raw_pdf("chu-thich.pdf", content, HELV, extra, b"/Annots[5 0 R 6 0 R 7 0 R]")


def page_rotation():
    c = new("xoay-trang.pdf", (400, 300))
    for r in (0, 90, 180, 270):
        c.setPageRotation(r)
        c.setFont("Sans", 16)
        c.drawString(60, 200, "Trang xoay %d độ" % r)
        c.saveState()
        c.translate(200, 60)
        c.rotate(30)
        c.drawString(0, 0, "Chữ chéo")
        c.restoreState()
        c.showPage()
    c.save()


def columns():
    """Words that stand close together in different columns or cells, and wide gaps inside of one line. bang-cot.txt holds
    the lines that have to be read."""
    c = new("bang-cot.pdf", (440, 640))
    seen = []
    width = lambda t, f, z: pdfmetrics.stringWidth(t, f, z)

    def words(x, y, text, font="Serif", size=10.0, gap=None, right=None):
        """Every word on its own, as TeX and many others do, justified up to the right edge or with a fixed gap."""
        w = text.split(" ")
        if right is not None:
            gap = (right - x - sum(width(t, font, size) for t in w)) / (len(w) - 1)
        c.setFont(font, size)
        for t in w:
            c.drawString(x, y, t)
            x += width(t, font, size) + gap
        seen.append(text)

    def column(x, y, text, right):
        line = []
        for t in text.split(" ") + [None]:
            if t is None:
                words(x, y, " ".join(line), gap=2.5)
            elif width(" ".join(line + [t]), "Serif", 10) > right - x:
                words(x, y, " ".join(line), right=right)
                line, y = [t], y - 13
            else:
                line.append(t)

    # two columns of text, one em apart like in LaTeX
    column(40, 600, "Bên mua đồng ý mua và bên bán đồng ý bán số hàng hoá ghi trong bảng dưới đây với giá đã gồm thuế, giao tại kho của bên mua trong "
           "vòng mười ngày kể từ ngày ký hợp đồng. Hai bên cùng kiểm đếm hàng trước khi ký biên bản nhận, ghi rõ số lượng còn thiếu và ngày giao bù.", 185)
    column(194.9, 600, "Tiền hàng trả làm hai lần, lần đầu một nửa ngay khi ký, phần còn lại trả trong bảy ngày sau khi nhận đủ hàng và hoá đơn. Trả chậm "
           "thì tính thêm lãi theo mức ngân hàng công bố tại ngày trả tiền. Hợp đồng lập thành hai bản, mỗi bên giữ một bản có giá trị như nhau.", 340)

    # a table with lines: the text fills its cells up to three points from the line
    size, y = 12, 450
    rows = [("1", "Máy in laser", "Cái", "3.250.000"), ("2", "Giấy in khổ lớn", "Thùng", "75.000"), ("3", "Mực in", "Hộp", "1.200.000")]
    edges = [40, 52.5, 142, 182, 243]
    for r in rows:
        for k, t in enumerate(r):
            seen.append(t)
            c.setFont("Sans", size)
            if k % 2:
                c.drawString(edges[k] + 3, y, t)
            else:
                c.drawRightString(edges[k + 1] - 3, y, t)
        y -= 18
    c.setLineWidth(0.5)
    for i in range(4):
        c.line(edges[0], 464 - i * 18, edges[-1], 464 - i * 18)
    for x in edges:
        c.line(x, 464, x, 410)

    # a table without lines
    y = 380
    for a, b in (("80.0", "149.12"), ("61.4", "114.43"), ("49.8", "92.846"), ("41.9", "78.102")):
        c.setFont("Sans", 12)
        c.drawRightString(80, y, a)
        c.drawString(88, y, b)
        seen += [a, b]
        y -= 16

    # items whose bullet or number belongs to the line
    for i, (a, b) in enumerate((("•", "Giao hàng đúng hẹn"), ("•", "Bảo hành một năm"), ("•", "Đổi trả trong tuần"), ("[1]", "Luật Thương mại"), ("[2]", "Bộ luật Dân sự"), ("[3]", "Luật Kế toán"))):
        c.setFont("Serif", 12)
        c.drawString(40, 300 - i * 16, a)
        c.drawString(63 if i > 2 else 52, 300 - i * 16, b)
        seen.append(a + " " + b)

    # a line set very tight, and one set very wide between others
    words(40, 190, "Dòng này xếp rất khít để vừa một hàng", gap=1.65)
    words(40, 170, "Những dòng ở trên và ở dưới bình thường nhưng riêng", right=280)
    words(40, 157, "dòng này giãn rất rộng ra cho vừa khít", right=248)
    words(40, 144, "rồi dòng cuối lại bình thường như chưa có gì xảy ra", right=280)

    # accents of their own, drawn back over the letter
    x = 40
    c.setFont("Serif", 14)
    for part, mark in (("Chữ vi", None), ("ê", "\u0301"), ("t b", None), ("ă", "\u0300"), ("ng d", None), ("â", "\u0301"), ("u r", None), ("ơ", "\u0300"), ("i", None)):
        c.drawString(x, 110, part)
        x += width(part, "Serif", 14)
        if mark:
            c.drawString(x - 2.5, 110, mark)
    seen.append("Chữ viết bằng dấu rời")
    c.save()
    with open(os.path.join(OUT, "bang-cot.txt"), "w", encoding="utf-8", newline="\n") as f:
        f.write("\n".join(seen) + "\n")


def scanned():
    """A scanned page with the recognised text below the picture, in a font that has the same box for every letter. Tesseract writes them so."""
    from fontTools.fontBuilder import FontBuilder
    from fontTools.pens.ttGlyphPen import TTGlyphPen
    from PIL import ImageFont

    # Two pixels for every point.
    im = Image.new("RGB", (840, 1190), (236, 224, 190))
    d, font, text = ImageDraw.Draw(im), ImageFont.truetype(LIB + "LiberationSerif-Regular.ttf", 32), [b"BT 3 Tr"]
    for i, t in enumerate(("Số hợp đồng: 2024/HĐ-15", "Bên A: Công ty Hoa Sen", "Bên B: Ông Trần Văn Bình", "Tổng số tiền: 45.000.000 đồng", "Ngày ký: 12/03/2024")):
        x, y = 80, 140 + 90 * i
        d.text((x, y), t, font=font, fill=(24, 34, 96), anchor="ls")
        wide = d.textlength(t, font=font) / 2 / (8 * len(t))
        text.append(b"/F1 16 Tf %.2f Tz 1 0 0 1 %d %d Tm <%s> Tj" % (100 * wide, x // 2, 595 - y // 2, t.encode("utf-16-be").hex().encode()))
    photo = io.BytesIO()
    im.save(photo, "JPEG", quality=80)

    pen = TTGlyphPen(None)
    for i, p in enumerate(((0, -200), (0, 800), (500, 800), (500, -200))):
        (pen.lineTo if i else pen.moveTo)(p)
    pen.closePath()
    f = FontBuilder(1000, isTTF=True)
    f.setupGlyphOrder([".notdef", "box"])
    f.setupCharacterMap({})
    f.setupGlyf({".notdef": TTGlyphPen(None).glyph(), "box": pen.glyph()})
    f.setupHorizontalMetrics({".notdef": (500, 0), "box": (500, 0)})
    f.setupHorizontalHeader(ascent=800, descent=-200)
    f.setupPost(keepGlyphNames=False)
    f.updateHead(created=0, modified=0)
    f.font.recalcTimestamp = False
    file = io.BytesIO()
    f.font.save(file)

    pack = lambda d, b, how=b"/Filter/FlateDecode": b"<<" + d + how + b"/Length %d>>\nstream\n" % len(b) + b + b"\nendstream"
    table = b"/CIDInit /ProcSet findresource begin 12 dict begin begincmap /CMapName /X def /CMapType 2 def\n1 begincodespacerange <0000> <FFFF> endcodespacerange\n"
    table += b"1 beginbfrange\n<0000> <FFFF> <0000>\nendbfrange\nendcmap end end"
    extra = [
        b"<</Type/Font/Subtype/Type0/BaseFont/GlyphLessFont/Encoding/Identity-H/DescendantFonts[6 0 R]/ToUnicode 9 0 R>>",
        b"<</Type/Font/Subtype/CIDFontType2/BaseFont/GlyphLessFont/CIDSystemInfo<</Registry(Adobe)/Ordering(Identity)/Supplement 0>>/CIDToGIDMap 8 0 R/DW 500/FontDescriptor 7 0 R>>",
        b"<</Type/FontDescriptor/FontName/GlyphLessFont/Flags 5/FontBBox[0 -200 500 800]/ItalicAngle 0/Ascent 800/Descent -200/CapHeight 800/StemV 80/FontFile2 10 0 R>>",
        pack(b"", zlib.compress(b"\0\1" * 65536, 9)),
        pack(b"", zlib.compress(table, 9)),
        pack(b"/Length1 %d" % len(file.getvalue()), zlib.compress(file.getvalue(), 9)),
        pack(b"/Type/XObject/Subtype/Image/Width 840/Height 1190/ColorSpace/DeviceRGB/BitsPerComponent 8", photo.getvalue(), b"/Filter/DCTDecode"),
    ]
    raw_pdf("trang-quet.pdf", b"\n".join(text) + b" ET\nq 420 0 0 595 0 0 cm /Im1 Do Q", b"<</Font<</F1 5 0 R>>/XObject<</Im1 11 0 R>>>>", extra, box=b"[0 0 420 595]")


def browser():
    """What browsers and the printer of Windows write: accents and digits whose meaning only a /Span tells, bold letters that are
    drawn as a Type 3 font standing on its head, fonts that are numbered instead of named, and a broken ToUnicode table."""
    from fontTools import subset
    from fontTools.pens.basePen import BasePen
    from fontTools.ttLib import TTFont as Font

    serif, sans = LIB + "LiberationSerif-Regular.ttf", LIB + "LiberationSans-Bold.ttf"
    pack = lambda d, b: b"<<" + d + b"/Filter/FlateDecode/Length %d>>\nstream\n" % len(z(b)) + z(b) + b"\nendstream"
    z = lambda b: zlib.compress(b, 9)
    extra, middle, marks = [], {}, "\u0300\u0301\u0302"

    def add(obj):
        extra.append(obj)
        return b"%d 0 R" % (len(extra) + 4)

    def composite(path, name, letters, unknown, names, wrong=None):
        """An embedded font with glyph numbers as codes. Returns glyph number and width of every character, and the middle of accents."""
        font = Font(path, recalcTimestamp=False)
        cmap, size, order = font.getBestCmap(), font["head"].unitsPerEm, font.getGlyphID
        gid = {ch: order(cmap[ord(ch)]) for ch in letters + unknown}
        width = {ch: font["hmtx"][cmap[ord(ch)]][0] * 1000 / size for ch in gid}
        middle.update((ch, (g.xMin + g.xMax) * 500 / size) for ch in gid if ch in marks for g in [font["glyf"][cmap[ord(ch)]]])
        o = subset.Options(retain_gids=True, hinting=False, layout_features=[], notdef_outline=True, name_IDs=[1, 2, 3, 4, 5, 6] if names else [])
        o.drop_tables += ["FFTM"] + ([] if names else ["OS/2", "post"])
        cut = subset.Subsetter(o)
        cut.populate(gids=list(gid.values()))
        cut.subset(font)
        del font["cmap"]
        data = io.BytesIO()
        font.save(data)
        text = dict((ch, ch.encode("utf-16-be").hex()) for ch in letters)
        text.update(wrong or {})
        table = b"/CIDInit /ProcSet findresource begin 12 dict begin begincmap /CMapName /X def /CMapType 2 def\n1 begincodespacerange <0000> <FFFF> endcodespacerange\n"
        table += b"%d beginbfchar\n" % len(text) + b"".join(b"<%04X> <%s>\n" % (gid[ch], text[ch].encode()) for ch in text) + b"endbfchar\nendcmap end end"
        file = add(pack(b"/Length1 %d" % len(data.getvalue()), data.getvalue()))
        about = add(b"<</Type/FontDescriptor/FontName/%s/Flags 4/FontBBox[-200 -300 1200 1000]/ItalicAngle 0/Ascent 891/Descent -216/CapHeight 660/StemV 80/FontFile2 %s>>" % (name, file))
        widths = b" ".join(b"%d[%.4g]" % (gid[ch], width[ch]) for ch in sorted(gid, key=gid.get))
        kid = add(b"<</Type/Font/Subtype/CIDFontType2/BaseFont/%s/CIDSystemInfo<</Registry(Adobe)/Ordering(Identity)/Supplement 0>>/CIDToGIDMap/Identity/DW 0/W[%s]/FontDescriptor %s>>" % (name, widths, about))
        return add(b"<</Type/Font/Subtype/Type0/BaseFont/%s/Encoding/Identity-H/DescendantFonts[%s]/ToUnicode %s>>" % (name, kid, add(pack(b"", table)))), gid, width

    class Down(BasePen):
        """Outlines as a content stream with the y axis pointing down."""
        def __init__(self, glyphs):
            BasePen.__init__(self, glyphs)
            self.out = []
        def put(self, op, *pts): self.out.append(" ".join("%d %d" % (x, -y) for x, y in pts) + " " + op)
        def _moveTo(self, p): self.put("m", p)
        def _lineTo(self, p): self.put("l", p)
        def _curveToOne(self, a, b, c): self.put("c", a, b, c)
        def _closePath(self): self.out.append("h")

    def bold(path, name, letters):
        """The same typeface made bold with a thick outline, for which there is no font file to embed."""
        font = Font(path)
        cmap, glyphs, size = font.getBestCmap(), font.getGlyphSet(), font["head"].unitsPerEm
        procs, code, width = b"", {}, {}
        for i, ch in enumerate(letters):
            pen, g = Down(glyphs), glyphs[cmap[ord(ch)]]
            g.draw(pen)
            code[ch], width[ch] = i + 1, g.width * 1000 / size
            body = "%d 0 0 500 %d -1900 d1 1 j 70 w %s B" % (g.width, g.width, " ".join(pen.out))
            procs += b"/g%d %s" % (i + 1, add(pack(b"", body.encode())))
        table = b"begincmap 1 begincodespacerange <00> <FF> endcodespacerange\n%d beginbfchar\n" % len(code)
        table += b"".join(b"<%02X> <%s>\n" % (code[ch], ch.encode("utf-16-be").hex().encode()) for ch in code) + b"endbfchar endcmap"
        about = add(b"<</Type/FontDescriptor/FontName/%s/Flags 4/ItalicAngle 0/FontWeight 400>>" % name)
        return add(b"<</Type/Font/Subtype/Type3/FontMatrix[%.10f 0 0 -%.10f 0 0]/FontBBox[0 500 2048 -1900]/FirstChar 1/LastChar %d/Widths[%s]/Encoding<</Type/Encoding/Differences[1%s]>>/CharProcs<<%s>>/FontDescriptor %s/ToUnicode %s>>" % (
            1 / size, 1 / size, len(code), b" ".join(b"%d" % (width[ch] * size / 1000) for ch in letters), b"".join(b"/g%d" % code[ch] for ch in letters), procs, about, add(pack(b"", table)))), code, width

    seen, out = [], [".75 0 0 -.75 0 300 cm"]

    def show(font, code, width, size, x, y, parts):
        """Every glyph on its own. A part is text, or text with the characters whose glyphs really draw it."""
        out.append("BT /%s %g Tf 1 0 0 -1 %g %g Tm" % (font, size, x, y))
        at = pen = before = 0
        for said, drawn in parts:
            out.extend(["/Span<</ActualText <FEFF%s> >> BDC" % said.encode("utf-16-be").hex()] if said else [])
            for ch in drawn:
                # An accent goes over the middle of the letter before it.
                x = pen - before / 2 - middle[ch] * size / 1000 if ch in marks else pen
                out.append("%.6g 0 Td <%0*X> Tj" % (x - at, 2 if font == "F2" else 4, code[ch]))
                at = x
                if ch not in marks:
                    before = width[ch] * size / 1000
                    pen += before
            out.extend(["EMC"] if said else [])
        out.append("ET")

    f1 = composite(serif, b"AAAAAA+LiberationSerif", "Hợp đồng số 15 viết bằng chữ có dấu rời Tệp cấu hình đã lưu Mã Việt-Nam Chữ ôêăo", marks + "fi2067.\u00A0", False)
    accented = [("", "Hợp đ"), ("ồ", "ô\u0300"), ("", "ng s"), ("ố", "o\u0302\u0301"), ("", " 15 vi"), ("ế", "ê\u0301"), ("", "t b"), ("ằ", "ă\u0300"), ("", "ng chữ có dấu rời")]
    show("F1", f1[1], f1[2], 20, 40, 50, accented)
    show("F1", f1[1], f1[2], 20, 40, 90, [("", "Tệp cấu hình "), ("fi", "fi"), ("", " đã lưu")])
    show("F1", f1[1], f1[2], 20, 40, 130, [("", "Mã số "), ("2", "2"), ("0", "0"), ("2", "2"), ("6", "6")])
    show("F1", f1[1], f1[2], 20, 300, 90, [("7", "7"), (".", "."), (" ", "\u00A0"), ("", "Việt")])
    # Where the font does tell, what is on the page counts and not what a program says instead of it.
    show("F1", f1[1], f1[2], 20, 280, 130, [("", "Việt"), ("\u00AD", "-"), ("", "Nam")])
    f2 = bold(serif, b"BAAAAA+LiberationSerif", "phần này in đậm")
    show("F1", f1[1], f1[2], 20, 40, 170, [("", "Chữ có dấu, ".replace(",", ""))])
    x = 40 + sum(f1[2][ch] for ch in "Chữ có dấu ") * 0.02
    show("F2", f2[1], f2[2], 20, x, 170, [("", "phần này in đậm")])
    f3 = composite(sans, b"CIDFont+F1", "In từ máy in của Windows", "", True)
    show("F3", f3[1], f3[2], 20, 40, 210, [("", "In từ máy in của Windows")])
    broken = {"A": "D8350041", "B": "FFFF", "C": "0043FFFE", "D": "FDD0", "E": "FDD00301", "G": "D835"}
    f4 = composite(serif, b"CAAAAA+LiberationSerif", "Mã hỏng: ABCDEGH\u0301", "", False, broken)
    show("F4", f4[1], f4[2], 20, 40, 250, [("", "Mã hỏng: ABCDE\u0301GH")])
    seen += ["Hợp đồng số 15 viết bằng chữ có dấu rời", "Tệp cấu hình fi đã lưu", "Mã số 2026", "7. Việt", "Việt-Nam", "Chữ có dấu phần này in đậm", "In từ máy in của Windows", "Mã hỏng: ?????\u0301?H"]
    used = b"<</Font<<" + b"".join(b"/F%d %s" % (i + 1, f[0]) for i, f in enumerate((f1, f2, f3, f4))) + b">>>>"
    raw_pdf("trinh-duyet.pdf", "\n".join(out).encode(), used, extra)
    with open(os.path.join(OUT, "trinh-duyet.txt"), "w", encoding="utf-8", newline="\n") as f:
        f.write("\n".join(seen) + "\n")


def qpdf(*args):
    r = subprocess.run(["qpdf"] + list(args))
    if r.returncode not in (0, 3):
        sys.exit("qpdf failed")


def variants():
    src = os.path.join(OUT, "duoi-overlay.pdf")
    p = lambda n: os.path.join(OUT, n)
    fixed = ["--deterministic-id"]
    qpdf(*fixed, "--object-streams=generate", src, p("nen-objstm.pdf"))
    qpdf("--static-id", "--static-aes-iv", "--allow-weak-crypto", "--encrypt", "", "chu", "128", "--use-aes=n", "--", src, p("mahoa-rc4.pdf"))
    qpdf("--static-id", "--static-aes-iv", "--allow-weak-crypto", "--object-streams=generate", "--encrypt", "", "chu", "128", "--use-aes=y", "--", src, p("mahoa-aes128.pdf"))
    qpdf("--static-id", "--static-aes-iv", "--encrypt", "mo", "chu", "256", "--", src, p("mahoa-aes256.pdf"))
    qpdf("--static-id", "--static-aes-iv", "--encrypt", "", "chu", "256", "--modify=none", "--", src, p("cam-sua.pdf"))
    data = open(src, "rb").read()
    cut = data.rindex(b"xref\n0 ")
    with open(p("hong-xref.pdf"), "wb") as f:
        f.write(b"rac o dau file\n" + data[:cut] + b"xref\n0 3\nhong het roi\n")


if __name__ == "__main__":
    rotated()
    overlays()
    watermark()
    operators()
    annotations()
    page_rotation()
    columns()
    browser()
    pictures()
    scanned()
    variants()
    for n in sorted(os.listdir(OUT)):
        print("%8d %s" % (os.path.getsize(os.path.join(OUT, n)), n))
