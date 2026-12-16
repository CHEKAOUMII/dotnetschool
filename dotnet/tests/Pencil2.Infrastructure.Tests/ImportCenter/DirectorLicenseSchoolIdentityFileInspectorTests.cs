using System.Text.Json;

using ClosedXML.Excel;

using Pencil2.Application.ImportCenter;
using Pencil2.Infrastructure.ImportCenter.SchoolProfiles;

using Xunit;

namespace Pencil2.Infrastructure.Tests.ImportCenter;

/// <summary>
/// Unit 05 (V07/V08): synthetic ListEleve workbooks and RH XML only. No real
/// school files are used and no person record may leak into a proposal.
/// </summary>
public sealed class DirectorLicenseSchoolIdentityFileInspectorTests : IDisposable
{
    private readonly string _directory = Directory.CreateDirectory(
        Path.Combine(Path.GetTempPath(), "nibras-school-inspect-" + Guid.NewGuid().ToString("N"))).FullName;

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_directory))
            {
                Directory.Delete(_directory, recursive: true);
            }
        }
        catch (IOException)
        {
            // Temp cleanup is best-effort.
        }
        catch (UnauthorizedAccessException)
        {
            // Temp cleanup is best-effort.
        }
    }

    [Fact]
    public async Task V07ListEleveTwoSheetsColonFormsMergedCellsAndCodesProposesOneSchoolWithBothCycles()
    {
        string path = WriteWorkbook("list-eleve.xlsx", workbook =>
        {
            IXLWorksheet collegial = workbook.AddWorksheet("الإعدادي");
            Set(collegial, "C5", "الأكاديمية:");
            collegial.Range("D5:E5").Merge();
            Set(collegial, "D5", "أكاديمية الدار البيضاء سطات");
            Set(collegial, "G5", ":الجماعة");
            Set(collegial, "H5", "أنفا");
            Set(collegial, "C6", ":المديرية الإقليمية");
            collegial.Range("D6:E6").Merge();
            Set(collegial, "D6", "إقليم أنفا");
            Set(collegial, "G6", "المؤسسة:");
            Set(collegial, "H6", "الثانوية التأهيلية التجريبية");
            Set(collegial, "C7", "المستوى:");
            Set(collegial, "D7", "الأولى إعدادي");
            Set(collegial, "G7", "السنة الدراسية:");
            Set(collegial, "H7", "2026/2027");
            Set(collegial, "A11", "رقم التلميذ");
            Set(collegial, "B11", "الاسم الكامل");
            Set(collegial, "A12", "T000000001");
            Set(collegial, "B12", "تلميذ سري تجريبي");

            IXLWorksheet qualifiant = workbook.AddWorksheet("التأهيلي");
            Set(qualifiant, "B2", "رمز المؤسسة:");
            Set(qualifiant, "C2", "001234E");
            Set(qualifiant, "B3", "الأكاديمية");
            Set(qualifiant, "C3", "أكاديمية الدار البيضاء سطات");
            Set(qualifiant, "B4", "المديرية الإقليمية:");
            Set(qualifiant, "C4", "أنفا");
            Set(qualifiant, "B5", ":الجماعة");
            Set(qualifiant, "C5", "أنفا");
            Set(qualifiant, "B6", "المؤسسة");
            Set(qualifiant, "C6", "الثانوية التأهيلية التجريبية");
            Set(qualifiant, "B8", "المستوى: الأولى باكالوريا");
        });

        SchoolIdentityFileProposal proposal = await new SchoolIdentityFileInspector().Inspect(path);

        Assert.Equal(SchoolIdentityFileKind.ListEleveWorkbook, proposal.FileKind);
        Assert.Equal("001234E", proposal.SchoolCode);
        Assert.Equal("الثانوية التأهيلية التجريبية", proposal.SchoolName);
        Assert.Equal("أكاديمية الدار البيضاء سطات", proposal.Academy);
        Assert.Equal("إقليم أنفا", proposal.Directorate);
        Assert.Equal("أنفا", proposal.Commune);
        Assert.Equal(["secondary_collegial", "secondary_qualifiant"], proposal.Cycles);
        Assert.Empty(proposal.Conflicts);
        Assert.False(proposal.HasConflicts);

        SchoolIdentityCandidate directorate = Assert.Single(proposal.DirectorateProvenance.Candidates);
        Assert.Equal("انفا", directorate.NormalizedValue);
        Assert.Equal(2, directorate.Sources.Count);
        Assert.Equal("الإعدادي", directorate.Sources[0].SheetName);
        Assert.Equal("التأهيلي", directorate.Sources[1].SheetName);
        Assert.Equal("إقليم أنفا", directorate.Sources[0].Detail);
        Assert.Equal("أنفا", directorate.Sources[1].Detail);

        SchoolIdentityCandidate code = Assert.Single(proposal.SchoolCodeProvenance.Candidates);
        Assert.Equal(SchoolIdentitySourceKind.ListEleveHeaderValue, code.Sources[0].Kind);
        Assert.Equal("التأهيلي", code.Sources[0].SheetName);
        Assert.Equal("C2", code.Sources[0].CellAddress);

        Assert.Equal(2, proposal.CyclesProvenance.Candidates.Count);
        Assert.Equal(
            "الأولى إعدادي",
            proposal.CyclesProvenance.Candidates[0].Sources[0].Detail);
        Assert.Equal(
            "الأولى باكالوريا",
            proposal.CyclesProvenance.Candidates[1].Sources[0].Detail);
        Assert.DoesNotContain(
            "تلميذ سري تجريبي",
            JsonSerializer.Serialize(proposal),
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task V07ListEleveQualifyingWordInSchoolNameNeitherAddsNorRemovesCycles()
    {
        string path = WriteWorkbook("one-cycle.xlsx", workbook =>
        {
            IXLWorksheet sheet = workbook.AddWorksheet("ورقة أولى");
            Set(sheet, "B2", "الأكاديمية:");
            Set(sheet, "C2", "أكاديمية الاختبار");
            Set(sheet, "B3", "المؤسسة:");
            Set(sheet, "C3", "الثانوية التأهيلية التجريبية");
            Set(sheet, "B4", "المستوى:");
            Set(sheet, "C4", "الأولى إعدادي");

            IXLWorksheet unknownLevel = workbook.AddWorksheet("ورقة ثانية");
            Set(unknownLevel, "B2", "الأكاديمية:");
            Set(unknownLevel, "C2", "أكاديمية الاختبار");
            Set(unknownLevel, "B3", "المؤسسة:");
            Set(unknownLevel, "C3", "الثانوية التأهيلية التجريبية");
            Set(unknownLevel, "B4", "المستوى:");
            Set(unknownLevel, "C4", "مستوى خاص بالمؤسسة");
        });

        SchoolIdentityFileProposal proposal = await new SchoolIdentityFileInspector().Inspect(path);

        Assert.Equal(["secondary_collegial"], proposal.Cycles);
        Assert.Empty(proposal.Conflicts);
        Assert.Null(proposal.SchoolCode);
        Assert.Equal(SchoolIdentityFieldState.Missing, proposal.SchoolCodeProvenance.State);
        Assert.Null(proposal.Directorate);
        Assert.Equal(SchoolIdentityFieldState.Missing, proposal.DirectorateProvenance.State);
        Assert.Null(proposal.Commune);
        Assert.Equal(SchoolIdentityFieldState.Missing, proposal.CommuneProvenance.State);
    }

    [Fact]
    public async Task V07RhXmlAgreedActivityCodeAndBoundCyclesIgnoresLastEtabCentreFormFileNameAndLookupCycles()
    {
        string xml = """
            <DsAgentExport xmlns="http://tempuri.org/DsAgentExport.xsd">
              <NewDataSet>
                <R_CYCLE><CD_CYCLE>00</CD_CYCLE><LA_CYCLE>التعليم الأولي</LA_CYCLE></R_CYCLE>
                <R_CYCLE><CD_CYCLE>10</CD_CYCLE><LA_CYCLE>الابتدائي</LA_CYCLE></R_CYCLE>
                <R_CYCLE><CD_CYCLE>2A</CD_CYCLE><LA_CYCLE>التعليم الثانوي الإعدادي</LA_CYCLE></R_CYCLE>
                <R_CYCLE><CD_CYCLE>3A</CD_CYCLE><LA_CYCLE>التعليم الثانوي التأهيلي</LA_CYCLE></R_CYCLE>
                <R_CYCLE><CD_CYCLE>4A</CD_CYCLE><LA_CYCLE>أقسام تحضيرية</LA_CYCLE></R_CYCLE>
                <R_CYCLE><CD_CYCLE>99</CD_CYCLE><LA_CYCLE>ذوو احتياجات خاصة</LA_CYCLE></R_CYCLE>
                <R_CentreForm><NOM_ETABL>مركز تكوين الأساتذة التجريبي</NOM_ETABL></R_CentreForm>
                <DATAIDENTIFPERSONNEL>
                  <PPR>777000111</PPR><NOMA>شخص سري تجريبي واحد</NOMA><CD_LAST_ETAB>99999Z</CD_LAST_ETAB>
                </DATAIDENTIFPERSONNEL>
                <ACTIVITE><CD_ETAB>001234E</CD_ETAB><CD_CYCLE>2A</CD_CYCLE></ACTIVITE>
                <ACTIVITE><CD_ETAB>001234E</CD_ETAB><CD_CYCLE>3A</CD_CYCLE></ACTIVITE>
                <ACTIVITE><CD_ETAB>001234E</CD_ETAB><CD_CYCLE> </CD_CYCLE></ACTIVITE>
                <ACTIVITE><CD_ETAB>001234E</CD_ETAB><CD_CYCLE>99</CD_CYCLE></ACTIVITE>
                <ACTIVITE><CD_ETAB> </CD_ETAB><CD_CYCLE>00</CD_CYCLE></ACTIVITE>
              </NewDataSet>
            </DsAgentExport>
            """;
        string path = await WriteXmlAsync("99999Z_20260101.xml", xml);

        SchoolIdentityFileProposal proposal = await new SchoolIdentityFileInspector().Inspect(path);

        Assert.Equal(SchoolIdentityFileKind.RhXml, proposal.FileKind);
        Assert.Equal("001234E", proposal.SchoolCode);
        Assert.Null(proposal.SchoolName);
        Assert.Null(proposal.Academy);
        Assert.Null(proposal.Directorate);
        Assert.Null(proposal.Commune);
        Assert.Equal(["secondary_collegial", "secondary_qualifiant"], proposal.Cycles);
        Assert.Empty(proposal.Conflicts);

        SchoolIdentityCandidate code = Assert.Single(proposal.SchoolCodeProvenance.Candidates);
        Assert.Equal(SchoolIdentitySourceKind.RhActiviteSchoolCode, code.Sources[0].Kind);
        Assert.Equal("ACTIVITE/CD_ETAB", code.Sources[0].XmlPath);
        Assert.Equal("activities=4", code.Sources[0].Detail);
        Assert.Equal(
            "2A",
            proposal.CyclesProvenance.Candidates[0].Sources[0].Detail);

        string serialized = JsonSerializer.Serialize(proposal);
        Assert.DoesNotContain("شخص سري تجريبي واحد", serialized, StringComparison.Ordinal);
        Assert.DoesNotContain("777000111", serialized, StringComparison.Ordinal);
        Assert.DoesNotContain("99999Z", serialized, StringComparison.Ordinal);
        Assert.DoesNotContain("مركز تكوين الأساتذة التجريبي", serialized, StringComparison.Ordinal);
    }

    [Fact]
    public async Task V07RhXmlOnlyEmployeesLastSchoolIsNotSelectedAsSchoolCode()
    {
        string xml = """
            <DsAgentExport xmlns="http://tempuri.org/DsAgentExport.xsd">
              <NewDataSet>
                <DATAIDENTIFPERSONNEL>
                  <PPR>777000222</PPR><NOMA>شخص سري تجريبي اثنان</NOMA><CD_LAST_ETAB>99999Z</CD_LAST_ETAB>
                </DATAIDENTIFPERSONNEL>
                <ACTIVITE><CD_ETAB> </CD_ETAB><CD_CYCLE>2A</CD_CYCLE></ACTIVITE>
              </NewDataSet>
            </DsAgentExport>
            """;
        string path = await WriteXmlAsync("rh-no-code.xml", xml);

        SchoolIdentityFileProposal proposal = await new SchoolIdentityFileInspector().Inspect(path);

        Assert.Null(proposal.SchoolCode);
        Assert.Equal(SchoolIdentityFieldState.Missing, proposal.SchoolCodeProvenance.State);
        Assert.Empty(proposal.Cycles);
        Assert.Empty(proposal.Conflicts);
        Assert.DoesNotContain("99999Z", JsonSerializer.Serialize(proposal), StringComparison.Ordinal);
    }

    [Fact]
    public async Task V08RhXmlMultipleActivityCodesMajorityIsNotSelected()
    {
        string xml = """
            <DsAgentExport xmlns="http://tempuri.org/DsAgentExport.xsd">
              <NewDataSet>
                <DATAIDENTIFPERSONNEL><PPR>777000333</PPR><CD_LAST_ETAB>001234E</CD_LAST_ETAB></DATAIDENTIFPERSONNEL>
                <ACTIVITE><CD_ETAB>001234E</CD_ETAB><CD_CYCLE>2A</CD_CYCLE></ACTIVITE>
                <ACTIVITE><CD_ETAB>001234E</CD_ETAB><CD_CYCLE>2A</CD_CYCLE></ACTIVITE>
                <ACTIVITE><CD_ETAB>001234E</CD_ETAB><CD_CYCLE>2A</CD_CYCLE></ACTIVITE>
                <ACTIVITE><CD_ETAB>009999E</CD_ETAB><CD_CYCLE>3A</CD_CYCLE></ACTIVITE>
              </NewDataSet>
            </DsAgentExport>
            """;
        string path = await WriteXmlAsync("rh-two-codes.xml", xml);

        SchoolIdentityFileProposal proposal = await new SchoolIdentityFileInspector().Inspect(path);

        Assert.Null(proposal.SchoolCode);
        Assert.Empty(proposal.Cycles);
        Assert.Equal(SchoolIdentityFieldState.Conflicting, proposal.SchoolCodeProvenance.State);

        SchoolIdentityFieldConflict conflict = Assert.Single(proposal.Conflicts);
        Assert.Equal(SchoolIdentityFields.SchoolCode, conflict.Field);
        Assert.Equal(SchoolIdentityConflictCodes.MultipleActivitySchoolCodes, conflict.Code);
        Assert.Equal(
            ["001234E", "009999E"],
            conflict.Candidates.Select(candidate => candidate.Value).ToArray());
    }

    [Fact]
    public async Task V08ListEleveSheetsWithDifferentSchoolNamesConflictWithoutSilentPick()
    {
        string path = WriteWorkbook("conflicting-names.xlsx", workbook =>
        {
            WriteSimpleSheet(workbook.AddWorksheet("ورقة أولى"), "ثانوية الأمل التجريبية", "الأولى إعدادي");
            WriteSimpleSheet(workbook.AddWorksheet("ورقة ثانية"), "ثانوية النور التجريبية", "الأولى باكالوريا");
        });

        SchoolIdentityFileProposal proposal = await new SchoolIdentityFileInspector().Inspect(path);

        Assert.Null(proposal.SchoolName);
        Assert.Equal(SchoolIdentityFieldState.Conflicting, proposal.SchoolNameProvenance.State);
        Assert.Equal("أكاديمية الاختبار", proposal.Academy);
        Assert.Equal(["secondary_collegial", "secondary_qualifiant"], proposal.Cycles);

        SchoolIdentityFieldConflict conflict = Assert.Single(proposal.Conflicts);
        Assert.Equal(SchoolIdentityFields.SchoolName, conflict.Field);
        Assert.Equal(SchoolIdentityConflictCodes.MultipleValues, conflict.Code);
        Assert.Equal(
            ["ثانوية الأمل التجريبية", "ثانوية النور التجريبية"],
            conflict.Candidates.Select(candidate => candidate.Value).ToArray());
        Assert.Equal("ورقة أولى", conflict.Candidates[0].Sources[0].SheetName);
        Assert.Equal("ورقة ثانية", conflict.Candidates[1].Sources[0].SheetName);
    }

    [Fact]
    public async Task V08ListEleveTransferStyleOtherSchoolInDataRowsIsNotProposed()
    {
        string path = WriteWorkbook("transfer-style.xlsx", workbook =>
        {
            IXLWorksheet sheet = workbook.AddWorksheet("ListEleveRecus");
            Set(sheet, "D2", "لائحة التحويلات (الوافدون)");
            Set(sheet, "C5", "الأكاديمية:");
            Set(sheet, "D5", "أكاديمية الاختبار");
            Set(sheet, "F6", "المؤسسة:");
            Set(sheet, "G6", "ثانوية المستقبل التجريبية");
            Set(sheet, "C7", "المستوى:");
            Set(sheet, "D7", "الأولى إعدادي");
            Set(sheet, "A10", "رقم التلميذ");
            Set(sheet, "F10", "المؤسسة الأصلية");
            Set(sheet, "G10", "م. الإقليمية الأصلية");
            Set(sheet, "H10", "الأكاديمية الأصلية");
            Set(sheet, "A11", "T000000001");
            Set(sheet, "F11", "المؤسسة الأخرى التجريبية");
            Set(sheet, "G11", "مديرية أخرى تجريبية");
            Set(sheet, "H11", "أكاديمية أخرى تجريبية");
        });

        SchoolIdentityFileProposal proposal = await new SchoolIdentityFileInspector().Inspect(path);

        Assert.Equal("ثانوية المستقبل التجريبية", proposal.SchoolName);
        Assert.Equal("أكاديمية الاختبار", proposal.Academy);
        Assert.Null(proposal.Directorate);
        Assert.Equal(["secondary_collegial"], proposal.Cycles);
        Assert.Empty(proposal.Conflicts);

        string serialized = JsonSerializer.Serialize(proposal);
        Assert.DoesNotContain("المؤسسة الأخرى التجريبية", serialized, StringComparison.Ordinal);
        Assert.DoesNotContain("مديرية أخرى تجريبية", serialized, StringComparison.Ordinal);
        Assert.DoesNotContain("أكاديمية أخرى تجريبية", serialized, StringComparison.Ordinal);
    }

    [Fact]
    public async Task V08ListEleveDirectoratesDifferBeyondRegionPrefixConflict()
    {
        string path = WriteWorkbook("conflicting-directorates.xlsx", workbook =>
        {
            WriteSimpleSheet(
                workbook.AddWorksheet("ورقة أولى"),
                "ثانوية الاختبار التجريبية",
                "الأولى إعدادي",
                directorate: "أنفا");
            WriteSimpleSheet(
                workbook.AddWorksheet("ورقة ثانية"),
                "ثانوية الاختبار التجريبية",
                "الأولى إعدادي",
                directorate: "عين الشق");
        });

        SchoolIdentityFileProposal proposal = await new SchoolIdentityFileInspector().Inspect(path);

        Assert.Null(proposal.Directorate);
        Assert.Equal(SchoolIdentityFieldState.Conflicting, proposal.DirectorateProvenance.State);

        SchoolIdentityFieldConflict conflict = Assert.Single(proposal.Conflicts);
        Assert.Equal(SchoolIdentityFields.Directorate, conflict.Field);
        Assert.Equal(
            ["انفا", "عين الشق"],
            conflict.Candidates.Select(candidate => candidate.NormalizedValue).ToArray());
    }

    [Fact]
    public async Task V07RejectsUnsupportedFilesWrongXmlRootAndHonorsCancellation()
    {
        var inspector = new SchoolIdentityFileInspector();
        string workbookPath = WriteWorkbook("supported.xlsx", workbook =>
        {
            IXLWorksheet sheet = workbook.AddWorksheet("ورقة");
            Set(sheet, "A1", "تجريبي");
        });
        string xmlPath = await WriteXmlAsync(
            "supported.xml",
            "<DsAgentExport xmlns=\"http://tempuri.org/DsAgentExport.xsd\"><NewDataSet /></DsAgentExport>");
        string csvPath = Path.Combine(_directory, "unsupported.csv");
        await File.WriteAllTextAsync(csvPath, "a,b");
        string wrongRootPath = await WriteXmlAsync("wrong.xml", "<Other />");
        string lockPath = Path.Combine(_directory, "~$supported.xlsx");
        await File.WriteAllTextAsync(lockPath, string.Empty);

        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => inspector.Inspect(workbookPath, cancellation.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => inspector.Inspect(xmlPath, cancellation.Token));
        await Assert.ThrowsAsync<InvalidDataException>(() => inspector.Inspect(csvPath));
        await Assert.ThrowsAsync<ImportTemplateException>(() => inspector.Inspect(wrongRootPath));
        await Assert.ThrowsAsync<InvalidDataException>(() => inspector.Inspect(lockPath));
        await Assert.ThrowsAsync<FileNotFoundException>(
            () => inspector.Inspect(Path.Combine(_directory, "missing.xlsx")));
    }

    private string WriteWorkbook(string fileName, Action<XLWorkbook> build)
    {
        string path = Path.Combine(_directory, fileName);
        using var workbook = new XLWorkbook();
        build(workbook);
        workbook.SaveAs(path);
        return path;
    }

    private async Task<string> WriteXmlAsync(string fileName, string xml)
    {
        string path = Path.Combine(_directory, fileName);
        await File.WriteAllTextAsync(path, xml);
        return path;
    }

    private static void WriteSimpleSheet(
        IXLWorksheet sheet,
        string schoolName,
        string level,
        string? directorate = null)
    {
        Set(sheet, "B2", "الأكاديمية:");
        Set(sheet, "C2", "أكاديمية الاختبار");
        if (directorate is not null)
        {
            Set(sheet, "B3", "المديرية:");
            Set(sheet, "C3", directorate);
        }

        Set(sheet, "B4", "المؤسسة:");
        Set(sheet, "C4", schoolName);
        Set(sheet, "B5", "المستوى:");
        Set(sheet, "C5", level);
    }

    private static void Set(IXLWorksheet sheet, string address, string value) =>
        sheet.Cell(address).Value = value;
}
