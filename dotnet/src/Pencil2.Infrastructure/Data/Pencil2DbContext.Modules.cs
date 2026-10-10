// Module entity sets + explicit configuration registration (see OnModelCreating).

using Microsoft.EntityFrameworkCore;
using Pencil2.Domain.Absences;
using Pencil2.Domain.Identity;
using Pencil2.Domain.Students;

namespace Pencil2.Infrastructure.Data;

public sealed partial class Pencil2DbContext
{
    public DbSet<Student> Students => Set<Student>();
    public DbSet<StudentFile> StudentFiles => Set<StudentFile>();
    public DbSet<StudentMovement> StudentMovements => Set<StudentMovement>();
    public DbSet<Absence> Absences => Set<Absence>();
    public DbSet<CorrespondenceLetter> CorrespondenceLetters => Set<CorrespondenceLetter>();

    public DbSet<UserAccount> Users => Set<UserAccount>();
    public DbSet<UserCycleAccessRow> UserCycleAccess => Set<UserCycleAccessRow>();
    public DbSet<SettingRow> Settings => Set<SettingRow>();
    public DbSet<SchoolIdentityRow> SchoolIdentity => Set<SchoolIdentityRow>();
    public DbSet<PageRoleAccessRow> PageRoleAccess => Set<PageRoleAccessRow>();
    public DbSet<LoginAttemptRow> LoginAttempts => Set<LoginAttemptRow>();

    static partial void ConfigureModuleEntities(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfiguration(new StudentEntityConfiguration());
        modelBuilder.ApplyConfiguration(new StudentFileEntityConfiguration());
        modelBuilder.ApplyConfiguration(new StudentMovementEntityConfiguration());
        modelBuilder.ApplyConfiguration(new AbsenceEntityConfiguration());
        modelBuilder.ApplyConfiguration(new CorrespondenceLetterEntityConfiguration());
        modelBuilder.ApplyConfiguration(new UserAccountConfiguration());
        modelBuilder.ApplyConfiguration(new UserCycleAccessConfiguration());
        modelBuilder.ApplyConfiguration(new SettingRowConfiguration());
        modelBuilder.ApplyConfiguration(new SchoolIdentityRowConfiguration());
        modelBuilder.ApplyConfiguration(new PageRoleAccessConfiguration());
        modelBuilder.ApplyConfiguration(new LoginAttemptConfiguration());
        modelBuilder.ApplyUtcTextConventions();
    }
}
