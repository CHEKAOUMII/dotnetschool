using System.Text.Json;
using Pencil2.Application.ImportCenter;
using Pencil2.Infrastructure.ImportCenter.Readers;
using Xunit;

namespace Pencil2.Infrastructure.Tests.ImportCenter.Ppr;

public sealed class PprXmlReaderTests
{
    [Fact]
    public void CanReadOnlyXmlFiles()
    {
        var reader = new PprXmlReader();

        Assert.Equal(ImportKind.PprTeachers, reader.Kind);
        Assert.True(reader.CanRead("teachers.xml"));
        Assert.True(reader.CanRead("TEACHERS.XML"));
        Assert.False(reader.CanRead("teachers.fet"));
        Assert.False(reader.CanRead("teachers.csv"));
        Assert.False(reader.CanRead("~$teachers.xml"));
        Assert.False(reader.CanRead(string.Empty));
    }

    [Fact]
    public async Task ReadsIdentityAndContactFields()
    {
        ImportRow firstRow = (await ReadMiniFixture()).Rows[0];
        Assert.Equal("00010001", firstRow.Values["ppr"]);
        Assert.Equal("اسم تجريبي 1 أستاذ", firstRow.Values["full_name"]);
        Assert.Equal("Test Last 1", firstRow.Values["full_name_fr"]);
        Assert.Equal("H01001", firstRow.Values["cin"]);
        Assert.Equal("ذكر", firstRow.Values["gender"]);
        Assert.Equal("1980-02-03", firstRow.Values["birth_date"]);
        Assert.Equal("2010-03-04", firstRow.Values["hire_date"]);
        Assert.Equal("مدينة افتراضية", firstRow.Values["birth_place"]);
        Assert.Equal("teacher1@example.invalid", firstRow.Values["email"]);
        Assert.Equal("0600000001", firstRow.Values["phone"]);
        Assert.Equal("شارع تجريبي, مدينة افتراضية, 10000", firstRow.Values["address"]);
    }

    [Fact]
    public async Task MapsMinistryLabelsAndCurrentActivity()
    {
        IReadOnlyList<ImportRow> rows = (await ReadMiniFixture()).Rows;
        ImportRow firstRow = rows[0];
        Assert.Equal("درجة أولى", firstRow.Values["grade"]);
        Assert.Equal("إطار تربوي", firstRow.Values["cadre"]);
        Assert.Equal("متزوج", firstRow.Values["marital_status"]);
        Assert.Equal("نشط", firstRow.Values["position"]);
        Assert.Equal("مرسم", firstRow.Values["statut"]);
        Assert.Equal("2", firstRow.Values["echelon"]);
        Assert.Equal("الرياضيات", firstRow.Values["specialty_subject"]);
        Assert.Equal("0019", firstRow.Values["discipline_code"]);
        Assert.Equal("E001", firstRow.Values["function_code"]);
        Assert.Equal("teaching_assignment", firstRow.Values["scope_type"]);
        Assert.Equal("secondary_collegial,secondary_qualifiant", firstRow.Values["cycle_codes"]);
        Assert.Equal("ministry_assignment", firstRow.Values["affiliation_reason"]);
        Assert.Equal("مدرس", firstRow.Values["function_title"]);
    }

    [Fact]
    public async Task TranslatesFrenchLabelsWhenArabicColumnsAreEmpty()
    {
        ImportReadResult read = await new PprXmlReader().ReadWithMetadataAsync(
            FixturePath("ppr-labels-empty-ar.xml"));
        ImportRow row = Assert.Single(read.Rows);

        Assert.Equal("أستاذ التعليم الثانوي المؤهَّل – الدرجة الأولى", row.Values["grade"]);
        Assert.Equal("أستاذ التعليم الثانوي المؤهَّل", row.Values["cadre"]);
        Assert.Equal("متزوج", row.Values["marital_status"]);
    }

