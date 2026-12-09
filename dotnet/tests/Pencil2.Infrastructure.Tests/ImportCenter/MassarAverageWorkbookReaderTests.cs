using ClosedXML.Excel;
using Pencil2.Application.Grades;
using Pencil2.Domain.Grading;
using Pencil2.Infrastructure.ImportCenter.Readers;
using Xunit;

namespace Pencil2.Infrastructure.Tests.ImportCenter;

public sealed class MassarAverageWorkbookReaderTests
{
    private static readonly string[] DefaultSubjects =
    [
        "اللغة العربية",
        "اللغة الفرنسية",
        "اللغة الإنجليزية",
        "الرياضيات",
        "علوم الحياة والأرض",
        "الفيزياء والكيمياء",
        "الاجتماعيات",
        "التربية الإسلامية",
        "التربية البدنية",
        "المعلوميات",
    ];

    [Fact]
    public async Task ReadsSectionSkippingMisleadingCoverAndTrailingColumns()
    {
        string[] subjects = [.. DefaultSubjects];
        subjects[3] = "الرِّياضيات";

        string path = CreateWorkbook(workbook =>
        {
            AddCoverSheet(workbook);
            AddSectionSheet(
                workbook,
                sheetName: "1APIC-2",
                subjects: subjects,
                rows:
                [
                    Student(
                        "SYN-001",
                        "تلميذ اصطناعي أول",
                        "12,5", 0, "", null, "14.25", 20, "0,0", 9.5, null, "",
                        "11,75"),
                    Student(
                        "syn-002",
                        "تلميذ اصطناعي ثانٍ",
                        null, null, null, null, null, null, null, null, null, null,
                        null),
                    new SyntheticRow("", "", []),
                    Student(
                        "SYN-003",
                        "تلميذ اصطناعي ثالث",
                        10, 10, 10, 10, 10, 10, 10, 10, 10, 10,
                        0),
                ],
                customize: worksheet =>
                {
                    worksheet.Cell(8, 15).Value = "المعدل السنوي";
                    worksheet.Cell(8, 20).Value = "معدل الامتحان";
                    worksheet.Cell(8, 24).Value = "المعدل";
                    worksheet.Cell(9, 20).Value = "غير محسوب";
                    worksheet.Cell(9, 24).Value = 99;
                    worksheet.Cell(10, 20).Value = "غير محسوب";
                });
        });

        try
        {
            MassarAverageWorkbook workbook =
                await new MassarAverageWorkbookReader().ReadAsync(path);

            Assert.Equal("2025/2026", workbook.SchoolYear);
            Assert.Equal(CycleCodes.Collegial, workbook.CycleCode);
            Assert.Equal(1, workbook.Semester);

            MassarAverageSheet sheet = Assert.Single(workbook.Sheets);
            Assert.Equal("1APIC-2", sheet.Name);
            Assert.Equal("1APIC-2", sheet.Section);
            Assert.Equal("1APIC", sheet.LevelCode);
            Assert.Equal(3, sheet.Rows.Count);

            MassarAverageReferenceRow first = sheet.Rows[0];
            Assert.Equal(9, first.RowNumber);
            Assert.Equal("SYN-001", first.StudentCode);
            Assert.Equal("تلميذ اصطناعي أول", first.StudentName);
            Assert.Equal(11.75, first.Average);
            Assert.Equal(
                [
                    "ARABIC", "FRENCH", "ENGLISH", "MATH", "EARTH_SCIENCES",
                    "PHYSICS_CHEMISTRY", "SOCIAL_STUDIES", "ISLAMIC_EDUCATION",
                    "PHYSICAL_EDUCATION", "COMPUTER_SCIENCE",
                ],
                first.SubjectAverages.Keys.ToArray());
            Assert.Equal(12.5, first.SubjectAverages["ARABIC"]);
            Assert.Equal<double?>(0.0, first.SubjectAverages["FRENCH"]);
            Assert.Null(first.SubjectAverages["ENGLISH"]);
            Assert.Null(first.SubjectAverages["MATH"]);
            Assert.Equal(14.25, first.SubjectAverages["EARTH_SCIENCES"]);
            Assert.Equal(20, first.SubjectAverages["PHYSICS_CHEMISTRY"]);
            Assert.Equal<double?>(0.0, first.SubjectAverages["SOCIAL_STUDIES"]);
            Assert.Equal(9.5, first.SubjectAverages["ISLAMIC_EDUCATION"]);
            Assert.Null(first.SubjectAverages["PHYSICAL_EDUCATION"]);
            Assert.Null(first.SubjectAverages["COMPUTER_SCIENCE"]);

            MassarAverageReferenceRow second = sheet.Rows[1];
            Assert.Equal(10, second.RowNumber);
            Assert.Equal("SYN-002", second.StudentCode);
            Assert.Null(second.Average);
            Assert.All(second.SubjectAverages.Values, value => Assert.Null(value));

            MassarAverageReferenceRow third = sheet.Rows[2];
            Assert.Equal(12, third.RowNumber);
            Assert.Equal("SYN-003", third.StudentCode);
            Assert.Equal<double?>(0.0, third.Average);
        }
        finally
        {
            DeleteFile(path);
        }
    }

