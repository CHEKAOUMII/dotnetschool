using System.Globalization;
using System.Text.Json;
using Pencil2.Application.SettingsMin;
using Pencil2.Domain.Common;
using Pencil2.Domain.Identity;

namespace Pencil2.Infrastructure.Audit;

/// <summary>
/// Reads one account's audit history and reduces every row to the fields a Directeur
/// may see. Raw before/after snapshots, password hashes and ordinary sign-in stamps
/// never leave this type.
/// </summary>
public sealed class EfUserAccountHistoryReader(IAuditReader audit) : IUserAccountHistoryReader
{
    /// <summary>Raw audit rows read per query; sign-in stamps are skipped between them.</summary>
    private const int RawPageSize = 200;

    /// <summary>Account columns shown in the history, keyed by the audit snapshot's property name.</summary>
    private static readonly Dictionary<string, string> VisibleFields =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [nameof(UserAccount.FullName)] = "fullName",
            [nameof(UserAccount.Name)] = "userName",
            [nameof(UserAccount.Email)] = "email",
            [nameof(UserAccount.Role)] = "role",
            [nameof(UserAccount.Disabled)] = "disabled",
            [nameof(UserAccount.MustChangePassword)] = "mustChangePassword",
            [nameof(UserAccount.PasswordHash)] = "password",
        };

    public async Task<IReadOnlyList<UserAccountHistoryEntry>> ListAsync(
        long userId, int page, int pageSize, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(userId);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(page);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pageSize);

        // Keep reads bounded to one batch at a time. Raw rows include ordinary
        // sign-ins, so only the end of this account's log can prove there are
        // no older visible changes.
        string entityId = userId.ToString(CultureInfo.InvariantCulture);
        int take = pageSize + 1;
        List<UserAccountHistoryEntry> entries = new(take);
        long remainingToSkip = (long)(page - 1) * pageSize;
        for (int rawPage = 1; entries.Count < take; rawPage++)
        {
            ct.ThrowIfCancellationRequested();
            IReadOnlyList<AuditLogEntry> rows = await audit
                .ListAsync(nameof(UserAccount), entityId, page: rawPage, pageSize: RawPageSize, cancellationToken: ct)
                .ConfigureAwait(false);
            foreach (AuditLogEntry row in rows)
            {
                if (Project(row) is not { } entry)
                {
                    continue;
                }

                if (remainingToSkip > 0)
                {
                    remainingToSkip--;
                    continue;
                }

                entries.Add(entry);
                if (entries.Count == take)
                {
                    break;
                }
            }

            if (rows.Count < RawPageSize)
            {
                break;
            }
        }

        return entries;
    }

    /// <summary>
    /// One history entry, or null when the row carries nothing a Directeur may see
    /// (a sign-in stamp or a revision-only change).
    /// </summary>
    private static UserAccountHistoryEntry? Project(AuditLogEntry row)
    {
        List<UserAccountChange> changes = new();
        if (row.Action == AuditAction.SessionsRevoked)
        {
            changes.Add(new UserAccountChange("sessions", OldValue: null, NewValue: "revoked"));
        }
        else
        {
            using JsonDocument before = Open(row.BeforeJson);
            using JsonDocument after = Open(row.AfterJson);
            HashSet<string> touched = new(StringComparer.Ordinal);
            Collect(touched, before);
            Collect(touched, after);

            foreach (string column in touched.OrderBy(static column => column, StringComparer.Ordinal))
            {
                if (!VisibleFields.TryGetValue(column, out string? field))
                {
                    continue;
                }

                // A secret reads as "***" before and after: report that it changed, never a value.
                if (column == nameof(UserAccount.PasswordHash))
                {
                    if (row.Action == AuditAction.Created)
                    {
                        continue;
                    }

                    changes.Add(new UserAccountChange(field, null, null));
                    continue;
                }

                changes.Add(new UserAccountChange(field, NewValue: Value(after, column), OldValue: Value(before, column)));
            }
        }

        return changes.Count == 0
            ? null
            : new UserAccountHistoryEntry(
                row.Id,
                AsUtc(row.UtcAt),
                row.ActorUserId,
                row.Action,
                row.Reason,
                changes);
    }

    private static JsonDocument Open(string? json) =>
        string.IsNullOrWhiteSpace(json) ? JsonDocument.Parse("{}") : JsonDocument.Parse(json);

    private static void Collect(HashSet<string> into, JsonDocument document)
    {
        if (document.RootElement.ValueKind == JsonValueKind.Object)
        {
            foreach (JsonProperty property in document.RootElement.EnumerateObject())
            {
                into.Add(property.Name);
            }
        }
    }

    private static string? Value(JsonDocument document, string column)
    {
        if (document.RootElement.ValueKind != JsonValueKind.Object
            || !document.RootElement.TryGetProperty(column, out JsonElement value)
            || value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        return value.ValueKind == JsonValueKind.String ? value.GetString() : value.GetRawText();
    }

    private static DateTime AsUtc(DateTime value) =>
        value.Kind == DateTimeKind.Unspecified
            ? DateTime.SpecifyKind(value, DateTimeKind.Utc)
            : value.ToUniversalTime();
}
