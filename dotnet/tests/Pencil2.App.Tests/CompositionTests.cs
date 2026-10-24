using Microsoft.Extensions.DependencyInjection;
using Pencil2.App.Navigation;
using Pencil2.App.Services;
using Pencil2.Application.Grades;
using Pencil2.Domain.Common;
using Xunit;

namespace Pencil2.App.Tests;

public sealed class CompositionTests
{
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
        IGradeStore store = host.Services.GetRequiredService<IGradeStore>();
        System.Reflection.MethodInfo method = typeof(IGradeStore).GetMethods()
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
}
