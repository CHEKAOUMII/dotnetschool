using System.Text.Json;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Data;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Staff;
using Pencil2.Application.Teachers;
using Pencil2.Application.Tests.Auth;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Staff;
using Pencil2.Domain.Teachers;
using Xunit;

namespace Pencil2.Application.Tests.Staff;

public sealed class StaffDocumentsServiceTests
{
    private const string Year = "2026/2027";
    private static readonly ActorContext Principal =
        new(1, CycleCodes.Collegial, new HashSet<string>(StringComparer.Ordinal) { Roles.Directeur });

    private sealed class FakeTeacherRepository(params Teacher[] teachers) : ITeacherRepository
    {
        public IReadOnlyList<Teacher> List(string schoolYear, CancellationToken ct = default) =>
            teachers.Where(t => t.SchoolYear == schoolYear).ToArray();

        public Teacher? Find(int id, CancellationToken ct = default) =>
            teachers.FirstOrDefault(t => t.Id == id);

        public int Add(Teacher teacher, CancellationToken ct = default) => throw new NotSupportedException();
        public void Update(Teacher teacher, CancellationToken ct = default) => throw new NotSupportedException();
        public void SoftDelete(int id, CancellationToken ct = default) => throw new NotSupportedException();
        public int SoftDeleteByYear(string schoolYear, CancellationToken ct = default) => throw new NotSupportedException();
        public IReadOnlyList<Teacher> ListActiveForCycle(string schoolYear, string cycleCode, CancellationToken ct = default) => [];
        public void Update(Teacher teacher, DateTime? expectedUpdatedAt, CancellationToken ct = default) => Update(teacher, ct);
    }

    private sealed class FakeCertificateRepository : IWorkCertificateRepository
    {
        public WorkCertificate? LastIssued { get; private set; }

        public Task<IReadOnlyList<WorkCertificate>> ListAsync(string schoolYear, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<WorkCertificate>>([]);

        public Task<int> NextNumberAsync(string schoolYear, CancellationToken ct) =>
            Task.FromResult(1);

        public Task<WorkCertificate> IssueAsync(WorkCertificate certificate, CancellationToken ct)
        {
            LastIssued = certificate;
            return Task.FromResult(certificate);
        }

        public Task RemoveAsync(string schoolYear, IReadOnlyList<int> ids, CancellationToken ct) =>
            Task.CompletedTask;
    }

    private sealed class MemorySettingsStore : ISettingsStore
    {
        public Dictionary<string, string> Values { get; } = new(StringComparer.Ordinal);

        public Task<string?> GetAsync(string key, CancellationToken ct = default) =>
            Task.FromResult(Values.TryGetValue(key, out string? value) ? value : null);

        public Task SetAsync(string key, string value, CancellationToken ct = default)
        {
            Values[key] = value;
            return Task.CompletedTask;
        }
    }

    private sealed class CountingUnitOfWork : IUnitOfWork
    {
        public int ExecuteCalls { get; private set; }

        public Task ExecuteAsync(Func<CancellationToken, Task> work, CancellationToken ct = default)
        {
            ExecuteCalls++;
            return work(ct);
        }

        public Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct = default)
        {
            ExecuteCalls++;
            return work(ct);
        }
    }

    private static (WorkCertificateService CertsService, StaffMinutesService MinutesService, MemorySettingsStore Settings, CountingUnitOfWork Unit, FakeCertificateRepository Certificates)
        CreateServices(ActorContext? actor = null, params Teacher[] teachers)
    {
        var actorProvider = new StubActorProvider(actor ?? Principal);
        var guard = new AcademicWriteGuard(actorProvider, PermissiveSchoolYearCalendarSnapshot.Instance,
            new FixedTestClock(new DateTimeOffset(2026, 11, 1, 10, 0, 0, TimeSpan.Zero)));
        var settings = new MemorySettingsStore();
        var unit = new CountingUnitOfWork();
        var certs = new FakeCertificateRepository();
        var teacherRepo = new FakeTeacherRepository(teachers);
        var certService = new WorkCertificateService(teacherRepo, certs, guard, unit);
        var minutesService = new StaffMinutesService(teacherRepo, settings, guard, unit);
        return (certService, minutesService, settings, unit, certs);
    }

