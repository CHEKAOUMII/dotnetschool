from pathlib import Path

import arabic_reshaper
from bidi.algorithm import get_display
from reportlab.lib import colors
from reportlab.lib.pagesizes import A4
from reportlab.pdfbase import pdfmetrics
from reportlab.pdfbase.ttfonts import TTFont
from reportlab.pdfgen import canvas


ROOT = Path(__file__).resolve().parents[2]
OUT = ROOT / 'output/pdf/teacher-personal-form-concept.pdf'
OUT.parent.mkdir(parents=True, exist_ok=True)
FONT_ROOT = ROOT / 'dotnet/src/Pencil2.UI/Fonts'
for name, filename in [('Body', 'IBMPlexSansArabic-Regular.ttf'), ('Bold', 'IBMPlexSansArabic-SemiBold.ttf')]:
    pdfmetrics.registerFont(TTFont(name, str(FONT_ROOT / filename)))

W, H = A4
M = 30
CW = W - M * 2
INK = colors.HexColor('#30323A')
MUTED = colors.HexColor('#656872')
RULE = colors.HexColor('#C1BDB5')
SOFT = colors.HexColor('#F3F1EC')
c = canvas.Canvas(str(OUT), pagesize=A4)
c.setTitle('الورقة الشخصية للأستاذ')
c.setAuthor('Pencil2')
y = 0


def ar(text):
    return get_display(arabic_reshaper.reshape(str(text)))


def text(value, x, top, size=9, bold=False, align='right', muted=False):
    c.setFont('Bold' if bold else 'Body', size)
    c.setFillColor(MUTED if muted else INK)
    func = {'right': c.drawRightString, 'left': c.drawString, 'center': c.drawCentredString}[align]
    func(x, H - top, ar(value))


def line(x1, top1, x2, top2, width=.45):
    c.setStrokeColor(RULE)
    c.setLineWidth(width)
    c.line(x1, H - top1, x2, H - top2)


def header(page):
    global y
    if page == 1:
        text('المملكة المغربية', W-M, 34, 9, True)
        text('وزارة التربية الوطنية', W-M, 50, 8.5)
        text('الأكاديمية: ................................................', M, 34, 8.5, align='left')
        text('المديرية: .....................................................', M, 50, 8.5, align='left')
        text('الورقة الشخصية للأستاذ', W/2, 68, 17, True, 'center')
        y = 80
        fields(['المؤسسة', 'رمز المؤسسة', 'السنة الدراسية'], [2, 1, 1], height=34)
        fields(['البلدة', 'الاسم الكامل', 'رقم التأجير'], [1, 2, 1], height=34)
    else:
        text('الورقة الشخصية للأستاذ', W-M, 35, 13, True)
        text('التكليف والخدمات واستعمال الزمن', W-M, 53, 9, muted=True)
        text('السنة الدراسية: ........ / ........', M, 35, 8.5, align='left')
        y = 60
        fields(['الاسم الكامل', 'رقم التأجير', 'المؤسسة'], [2, 1, 2], height=32)


def section(title):
    global y
    y += 4
    c.setFillColor(SOFT)
    c.rect(M, H-y-22, CW, 22, stroke=0, fill=1)
    text(title, W-M-8, y+15, 10.5, True)
    y += 25


def fields(labels, weights=None, height=35):
    global y
    weights = weights or [1] * len(labels)
    edge = W-M
    for label, weight in zip(labels, weights):
        width = CW * weight / sum(weights)
        text(label, edge-6, y+10, 8, muted=True)
        line(edge-width+6, y+height-5, edge-6, y+height-5)
        edge -= width
    y += height


def table(headers, weights, row_count, row_height=20, header_height=26, preset_rows=None):
    global y
    widths = [CW*w/sum(weights) for w in weights]
    total_h = header_height + row_count*row_height
    c.setFillColor(SOFT)
    c.rect(M, H-y-header_height, CW, header_height, fill=1, stroke=0)
    edge = W-M
    for header, width in zip(headers, widths):
        line(edge, y, edge, y+total_h)
        text(header, edge-width/2, y+header_height/2+3, 8.4, True, 'center')
        edge -= width
    line(M, y, M, y+total_h)
    line(M, y, W-M, y)
    line(M, y+header_height, W-M, y+header_height)
    for r in range(row_count):
        bottom = y+header_height+(r+1)*row_height
        line(M, bottom, W-M, bottom)
        if preset_rows and r < len(preset_rows):
            edge = W-M
            for value, width in zip(preset_rows[r], widths):
                text(value, edge-width/2, bottom-row_height/2+3, 8.4, align='center')
                edge -= width
    y += total_h


