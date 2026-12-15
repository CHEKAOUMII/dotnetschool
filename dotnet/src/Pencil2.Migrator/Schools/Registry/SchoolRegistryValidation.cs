using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using Npgsql;
using Pencil2.Contracts.Tenancy;

namespace Pencil2.Migrator.Schools.Registry;

/// <summary>
/// Turns arbitrary exceptions and operator-supplied error text into the
/// revised (sanitized) form stored in operation, step and audit rows: a short
/// lowercase slug plus a bounded detail that never echoes exception messages,
/// connection strings or secret values.
/// </summary>
public static class SchoolRegistryErrors
{
    /// <summary>Maximum stored length of a sanitized error detail.</summary>
    public const int MaxErrorDetailLength = 500;

    /// <summary>
    /// Maps an exception to a safe (error code, detail) pair. PostgreSQL
    /// failures keep only their SQLSTATE; other failures keep only the leaf
    /// exception type name. Message text is never copied.
    /// </summary>
    public static (string ErrorCode, string Detail) Sanitize(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is PostgresException postgres)
            {
                string sqlState = string.IsNullOrWhiteSpace(postgres.SqlState)
                    ? "unknown"
                    : postgres.SqlState.Trim();
                return (
                    "postgres-" + sqlState.ToLowerInvariant(),
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"PostgreSQL error {sqlState} ({postgres.GetType().Name})."));
            }
        }

        string typeName = exception.GetType().Name;
        if (typeName.EndsWith("Exception", StringComparison.Ordinal) && typeName.Length > "Exception".Length)
        {
            typeName = typeName[..^"Exception".Length];
        }

        StringBuilder slug = new StringBuilder(typeName.Length + 6);
        slug.Append("error-");
        foreach (char current in typeName)
        {
            if (char.IsAsciiLetterOrDigit(current))
            {
                slug.Append(char.ToLowerInvariant(current));
            }
            else
            {
                slug.Append('-');
            }
        }

        return (slug.ToString(), exception.GetType().Name + ".");
    }

    /// <summary>
    /// True when <paramref name="errorCode"/> is a storable slug:
    /// <c>^[a-z][a-z0-9_.\-]{0,63}$</c> (the same shape the registry check
    /// constraints enforce).
    /// </summary>
    public static bool IsValidErrorCode([NotNullWhen(true)] string? errorCode)
    {
        if (string.IsNullOrEmpty(errorCode) || errorCode.Length > 64)
        {
            return false;
        }

        if (errorCode[0] is < 'a' or > 'z')
        {
            return false;
        }

        foreach (char current in errorCode)
        {
            bool allowed = current is >= 'a' and <= 'z'
                || current is >= '0' and <= '9'
                || current is '_' or '.' or '-';
            if (!allowed)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Normalizes operator-supplied error detail for storage: control
    /// characters become spaces, runs of whitespace collapse, the result is
    /// trimmed and truncated to <see cref="MaxErrorDetailLength"/> characters.
    /// Returns <c>null</c> when nothing usable remains. Callers must still not
    /// pass secrets; this only bounds shape, it cannot detect secret values.
    /// </summary>
    public static string? SanitizeDetail(string? detail)
    {
        if (string.IsNullOrWhiteSpace(detail))
        {
            return null;
        }

        StringBuilder builder = new StringBuilder(Math.Min(detail.Length, MaxErrorDetailLength));
        bool previousWasSpace = true;
        foreach (char current in detail)
        {
            char mapped = char.IsControl(current) ? ' ' : current;
            if (mapped == ' ')
            {
                if (previousWasSpace)
                {
                    continue;
                }

                previousWasSpace = true;
            }
            else
            {
                previousWasSpace = false;
            }

            if (builder.Length < MaxErrorDetailLength)
            {
                builder.Append(mapped);
            }
        }

        string result = builder.ToString().Trim();
        return result.Length == 0 ? null : result;
    }
}

/// <summary>
/// Argument normalization and validation shared by every school-registry
/// operation. Validation runs before any connection is opened, so malformed
/// requests fail without touching PostgreSQL.
/// </summary>
internal static class SchoolRegistryValidation
{
    /// <summary>
    /// Normalizes a login code to the single stored form
    /// <c>^[A-Z0-9]+(-[A-Z0-9]+)*$</c> by delegating to the shared contract
    /// <see cref="LoginCode.Normalize"/> (surrounding whitespace removed,
    /// Latin a-z and Arabic-Indic/Persian digits mapped to ASCII, single ASCII
    /// hyphens between non-empty segments), so normalization can never drift
    /// from the server/client contract. The result is a routing key only and
    /// never derives a database name.
    /// </summary>
    internal static string NormalizeLoginCode(string? loginCode)
    {
        if (string.IsNullOrWhiteSpace(loginCode))
        {
            throw new ArgumentException("A login code is required.", nameof(loginCode));
        }

        return LoginCode.Normalize(loginCode);
    }

    /// <summary>
    /// Trims and upper-cases an official school code. Blank input means
    /// "absent" and returns <c>null</c>; production callers must additionally
    /// require a non-null result plus a verification timestamp.
    /// </summary>
    internal static string? NormalizeSchoolCode(string? schoolCode)
    {
        if (string.IsNullOrWhiteSpace(schoolCode))
        {
            return null;
        }

        return schoolCode.Trim().ToUpperInvariant();
    }

    /// <summary>Requires a non-blank trimmed value and returns the trimmed text.</summary>
    internal static string RequireText(string? value, string paramName, string displayName)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException($"A non-blank {displayName} is required.", paramName);
        }

        return value.Trim();
    }

    /// <summary>Requires a non-empty Guid (a stable caller-generated identity).</summary>
    internal static Guid RequireId(Guid value, string paramName)
    {
        if (value == Guid.Empty)
        {
            throw new ArgumentException("A non-empty identifier is required.", paramName);
        }

        return value;
    }

    /// <summary>Requires a defined enum member.</summary>
    internal static T RequireDefined<T>(T value, string paramName)
        where T : struct, Enum
    {
        if (!Enum.IsDefined(value))
        {
            throw new ArgumentException("The supplied value is not a defined option.", paramName);
        }

        return value;
    }

    /// <summary>Validates actor/reason and returns them trimmed.</summary>
    internal static (string Actor, string Reason) RequireActorReason(string? actor, string? reason)
    {
        return (
            RequireText(actor, "Actor", "actor"),
            RequireText(reason, "Reason", "reason"));
    }

    /// <summary>Short lowercase slug stored for each conflict kind.</summary>
    internal static string ErrorCodeFor(SchoolConflictKind kind) => kind switch
    {
        SchoolConflictKind.TenantId => "tenant-id-conflict",
        SchoolConflictKind.LoginCode => "login-code-conflict",
        SchoolConflictKind.Destination => "destination-conflict",
        SchoolConflictKind.SchoolCode => "school-code-conflict",
        SchoolConflictKind.OperationPayload => "operation-payload-conflict",
        SchoolConflictKind.RevisionMismatch => "revision-mismatch",
        _ => "registry-conflict",
    };

    /// <summary>Stored text for a delivery channel.</summary>
    internal static string DeliveryChannelText(SchoolDeliveryChannel channel) => channel switch
    {
        SchoolDeliveryChannel.InPerson => "InPerson",
        SchoolDeliveryChannel.SeparateSecureChannel => "SeparateSecureChannel",
        _ => throw new ArgumentException("The supplied value is not a defined option.", nameof(channel)),
    };

    /// <summary>
    /// Validates a delivery confirmation before activation: recipient present,
    /// channel defined, delivery moment neither default nor in the future
    /// (five minutes of clock skew is tolerated).
    /// </summary>
    internal static (string Recipient, string ChannelText, DateTimeOffset DeliveredAtUtc)
        RequireDelivery(SchoolDeliveryConfirmation? delivery)
    {
        if (delivery is null)
        {
            throw new ArgumentException("A delivery confirmation is required before activation.", nameof(delivery));
        }

        string recipient = RequireText(delivery.Recipient, "Recipient", "delivery recipient");
        RequireDefined(delivery.Channel, "Channel");
        DateTimeOffset deliveredAt = delivery.DeliveredAtUtc;
        if (deliveredAt == default)
        {
            throw new ArgumentException("The delivery moment is required.", nameof(delivery));
        }

        if (deliveredAt > DateTimeOffset.UtcNow)
        {
            throw new ArgumentException("The delivery moment must not be in the future.", nameof(delivery));
        }

        return (recipient, DeliveryChannelText(delivery.Channel), deliveredAt);
    }
}
