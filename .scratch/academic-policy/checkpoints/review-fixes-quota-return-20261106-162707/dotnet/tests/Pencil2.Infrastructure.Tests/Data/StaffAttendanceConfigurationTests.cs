using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Pencil2.Domain.Teachers;
using Pencil2.Infrastructure.Data;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Data;

public sealed class StaffAttendanceConfigurationTests
{
    private static (Pencil2DbContextFactory Factory, string DbPath) CreateFactory()
    {
        byte[] key = RandomNumberGenerator.GetBytes(32);
        string dbPath = Path.Combine(
            Path.GetTempPath(), $"pencil2-staff-config-{Guid.NewGuid():N}.db");
        return (new Pencil2DbContextFactory(dbPath, () => (byte[])key.Clone(), true), dbPath);
    }

    [Fact]
    public async Task StaffAttendanceWithInvalidTypeOrPeriodThrowsInvalidOperationException()
    {
        var (factory, dbPath) = CreateFactory();
        string nowText = UtcTextValueConverter.ToText(DateTime.UtcNow);
        try
        {
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                IMigrator migrator = db.Database.GetService<IMigrator>();
                await migrator.MigrateAsync();

                await db.Database.ExecuteSqlAsync(
                    $"INSERT INTO staff_attendance (teacher_name, attendance_date, type, absence_period, school_year, created_at, updated_at) VALUES ('Teacher 1', '2025-10-15', 'unsupported_type', 'full_day', '2025/2026', {nowText}, {nowText})");

                InvalidOperationException exType = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
                {
                    await db.StaffAttendanceRecords.ToListAsync();
                });
                Assert.Contains("unsupported_type", exType.Message);

                await db.Database.ExecuteSqlAsync($"DELETE FROM staff_attendance");

                await db.Database.ExecuteSqlAsync(
                    $"INSERT INTO staff_attendance (teacher_name, attendance_date, type, absence_period, school_year, created_at, updated_at) VALUES ('Teacher 2', '2025-10-15', 'absence', 'unsupported_period', '2025/2026', {nowText}, {nowText})");

                InvalidOperationException exPeriod = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
                {
                    await db.StaffAttendanceRecords.ToListAsync();
                });
                Assert.Contains("unsupported_period", exPeriod.Message);
            }
        }
        finally
        {
            TestDb.ClearPool(dbPath);
            try
            {
                File.Delete(dbPath);
            }
            catch (IOException)
            {
            }
        }
    }
}
