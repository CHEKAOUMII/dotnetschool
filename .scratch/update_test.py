import os

path = os.path.abspath(r"dotnet\tests\Pencil2.Infrastructure.Tests\Importer\ElectronImportEndToEndTests.cs")
with open(path, "r", encoding="utf-8") as f:
    content = f.read()

content_norm = content.replace("\r\n", "\n")

if "using Pencil2.Domain.Grading;" not in content_norm:
    content_norm = content_norm.replace(
        "using Pencil2.Domain.Lookups;\n",
        "using Pencil2.Domain.Lookups;\nusing Pencil2.Domain.Grading;\n"
    )

old_part = """    [Fact]
    public async Task ImportReportsGradeBackfillFailure()
    {
        string source = CreateSyntheticSourceWithDatedAbsences(withValidGrade: true);
        string targetDb = Path.Combine(_dir, "fail-grade-" + Guid.NewGuid().ToString("N") + ".db");
        Pencil2DbContextFactory factory = new(targetDb, () => (byte[])_key.Clone(), true);
        await using (Pencil2DbContext migrate = factory.CreateDbContext())
        {
            await migrate.Database.MigrateAsync();
            await SeedLookupParentsAsync(migrate);
            await migrate.Database.ExecuteSqlRawAsync(
                "CREATE TRIGGER fail_grades BEFORE UPDATE ON grades BEGIN SELECT RAISE(ABORT, 'boom'); END;");
        }"""

new_part = """    [Fact]
    public async Task ImportReportsGradeBackfillFailure()
    {
        string source = CreateSyntheticSource();
        string targetDb = Path.Combine(_dir, "fail-grade-" + Guid.NewGuid().ToString("N") + ".db");
        Pencil2DbContextFactory factory = new(targetDb, () => (byte[])_key.Clone(), true);
        await using (Pencil2DbContext migrate = factory.CreateDbContext())
        {
            await migrate.Database.MigrateAsync();
            await SeedLookupParentsAsync(migrate);
            migrate.Grades.Add(new GradeRecord
            {
                StudentCode = "A1",
                SchoolYear = "2025/2026",
                CycleCode = "secondary_collegial",
                Subject = "الرياضيات-ف1",
                SubjectCode = null,
                Semester = "S1"
            });
            await migrate.SaveChangesAsync();
            await migrate.Database.ExecuteSqlRawAsync(
                "CREATE TRIGGER fail_grades BEFORE UPDATE ON grades BEGIN SELECT RAISE(ABORT, 'boom'); END;");
        }"""

if old_part in content_norm:
    content_norm = content_norm.replace(old_part, new_part)
    with open(path, "wb") as f:
        f.write(content_norm.replace("\n", "\r\n").encode("utf-8"))
    print("SUCCESS")
else:
    print("NOT FOUND")