    [Fact]
    public async Task ReadsSecondSemesterAcrossMultipleSections()
    {
        string path = CreateWorkbook(workbook =>
        {
            AddSectionSheet(
                workbook,
                sheetName: "1APIC-1",
                semesterLabel: "الدورة الثانية",
                rows: [Student("SYN-101", "تلميذ اصطناعي", "10,5")]);
            AddSectionSheet(
                workbook,
                sheetName: "1APIC-2",
                semesterLabel: "الدورة الثانية",
                rows: [Student("SYN-102", "تلميذ اصطناعي", 12)]);
        });

        try
        {
            MassarAverageWorkbook workbook =
                await new MassarAverageWorkbookReader().ReadAsync(path);

            Assert.Equal(2, workbook.Semester);
            Assert.Equal(2, workbook.Sheets.Count);
            Assert.Equal("1APIC-1", workbook.Sheets[0].Section);
            Assert.Equal("1APIC-2", workbook.Sheets[1].Section);
            Assert.Equal(
                10.5,
                workbook.Sheets[0].Rows[0].SubjectAverages["ARABIC"]);
            Assert.Equal(12, workbook.Sheets[1].Rows[0].SubjectAverages["ARABIC"]);
        }
        finally
        {
            DeleteFile(path);
        }
    }

    [Fact]
    public async Task ResolvesSubjectHeaderThroughMassarAlias()
    {
        string[] subjects = [.. DefaultSubjects];
        subjects[3] = "MATHEMATIQUES";

        string path = CreateWorkbook(workbook => AddSectionSheet(
            workbook,
            sheetName: "1APIC-1",
            subjects: subjects,
            rows: [Student("SYN-201", "تلميذ اصطناعي", null, null, null, 15)]));

        try
        {
            MassarAverageWorkbook workbook =
                await new MassarAverageWorkbookReader().ReadAsync(path);

            Assert.Equal(
                15,
                Assert.Single(workbook.Sheets).Rows[0].SubjectAverages["MATH"]);
        }
        finally
        {
            DeleteFile(path);
        }
    }

    [Fact]
    public async Task RejectsDuplicateStudentCodeAcrossSections()
    {
        string path = CreateWorkbook(workbook =>
        {
            AddSectionSheet(
                workbook,
                sheetName: "1APIC-1",
                rows: [Student("SYN-001", "تلميذ اصطناعي أول", 10)]);
            AddSectionSheet(
                workbook,
                sheetName: "1APIC-2",
                rows: [Student("SYN-001", "تلميذ اصطناعي ثانٍ", 10)]);
        });

        try
        {
            MassarAverageWorkbookException exception =
                await Assert.ThrowsAsync<MassarAverageWorkbookException>(
                    () => new MassarAverageWorkbookReader().ReadAsync(path));

            Assert.Contains("تكرار", exception.Message);
            Assert.DoesNotContain("SYN-001", exception.Message);
            Assert.DoesNotContain(path, exception.Message);
        }
        finally
        {
            DeleteFile(path);
        }
    }

