using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Pencil2.App.Navigation;
using Pencil2.App.Services;
using Pencil2.App.Timetable;
using Pencil2.App.Teachers;
using Pencil2.App.Teachers.Documents;
using Pencil2.Application.Exams;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Students;
using Pencil2.Domain.Common;
using Pencil2.Infrastructure.Importer;
using Pencil2.Infrastructure.Repositories;
using Xunit;

namespace Pencil2.App.Tests;

public sealed class CompositionTests
{
    [Fact]
    public void DisposablePilotStoresAreOwnedOnceByTheApplicationHost()
    {
        IServiceCollection services = new ServiceCollection().AddPencil2PilotOverrides();
        Type[] stores =
        [
            typeof(Pencil2.App.Services.Pilot.PilotTimetableDataStore), typeof(Pencil2.App.Services.Pilot.PilotTimetableAuditSink),
            typeof(Pencil2.App.Services.Pilot.PilotSubjectAliasStore), typeof(Pencil2.App.Services.Pilot.PilotSectionStore),
            typeof(Pencil2.App.Services.Pilot.PilotFetSectionMappingStore), typeof(Pencil2.App.Services.Pilot.PilotGradeStore),
            typeof(Pencil2.App.Services.Pilot.PilotGradeCorrectionStore), typeof(Pencil2.App.Services.Pilot.PilotGradeTeacherCorrectionStore),
        ];
        foreach (Type store in stores)
        {
            var registration = Assert.Single(services, x => !x.IsKeyedService && x.ImplementationType == store);
            Assert.Equal(ServiceLifetime.Singleton, registration.Lifetime);
        }
    }