    [Fact]
    public async Task PrefersSurplusActivityOverNewerActivity()
    {
        ImportRow surplusRow = (await ReadMiniFixture()).Rows[1];
        Assert.Equal("E002", surplusRow.Values["function_code"]);
        Assert.Equal("مدرس (فائض)", surplusRow.Values["function_title"]);
        Assert.Equal("true", surplusRow.Values["is_surplus"]);
        Assert.Equal("secondary_collegial,primary", surplusRow.Values["cycle_codes"]);
        Assert.Equal("أنثى", surplusRow.Values["gender"]);
        Assert.Equal("2011-06-07", surplusRow.Values["hire_date"]);
    }

    [Fact]
    public async Task MapsInstitutionAndUnknownCyclesAndDisciplineFallback()
    {
        IReadOnlyList<ImportRow> rows = (await ReadMiniFixture()).Rows;
        Assert.Equal("institution_wide", rows[2].Values["scope_type"]);
        Assert.Equal("primary", rows[2].Values["cycle_codes"]);
        Assert.Equal("علوم تجريبية", rows[5].Values["specialty_subject"]);
        Assert.Equal("0132", rows[5].Values["discipline_code"]);
    }

    [Fact]
    public async Task GroupsServicesAndReportsCounts()
    {
        ImportReadResult readResult = await ReadMiniFixture();
        ImportRow firstRow = readResult.Rows[0];

        Assert.Equal("true", firstRow.Values["has_service"]);
        Assert.Equal("9", firstRow.Values["service_hours"]);
        Assert.Equal("3.5", firstRow.Values["service_overtime_hours"]);
        Assert.Equal("5", firstRow.Values["service_class_count"]);
        using JsonDocument serviceJson = JsonDocument.Parse(firstRow.Values["service_json"]!);
        Assert.Equal(2, serviceJson.RootElement.GetArrayLength());

        Assert.Equal(6, readResult.Rows.Count);
        Assert.Equal(Enumerable.Range(1, 6), readResult.Rows.Select(row => row.RowNumber));
        Assert.Equal("10401E", readResult.Metadata["school_code"]);
        Assert.Null(readResult.Metadata["export_date"]);
        Assert.Equal("2025/2026", readResult.Metadata["ministry_year"]);
        Assert.Equal("6", readResult.Metadata["persons"]);
        Assert.Equal("8", readResult.Metadata["activities"]);
        Assert.Equal("2", readResult.Metadata["service_rows"]);
    }

    [Fact]
    public async Task PreservesOutOfRangeDatesMissingCyclesAndCinFormatting()
    {
        IReadOnlyList<ImportRow> rows = (await ReadMiniFixture()).Rows;
        ImportRow noCycleRow = rows[3];

        Assert.Null(noCycleRow.Values["cycle_codes"]);
        Assert.Equal("true", noCycleRow.Values["hire_date_out_of_range"]);
        Assert.Equal("2500-08-18T00:00:00+00:00", noCycleRow.Values["hire_date_raw"]);
        Assert.Null(noCycleRow.Values["hire_date"]);
        Assert.Equal("true", noCycleRow.Values["birth_date_out_of_range"]);
        Assert.Equal("1850-08-18", noCycleRow.Values["birth_date_raw"]);
        Assert.Null(noCycleRow.Values["birth_date"]);
        Assert.Equal("Z12345", rows[4].Values["cin"]);
        Assert.Equal("99999X", rows[5].Values["last_etab"]);
        Assert.Equal("99", rows[5].Values["unknown_cycle_codes"]);
        Assert.Equal("false", rows[2].Values["has_service"]);
        Assert.Null(rows[2].Values["service_json"]);
    }