    [Fact]
    public async Task RejectsDuplicateSectionCode()
    {
        string path = CreateWorkbook(workbook =>
        {
            AddSectionSheet(
                workbook,
                sheetName: "1APIC-1",
                rows: [Student("SYN-301", "تلميذ اصطناعي", 10)]);
            AddSectionSheet(
                workbook,
                sheetName: "1APIC-2",
                section: "1APIC-1",
                rows: [Student("SYN-302", "تلميذ اصطناعي", 10)]);
        });

        try
        {
            MassarAverageWorkbookException exception =
                await Assert.ThrowsAsync<MassarAverageWorkbookException>(
                    () => new MassarAverageWorkbookReader().ReadAsync(path));

            Assert.Contains("تكرار", exception.Message);
        }
        finally
        {
            DeleteFile(path);
        }
    }

    [Fact]
    public async Task RejectsUnknownSubjectColumn()
    {
        string[] subjects = [.. DefaultSubjects];
        subjects[4] = "مادة مجهولة";

        string path = CreateWorkbook(workbook => AddSectionSheet(
            workbook,
            sheetName: "1APIC-1",
            subjects: subjects,
            rows: [Student("SYN-401", "تلميذ اصطناعي", 10)]));

        try
        {
            MassarAverageWorkbookException exception =
                await Assert.ThrowsAsync<MassarAverageWorkbookException>(
                    () => new MassarAverageWorkbookReader().ReadAsync(path));

            Assert.Contains("غير معروف", exception.Message);
            Assert.Contains("H8", exception.Message);
            Assert.DoesNotContain(path, exception.Message);
        }
        finally
        {
            DeleteFile(path);
        }
    }

    [Fact]
    public async Task RejectsDuplicateSubjectColumn()
    {
        string[] subjects = [.. DefaultSubjects];
        subjects[5] = subjects[3];

        string path = CreateWorkbook(workbook => AddSectionSheet(
            workbook,
            sheetName: "1APIC-1",
            subjects: subjects,
            rows: [Student("SYN-501", "تلميذ اصطناعي", 10)]));

        try
        {
            MassarAverageWorkbookException exception =
                await Assert.ThrowsAsync<MassarAverageWorkbookException>(
                    () => new MassarAverageWorkbookReader().ReadAsync(path));

            Assert.Contains("تكرار", exception.Message);
            Assert.Contains("I8", exception.Message);
        }
        finally
        {
            DeleteFile(path);
        }
    }

    [Fact]
    public async Task RejectsMismatchedFixedHeaders()
    {
        string path = CreateWorkbook(workbook => AddSectionSheet(
            workbook,
            sheetName: "1APIC-1",
            rows: [Student("SYN-601", "تلميذ اصطناعي", 10)],
            customize: worksheet => worksheet.Cell(8, 2).Value = "الرمز"));

        try
        {
            MassarAverageWorkbookException exception =
                await Assert.ThrowsAsync<MassarAverageWorkbookException>(
                    () => new MassarAverageWorkbookReader().ReadAsync(path));

            Assert.Contains("عناوين الصف 8", exception.Message);
        }
        finally
        {
            DeleteFile(path);
        }
    }

