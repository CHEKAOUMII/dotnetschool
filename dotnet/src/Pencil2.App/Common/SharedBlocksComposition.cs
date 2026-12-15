// Shared staff/students reconstruction (§4): DI wiring for the shared staff
// blocks. Call AddStaffSharedBlocks from the composition root (one line in
// AppComposition) once the staff slices land; until then the registrations are
// additive and backward compatible (new services only, no overrides).
// Pages resolve PrintPreviewService directly (implicit concrete registration)
// and fall back to NullStaffTimetableReader when no reader is registered.
using Microsoft.Extensions.DependencyInjection;
using Pencil2.App.Services.Pilot;
using Pencil2.Application.Staff;

namespace Pencil2.App.Common;

public static class SharedBlocksComposition
{
    public static IServiceCollection AddStaffSharedBlocks(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<IStaffTimetableReader>(_ => NullStaffTimetableReader.Instance);
        // Tenant pin (wave-3 batch 08): active pilot session school, when present.
        services.AddTransient<PrintPreviewService>(sp => new PrintPreviewService(
            sp.GetRequiredService<Pencil2.Infrastructure.Reporting.IReportRenderer>(),
            sp.GetRequiredService<Pencil2.Application.SettingsMin.ISchoolIdentityStore>(),
            sp.GetRequiredService<Pencil2.App.Common.Mvvm.ICommandErrorSink>(),
            () => sp.GetService<PilotSessionState>()?.School,
            sp.GetService<Documents.DirectorLicenseDocumentGate>()));
        return services;
    }
}