    [Fact]
    public void ProductionHostBuildsWithValidationAndResolvesEveryPage()
    {
        string dir = Path.Combine(Path.GetTempPath(), "pencil2-composition-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            using IHost host = AppHostFactory.Create(
            [
                $"--DbPath={Path.Combine(dir, "pencil2.db")}",
                "--Encryption:Enabled=false",
                "--ServerPilot:Enabled=false",
            ]);

            foreach (PageViewEntry entry in PageRegistrations.All)
            {
                object vm = PageViewModelFactory.Create(host.Services, entry.ViewModelType);
                Assert.IsType(entry.ViewModelType, vm);
            }
        }
        finally
        {
            TestDb.ClearPoolsIn(dir);
            try
            {
                Directory.Delete(dir, recursive: true);
            }
            catch (IOException)
            {
                // best effort: the host may still hold a log-file handle briefly
            }
        }
    }

    [Fact]
    public void TeacherPageGraphResolvesFromProductionComposition()
    {
        using TestHost host = new();
        TeacherWorkspaceViewModel vm = host.Services.GetRequiredService<TeacherWorkspaceViewModel>();
        Assert.NotNull(vm);
        using TeachersViewModel directory = ActivatorUtilities.GetServiceOrCreateInstance<TeachersViewModel>(host.Services);
        Assert.NotNull(directory.Workspace);
        Assert.NotNull(host.Services.GetRequiredService<ITeacherDocumentPrintService>());
    }

    [Fact]
    public void HostProviderValidationIsMandatoryInEveryEnvironment()
    {
        ServiceProviderOptions options = new();
        AppHostFactory.ConfigureProviderValidation(options);
        Assert.True(options.ValidateOnBuild);
        Assert.True(options.ValidateScopes);
    }

    [Fact]
    public void NavigationServiceResolvesWithTimetableLeaveGuardFromProductionHost()
    {
        using TestHost host = new();

        Assert.IsType<NavigationService>(
            host.Services.GetRequiredService<INavigationService>());
        Assert.Contains(
            host.Services.GetServices<INavigationLeaveGuard>(),
            guard => guard is TimetableNavigationLeaveGuard);
    }

    [Fact]
    public void ElectronImportTargetIsNotHeldByTheRootProvider()
    {
        using TestHost host = new();
        Assert.DoesNotContain(
            host.Registrations,
            descriptor => descriptor.ServiceType == typeof(SqliteImportTarget));
    }

    [Fact]
    public void SessionSingletonsTakeTransientStoresThroughFactories()
    {
        Type[] sessionParameters = ConstructorParameterTypes(typeof(AppSession));
        Assert.Contains(typeof(Func<IStudentRepository>), sessionParameters);
        Assert.DoesNotContain(typeof(Func<ISchoolIdentityStore>), sessionParameters);
        Assert.DoesNotContain(typeof(IStudentRepository), sessionParameters);
        Assert.DoesNotContain(typeof(ISchoolIdentityStore), sessionParameters);

        // ADR 0004: no local page-role store is registered. The fixed role
        // matrix is the only local authority; only pilot mode adds the
        // bootstrap-backed PilotPageAccessStore (which can only narrow it).
        using TestHost host = new();
        Assert.DoesNotContain(
            host.Registrations,
            descriptor => descriptor.ServiceType == typeof(IPageAccessStore));
    }

    private static Type[] ConstructorParameterTypes(Type type) =>
        [.. type.GetConstructors().Single().GetParameters().Select(parameter => parameter.ParameterType)];

    public static TheoryData<string, Type> Pages()
    {
        TheoryData<string, Type> data = new();
        foreach (PageViewEntry entry in PageRegistrations.All)
        {
            data.Add(entry.PageId, entry.ViewModelType);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Pages))]
    public void EveryRegisteredPageViewModelResolvesFromTheContainer(string pageId, Type viewModelType)
    {
        using TestHost host = new();
        object vm = PageViewModelFactory.Create(host.Services, viewModelType);
        Assert.NotNull(vm);
        Assert.IsType(viewModelType, vm);
        Assert.False(string.IsNullOrEmpty(pageId));
    }

    [Fact]
    public void CycleCodeViewModelsReceiveTheActiveCycleSlot()
    {
        Assert.True(PageViewModelFactory.RequiresCycleCode(typeof(Pencil2.App.Absences.AbsenceWeeklyViewModel)));
        Assert.False(PageViewModelFactory.RequiresCycleCode(typeof(Pencil2.App.Students.StudentsListViewModel)));
    }

    [Fact]
    public void AuditCurrentUserIsTheSessionBackedImplementation()
    {
        using TestHost host = new();
        Assert.IsType<SessionCurrentUser>(host.Services.GetRequiredService<ICurrentUser>());
    }

    [Fact]
    public void CommandErrorsResolveToTheProductionSink()
    {
        using TestHost host = new();
        Assert.IsType<Pencil2.App.Common.Mvvm.CommandErrorSink>(
            host.Services.GetRequiredService<Pencil2.App.Common.Mvvm.ICommandErrorSink>());
    }

    [Fact]
    public void DeadSingleInstanceRegistrationIsGone()
    {
        using TestHost host = new();
        Assert.Null(host.Services.GetService<SingleInstanceService>());
    }

    [Fact]
    public async Task PortsWithoutAdapterFailClosedInsteadOfReturningFakeData()
    {
        using TestHost host = new();
        IExamScheduleService store = host.Services.GetRequiredService<IExamScheduleService>();
        System.Reflection.MethodInfo method = typeof(IExamScheduleService).GetMethods()
            .First(m => typeof(Task).IsAssignableFrom(m.ReturnType));
        object?[] args = method.GetParameters().Select(p =>
            p.ParameterType.IsValueType ? Activator.CreateInstance(p.ParameterType) : null).ToArray();
        Task task = (Task)method.Invoke(store, args)!;
        await Assert.ThrowsAsync<ModuleNotAvailableException>(() => task);
    }

    [Fact]
    public void ModuleNotAvailableExceptionInheritsUserFacingException()
    {
        var ex = new ModuleNotAvailableException("ITestPort");
        Assert.True(ex is Pencil2.Domain.Common.UserFacingException);
        Assert.Equal("MODULE_NOT_AVAILABLE", ex.Code);
        Assert.Equal("ITestPort", ex.Port);
    }
    [Fact]
    public void AppHostFactoryBindsBackupKeepDaysAndKeepPreMigration()
    {
        string dir = Path.Combine(Path.GetTempPath(), "pencil2-cfg-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            using IHost host = AppHostFactory.Create(
            [
                $"--DbPath={Path.Combine(dir, "pencil2.db")}",
                "--Encryption:Enabled=false",
                "--ServerPilot:Enabled=false",
                "--Backup:Keep=7",
                "--Backup:KeepDays=21",
                "--Backup:KeepPreMigration=5",
            ]);

            var backupService = host.Services.GetRequiredService<Pencil2.Infrastructure.Backup.EncryptedBackupService>();
            Assert.Equal(7, backupService.Options.KeepCount);
            Assert.Equal(21, backupService.Options.KeepDailyDays);
            Assert.Equal(5, backupService.Options.KeepPreMigration);
        }
        finally
        {
            TestDb.ClearPoolsIn(dir);
            try
            {
                Directory.Delete(dir, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }
}