    [Theory]
    [InlineData("20,5")]
    [InlineData("-1")]
    [InlineData("غير-رقمي")]
    public async Task RejectsMalformedOrOutOfRangeSubjectValue(string value)
    {
        string path = CreateWorkbook(workbook => AddSectionSheet(
            workbook,
            sheetName: "1APIC-1",
            rows: [Student("SYN-701", "تلميذ اصطناعي", value)]));

        try
        {
            MassarAverageWorkbookException exception =
                await Assert.ThrowsAsync<MassarAverageWorkbookException>(
                    () => new MassarAverageWorkbookReader().ReadAsync(path));

            Assert.DoesNotContain(value, exception.Message);
            Assert.DoesNotContain(path, exception.Message);
        }
        finally
        {
            DeleteFile(path);
        }
    }

    [Theory]
    [InlineData(4, "D", "\"\"")]
    [InlineData(14, "N", "\"\"")]
    [InlineData(4, "D", WorkbookFormulaFixture.ExternalReference)]
    public async Task ReportsCellLocationWhenGradeFormulaHasNoUsableResult(
        int column, string columnLetter, string formula)
    {
        string path = CreateWorkbook(workbook => AddSectionSheet(
            workbook,
            sheetName: "1APIC-1",
            rows: [Student("SYN-713", "تلميذ اصطناعي", 10)],
            customize: worksheet => worksheet.Cell(9, column).FormulaA1 = "1+1"));

        try
        {
            WorkbookFormulaFixture.ReplaceUncachedFormula(path, "1APIC-1", $"{columnLetter}9", formula);
            MassarAverageWorkbookException exception =
                await Assert.ThrowsAsync<MassarAverageWorkbookException>(
                    () => new MassarAverageWorkbookReader().ReadAsync(path));

            Assert.Contains("الصف 9", exception.Message);
            Assert.Contains($"العمود {columnLetter}", exception.Message);
            Assert.DoesNotContain(formula, exception.Message);
            Assert.DoesNotContain(path, exception.Message);
        }
        finally
        {
            DeleteFile(path);
        }
    }

    [Fact]
    public async Task ReadsSupportedFormulasWithUsableValues()
    {
        string path = CreateWorkbook(workbook => AddSectionSheet(
            workbook,
            sheetName: "1APIC-1",
            rows:
            [
                Student(
                    "SYN-715",
                    "تلميذ اصطناعي",
                    10, 10, 10, 10, 10, 10, 10, 10, 10, 10,
                    10),
            ],
            customize: worksheet =>
            {
                worksheet.Cell(9, 4).FormulaA1 = "1+1";
                worksheet.Cell(9, 14).FormulaA1 = "10+2";
            }));

        try
        {
            MassarAverageWorkbook workbook =
                await new MassarAverageWorkbookReader().ReadAsync(path);

            MassarAverageReferenceRow row =
                Assert.Single(workbook.Sheets).Rows[0];
            Assert.Equal(2, row.SubjectAverages["ARABIC"]);
            Assert.Equal(12, row.Average);
        }
        finally
        {
            DeleteFile(path);
        }
    }

    [Fact]
    public async Task RejectsOutOfRangeAverage()
    {
        string path = CreateWorkbook(workbook => AddSectionSheet(
            workbook,
            sheetName: "1APIC-1",
            rows:
            [
                Student(
                    "SYN-801",
                    "تلميذ اصطناعي",
                    10, 10, 10, 10, 10, 10, 10, 10, 10, 10,
                    21),
            ]));

        try
        {
            MassarAverageWorkbookException exception =
                await Assert.ThrowsAsync<MassarAverageWorkbookException>(
                    () => new MassarAverageWorkbookReader().ReadAsync(path));

            Assert.Contains("خارج النطاق", exception.Message);
            Assert.Contains("N", exception.Message);
        }
        finally
        {
            DeleteFile(path);
        }
    }

