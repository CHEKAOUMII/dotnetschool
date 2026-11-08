using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Pencil2.Domain.Issuance;

namespace Pencil2.Infrastructure.Data.Issuance;

/// <summary>
/// Enforces immutability of calculation issuance records at the storage boundary/backstop.
/// Prevents deletion, prevents changes to submitted records, and blocks alteration of
/// the deterministic academic snapshot or provenance.
/// </summary>
internal static class CalculationIssuanceGuard
{
    internal static void ThrowIfBlocked(Pencil2DbContext db)
    {
        // 1. Refuse Hard Deletion
        bool anyDeleted = db.ChangeTracker.Entries<CalculationIssuanceRecord>()
            .Any(e => e.State == EntityState.Deleted);
        if (anyDeleted)
        {
            throw new InvalidOperationException("Calculation issuance records cannot be deleted.");
        }

        // Allowed properties that may be modified during transition from prepared to a terminal state
        HashSet<string> allowedMutableProperties = new(StringComparer.Ordinal)
        {
            nameof(CalculationIssuanceRecord.Status),
            nameof(CalculationIssuanceRecord.SubmittedAt),
            nameof(CalculationIssuanceRecord.Destination),
            nameof(CalculationIssuanceRecord.FailureReason),
            nameof(CalculationIssuanceRecord.UpdatedAt),
        };

        // 2. Refuse invalid updates and soft deletion
        foreach (EntityEntry<CalculationIssuanceRecord> entry in db.ChangeTracker.Entries<CalculationIssuanceRecord>()
            .Where(e => e.State == EntityState.Modified))
        {
            // Refuse soft deletion
            if (entry.Property(nameof(CalculationIssuanceRecord.DeletedAt)).IsModified
                || entry.Entity.DeletedAt != null)
            {
                throw new InvalidOperationException("Calculation issuance records cannot be deleted.");
            }

            string originalStatus = (string)entry.Property(nameof(CalculationIssuanceRecord.Status)).OriginalValue!;
            string currentStatus = entry.Entity.Status;

            // Terminal records cannot be modified or reopened
            if (string.Equals(originalStatus, CalculationIssuanceStatus.Submitted, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("Submitted calculation issuance records are immutable.");
            }
            if (!string.Equals(originalStatus, CalculationIssuanceStatus.Prepared, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"Terminal calculation issuance record in state '{originalStatus}' is immutable.");
            }

            // Every frozen snapshot, provenance, and student identity field cannot be modified
            foreach (PropertyEntry prop in entry.Properties)
            {
                if (prop.IsModified && !allowedMutableProperties.Contains(prop.Metadata.Name))
                {
                    throw new InvalidOperationException($"Calculation issuance academic snapshot and provenance cannot be modified (field '{prop.Metadata.Name}').");
                }
            }

            // Only prepared -> submitted/cancelled/failed transitions are allowed
            if (!string.Equals(currentStatus, CalculationIssuanceStatus.Submitted, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(currentStatus, CalculationIssuanceStatus.Cancelled, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(currentStatus, CalculationIssuanceStatus.Failed, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"Invalid status transition from '{originalStatus}' to '{currentStatus}'.");
            }
        }
    }
}
