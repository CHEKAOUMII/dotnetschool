// Shared staff/students reconstruction (§4): DI wiring for the shared staff
// blocks. Call AddStaffSharedBlocks from the composition root (one line in
// AppComposition) once the staff slices land; until then the registrations are
// additive and backward compatible (new services only, no overrides).
// Pages resolve PrintPreviewService directly (implicit concrete registration)
// and fall back to NullStaffTimetableReader when no reader is registered.
using Microsoft.Extensions.DependencyInjection;
using Pencil2.Application.Staff;

namespace Pencil2.App.Common;

public static class SharedBlocksComposition
{
    public static IServiceCollection AddStaffSharedBlocks(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<IStaffTimetableReader>(_ => NullStaffTimetableReader.Instance);
        services.AddTransient<PrintPreviewService>();
        return services;
    }
}