    [Theory]
    [InlineData("تلميذ بدون رمز")]
    [InlineData("")]
    public async Task RejectsDataRowWithoutStudentCode(string name)
    {
        string path = CreateWorkbook(workbook =>
        {
            AddSectionSheet(workbook, sheetName: "1APIC-1", rows: [Student("A10000", "تلميذ", 10)]);
            AddSectionSheet(workbook, sheetName: "1APIC-2", rows: [Student("", name, 10)]);
        });

        try
        {
            MassarAverageWorkbookException exception =
                await Assert.ThrowsAsync<MassarAverageWorkbookException>(
                    () => new MassarAverageWorkbookReader().ReadAsync(path));

            Assert.Contains("الصف 9", exception.Message);
        }
        finally
        {
            DeleteFile(path);
        }
    }

    [Fact]
    public async Task RejectsInconsistentSchoolYearBetweenSections()
    {
        string path = CreateWorkbook(workbook =>
        {
            AddSectionSheet(
                workbook,
                sheetName: "1APIC-1",
                rows: [Student("SYN-901", "تلميذ اصطناعي", 10)]);
            AddSectionSheet(
                workbook,
                sheetName: "1APIC-2",
                schoolYear: "2024/2025",
                rows: [Student("SYN-902", "تلميذ اصطناعي", 10)]);
        });

        try
        {
            MassarAverageWorkbookException exception =
                await Assert.ThrowsAsync<MassarAverageWorkbookException>(
                    () => new MassarAverageWorkbookReader().ReadAsync(path));

            Assert.Contains("سنة دراسية مختلفة", exception.Message);
        }
        finally
        {
            DeleteFile(path);
        }
    }

    [Fact]
    public async Task RejectsInconsistentSemesterBetweenSections()
    {
        string path = CreateWorkbook(workbook =>
        {
            AddSectionSheet(
                workbook,
                sheetName: "1APIC-1",
                rows: [Student("SYN-911", "تلميذ اصطناعي", 10)]);
            AddSectionSheet(
                workbook,
                sheetName: "1APIC-2",
                semesterLabel: "الدورة الثانية",
                rows: [Student("SYN-912", "تلميذ اصطناعي", 10)]);
        });

        try
        {
            MassarAverageWorkbookException exception =
                await Assert.ThrowsAsync<MassarAverageWorkbookException>(
                    () => new MassarAverageWorkbookReader().ReadAsync(path));

            Assert.Contains("دورة دراسية مختلفة", exception.Message);
        }
        finally
        {
            DeleteFile(path);
        }
    }

    [Fact]
    public async Task RejectsLevelLabelConflictingWithSection()
    {
        string path = CreateWorkbook(workbook => AddSectionSheet(
            workbook,
            sheetName: "1APIC-2",
            levelLabel: "الثانية إعدادي مسار دولي",
            rows: [Student("SYN-921", "تلميذ اصطناعي", 10)]));

        try
        {
            MassarAverageWorkbookException exception =
                await Assert.ThrowsAsync<MassarAverageWorkbookException>(
                    () => new MassarAverageWorkbookReader().ReadAsync(path));

            Assert.Contains("تعارض", exception.Message);
        }
        finally
        {
            DeleteFile(path);
        }
    }

    [Fact]
    public async Task RejectsSheetNameConflictingWithSectionCell()
    {
        string path = CreateWorkbook(workbook => AddSectionSheet(
            workbook,
            sheetName: "1APIC-2",
            section: "1APIC-3",
            rows: [Student("SYN-931", "تلميذ اصطناعي", 10)]));

        try
        {
            MassarAverageWorkbookException exception =
                await Assert.ThrowsAsync<MassarAverageWorkbookException>(
                    () => new MassarAverageWorkbookReader().ReadAsync(path));

            Assert.Contains("اسم ورقة القسم", exception.Message);
        }
        finally
        {
            DeleteFile(path);
        }
    }

