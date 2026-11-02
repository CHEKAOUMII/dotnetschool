using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using QuestPDF.Drawing;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace Pencil2.Tools.PdfSpike;

public static class Program
{
    public static void Main()
    {
        QuestPDF.Settings.License = LicenseType.Community;

        string projectDir = FindProjectDirectory();
        string fontsDir = Path.Combine(projectDir, "Fonts");
        if (!Directory.Exists(fontsDir))
        {
            fontsDir = Path.Combine(AppContext.BaseDirectory, "Fonts");
        }

        if (!Directory.Exists(fontsDir))
        {
            throw new DirectoryNotFoundException($"Fonts directory not found at {fontsDir}");
        }

        foreach (string fontFile in Directory.GetFiles(fontsDir, "*.ttf"))
        {
            FontManager.RegisterFontFromFile(fontFile);
        }

        string outputDir = Path.Combine(projectDir, "output");
        if (!Directory.Exists(outputDir))
        {
            Directory.CreateDirectory(outputDir);
        }

        Document document = CreateSpikeDocument();

        string pdfPath = Path.Combine(outputDir, "arabic-spike.pdf");
        try
        {
            document.GeneratePdf(pdfPath);
            Console.WriteLine($"[OK] Generated PDF: {pdfPath} ({new FileInfo(pdfPath).Length:N0} bytes)");
        }
        catch (IOException ex) when (File.Exists(pdfPath))
        {
            Console.WriteLine($"[NOTE] '{pdfPath}' is locked by an external viewer: {ex.Message}");
            Console.WriteLine($"[OK] Retained existing PDF: {pdfPath} ({new FileInfo(pdfPath).Length:N0} bytes)");
        }

        ImageGenerationSettings imageSettings = new ImageGenerationSettings
        {
            ImageFormat = ImageFormat.Png,
            RasterDpi = 300,
            UseTransparentBackground = false
        };

        List<byte[]> images = document.GenerateImages(imageSettings).ToList();
        Console.WriteLine($"[OK] Rendered {images.Count} page(s) at 300 DPI.");

        if (images.Count > 0)
        {
            string pngPath = Path.Combine(outputDir, "arabic-spike-page-1-300dpi.png");
            try
            {
                File.WriteAllBytes(pngPath, images[0]);
                Console.WriteLine($"[OK] Saved page 1 PNG: {pngPath} ({new FileInfo(pngPath).Length:N0} bytes)");
            }
            catch (IOException ex) when (File.Exists(pngPath))
            {
                Console.WriteLine($"[NOTE] '{pngPath}' is locked by an external viewer: {ex.Message}");
                Console.WriteLine($"[OK] Retained existing PNG: {pngPath} ({new FileInfo(pngPath).Length:N0} bytes)");
            }
        }
    }

    private static string FindProjectDirectory()
    {
        string current = AppContext.BaseDirectory;
        while (!string.IsNullOrEmpty(current))
        {
            if (File.Exists(Path.Combine(current, "PdfSpike.csproj")))
            {
                return current;
            }

            string candidate = Path.Combine(current, "dotnet", "tools", "PdfSpike");
            if (File.Exists(Path.Combine(candidate, "PdfSpike.csproj")))
            {
                return candidate;
            }

            DirectoryInfo? parent = Directory.GetParent(current);
            if (parent == null)
            {
                break;
            }

            current = parent.FullName;
        }

        return Path.Combine(AppContext.BaseDirectory, "..", "..", "..");
    }

    private static Document CreateSpikeDocument()
    {
        const string fontFamily = "IBM Plex Sans Arabic";

        return Document.Create(container =>
        {
            container.Page(page =>
            {
                page.Size(PageSizes.A4);
                page.MarginTop(12, Unit.Millimetre);
                page.MarginBottom(12, Unit.Millimetre);
                page.MarginLeft(14, Unit.Millimetre);
                page.MarginRight(14, Unit.Millimetre);
                page.PageColor(Colors.White);

                page.DefaultTextStyle(style => style
                    .FontFamily(fontFamily)
                    .FontSize(9.5f)
                    .FontColor(Colors.Grey.Darken4)
                    .DirectionFromRightToLeft());

                page.ContentFromRightToLeft();

                page.Content().Column(col =>
                {
                    col.Spacing(6);

                    // 1. Ministry Letterhead
                    col.Item().Element(ComposeLetterhead);

                    // Decorative separator
                    col.Item().PaddingVertical(2).LineHorizontal(1).LineColor(Colors.Grey.Lighten1);

                    // 2. Student Info Card
                    col.Item().Element(ComposeStudentCard);

                    // 3. Arabic Paragraph (with joined letters, Lam-Alef, and Unicode isolates)
                    col.Item().Element(ComposeCertificateParagraph);

                    // 4. Right-to-Left Grades Table
                    col.Item().Element(ComposeGradesTable);

                    // 5. Signature Block
                    col.Item().PaddingTop(4).Element(ComposeSignatureBlock);
                });

                page.Footer().Element(ComposeFooter);
            });
        });
    }

