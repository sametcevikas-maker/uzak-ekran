import markdown
import re
from fpdf import FPDF
import os

# Read markdown
with open('KULLANIM_KILAVUZU.md', 'r', encoding='utf-8') as f:
    md_text = f.read()

class PDF(FPDF):
    def header(self):
        if self.page_no() > 1:
            self.set_font('Arial', 'I', 8)
            self.set_text_color(128)
            self.cell(0, 5, 'UzakEkran Agent - Kullanim Kilavuzu', 0, 1, 'C')
            self.line(10, 12, 200, 12)
            self.ln(3)

    def footer(self):
        self.set_y(-15)
        self.set_font('Arial', 'I', 8)
        self.set_text_color(128)
        self.cell(0, 10, f'Sayfa {self.page_no()}/{{nb}}', 0, 0, 'C')

    def chapter_title(self, title, level=1):
        if level == 1:
            self.set_font('Arial', 'B', 16)
            self.set_text_color(0, 70, 130)
        elif level == 2:
            self.set_font('Arial', 'B', 13)
            self.set_text_color(0, 90, 160)
        else:
            self.set_font('Arial', 'B', 11)
            self.set_text_color(60, 60, 60)
        self.cell(0, 10, title, 0, 1, 'L')
        self.ln(2)

    def body_text(self, text):
        self.set_font('Arial', '', 10)
        self.set_text_color(30, 30, 30)
        self.multi_cell(0, 5.5, text)
        self.ln(2)

    def code_block(self, code):
        self.set_font('Arial', '', 8.5)
        self.set_fill_color(245, 245, 245)
        self.set_text_color(30, 30, 30)
        lines = code.split('\n')
        for line in lines:
            self.cell(0, 4.5, '    ' + line, 0, 1, 'L', fill=True)
        self.ln(3)

    def bullet_point(self, text):
        self.set_font('Arial', '', 10)
        self.set_text_color(30, 30, 30)
        x = self.get_x()
        self.cell(5, 5.5, chr(8226), 0, 0)
        self.multi_cell(0, 5.5, text)
        self.ln(1)

def parse_markdown(md):
    lines = md.split('\n')
    sections = []
    in_code = False
    code_lines = []
    in_table = False
    table_rows = []

    for line in lines:
        if line.startswith('### '):
            if in_code:
                sections.append(('code', '\n'.join(code_lines)))
                code_lines = []
                in_code = False
            sections.append(('h3', line[4:].strip()))
        elif line.startswith('## '):
            if in_code:
                sections.append(('code', '\n'.join(code_lines)))
                code_lines = []
                in_code = False
            sections.append(('h2', line[3:].strip()))
        elif line.startswith('# '):
            if in_code:
                sections.append(('code', '\n'.join(code_lines)))
                code_lines = []
                in_code = False
            sections.append(('h1', line[2:].strip()))
        elif line.startswith('```'):
            if not in_code:
                in_code = True
                code_lines = []
            else:
                sections.append(('code', '\n'.join(code_lines)))
                code_lines = []
                in_code = False
        elif in_code:
            code_lines.append(line)
        elif line.startswith('|') and line.endswith('|'):
            if not in_table:
                in_table = True
                table_rows = []
            table_rows.append(line)
        elif in_table:
            sections.append(('table', table_rows))
            table_rows = []
            in_table = False
            if line.startswith('# '):
                sections.append(('h1', line[2:].strip()))
            elif line.startswith('## '):
                sections.append(('h2', line[3:].strip()))
            elif line.startswith('### '):
                sections.append(('h3', line[4:].strip()))
            elif line.startswith('- ') or line.startswith('* '):
                sections.append(('bullet', line[2:].strip()))
            elif line.strip() == '':
                pass
            else:
                sections.append(('text', line))
        elif line.startswith('- ') or line.startswith('* '):
            if in_code:
                code_lines.append(line)
            else:
                sections.append(('bullet', line[2:].strip()))
        elif line.strip() == '':
            if in_code:
                code_lines.append(line)
        else:
            if in_code:
                code_lines.append(line)
            else:
                sections.append(('text', line))

    if in_code:
        sections.append(('code', '\n'.join(code_lines)))
    if in_table:
        sections.append(('table', table_rows))

    return sections

# Parse markdown
with open('KULLANIM_KILAVUZU.md', 'r', encoding='utf-8') as f:
    md_text = f.read()

md_sections = parse_markdown(md_text)

# Create PDF
pdf = PDF()
pdf.alias_nb_pages()

# Add Arial fonts - check multiple locations
font_paths = [
    'C:/Windows/Fonts/ArialSans.ttf',
    'C:/Windows/Fonts/ArialSans-Bold.ttf',
    'C:/Windows/Fonts/ArialSans-Oblique.ttf',
    'C:/Windows/Fonts/ArialSans-BoldOblique.ttf',
    '/usr/share/fonts/truetype/dejavu/ArialSans.ttf',
    '/usr/share/fonts/truetype/dejavu/ArialSans-Bold.ttf',
]

font_found = False
for path in font_paths:
    if os.path.exists(path.replace('ArialSans.ttf', 'ArialSans.ttf')):
        pass  # just checking

# Use Arial (built-in Unicode support in fpdf2)
pdf.add_font('Arial', '', 'C:/Windows/Fonts/arial.ttf', uni=True)
pdf.add_font('Arial', 'B', 'C:/Windows/Fonts/arialbd.ttf', uni=True)
pdf.add_font('Arial', 'I', 'C:/Windows/Fonts/ariali.ttf', uni=True)
pdf.add_font('Arial', 'BI', 'C:/Windows/Fonts/arialbi.ttf', uni=True)

pdf.set_auto_page_break(auto=True, margin=20)
pdf.add_page()

# Process sections
first_title = True
for sec_type, content in parse_markdown(md_text):
    if sec_type == 'h1':
        if first_title:
            pdf.set_font('Arial', 'B', 24)
            pdf.set_text_color(0, 70, 130)
            pdf.cell(0, 20, content, 0, 1, 'C')
            pdf.ln(5)
            pdf.set_font('Arial', '', 12)
            pdf.set_text_color(80, 80, 80)
            pdf.cell(0, 8, 'Self-contained Windows Remote Desktop Agent', 0, 1, 'C')
            pdf.ln(10)
            first_title = False
        else:
            pdf.chapter_title(content, 1)
    elif sec_type == 'h2':
        pdf.chapter_title(content, 2)
    elif sec_type == 'h3':
        pdf.chapter_title(content, 3)
    elif sec_type == 'text':
        if content.strip():
            pdf.body_text(content.strip())
    elif sec_type == 'bullet':
        pdf.bullet_point(content.strip())
    elif sec_type == 'code':
        pdf.code_block(content)
    elif sec_type == 'table':
        for row in content:
            pdf.set_font('Arial', 'B', 9)
            pdf.set_fill_color(0, 70, 130)
            pdf.set_text_color(255, 255, 255)
            cells = [c.strip() for c in row.split('|')[1:-1]]
            col_w = 180 / len(cells) if cells else 60
            for c in cells:
                pdf.cell(180/len([c for c in row.split('|')[1:-1]]), 7, c, 1, 0, 'C', fill=True)
            pdf.ln()

pdf.output('KULLANIM_KILAVUZU.pdf')
print('PDF created successfully!')