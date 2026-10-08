// Module entity sets + explicit configuration registration (see OnModelCreating).

using Microsoft.EntityFrameworkCore;
using Pencil2.Domain.Absences;
using Pencil2.Domain.Students;

namespace Pencil2.Infrastructure.Data;

public sealed partial class Pencil2DbContext
{
    public DbSet<Student> Students => Set<Student>();
    public DbSet<StudentFile> StudentFiles => Set<StudentFile>();
    public DbSet<StudentMovement> StudentMovements => Set<StudentMovement>();
    public DbSet<Absence> Absences => Set<Absence>();
    public DbSet<CorrespondenceLetter> CorrespondenceLetters => Set<CorrespondenceLetter>();

    static partial void ConfigureModuleEntities(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfiguration(new StudentEntityConfiguration());
        modelBuilder.ApplyConfiguration(new StudentFileEntityConfiguration());
        modelBuilder.ApplyConfiguration(new StudentMovementEntityConfiguration());
        modelBuilder.ApplyConfiguration(new AbsenceEntityConfiguration());
        modelBuilder.ApplyConfiguration(new CorrespondenceLetterEntityConfiguration());
        modelBuilder.ApplyUtcTextConventions();
    }
}
