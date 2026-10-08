using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Pencil2.Application.Absences;
using Pencil2.Application.Auth;
using Pencil2.Application.Students;
using Pencil2.Domain.Common;
using Pencil2.Infrastructure.Auth;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Importer;
using Pencil2.Infrastructure.Repositories;

namespace Microsoft.Extensions.DependencyInjection;

public static class Pencil2ServiceCollectionExtensions
{
    /// <summary>
    /// Registers the Pencil2 data layer: clock + ambient user defaults, context
    /// factory (keyed encryption via <paramref name="keyProvider"/>), repositories,
    /// password hashing, importer. A null key opens plaintext databases and fails
    /// closed on encrypted ones.
    /// </summary>
    public static IServiceCollection AddPencil2Data(
        this IServiceCollection services,
        string dbPath,
        Func<byte[]?> keyProvider,
        bool encryptionEnabled)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(dbPath);
        ArgumentNullException.ThrowIfNull(keyProvider);

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<ICurrentUser>(SystemCurrentUser.Instance);
        services.AddSingleton<IDbContextFactory<Pencil2DbContext>>(sp =>
            new Pencil2DbContextFactory(
                dbPath,
                keyProvider,
                encryptionEnabled,
                sp.GetService<TimeProvider>(),
                sp.GetService<ICurrentUser>()));
        services.AddScoped<IStudentRepository, EfStudentRepository>();
        services.AddScoped<IAbsenceRepository, EfAbsenceRepository>();
        services.AddScoped<ICorrespondenceRepository, EfCorrespondenceRepository>();
        services.AddSingleton<IPasswordHasher, PasswordHasher>();
        services.AddTransient<IElectronDbImporter, ElectronDbImporter>();
        return services;
    }
}