    [Fact]
    public async Task RejectsNonCollegialLevelLabel()
    {
        string path = CreateWorkbook(workbook => AddSectionSheet(
            workbook,
            sheetName: "1APIC-2",
            levelLabel: "الأولى ابتدائي",
            rows: [Student("SYN-941", "تلميذ اصطناعي", 10)]));

        try
        {
            MassarAverageWorkbookException exception =
                await Assert.ThrowsAsync<MassarAverageWorkbookException>(
                    () => new MassarAverageWorkbookReader().ReadAsync(path));

            Assert.Contains("B5", exception.Message);
        }
        finally
        {
            DeleteFile(path);
        }
    }

    [Theory]
    [InlineData("غير معروف", "الدورة الأولى", "G2")]
    [InlineData("2025/2026", "فصل غير معروف", "H3")]
    public async Task RejectsInvalidYearOrSemester(
        string schoolYear,
        string semesterLabel,
        string expectedCell)
    {
        string path = CreateWorkbook(workbook => AddSectionSheet(
            workbook,
            sheetName: "1APIC-1",
            schoolYear: schoolYear,
            semesterLabel: semesterLabel,
            rows: [Student("SYN-951", "تلميذ اصطناعي", 10)]));

        try
        {
            MassarAverageWorkbookException exception =
                await Assert.ThrowsAsync<MassarAverageWorkbookException>(
                    () => new MassarAverageWorkbookReader().ReadAsync(path));

            Assert.Contains(expectedCell, exception.Message);
        }
        finally
        {
            DeleteFile(path);
        }
    }

    [Fact]
    public async Task RejectsWorkbookWithOnlyCoverSheet()
    {
        string path = CreateWorkbook(AddCoverSheet);

        try
        {
            MassarAverageWorkbookException exception =
                await Assert.ThrowsAsync<MassarAverageWorkbookException>(
                    () => new MassarAverageWorkbookReader().ReadAsync(path));

            Assert.Contains("ورقة قسم", exception.Message);
        }
        finally
        {
            DeleteFile(path);
        }
    }

