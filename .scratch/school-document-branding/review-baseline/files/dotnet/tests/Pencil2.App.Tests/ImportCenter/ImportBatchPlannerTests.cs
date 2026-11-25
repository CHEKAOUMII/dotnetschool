using Pencil2.App.ImportCenter;
using Pencil2.Application.ImportCenter.NotesCc;
using Xunit;

namespace Pencil2.App.Tests.ImportCenter;

/// <summary>Task 9.1: the batch file filter keeps only real .xlsx exports.</summary>
public sealed class ImportBatchPlannerTests : IDisposable
{
    private readonly string _folder = Path.Combine(
        Path.GetTempPath(), $"pencil2-planner-{Guid.NewGuid():N}");

    public ImportBatchPlannerTests() => Directory.CreateDirectory(_folder);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_folder, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public void FilterPathsKeepsXlsxAndSkipsLockAndOtherFiles()
    {
        string xlsx = Create("notes.XLSX", "root");
        string lockFile = Create("~$notes.xlsx", "root");
        string xls = Create("notes.xls", "root");
        string csv = Create("notes.csv", "root");

        IReadOnlyList<string> paths = ImportBatchPlanner.FilterPaths(
            [xlsx, lockFile, xls, csv, xlsx.ToUpperInvariant(), "  "]);

        Assert.Equal([xlsx], paths);
    }

    [Fact]
    public void CollectFolderHonoursTheSubfolderToggle()
    {
        string top = Create("top.xlsx", "root");
        string nested = Create("nested.xlsx", "nested");
        Create("ignored.txt", "nested");

        IReadOnlyList<string> topOnly = ImportBatchPlanner.CollectFolder(_folder, includeSubfolders: false);
        IReadOnlyList<string> all = ImportBatchPlanner.CollectFolder(_folder, includeSubfolders: true);

        Assert.Equal([top], topOnly);
        Assert.Equal(2, all.Count);
        Assert.Contains(top, all);
        Assert.Contains(nested, all);
    }

    [Fact]
    public void ResolveTimestampPrefersTheExportSuffixThenTheModificationTime()
    {
        string named = Create("notes_1APIC-1_0019_02102024153045.xlsx", "root");
        string unnamed = Create("notes.xlsx", "root");
        File.SetLastWriteTime(unnamed, new DateTime(2024, 10, 1, 8, 30, 0));

        Assert.Equal(new DateTime(2024, 10, 2, 15, 30, 45), ImportBatchPlanner.ResolveTimestamp(named));
        Assert.Equal(new DateTime(2024, 10, 1, 8, 30, 0), ImportBatchPlanner.ResolveTimestamp(unnamed));
    }

    [Fact]
    public void DuplicateKeyIgnoresHashDecorationAndNormalizesTheSubject()
    {
        NotesCcIdentity plain = Identity("0019", "1APIC-1", "الدورة الأولى");
        NotesCcIdentity decorated = Identity("#0019#", "1apic-1", "الدورة الاولى");

        Assert.Equal(
            ImportBatchPlanner.DuplicateKey(plain),
            ImportBatchPlanner.DuplicateKey(decorated));
    }

    private string Create(string fileName, string relativeFolder)
    {
        string folder = relativeFolder == "root" ? _folder : Path.Combine(_folder, relativeFolder);
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, fileName);
        File.WriteAllText(path, "synthetic");
        return path;
    }

    private static NotesCcIdentity Identity(string subjectCode, string section, string session) =>
        new(
            SchoolCode: "INST1",
            ClassId: "CLASS1",
            TeachingType: "1",
            SubjectCode: subjectCode,
            YearId: "17",
            LevelCode: "2AC",
            SchoolName: "Synthetic School",
            LevelLabel: "الثانية إعدادي",
            Section: section,
            TeacherName: "Synthetic Teacher",
            Session: session,
            SubjectLabel: "الرياضيات",
            YearLabel: "2024/2025");
}