    [Fact]
    public async Task OutOfRangeBirthDateYieldsFlagWhileInvalidCalendarDateStaysNull()
    {
        string xml = """
            <DsAgentExport xmlns="http://tempuri.org/DsAgentExport.xsd">
              <NewDataSet>
                <DATAIDENTIFPERSONNEL>
                  <PPR>111111</PPR>
                  <NOMA>أستاذ 1</NOMA>
                  <AN_NAIS>1850</AN_NAIS>
                  <MOIS_NAIS>8</MOIS_NAIS>
                  <JOUR_NAIS>18</JOUR_NAIS>
                </DATAIDENTIFPERSONNEL>
                <DATAIDENTIFPERSONNEL>
                  <PPR>222222</PPR>
                  <NOMA>أستاذ 2</NOMA>
                  <AN_NAIS>2500</AN_NAIS>
                  <MOIS_NAIS>1</MOIS_NAIS>
                  <JOUR_NAIS>15</JOUR_NAIS>
                </DATAIDENTIFPERSONNEL>
                <DATAIDENTIFPERSONNEL>
                  <PPR>333333</PPR>
                  <NOMA>أستاذ 3</NOMA>
                  <AN_NAIS>1980</AN_NAIS>
                  <MOIS_NAIS>13</MOIS_NAIS>
                  <JOUR_NAIS>1</JOUR_NAIS>
                </DATAIDENTIFPERSONNEL>
              </NewDataSet>
            </DsAgentExport>
            """;
        string tempFile = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.xml");
        try
        {
            await File.WriteAllTextAsync(tempFile, xml);
            IReadOnlyList<ImportRow> rows = await new PprXmlReader().ReadAsync(tempFile);

            Assert.Equal(3, rows.Count);

            Assert.Null(rows[0].Values["birth_date"]);
            Assert.Equal("true", rows[0].Values["birth_date_out_of_range"]);
            Assert.Equal("1850-08-18", rows[0].Values["birth_date_raw"]);

            Assert.Null(rows[1].Values["birth_date"]);
            Assert.Equal("true", rows[1].Values["birth_date_out_of_range"]);
            Assert.Equal("2500-01-15", rows[1].Values["birth_date_raw"]);

            Assert.Null(rows[2].Values["birth_date"]);
            Assert.Null(rows[2].Values["birth_date_out_of_range"]);
            Assert.Null(rows[2].Values["birth_date_raw"]);
        }
        finally
        {
            if (File.Exists(tempFile))
            {
                File.Delete(tempFile);
            }
        }
    }

    [Fact]
    public async Task ConvertsExportDateFromTheFileName()
    {
        ImportReadResult readResult = await new PprXmlReader().ReadWithMetadataAsync(
            FixturePath("10401E_20261026.xml"));

        Assert.Equal("2026-10-26", readResult.Metadata["export_date"]);
    }

    [Fact]
    public async Task RejectsWrongRootAndMalformedOrDtdXml()
    {
        var reader = new PprXmlReader();

        await Assert.ThrowsAsync<ImportTemplateException>(
            () => reader.ReadWithMetadataAsync(FixturePath("ppr-wrong-root.xml")));
        await Assert.ThrowsAsync<InvalidDataException>(
            () => reader.ReadWithMetadataAsync(FixturePath("ppr-malformed.xml")));
        await Assert.ThrowsAsync<InvalidDataException>(
            () => reader.ReadWithMetadataAsync(FixturePath("ppr-doctype.xml")));
    }