    private static void ComposeLetterhead(IContainer container)
    {
        container.Row(row =>
        {
            // Right column: Kingdom & Ministry details
            row.RelativeItem(4).Column(rightCol =>
            {
                rightCol.Item().Text("المملكة المغربية").FontSize(11).Bold();
                rightCol.Item().Text("وزارة التربية الوطنية والتعليم الأولي والرياضة").FontSize(8.5f).SemiBold();
                rightCol.Item().Text("الأكاديمية الجهوية للتربية والتكوين جهة الدار البيضاء - سطات").FontSize(8);
                rightCol.Item().Text("المديرية الإقليمية: أنفا").FontSize(8);
                rightCol.Item().Text("المؤسسة: ثانوية ابن رشد التأهيلية").FontSize(8.5f).Bold();
            });

            // Center column: Document Title
            row.RelativeItem(3).AlignCenter().AlignMiddle().Column(centerCol =>
            {
                centerCol.Item().Border(1.2f).BorderColor(Colors.Grey.Darken2)
                    .Background(Colors.Grey.Lighten4)
                    .PaddingVertical(5)
                    .PaddingHorizontal(8)
                    .AlignCenter()
                    .Text(text =>
                    {
                        text.Span("بيان النتائج الدراسية").FontSize(12).Bold();
                        text.EmptyLine();
                        text.Span("الدورة الأولى").FontSize(9.5f).SemiBold();
                    });
            });

            // Left column: Academic metadata with Unicode isolates
            row.RelativeItem(3).AlignLeft().Column(leftCol =>
            {
                leftCol.Item().Text("الموسم الدراسي: \u20662026/2027\u2069").FontSize(8.5f).Bold();
                leftCol.Item().Text("القسم: \u20663APIC-2\u2069").FontSize(8.5f).Bold();
                leftCol.Item().Text("رمز المؤسسة: \u206604281M\u2069").FontSize(8);
                leftCol.Item().Text("تاريخ الإصدار: \u206628/10/2026\u2069").FontSize(8);
            });
        });
    }

    private static void ComposeStudentCard(IContainer container)
    {
        container.Border(1)
            .BorderColor(Colors.Grey.Lighten2)
            .Background(Colors.Grey.Lighten5)
            .Padding(7)
            .Row(row =>
            {
                row.RelativeItem(3).Column(c =>
                {
                    c.Item().Text(t =>
                    {
                        t.Span("الاسم الكامل: ").Bold();
                        // Student name with diacritics/tashkeel
                        t.Span("مُحَمَّد العَرَبي").FontSize(10.5f).Bold().FontColor(Colors.Blue.Darken3);
                    });
                    c.Item().Text(t =>
                    {
                        t.Span("تاريخ ومكان الازدياد: ");
                        t.Span("\u206615/03/2011\u2069 بالدار البيضاء");
                    });
                });

                row.RelativeItem(3).Column(c =>
                {
                    c.Item().Text(t =>
                    {
                        t.Span("الرقم الوطني (مسار): ").Bold();
                        t.Span("\u2066G134567890\u2069").Bold();
                    });
                    c.Item().Text(t =>
                    {
                        t.Span("رقم التسجيل الداخلي: ");
                        t.Span("\u20662026-0842\u2069");
                    });
                });

                row.RelativeItem(2).Column(c =>
                {
                    c.Item().Text(t =>
                    {
                        t.Span("المستوى: ");
                        t.Span("الثالثة إعدادي");
                    });
                    c.Item().Text(t =>
                    {
                        t.Span("القسم: ").Bold();
                        t.Span("\u20663APIC-2\u2069").Bold();
                    });
                });
            });
    }

    private static void ComposeCertificateParagraph(IContainer container)
    {
        container.Border(0.8f)
            .BorderColor(Colors.Grey.Lighten3)
            .Background(Colors.White)
            .Padding(6)
            .Text(text =>
            {
                text.DefaultTextStyle(s => s.LineHeight(1.35f));
                text.Justify();
                text.Span("شهادة الإدارة: ").Bold().FontColor(Colors.Blue.Darken2);
                text.Span("يشهد مدير المؤسسة التعليمية بأن التلميذ المسجل أعلاه يتابع دراسته بانتظام واجتهاد في ");
                text.Span("القسم \u20663APIC-2\u2069").Bold();
                text.Span(" خلال الموسم الدراسي ");
                text.Span("\u20662026/2027\u2069").Bold();
                text.Span("، وحصل في مادة الرياضيات على معدل ");
                text.Span("\u206612,50\u2069").Bold();
                text.Span("، ولا تشوب ملفه المدرسي أي ملاحظة تأديبية، ولا يتوانى عن المشاركة الإيجابية في كافة الأنشطة الصفية واللاصفية. ونشهد له بالأخلاق الرفيعة والاستقامة والانضباط، ومواظبته على الحضور دون أي غياب غير مبرر، ولا سيما في المواد العلمية والأدبية. وقد سلمت له هذه الوثيقة الرسمية للإدلاء بها عند الحاجة ولإثبات الاستحقاق.");
            });
    }