def footer(page):
    assert y <= H-57, f'Content overflow on page {page}: {y}'
    line(M, H-40, W-M, H-40)
    text('الورقة الشخصية للأستاذ', W-M, H-25, 7.5, muted=True)
    text(f'{page} / 2', M, H-25, 8, align='left', muted=True)


header(1)
section('البيانات الشخصية')
fields(['رقم البطاقة الوطنية', 'تاريخ الازدياد', 'مكان الازدياد'], [1, 1, 1])
fields(['الاسم بالفرنسية بأحرف كبيرة', 'مغربي الجنسية: نعم / لا', 'الجنس: ذكر / أنثى'], [2, 1, 1])
section('الوضعية المهنية والإدارية')
fields(['تاريخ التوظيف', 'الإطار الحالي', 'السلم', 'الرتبة'], [1, 2, 1, 1])
fields(['المهمة الحالية', 'تاريخ التعيين بالمؤسسة', 'المادة المدرسة', 'سلك التدريس'])
section('الشهادات والتكوين')
table(['النوع', 'الشهادة', 'التخصص', 'جهة الحصول عليها', 'السنة'], [1.8, 2, 1.8, 2, .8], 2, 24,
      preset_rows=[['آخر شهادة مدرسية أو جامعية', '', '', '', ''], ['آخر شهادة مهنية', '', '', '', '']])
y += 7
text('شهادات مدرسية أو جامعية أخرى', W-M, y+9, 8.5, True)
y += 16
table(['الشهادة', 'التخصص', 'المؤسسة أو الكلية المانحة', 'السنة'], [2, 2, 3, 1], 3, 20, 23)
section('التقييم والوضعية العائلية')
fields(['آخر نقطة تفتيش', 'سنة الحصول عليها', 'آخر نقطة إدارية'])
fields(['الوضعية العائلية', 'عدد الأطفال', 'الزوج(ة) موظف(ة) بالوزارة: نعم / لا'], [1, 1, 2])
fields(['رقم تأجير الزوج(ة) إذا كان موظفًا(ة) بالوزارة'], height=32)
section('معلومات التواصل')
fields(['العنوان الشخصي'], height=32)
fields(['رقم الهاتف', 'البريد الإلكتروني'], [1, 2], height=32)
footer(1)
c.showPage()

header(2)
section('لائحة الخدمات')
table(['المهمة', 'المؤسسة والبلدة', 'المديرية', 'من', 'إلى'], [1.5, 3, 1.7, 1, 1], 5, 18, 24)
section('مجمل جدول الحصص')
table(['القسم', 'المادة', 'عدد الساعات الأسبوعية', 'عدد التلاميذ'], [2, 2, 2, 1.3], 4, 18, 25)
fields(['مجموع الساعات الأسبوعية', 'عدد الساعات المنجزة', 'عدد الساعات الإضافية'], height=33)
section('البنية التربوية للمؤسسة حسب سنة الوثيقة')
table(['السلك', 'المستوى', 'النوع أو المسار', 'عدد الأقسام'], [2, 2, 2, 1.2], 3, 18, 24)
section('جدول الحصص')
table(['اليوم', 'ص 1', 'ص 2', 'ص 3', 'ص 4', 'م 1', 'م 2', 'م 3', 'م 4'],
      [1.6, 1, 1, 1, 1, 1, 1, 1, 1], 6, 19, 23,
      preset_rows=[[day]+['']*8 for day in ['الإثنين', 'الثلاثاء', 'الأربعاء', 'الخميس', 'الجمعة', 'السبت']])
y += 7
text('ص: الفترة الصباحية   |   م: الفترة المسائية', W-M, y+8, 7.5, muted=True)
y += 15
section('التوقيعات')
table(['الموظف(ة)', 'رئيس(ة) المؤسسة أو الخاتم', 'المفتش(ة) أو الخاتم'], [1, 1, 1], 1, 41, 23,
      preset_rows=[['الإمضاء: ................  التاريخ: ............']*3])
footer(2)
c.save()
print(OUT)