    [Fact]
    public async Task RejectsWrongKindAndHonorsCancellation()
    {
        var reader = new PprXmlReader();

        await Assert.ThrowsAsync<ArgumentException>(
            () => reader.ReadAsync(FixturePath("ppr-mini.xml"), ImportKind.Grades));

        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => reader.ReadWithMetadataAsync(FixturePath("ppr-mini.xml"), cancellation.Token));
    }

    [Fact]
    public async Task FrenchOnlyPersonYieldsArabicFallbackAndFrenchNames()
    {
        string xml = """
            <DsAgentExport xmlns="http://tempuri.org/DsAgentExport.xsd">
              <NewDataSet>
                <DATAIDENTIFPERSONNEL>
                  <PPR>111111</PPR>
                  <NOML>Dupont</NOML><PRENOML>Jean</PRENOML>
                </DATAIDENTIFPERSONNEL>
              </NewDataSet>
            </DsAgentExport>
            """;
        IReadOnlyList<ImportRow> rows = await ReadTempXmlAsync(xml);

        ImportRow row = Assert.Single(rows);
        Assert.Equal("Dupont Jean", row.Values["full_name"]);
        Assert.Null(row.Values["full_name_ar"]);        Assert.Equal("Jean Dupont", row.Values["full_name_fr"]);
    }

    [Fact]
    public async Task CycleAliasesMapThroughTheSharedPprCycleMap()
    {
        string xml = """
            <DsAgentExport xmlns="http://tempuri.org/DsAgentExport.xsd">
              <NewDataSet>
                <DATAIDENTIFPERSONNEL>
                  <PPR>222222</PPR><NOMA>أستاذ</NOMA><PRENOMA>اختبار</PRENOMA>
                </DATAIDENTIFPERSONNEL>
                <ACTIVITE><CD_ACTIVITES>A1</CD_ACTIVITES><PPR>222222</PPR><CD_CYCLE>2a</CD_CYCLE></ACTIVITE>
                <ACTIVITE><CD_ACTIVITES>A2</CD_ACTIVITES><PPR>222222</PPR><CD_CYCLE>secondary_qualifiant</CD_CYCLE></ACTIVITE>
                <ACTIVITE><CD_ACTIVITES>A3</CD_ACTIVITES><PPR>222222</PPR><CD_CYCLE>Primary</CD_CYCLE></ACTIVITE>
                <ACTIVITE><CD_ACTIVITES>A4</CD_ACTIVITES><PPR>222222</PPR><CD_CYCLE>99</CD_CYCLE></ACTIVITE>
              </NewDataSet>
            </DsAgentExport>
            """;
        IReadOnlyList<ImportRow> rows = await ReadTempXmlAsync(xml);

        ImportRow row = Assert.Single(rows);
        Assert.Equal(
            "secondary_collegial,secondary_qualifiant,primary",
            row.Values["cycle_codes"]);
        Assert.Equal("99", row.Values["unknown_cycle_codes"]);
    }

    private static async Task<IReadOnlyList<ImportRow>> ReadTempXmlAsync(string xml)
    {
        string tempFile = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.xml");
        try
        {
            await File.WriteAllTextAsync(tempFile, xml);
            return await new PprXmlReader().ReadAsync(tempFile);
        }
        finally
        {
            if (File.Exists(tempFile))
            {
                File.Delete(tempFile);
            }
        }
    }

    private static string FixturePath(string fileName)
    {
        string copiedPath = Path.Combine(
            AppContext.BaseDirectory,
            "ImportCenter",
            "Fixtures",
            fileName);
        if (File.Exists(copiedPath))
        {
            return copiedPath;
        }

        DirectoryInfo? projectRoot = FindProjectRoot();
        if (projectRoot is null)
        {
            throw new DirectoryNotFoundException("Could not locate the repository root.");
        }

        return Path.Combine(
            projectRoot.FullName,
            "dotnet",
            "tests",
            "Pencil2.Infrastructure.Tests",
            "ImportCenter",
            "Fixtures",
            fileName);
    }

    private static Task<ImportReadResult> ReadMiniFixture() =>
        new PprXmlReader().ReadWithMetadataAsync(FixturePath("ppr-mini.xml"));

    private static DirectoryInfo? FindProjectRoot()
    {
        for (DirectoryInfo? directory = new(AppContext.BaseDirectory);
             directory is not null;
             directory = directory.Parent)
        {
            string fixtureDirectory = Path.Combine(
                directory.FullName,
                "dotnet",
                "tests",
                "Pencil2.Infrastructure.Tests",
                "ImportCenter",
                "Fixtures");
            if (Directory.Exists(fixtureDirectory))
            {
                return directory;
            }
        }

        return null;
    }
}