    private static void ComposeGradesTable(IContainer container)
    {
        (string Subject, int Coeff, string CC1, string CC2, string Exam, string Avg, string Rank, string Note)[] rows =
        [
            ("اللغة العربية", 4, "16,00", "15,50", "16,50", "\u206616,00\u2069", "2/38", "عمل ممتاز ومثابرة مستمرة"),
            ("اللغة الفرنسية", 4, "14,00", "13,50", "14,50", "\u206614,00\u2069", "4/38", "مستوى جيد جدا وتفاعل إيجابي"),
            ("اللغة الإنجليزية", 2, "17,50", "18,00", "17,00", "\u206617,50\u2069", "1/38", "أداء لغوي رفيع وتمكن متميز"),
            ("الرياضيات", 4, "13,00", "12,00", "12,50", "\u206612,50\u2069", "6/38", "نتائج حسنة ولا بد من التركيز"),
            ("علوم الحياة والأرض", 3, "15,00", "15,50", "16,00", "\u206615,50\u2069", "3/38", "استيعاب ممتاز للمفاهيم العلمية"),
            ("الفيزياء والكيمياء", 3, "14,50", "15,00", "15,50", "\u206615,00\u2069", "4/38", "منهجية علمية جيدة وتطبيق سليم"),
            ("التاريخ والجغرافيا", 3, "16,50", "17,00", "17,50", "\u206617,00\u2069", "1/38", "تمكن ممتاز وإحاطة بالمواضيع"),
            ("التربية الإسلامية", 2, "18,00", "18,50", "19,00", "\u206618,50\u2069", "1/38", "حفظ سليم وإتقان متميز وسلوك حسن"),
            ("المعلوميات", 1, "19,00", "18,50", "19,50", "\u206619,00\u2069", "1/38", "كفاءة تقنية عالية وإبداع عملي"),
            ("التربية البدنية", 1, "16,00", "16,00", "16,00", "\u206616,00\u2069", "5/38", "انضباط وروح رياضية ومواظبة")
        ];

        container.Table(table =>
        {
            table.ColumnsDefinition(columns =>
            {
                // In RTL layout, column 1 is on the far right:
                columns.RelativeColumn(3.2f); // 1. المادة
                columns.RelativeColumn(1.0f); // 2. المعامل
                columns.RelativeColumn(1.4f); // 3. مراقبة 1
                columns.RelativeColumn(1.4f); // 4. مراقبة 2
                columns.RelativeColumn(1.4f); // 5. الامتحان
                columns.RelativeColumn(1.6f); // 6. المعدل الدوري
                columns.RelativeColumn(1.2f); // 7. الرتبة
                columns.RelativeColumn(4.2f); // 8. ملاحظات الأستاذ
            });

            table.Header(header =>
            {
                void AddHeaderCell(string text, bool center = true)
                {
                    IContainer cell = header.Cell()
                        .Border(1)
                        .BorderColor(Colors.Grey.Lighten1)
                        .Background(Colors.Grey.Lighten3)
                        .PaddingVertical(4)
                        .PaddingHorizontal(2);

                    if (center)
                    {
                        cell.AlignCenter().Text(text).FontSize(8.5f).Bold();
                    }
                    else
                    {
                        cell.AlignRight().Text(text).FontSize(8.5f).Bold();
                    }
                }

                AddHeaderCell("المادة الدراسية", false);
                AddHeaderCell("المعامل");
                AddHeaderCell("ف. مراقبة 1");
                AddHeaderCell("ف. مراقبة 2");
                AddHeaderCell("الامتحان");
                AddHeaderCell("معدل المادة");
                AddHeaderCell("الرتبة");
                AddHeaderCell("ملاحظات الأستاذ", false);
            });

            for (int i = 0; i < rows.Length; i++)
            {
                (string Subject, int Coeff, string CC1, string CC2, string Exam, string Avg, string Rank, string Note) = rows[i];
                string rowBackground = (i % 2 == 1) ? Colors.Grey.Lighten5 : Colors.White;

                void AddBodyCell(string text, bool center = true, bool bold = false, string? customColor = null)
                {
                    IContainer cell = table.Cell()
                        .Border(0.6f)
                        .BorderColor(Colors.Grey.Lighten2)
                        .Background(rowBackground)
                        .PaddingVertical(2.5f)
                        .PaddingHorizontal(2.5f);

                    TextSpanDescriptor textSpan = center ? cell.AlignCenter().Text(text) : cell.AlignRight().Text(text);
                    textSpan.FontSize(8);
                    if (bold)
                    {
                        textSpan.Bold();
                    }

                    if (customColor != null)
                    {
                        textSpan.FontColor(customColor);
                    }
                }

                AddBodyCell(Subject, center: false, bold: true);
                AddBodyCell(Coeff.ToString(CultureInfo.InvariantCulture));
                AddBodyCell($"\u2066{CC1}\u2069");
                AddBodyCell($"\u2066{CC2}\u2069");
                AddBodyCell($"\u2066{Exam}\u2069");
                AddBodyCell(Avg, bold: true, customColor: Colors.Blue.Darken3);
                AddBodyCell($"\u2066{Rank}\u2069");
                AddBodyCell(Note, center: false);
            }

            // Summary row spanning across columns
            table.Cell().ColumnSpan(8)
                .Border(1)
                .BorderColor(Colors.Grey.Darken1)
                .Background(Colors.Grey.Lighten4)
                .Padding(4)
                .Row(summaryRow =>
                {
                    summaryRow.RelativeItem(2).AlignRight().Text("مجموع المعاملات: \u206627\u2069").FontSize(8.5f).Bold();
                    summaryRow.RelativeItem(3).AlignCenter().Text(t =>
                    {
                        t.Span("المعدل العام للدورة: ").Bold();
                        t.Span("\u206615,54/20\u2069").FontSize(9.5f).Bold().FontColor(Colors.Green.Darken3);
                    });
                    summaryRow.RelativeItem(2).AlignCenter().Text("الرتبة: \u20662/38\u2069").FontSize(8.5f).Bold();
                    summaryRow.RelativeItem(3).AlignCenter().Text("قرار المجلس: تشجيع مع لوحة شرف").FontSize(8.5f).Bold().FontColor(Colors.Blue.Darken2);
                });
        });
    }

