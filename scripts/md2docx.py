#!/usr/bin/env python3
"""把 docs/*.md 转成发布用 .docx（标题/表格/列表/代码块/图片）。"""
import os
import re
import sys

from docx import Document
from docx.shared import Cm, Pt
from docx.oxml import OxmlElement
from docx.oxml.ns import qn

FONT = "Microsoft YaHei"
CODE_FONT = "Consolas"
BT = chr(96)
FENCE_BT = BT * 3
FENCE_TILDE = "~" * 3
FENCE_RE = re.compile(r"^(```|~~~)")
INLINE = re.compile("(" + BT + "[^" + BT + "]+" + BT + r"|\*\*[^*]+\*\*)")
LINK = re.compile(r"\[([^\]]+)\]\([^)]+\)")


def set_run_font(run, name, size=None):
    run.font.name = name
    rpr = run._element.get_or_add_rPr()
    rfonts = rpr.find(qn("w:rFonts"))
    if rfonts is None:
        rfonts = OxmlElement("w:rFonts")
        rpr.append(rfonts)
    rfonts.set(qn("w:eastAsia"), name)
    if size:
        run.font.size = Pt(size)


def shade(paragraph, color="F2F3F5"):
    ppr = paragraph._p.get_or_add_pPr()
    shd = OxmlElement("w:shd")
    shd.set(qn("w:val"), "clear")
    shd.set(qn("w:color"), "auto")
    shd.set(qn("w:fill"), color)
    ppr.append(shd)


def add_inline(paragraph, text):
    text = LINK.sub(r"\1", text)
    for part in INLINE.split(text):
        if not part:
            continue
        if len(part) > 1 and part.startswith(BT) and part.endswith(BT):
            run = paragraph.add_run(part[1:-1])
            set_run_font(run, CODE_FONT, 9)
        elif len(part) > 3 and part.startswith("**") and part.endswith("**"):
            run = paragraph.add_run(part[2:-2])
            run.bold = True
        else:
            paragraph.add_run(part)


def setup_styles(doc):
    normal = doc.styles["Normal"]
    normal.font.name = FONT
    normal.font.size = Pt(10.5)
    normal.element.rPr.rFonts.set(qn("w:eastAsia"), FONT)
    for level in range(1, 5):
        style = doc.styles[f"Heading {level}"]
        style.font.name = FONT
        rpr = style.element.get_or_add_rPr()
        rfonts = rpr.find(qn("w:rFonts"))
        if rfonts is None:
            rfonts = OxmlElement("w:rFonts")
            rpr.append(rfonts)
        rfonts.set(qn("w:eastAsia"), FONT)
    for section in doc.sections:
        section.top_margin = Cm(2.0)
        section.bottom_margin = Cm(2.0)
        section.left_margin = Cm(2.2)
        section.right_margin = Cm(2.2)


def add_table(doc, rows):
    width = max(len(row) for row in rows)
    table = doc.add_table(rows=len(rows), cols=width)
    table.style = "Table Grid"
    for ri, row in enumerate(rows):
        for ci in range(width):
            cell = table.cell(ri, ci)
            cell.text = ""
            add_inline(cell.paragraphs[0], row[ci] if ci < len(row) else "")
            if ri == 0:
                for run in cell.paragraphs[0].runs:
                    run.bold = True


def convert(src, dst):
    base = os.path.dirname(os.path.abspath(src))
    with open(src, encoding="utf-8") as f:
        lines = f.read().splitlines()
    doc = Document()
    setup_styles(doc)

    i = 0
    while i < len(lines):
        line = lines[i]

        fence_match = FENCE_RE.match(line)
        if fence_match:
            fence = fence_match.group(1)
            i += 1
            block = []
            while i < len(lines) and not lines[i].startswith(fence):
                block.append(lines[i])
                i += 1
            if i < len(lines):
                i += 1
            paragraph = doc.add_paragraph()
            shade(paragraph)
            run = paragraph.add_run("\n".join(block))
            set_run_font(run, CODE_FONT, 9)
            continue

        image = re.match(r"^\s*!\[[^\]]*\]\(([^)]+)\)\s*$", line)
        if image:
            path = os.path.join(base, image.group(1))
            if os.path.exists(path):
                doc.add_picture(path, width=Cm(15))
            i += 1
            continue

        if line.startswith("|"):
            rows = []
            while i < len(lines) and lines[i].startswith("|"):
                cells = [c.strip() for c in lines[i].strip().strip("|").split("|")]
                if not all(re.fullmatch(r":?-{2,}:?", c) for c in cells):
                    rows.append(cells)
                i += 1
            if rows:
                add_table(doc, rows)
            continue

        heading = re.match(r"^(#{1,6})\s+(.*)$", line)
        if heading:
            level = min(len(heading.group(1)), 4)
            add_inline(doc.add_heading(level=level), heading.group(2))
            i += 1
            continue

        bullet = re.match(r"^\s*[-*]\s+(.*)$", line)
        if bullet:
            add_inline(doc.add_paragraph(style="List Bullet"), bullet.group(1))
            i += 1
            continue

        numbered = re.match(r"^\s*\d+\.\s+(.*)$", line)
        if numbered:
            add_inline(doc.add_paragraph(style="List Number"), numbered.group(1))
            i += 1
            continue

        if re.match(r"^-{3,}$", line.strip()):
            i += 1
            continue

        if line.startswith(">"):
            add_inline(doc.add_paragraph(), line.lstrip("> ").strip())
            i += 1
            continue

        if not line.strip():
            i += 1
            continue

        buffer = [line]
        i += 1
        while i < len(lines) and lines[i].strip() and not re.match(
            r"^(#{1,6}\s|[-*]\s|\d+\.\s|\||```|~~~|>|!\[)", lines[i]
        ):
            buffer.append(lines[i])
            i += 1
        add_inline(doc.add_paragraph(), " ".join(buffer))

    doc.save(dst)


if __name__ == "__main__":
    if len(sys.argv) != 3:
        print("usage: md2docx.py <input.md> <output.docx>")
        raise SystemExit(2)
    convert(sys.argv[1], sys.argv[2])
    print("ok:", sys.argv[2])
