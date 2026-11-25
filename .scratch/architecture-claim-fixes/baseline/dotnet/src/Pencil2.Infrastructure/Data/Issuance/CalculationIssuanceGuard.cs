using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata;
using Pencil2.Domain.Issuance;

namespace Pencil2.Infrastructure.Data.Issuance;

internal static class CalculationIssuanceGuard
{
    private static readonly HashSet<string> AllowedMutableProperties = new(StringComparer.Ordinal)
    {
        nameof(CalculationIssuanceRecord.Status),
        nameof(CalculationIssuanceRecord.SubmittedAt),
        nameof(CalculationIssuanceRecord.Destination),
        nameof(CalculationIssuanceRecord.FailureReason),
        nameof(CalculationIssuanceRecord.UpdatedAt),
    };

    internal static void ThrowIfBlocked(Pencil2DbContext db)
    {
        foreach (EntityEntry<CalculationIssuanceRecord> entry in db.ChangeTracker.Entries<CalculationIssuanceRecord>()
            .Where(e => e.State is EntityState.Modified or EntityState.Deleted))
        {
            if (entry.State == EntityState.Deleted || entry.Entity.DeletedAt is not null
                || entry.Property(nameof(CalculationIssuanceRecord.DeletedAt)).IsModified)
            {
                throw new InvalidOperationException("Calculation issuance records cannot be deleted.");
            }
            PropertyValues stored = entry.GetDatabaseValues()
                ?? throw new InvalidOperationException("The calculation issuance record no longer exists.");
            string storedStatus = (string)stored[nameof(CalculationIssuanceRecord.Status)]!;
            if (storedStatus == CalculationIssuanceStatus.Submitted)
            {
                throw new InvalidOperationException("Submitted calculation issuance records are immutable.");
            }
            if (storedStatus != CalculationIssuanceStatus.Prepared)
            {
                throw new InvalidOperationException($"Terminal calculation issuance record in state '{storedStatus}' is immutable.");
            }

            // Compare every frozen field with persisted values, including properties
            // whose tracked originals and modified flags were forged together.
            foreach (PropertyEntry property in entry.Properties)
            {
                if (!AllowedMutableProperties.Contains(property.Metadata.Name)
                    && !StoredValuesEqual(property, stored[property.Metadata.Name]))
                {
                    throw new InvalidOperationException($"Calculation issuance academic snapshot and provenance cannot be modified (field '{property.Metadata.Name}').");
                }
            }
            string currentStatus = entry.Entity.Status;
            if (currentStatus != CalculationIssuanceStatus.Submitted
                && currentStatus != CalculationIssuanceStatus.Cancelled
                && currentStatus != CalculationIssuanceStatus.Failed)
            {
                throw new InvalidOperationException($"Invalid status transition from '{storedStatus}' to '{currentStatus}'.");
            }
        }
    }

    private static bool StoredValuesEqual(PropertyEntry property, object? persisted)
    {
        // Compare at the mapped storage precision (UTC timestamps use milliseconds).
        var converter = property.Metadata.GetTypeMapping().Converter;
        return converter is null ? Equals(property.CurrentValue, persisted)
            : Equals(converter.ConvertToProvider(property.CurrentValue), converter.ConvertToProvider(persisted));
    }
}
