// D-RF1: the real availability probe must fail closed for a missing or proxy
// service and stay true for a wired adapter.

using Microsoft.Extensions.DependencyInjection;
using Pencil2.App.Services;
using Pencil2.Application.Exams;
using Pencil2.Application.Students;
using Xunit;

namespace Pencil2.App.Tests.Services;

public sealed class ModuleAvailabilityTests
{
    private interface IMissingPort;

    [Fact]
    public void ReportsUnavailablePortsAndRealAdapters()
    {
        using TestHost host = new();
        IModuleAvailability availability = host.Services.GetRequiredService<IModuleAvailability>();

        Assert.False(availability.IsAvailable(typeof(IExamScheduleService)));
        Assert.True(availability.IsAvailable(typeof(IStudentRepository)));
        Assert.False(availability.IsAvailable(typeof(IMissingPort)));
    }

    [Fact]
    public void ModuleNotAvailableExceptionUsesCleanArabicMessageWithoutRawInterfaceName()
    {
        var ex = new ModuleNotAvailableException(nameof(IExamScheduleService));

        Assert.Equal(nameof(IExamScheduleService), ex.Port);
        Assert.Equal("MODULE_NOT_AVAILABLE", ex.Code);
        Assert.Equal("هذه الوحدة غير متاحة بعد في هذا الإصدار.", ex.Message);
        Assert.DoesNotContain(nameof(IExamScheduleService), ex.Message, StringComparison.Ordinal);
    }
}
