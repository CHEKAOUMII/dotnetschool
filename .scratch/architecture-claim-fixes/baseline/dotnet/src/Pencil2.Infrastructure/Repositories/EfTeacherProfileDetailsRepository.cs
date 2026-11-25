// EF adapter for the annual teacher personal-form aggregate. Reads include the
// ordered child rows; saves replace child rows atomically and honour the aggregate
// concurrency stamp so an open window cannot silently overwrite another session.
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Teachers;
using Pencil2.Domain.Common;
using Pencil2.Domain.Teachers;
using Pencil2.Infrastructure.Data;

namespace Pencil2.Infrastructure.Repositories;

public sealed class EfTeacherProfileDetailsRepository : ITeacherProfileDetailsRepository
{
    private readonly AmbientDbScope _db;

    public EfTeacherProfileDetailsRepository(
        IDbContextFactory<Pencil2DbContext> factory, AmbientDbScope? ambient = null)
    {
        ArgumentNullException.ThrowIfNull(factory);
        _db = ambient ?? new AmbientDbScope(factory);
    }

    public async Task<TeacherProfileDetailsSnapshot?> GetAsync(
        int teacherId, string schoolYear, CancellationToken ct = default)
    {
        await using DbContextLease lease = _db.Lease();
        TeacherProfileDetails? row = await lease.Context.TeacherProfileDetails
            .AsNoTracking()
            .Include(x => x.Qualifications)
            .Include(x => x.ServiceHistory)
            .FirstOrDefaultAsync(x => x.TeacherId == teacherId && x.SchoolYear == schoolYear, ct)
            .ConfigureAwait(false);
        return row is null ? null : ToSnapshot(row);
    }
    public async Task<TeacherProfileDetailsSnapshot> SaveAsync(
        TeacherProfileSaveRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        TeacherProfileDetails? row = await context.TeacherProfileDetails
            .Include(x => x.Qualifications)
            .Include(x => x.ServiceHistory)
            .FirstOrDefaultAsync(x => x.TeacherId == request.TeacherId
                && x.SchoolYear == request.SchoolYear, ct)
            .ConfigureAwait(false);
        if (request.ExpectAbsent && row is not null)
        {
            throw new BusinessRuleException("تم إنشاء بيانات الملف في جلسة أخرى", "CONCURRENT_CHANGE");
        }
        if (row is null)
        {
            if (request.ExpectedUpdatedAt is not null)
            {
                throw new BusinessRuleException("تم حذف بيانات الملف في جلسة أخرى", "CONCURRENT_CHANGE");
            }
            row = new TeacherProfileDetails
            {
                TeacherId = request.TeacherId,
                SchoolYear = request.SchoolYear,
            };
            context.TeacherProfileDetails.Add(row);
        }
        else if (request.ExpectedUpdatedAt is { } expected && row.UpdatedAt != expected)
        {
            throw new BusinessRuleException("تم تعديل بيانات الملف في جلسة أخرى", "CONCURRENT_CHANGE");
        }

        if (row.Id != 0)
        {
            context.TeacherQualifications.RemoveRange(row.Qualifications);
            context.TeacherPostingRecords.RemoveRange(row.ServiceHistory);
        }
        Apply(row, request);
        try
        {
            if (request.ExpectedUpdatedAt is { } stamp)
            {
                context.Entry(row).Property(x => x.UpdatedAt).OriginalValue = stamp;
            }
            if (row.Id != 0)
            {
                // Child-only edits must still stamp the aggregate and write its audit row.
                context.Entry(row).Property(x => x.UpdatedAt).IsModified = true;
            }
            await context.SaveChangesAsync(ct).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            throw new BusinessRuleException("تم تعديل بيانات الملف في جلسة أخرى", "CONCURRENT_CHANGE", ex);
        }
        return ToSnapshot(row);
    }
    private static void Apply(TeacherProfileDetails row, TeacherProfileSaveRequest request)
    {
        TeacherProfileDetailsData d = request.Data;
        row.Nationality = d.Nationality;
        row.SalaryScale = d.SalaryScale;
        row.InstitutionAppointmentDate = d.InstitutionAppointmentDate;
        row.LastAcademicQualificationType = d.LastAcademicQualificationType;
        row.LastAcademicQualificationTitle = d.LastAcademicQualificationTitle;
        row.LastAcademicQualificationSpecialty = d.LastAcademicQualificationSpecialty;
        row.LastAcademicQualificationInstitution = d.LastAcademicQualificationInstitution;
        row.LastAcademicQualificationYear = d.LastAcademicQualificationYear;
        row.LastProfessionalQualificationTitle = d.LastProfessionalQualificationTitle;
        row.LastProfessionalQualificationSpecialty = d.LastProfessionalQualificationSpecialty;
        row.LastProfessionalQualificationInstitution = d.LastProfessionalQualificationInstitution;
        row.LastProfessionalQualificationYear = d.LastProfessionalQualificationYear;
        row.InspectionScore = d.InspectionScore;
        row.InspectionYear = d.InspectionYear;
        row.AdministrativeScore = d.AdministrativeScore;
        row.ChildrenCount = d.ChildrenCount;
        row.SpouseWorksInMinistry = d.SpouseWorksInMinistry;
        row.SpousePpr = d.SpousePpr;
        row.WeeklySupportHours = d.WeeklySupportHours;
        row.WeeklyActivityHours = d.WeeklyActivityHours;
        row.SupportNote = d.SupportNote;
        row.ActivityNote = d.ActivityNote;
        row.ReferenceWeeklyHours = d.ReferenceWeeklyHours;
        row.Notes = d.Notes;
        if (row.Id != 0)
        {
            row.Qualifications.Clear();
            row.ServiceHistory.Clear();
        }
        int order = 0;
        foreach (TeacherQualificationEntry q in request.Qualifications)
        {
            row.Qualifications.Add(new TeacherQualification
            {
                Kind = q.Kind,
                Title = q.Title,
                Specialty = q.Specialty,
                AwardingInstitution = q.AwardingInstitution,
                Year = q.Year,
                SortOrder = order++,
            });
        }
        order = 0;
        foreach (TeacherServiceEntry s in request.ServiceHistory)
        {
            row.ServiceHistory.Add(new TeacherPostingRecord
            {
                Task = s.Task,
                Institution = s.Institution,
                Locality = s.Locality,
                Directorate = s.Directorate,
                FromDate = s.FromDate,
                ToDate = s.ToDate,
                SortOrder = order++,
            });
        }
    }
    private static TeacherProfileDetailsSnapshot ToSnapshot(TeacherProfileDetails row) => new(
        row.TeacherId,
        row.SchoolYear,
        new TeacherProfileDetailsData
        {
            Nationality = row.Nationality,
            SalaryScale = row.SalaryScale,
            InstitutionAppointmentDate = row.InstitutionAppointmentDate,
            LastAcademicQualificationType = row.LastAcademicQualificationType,
            LastAcademicQualificationTitle = row.LastAcademicQualificationTitle,
            LastAcademicQualificationSpecialty = row.LastAcademicQualificationSpecialty,
            LastAcademicQualificationInstitution = row.LastAcademicQualificationInstitution,
            LastAcademicQualificationYear = row.LastAcademicQualificationYear,
            LastProfessionalQualificationTitle = row.LastProfessionalQualificationTitle,
            LastProfessionalQualificationSpecialty = row.LastProfessionalQualificationSpecialty,
            LastProfessionalQualificationInstitution = row.LastProfessionalQualificationInstitution,
            LastProfessionalQualificationYear = row.LastProfessionalQualificationYear,
            InspectionScore = row.InspectionScore,
            InspectionYear = row.InspectionYear,
            AdministrativeScore = row.AdministrativeScore,
            ChildrenCount = row.ChildrenCount,
            SpouseWorksInMinistry = row.SpouseWorksInMinistry,
            SpousePpr = row.SpousePpr,
            WeeklySupportHours = row.WeeklySupportHours,
            WeeklyActivityHours = row.WeeklyActivityHours,
            SupportNote = row.SupportNote,
            ActivityNote = row.ActivityNote,
            ReferenceWeeklyHours = row.ReferenceWeeklyHours,
            Notes = row.Notes,
        },
        row.Qualifications.OrderBy(q => q.SortOrder).ThenBy(q => q.Id)
            .Select(q => new TeacherQualificationEntry(q.Kind, q.Title, q.Specialty, q.AwardingInstitution, q.Year)).ToList(),
        row.ServiceHistory.OrderBy(s => s.SortOrder).ThenBy(s => s.Id)
            .Select(s => new TeacherServiceEntry(s.Task, s.Institution, s.Locality, s.Directorate, s.FromDate, s.ToDate)).ToList(),
        row.UpdatedAt);
}