    [Fact]
    public async Task HonorsCancellation()
    {
        string path = CreateWorkbook(workbook => AddSectionSheet(
            workbook,
            sheetName: "1APIC-1",
            rows: [Student("SYN-961", "تلميذ اصطناعي", 10)]));

        try
        {
            using var cts = new CancellationTokenSource();
            cts.Cancel();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => new MassarAverageWorkbookReader().ReadAsync(path, cts.Token));
        }
        finally
        {
            DeleteFile(path);
        }
    }

    [Fact]
    public async Task RejectsMalformedAndMissingFilesWithSafeErrors()
    {
        string malformedPath = Path.Combine(
            Path.GetTempPath(),
            $"massar-average-malformed-{Guid.NewGuid():N}.xlsx");
        string missingPath = Path.Combine(
            Path.GetTempPath(),
            $"massar-average-missing-{Guid.NewGuid():N}.xlsx");

        try
        {
            await File.WriteAllTextAsync(malformedPath, "not a workbook");

            MassarAverageWorkbookException malformed =
                await Assert.ThrowsAsync<MassarAverageWorkbookException>(
                    () => new MassarAverageWorkbookReader().ReadAsync(malformedPath));
            Assert.DoesNotContain(malformedPath, malformed.Message);
            Assert.DoesNotContain("not a workbook", malformed.Message);

            MassarAverageWorkbookException missing =
                await Assert.ThrowsAsync<MassarAverageWorkbookException>(
                    () => new MassarAverageWorkbookReader().ReadAsync(missingPath));
            Assert.DoesNotContain(missingPath, missing.Message);
        }
        finally
        {
            DeleteFile(malformedPath);
            DeleteFile(missingPath);
        }
    }

    private sealed record SyntheticRow(string Code, string Name, object?[] Grades);

    private static SyntheticRow Student(
        string code,
        string name,
        params object?[] grades) => new(code, name, grades);

    private static string CreateWorkbook(Action<XLWorkbook> build)
    {
        string path = Path.Combine(
            Path.GetTempPath(),
            $"massar-average-{Guid.NewGuid():N}.xlsx");
        using var workbook = new XLWorkbook();
        build(workbook);
        workbook.SaveAs(path);
        return path;
    }

    private static void AddCoverSheet(XLWorkbook workbook)
    {
        IXLWorksheet worksheet = workbook.Worksheets.Add("ExportMoGenNoteCcParMatie");
        worksheet.Cell(2, 7).Value = "2024/2025";
        worksheet.Cell(3, 8).Value = "الدورة الثانية";
        worksheet.Cell(5, 2).Value = "الثانية إعدادي مسار دولي";
        worksheet.Cell(5, 4).Value = "2APIC-9";
        WriteHeaders(worksheet, DefaultSubjects);

        // Misleading annual/exam columns and values, but no student rows.
        worksheet.Cell(8, 20).Value = "المعدل السنوي";
        worksheet.Cell(8, 21).Value = "معدل الامتحان";
        worksheet.Cell(8, 22).Value = "الرياضيات";
        worksheet.Cell(8, 23).Value = "المعدل";
        worksheet.Cell(8, 24).Value = "ملاحظة";
        worksheet.Cell(9, 20).Value = 18.5;
        worksheet.Cell(9, 21).Value = "غير محسوب";
        worksheet.Cell(9, 22).Value = 99;
        worksheet.Cell(9, 23).Value = 99;
        worksheet.Cell(9, 24).Value = "تجريبي";
    }

    private static void AddSectionSheet(
        XLWorkbook workbook,
        string sheetName,
        string? section = null,
        string levelLabel = "الأولى إعدادي مسار دولي",
        string schoolYear = "2025/2026",
        string semesterLabel = "الدورة الأولى",
        IReadOnlyList<string>? subjects = null,
        IReadOnlyList<SyntheticRow>? rows = null,
        Action<IXLWorksheet>? customize = null)
    {
        IXLWorksheet worksheet = workbook.Worksheets.Add(sheetName);
        worksheet.Cell(2, 7).Value = schoolYear;
        worksheet.Cell(3, 8).Value = semesterLabel;
        worksheet.Cell(5, 2).Value = levelLabel;
        worksheet.Cell(5, 4).Value = section ?? sheetName;
        WriteHeaders(worksheet, subjects ?? DefaultSubjects);

        if (rows is not null)
        {
            for (int index = 0; index < rows.Count; index++)
            {
                int row = 9 + index;
                SyntheticRow student = rows[index];
                worksheet.Cell(row, 1).Value = index + 1;
                if (student.Code.Length > 0)
                {
                    worksheet.Cell(row, 2).Value = student.Code;
                }

                if (student.Name.Length > 0)
                {
                    worksheet.Cell(row, 3).Value = student.Name;
                }

                for (int gradeIndex = 0; gradeIndex < student.Grades.Length; gradeIndex++)
                {
                    IXLCell cell = worksheet.Cell(row, 4 + gradeIndex);
                    switch (student.Grades[gradeIndex])
                    {
                        case null:
                            break;
                        case string text:
                            cell.Value = text;
                            break;
                        case double number:
                            cell.Value = number;
                            break;
                        case int number:
                            cell.Value = number;
                            break;
                        default:
                            throw new InvalidOperationException(
                                "Unsupported synthetic grade value.");
                    }
                }
            }
        }

        customize?.Invoke(worksheet);
    }

    private static void WriteHeaders(
        IXLWorksheet worksheet,
        IReadOnlyList<string> subjects)
    {
        worksheet.Cell(8, 1).Value = "ر.ت";
        worksheet.Cell(8, 2).Value = "رقم التلميذ";
        worksheet.Cell(8, 3).Value = "اسم التلميذ";
        for (int index = 0; index < subjects.Count; index++)
        {
            worksheet.Cell(8, 4 + index).Value = subjects[index];
        }

        worksheet.Cell(8, 14).Value = "المعدل";
    }

    private static void DeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
            // Best effort: a failed workbook load may hold the file briefly.
        }
    }
}