    [Fact]
    public async Task SavingTeachingEntryLayoutDoesNotOverwriteAdministrationEntryLayout()
    {
        var (_, service, _, _, _) = CreateServices();
        var teachingCustom = new StaffMinutesLayout([StaffMinutesColumn.Name, StaffMinutesColumn.Ppr], BlankAddresses: true);
        var adminCustom = new StaffMinutesLayout([StaffMinutesColumn.Name, StaffMinutesColumn.Function, StaffMinutesColumn.Signature], BlankAddresses: false);

        await service.SaveLayoutAsync(Year, StaffMinutesKind.TeachingEntry, teachingCustom, CancellationToken.None);
        await service.SaveLayoutAsync(Year, StaffMinutesKind.AdministrationEntry, adminCustom, CancellationToken.None);

        StaffMinutesLayout? loadedTeaching = await service.LoadLayoutAsync(StaffMinutesKind.TeachingEntry, CancellationToken.None);
        StaffMinutesLayout? loadedAdmin = await service.LoadLayoutAsync(StaffMinutesKind.AdministrationEntry, CancellationToken.None);

        Assert.Equal(teachingCustom.Columns, loadedTeaching?.Columns);
        Assert.Equal(adminCustom.Columns, loadedAdmin?.Columns);
        Assert.Contains(StaffMinutesColumn.Function, loadedAdmin!.Columns);
        Assert.DoesNotContain(StaffMinutesColumn.Function, loadedTeaching!.Columns);
    }

    [Fact]
    public async Task LoadLayoutFallsBackToLegacySharedKeyAndSavesPerKindIndependently()
    {
        var (_, service, settings, _, _) = CreateServices();
        var legacy = new StaffMinutesLayout([StaffMinutesColumn.Name, StaffMinutesColumn.Cin], BlankAddresses: true);
        settings.Values["staffMinutes.entryLayout"] = JsonSerializer.Serialize(legacy);

        StaffMinutesLayout? loadedTeaching = await service.LoadLayoutAsync(StaffMinutesKind.TeachingEntry, CancellationToken.None);
        StaffMinutesLayout? loadedAdmin = await service.LoadLayoutAsync(StaffMinutesKind.AdministrationEntry, CancellationToken.None);

        Assert.Equal(legacy.Columns, loadedTeaching?.Columns);
        Assert.Equal(legacy.Columns, loadedAdmin?.Columns);

        var updatedTeaching = new StaffMinutesLayout([StaffMinutesColumn.Name, StaffMinutesColumn.Signature], BlankAddresses: false);
        await service.SaveLayoutAsync(Year, StaffMinutesKind.TeachingEntry, updatedTeaching, CancellationToken.None);

        Assert.Equal(updatedTeaching.Columns, (await service.LoadLayoutAsync(StaffMinutesKind.TeachingEntry, CancellationToken.None))?.Columns);
        Assert.Equal(legacy.Columns, (await service.LoadLayoutAsync(StaffMinutesKind.AdministrationEntry, CancellationToken.None))?.Columns);
    }

    [Fact]
    public async Task InvalidInputAndUnauthorizedCallsFailBeforeOpeningUnitOfWork()
    {
        var viewer = new ActorContext(2, CycleCodes.Collegial, new HashSet<string>(StringComparer.Ordinal) { Roles.Specialiste });
        var (certService, minutesService, _, unit, _) = CreateServices();
        var (viewerCertService, _, _, viewerUnit, _) = CreateServices(viewer);

        await Assert.ThrowsAsync<BusinessRuleException>(() =>
            certService.IssueCertificateAsync(
                new IssueWorkCertificateRequest(Year, 1, 0, new DateOnly(2026, 11, 1), WorkCertificateLanguage.Arabic),
                CancellationToken.None));
        await Assert.ThrowsAsync<BusinessRuleException>(() =>
            minutesService.SaveLayoutAsync(Year, StaffMinutesKind.TeachingEntry, new StaffMinutesLayout([StaffMinutesColumn.Ppr], false), CancellationToken.None));
        await Assert.ThrowsAsync<AuthorizationException>(() =>
            viewerCertService.RemoveCertificatesAsync(Year, [1], CancellationToken.None));

        Assert.Equal(0, unit.ExecuteCalls);
        Assert.Equal(0, viewerUnit.ExecuteCalls);
    }

    [Fact]
    public async Task IssueCertificateTrimsArabicNameAndStoresNullForWhitespaceFrenchOptionalFields()
    {
        var teacher = new Teacher
        {
            Id = 5,
            SchoolYear = Year,
            FullName = "  سلمى أمين  ",
            FullNameFr = "Salma Amine",
            Active = true,
        };
        var (certService, _, _, _, certs) = CreateServices(teachers: teacher);

        await certService.IssueCertificateAsync(
            new IssueWorkCertificateRequest(Year, 5, 1, new DateOnly(2026, 11, 29), WorkCertificateLanguage.Arabic),
            CancellationToken.None);
        Assert.Equal("سلمى أمين", certs.LastIssued!.EmployeeName);

        await certService.IssueCertificateAsync(
            new IssueWorkCertificateRequest(
                Year, 5, 2, new DateOnly(2026, 11, 29), WorkCertificateLanguage.French,
                new WorkCertificateFrenchDetails("  Salma Amine  ", "   ", "\t")),
            CancellationToken.None);
        Assert.Equal("Salma Amine", certs.LastIssued!.EmployeeName);
        Assert.Null(certs.LastIssued.Cadre);
        Assert.Null(certs.LastIssued.Function);
    }
}
