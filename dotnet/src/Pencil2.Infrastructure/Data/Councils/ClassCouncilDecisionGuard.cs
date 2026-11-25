using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Pencil2.Application.Councils;
using Pencil2.Domain.Councils;

namespace Pencil2.Infrastructure.Data.Councils;

internal static class ClassCouncilDecisionGuard
{
    private static readonly HashSet<string> SupersedeAllowedProperties = new(StringComparer.Ordinal)
    {
        nameof(ClassCouncilDecision.Status),
        nameof(ClassCouncilDecision.IsCurrent),
        nameof(ClassCouncilDecision.UpdatedAt),
    };

    internal static void ThrowIfBlocked(Pencil2DbContext db)
    {
        ArgumentNullException.ThrowIfNull(db);

        List<EntityEntry<ClassCouncilDecision>> addedEntries = db.ChangeTracker
            .Entries<ClassCouncilDecision>()
            .Where(e => e.State == EntityState.Added)
            .ToList();

        foreach (EntityEntry<ClassCouncilDecision> added in addedEntries)
        {
            if (added.Entity.Status == ClassCouncilDecisionStatus.Approved)
            {
                ValidateApprovedSnapshotIntegrity(added.Entity);
            }
        }

        foreach (EntityEntry<ClassCouncilDecision> entry in db.ChangeTracker
            .Entries<ClassCouncilDecision>()
            .Where(e => e.State is EntityState.Modified or EntityState.Deleted))
        {
            if (entry.State == EntityState.Deleted
                || entry.Entity.DeletedAt is not null
                || entry.Property(nameof(ClassCouncilDecision.DeletedAt)).IsModified)
            {
                PropertyValues? storedForDelete = entry.GetDatabaseValues();
                string? storedDeleteStatus = storedForDelete?[nameof(ClassCouncilDecision.Status)] as string;
                if (storedDeleteStatus is ClassCouncilDecisionStatus.Approved or ClassCouncilDecisionStatus.Superseded)
                {
                    throw new InvalidOperationException("Approved or superseded class council decisions cannot be deleted.");
                }
            }

            PropertyValues stored = entry.GetDatabaseValues()
                ?? throw new InvalidOperationException("The class council decision record no longer exists.");
            string storedStatus = (string)stored[nameof(ClassCouncilDecision.Status)]!;

            if (storedStatus == ClassCouncilDecisionStatus.Superseded)
            {
                throw new InvalidOperationException("Superseded class council decisions are immutable.");
            }

            if (storedStatus == ClassCouncilDecisionStatus.Draft)
            {
                if (entry.Entity.Status == ClassCouncilDecisionStatus.Approved)
                {
                    ValidateApprovedSnapshotIntegrity(entry.Entity);
                }
                continue;
            }

            if (storedStatus == ClassCouncilDecisionStatus.Approved)
            {
                bool transitioningToSuperseded =
                    entry.Entity.Status == ClassCouncilDecisionStatus.Superseded
                    && !entry.Entity.IsCurrent;

                if (!transitioningToSuperseded)
                {
                    throw new InvalidOperationException("Approved class council decisions are immutable.");
                }

                foreach (PropertyEntry property in entry.Properties)
                {
                    if (!SupersedeAllowedProperties.Contains(property.Metadata.Name)
                        && !StoredValuesEqual(property, stored[property.Metadata.Name]))
                    {
                        throw new InvalidOperationException(
                            $"Approved class council decision field '{property.Metadata.Name}' cannot be modified during supersession.");
                    }
                }

                bool hasTrackedReplacement = addedEntries.Any(a =>
                    a.Entity.SupersedesDecisionId == entry.Entity.Id
                    && a.Entity.Revision == entry.Entity.Revision + 1
                    && string.Equals(a.Entity.SchoolYear, entry.Entity.SchoolYear, StringComparison.Ordinal)
                    && string.Equals(a.Entity.CycleCode, entry.Entity.CycleCode, StringComparison.Ordinal)
                    && string.Equals(a.Entity.TermCode, entry.Entity.TermCode, StringComparison.Ordinal)
                    && string.Equals(a.Entity.StudentCode, entry.Entity.StudentCode, StringComparison.OrdinalIgnoreCase)
                    && !string.IsNullOrWhiteSpace(a.Entity.RevisionReason));

                if (!hasTrackedReplacement)
                {
                    throw new InvalidOperationException(
                        "Superseding an approved class council decision requires an accompanying tracked revision with a reason.");
                }
            }
        }
    }

    private static void ValidateApprovedSnapshotIntegrity(ClassCouncilDecision entity)
    {
        if (string.IsNullOrWhiteSpace(entity.ApprovedByUserId) || entity.ApprovedAt is null)
        {
            throw new InvalidOperationException("Approved class council decision must record approver identity and timestamp.");
        }

        if (string.IsNullOrWhiteSpace(entity.SnapshotJson) || string.IsNullOrWhiteSpace(entity.SnapshotHash))
        {
            throw new InvalidOperationException("Approved class council decision must contain a canonical snapshot and SHA-256 hash.");
        }

        if (!ClassCouncilSnapshotPayload.VerifyHash(entity.SnapshotJson, entity.SnapshotHash))
        {
            throw new InvalidOperationException("Class council snapshot hash does not match snapshot JSON payload.");
        }
    }

    private static bool StoredValuesEqual(PropertyEntry property, object? persisted)
    {
        var converter = property.Metadata.GetTypeMapping().Converter;
        return converter is null
            ? Equals(property.CurrentValue, persisted)
            : Equals(converter.ConvertToProvider(property.CurrentValue), converter.ConvertToProvider(persisted));
    }
}
