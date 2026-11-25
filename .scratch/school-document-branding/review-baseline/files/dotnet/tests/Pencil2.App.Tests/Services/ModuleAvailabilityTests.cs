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
}
