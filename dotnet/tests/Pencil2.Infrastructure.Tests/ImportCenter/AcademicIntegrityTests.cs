using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Xunit;

namespace Pencil2.Infrastructure.Tests.ImportCenter;

public sealed class AcademicIntegrityTests
{
    [Fact]
    public async Task DatabaseEnforcesPrimaryScaleInGradesAndUndoHistory()
    {
        await using ImportBatchTestDatabase fixture = await ImportBatchTestDatabase.CreateAsync();
        await using var db = fixture.Open();
        db.Cycles.Add(new Cycle { Code = CycleCodes.Primary, LabelAr = "ابتدائي" });
        db.EducationSubjects.Add(new EducationSubject { SubjectCode = "M", LabelAr = "رياضيات" });
        await db.SaveChangesAsync();
        await db.Database.ExecuteSqlRawAsync("""
            INSERT INTO grades(id,school_year,cycle_code,student_code,subject,grade,created_at,updated_at)
            VALUES (1,'2026/2027','primary','S','M',10,CURRENT_TIMESTAMP,CURRENT_TIMESTAMP);
            INSERT INTO grade_import_batches(id,created_at,cycle_code,file_name,inserted,updated,school_year,subject_code)
            VALUES (1,CURRENT_TIMESTAMP,'primary','fixture',1,0,'2026/2027','M');
            INSERT INTO grade_import_changes(id,batch_id,grade_id,action,new_grade) VALUES (1,1,1,'insert',10);
            """);
        async Task Reject(string sql)
        {
            SqliteException error = await Assert.ThrowsAsync<SqliteException>(() => db.Database.ExecuteSqlRawAsync(sql));
            Assert.Equal(19, error.SqliteErrorCode);
        }

        await Reject("UPDATE grades SET grade = 10.01 WHERE id = 1");
        await Reject("UPDATE grades SET absence = 'justified' WHERE id = 1");
        await Reject("UPDATE grade_import_changes SET new_grade = 11 WHERE id = 1");
        await Reject("INSERT INTO grade_import_changes(batch_id,grade_id,action,old_grade) VALUES(1,1,'update',11)");
        await db.Database.ExecuteSqlRawAsync("UPDATE grades SET grade = NULL, absence = 'justified' WHERE id = 1");
    }
}
