#!/usr/bin/env python3
"""Creates the small PDFs in tests/samples. Needs reportlab, pikepdf-free qpdf CLI and the Liberation/DejaVu fonts.
The results are committed, so this only has to run again when a sample changes."""
import io
import os
import subprocess
import sys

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
    variants()
    for n in sorted(os.listdir(OUT)):
        print("%8d %s" % (os.path.getsize(os.path.join(OUT, n)), n))