    private static void ComposeSignatureBlock(IContainer container)
    {
        container.Row(row =>
        {
            row.RelativeItem().Border(0.8f).BorderColor(Colors.Grey.Lighten2).Padding(6).Column(col =>
            {
                col.Item().AlignCenter().Text("توقيع الأستاذ الرئيس").FontSize(8.5f).Bold();
                col.Item().PaddingTop(25).AlignCenter().Text("......................................").FontSize(8).FontColor(Colors.Grey.Lighten1);
            });

            row.ConstantItem(15);

            row.RelativeItem().Border(0.8f).BorderColor(Colors.Grey.Lighten2).Padding(6).Column(col =>
            {
                col.Item().AlignCenter().Text("ملاحظات وقرار مجلس القسم").FontSize(8.5f).Bold();
                col.Item().PaddingTop(4).AlignCenter().Text("تلميذ مجد ذو سيرة حسنة، يرجى مواصلة نفس الجهد.").FontSize(8);
                col.Item().PaddingTop(12).AlignCenter().Text("تاريخ المداولة: \u206628/10/2026\u2069").FontSize(7.5f).FontColor(Colors.Grey.Darken1);
            });

            row.ConstantItem(15);

            row.RelativeItem().Border(0.8f).BorderColor(Colors.Grey.Lighten2).Padding(6).Column(col =>
            {
                col.Item().AlignCenter().Text("خاتم وتوقيع رئيس المؤسسة").FontSize(8.5f).Bold();
                col.Item().PaddingTop(4).AlignCenter().Text("السيد المدير: \u2066CHEKAOUMI\u2069").FontSize(8).Bold();
                col.Item().PaddingTop(16).AlignCenter().Text("ثانوية ابن رشد التأهيلية").FontSize(7.5f).FontColor(Colors.Grey.Darken1);
            });
        });
    }

    private static void ComposeFooter(IContainer container)
    {
        container.BorderTop(0.5f).BorderColor(Colors.Grey.Lighten2).PaddingTop(2).Row(row =>
        {
            row.RelativeItem().AlignRight().Text("منظومة تدبير التمدرس — وثيقة رسمية غير قابلة للتغيير").FontSize(7).FontColor(Colors.Grey.Darken1);
            row.RelativeItem().AlignCenter().Text("رمز التحقق الإلكتروني: \u2066P2-2026-AR-001\u2069").FontSize(7).FontColor(Colors.Grey.Darken1);
            row.RelativeItem().AlignLeft().Text(x =>
            {
                x.Span("الصفحة ");
                x.CurrentPageNumber();
                x.Span(" من ");
                x.TotalPages();
            });
        });
    }
}
