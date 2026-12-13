using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Pencil2.Server.Monitoring;

/// <summary>
/// Backup/recovery reading for <c>GET /monitor/recovery</c>. Legacy evidence and
/// the <c>recovery-v2.json</c> sidecar keep their existing contracts; the new
/// <c>backup-policy.json</c> and independent <c>restore-drill.json</c> records are
/// strict, all-or-nothing, and matched to the evidence they describe. RPO/RTO
/// targets come only from optional <c>Monitoring:RpoHours</c> /
/// <c>Monitoring:RtoMinutes</c> configuration — never from assumed defaults —
/// and the next-run window is labelled as coming from the timer template
/// (daily 02:15 UTC plus up to 20 minutes of randomized delay).
/// </summary>
internal sealed record MonitoringRecoverySummary(
    [property: JsonPropertyName("measuredAtUtc"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] DateTimeOffset MeasuredAtUtc,
    [property: JsonPropertyName("lastExternalSuccessUtc"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] DateTimeOffset? LastExternalSuccessUtc,
    [property: JsonPropertyName("jobStatus"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? JobStatus,
    [property: JsonPropertyName("jobStartedAtUtc"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] DateTimeOffset? JobStartedAtUtc,
    [property: JsonPropertyName("backupStartedAtUtc"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] DateTimeOffset? BackupStartedAtUtc,
    [property: JsonPropertyName("snapshotAtUtc"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] DateTimeOffset? SnapshotAtUtc,
    [property: JsonPropertyName("backupSizeBytes"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] long? BackupSizeBytes,
    [property: JsonPropertyName("backupDurationSeconds"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] double? BackupDurationSeconds,
    [property: JsonPropertyName("retentionDays"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] int? RetentionDays,
    [property: JsonPropertyName("encryption"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? Encryption,
    [property: JsonPropertyName("checksum"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? Checksum,
    [property: JsonPropertyName("policyMeasuredAtUtc"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] DateTimeOffset? PolicyMeasuredAtUtc,
    [property: JsonPropertyName("nextBackupWindowStartUtc"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] DateTimeOffset NextBackupWindowStartUtc,
    [property: JsonPropertyName("nextBackupWindowEndUtc"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] DateTimeOffset NextBackupWindowEndUtc,
    [property: JsonPropertyName("scheduleSource"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] string ScheduleSource,
    [property: JsonPropertyName("dataAgeSeconds"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] long? DataAgeSeconds,
    [property: JsonPropertyName("dataAgeBasis"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? DataAgeBasis,
    [property: JsonPropertyName("rpoTargetHours"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] double? RpoTargetHours,
    [property: JsonPropertyName("rtoTargetMinutes"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] double? RtoTargetMinutes,
    [property: JsonPropertyName("rpoExceeded"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] bool? RpoExceeded,
    [property: JsonPropertyName("drill"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] RecoveryDrillSummary? Drill);

/// <summary>One independent full-service drill, matched to a successful <c>restore.json</c>.</summary>
internal sealed record RecoveryDrillSummary(
    [property: JsonPropertyName("measuredAtUtc"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] DateTimeOffset MeasuredAtUtc,
    [property: JsonPropertyName("outageAtUtc"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] DateTimeOffset OutageAtUtc,
    [property: JsonPropertyName("snapshotAtUtc"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] DateTimeOffset SnapshotAtUtc,
    [property: JsonPropertyName("verifiedAtUtc"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] DateTimeOffset VerifiedAtUtc,
    [property: JsonPropertyName("officesReadyAtUtc"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] DateTimeOffset OfficesReadyAtUtc,
    [property: JsonPropertyName("rpoSeconds"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] long RpoSeconds,
    [property: JsonPropertyName("rtoSeconds"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] long RtoSeconds,
    [property: JsonPropertyName("rpoTargetHours"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] double? RpoTargetHours,
    [property: JsonPropertyName("rtoTargetMinutes"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] double? RtoTargetMinutes,
    [property: JsonPropertyName("rpoMet"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] bool? RpoMet,
    [property: JsonPropertyName("rtoMet"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] bool? RtoMet);

internal static class MonitoringRecoveryReader
{
    private const int MaxEvidenceBytes = 4096;
    private const string TimerTemplateSource = "timer-template";
    private static readonly TimeSpan TimerHourUtc = TimeSpan.FromHours(2) + TimeSpan.FromMinutes(15);
    private static readonly TimeSpan TimerRandomDelay = TimeSpan.FromMinutes(20);

    private static readonly string[] PolicyFields =
        ["schema", "measuredAtUtc", "retentionDays", "encryption", "checksum"];
    private static readonly string[] DrillFields =
        ["schema", "measuredAtUtc", "outageAtUtc", "snapshotAtUtc", "verifiedAtUtc", "officesReadyAtUtc"];

    internal static async Task<MonitoringRecoverySummary> ReadAsync(
        IConfiguration configuration, DateTimeOffset now, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        DateTimeOffset nowUtc = now.ToUniversalTime();
        string? directory = configuration["Monitoring:EvidenceDirectory"];
        MonitoringEvidenceDetails evidence = await MonitoringDetailsEvidence.ReadAsync(
            directory, nowUtc, cancellationToken).ConfigureAwait(false);
        (int? retentionDays, string? encryption, string? checksum, DateTimeOffset? policyMeasuredAt) =
            await ReadBackupPolicyAsync(directory, nowUtc, evidence.LastExternalSuccessUtc, cancellationToken)
                .ConfigureAwait(false);
        double? rpoTargetHours = ReadPositiveTarget(configuration["Monitoring:RpoHours"], max: 8_760);
        double? rtoTargetMinutes = ReadPositiveTarget(configuration["Monitoring:RtoMinutes"], max: 10_080);
        RecoveryDrillSummary? drill = await ReadDrillAsync(
            directory, nowUtc, rpoTargetHours, rtoTargetMinutes, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

        (DateTimeOffset windowStart, DateTimeOffset windowEnd) = NextBackupWindow(nowUtc);
        DateTimeOffset? dataBasis = evidence.SnapshotAtUtc ?? evidence.BackupStartedAtUtc;
        string? dataAgeBasis = evidence.SnapshotAtUtc is not null ? "snapshot"
            : evidence.BackupStartedAtUtc is not null ? "backup-started-estimate" : null;
        long? dataAgeSeconds = dataBasis is { } basis && nowUtc >= basis
            ? (long)(nowUtc - basis).TotalSeconds
            : null;
        bool? rpoExceeded = rpoTargetHours is { } target && dataAgeSeconds is { } age
            ? age > target * 3600d
            : null;

        return new MonitoringRecoverySummary(
            nowUtc,
            evidence.LastExternalSuccessUtc, evidence.JobStatus, evidence.JobStartedAtUtc,
            evidence.BackupStartedAtUtc, evidence.SnapshotAtUtc, evidence.BackupSizeBytes,
            evidence.BackupDurationSeconds,
            retentionDays, encryption, checksum, policyMeasuredAt,
            windowStart, windowEnd, TimerTemplateSource,
            dataAgeSeconds, dataAgeBasis,
            rpoTargetHours, rtoTargetMinutes, rpoExceeded, drill);
    }

    internal static (DateTimeOffset StartUtc, DateTimeOffset EndUtc) NextBackupWindow(DateTimeOffset nowUtc)
    {
        var start = new DateTimeOffset(nowUtc.Date, TimeSpan.Zero) + TimerHourUtc;
        if (nowUtc > start + TimerRandomDelay)
        {
            start = start.AddDays(1);
        }

        return (start, start + TimerRandomDelay);
    }

    private static async Task<(int? RetentionDays, string? Encryption, string? Checksum, DateTimeOffset? MeasuredAt)>
        ReadBackupPolicyAsync(
            string? directory, DateTimeOffset nowUtc, DateTimeOffset? lastExternalSuccess,
            CancellationToken cancellationToken)
    {
        (int?, string?, string?, DateTimeOffset?) empty = (null, null, null, null);
        if (string.IsNullOrWhiteSpace(directory) || !Path.IsPathFullyQualified(directory)
            || lastExternalSuccess is null)
        {
            return empty;
        }

        using JsonDocument? json = await MonitoringDetailsEvidence.ReadJsonAsync(
            directory, "backup-policy.json", MaxEvidenceBytes, cancellationToken).ConfigureAwait(false);
        if (json is null || !HasExactFields(json.RootElement, PolicyFields))
        {
            return empty;
        }

        JsonElement root = json.RootElement;
        if (!IsSchemaOne(root)
            || !TryGetUtcZ(root, "measuredAtUtc", nowUtc, out DateTimeOffset measuredAt)
            || measuredAt != lastExternalSuccess
            || !root.TryGetProperty("retentionDays", out JsonElement retention)
            || retention.ValueKind != JsonValueKind.Number
            || !retention.TryGetInt32(out int retentionDays) || retentionDays is < 1 or > 3650
            || !TryGetString(root, "encryption", out string? encryption) || encryption != "age"
            || !TryGetString(root, "checksum", out string? checksum) || checksum != "sha256")
        {
            return empty;
        }

        return (retentionDays, encryption, checksum, measuredAt);
    }

    private static async Task<RecoveryDrillSummary?> ReadDrillAsync(
        string? directory, DateTimeOffset nowUtc, double? rpoTargetHours, double? rtoTargetMinutes,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Path.IsPathFullyQualified(directory))
        {
            return null;
        }

        DateTimeOffset? restoreMeasuredAt = await ReadRestoreSuccessAsync(
            directory, nowUtc, cancellationToken).ConfigureAwait(false);
        if (restoreMeasuredAt is null)
        {
            return null;
        }

        using JsonDocument? json = await MonitoringDetailsEvidence.ReadJsonAsync(
            directory, "restore-drill.json", MaxEvidenceBytes, cancellationToken).ConfigureAwait(false);
        if (json is null || !HasExactFields(json.RootElement, DrillFields))
        {
            return null;
        }

        JsonElement root = json.RootElement;
        if (!IsSchemaOne(root)
            || !TryGetUtcZ(root, "measuredAtUtc", nowUtc, out DateTimeOffset measuredAt)
            || !TryGetUtcZ(root, "outageAtUtc", nowUtc, out DateTimeOffset outageAt)
            || !TryGetUtcZ(root, "snapshotAtUtc", nowUtc, out DateTimeOffset snapshotAt)
            || !TryGetUtcZ(root, "verifiedAtUtc", nowUtc, out DateTimeOffset verifiedAt)
            || !TryGetUtcZ(root, "officesReadyAtUtc", nowUtc, out DateTimeOffset officesReadyAt)
            || measuredAt != restoreMeasuredAt
            || !(snapshotAt <= verifiedAt && verifiedAt <= outageAt
                && outageAt <= officesReadyAt && officesReadyAt <= measuredAt))
        {
            return null;
        }

        long rpoSeconds = (long)(outageAt - snapshotAt).TotalSeconds;
        long rtoSeconds = (long)(officesReadyAt - outageAt).TotalSeconds;
        return new RecoveryDrillSummary(
            measuredAt, outageAt, snapshotAt, verifiedAt, officesReadyAt,
            rpoSeconds, rtoSeconds,
            rpoTargetHours, rtoTargetMinutes,
            rpoTargetHours is { } rpo ? rpoSeconds <= rpo * 3600d : null,
            rtoTargetMinutes is { } rto ? rtoSeconds <= rto * 60d : null);
    }

    private static async Task<DateTimeOffset?> ReadRestoreSuccessAsync(
        string directory, DateTimeOffset nowUtc, CancellationToken cancellationToken)
    {
        using JsonDocument? json = await MonitoringDetailsEvidence.ReadJsonAsync(
            directory, "restore.json", MonitoringDetailsEvidence.MaxLegacyBytes, cancellationToken)
            .ConfigureAwait(false);
        if (json is null || !HasExactFields(json.RootElement, ["status", "measuredAtUtc"]))
        {
            return null;
        }

        JsonElement root = json.RootElement;
        if (!TryGetString(root, "status", out string? status) || status != "ok"
            || !MonitoringDetailsEvidence.TryGetUtc(root.GetProperty("measuredAtUtc"), nowUtc, out DateTimeOffset measuredAt))
        {
            return null;
        }

        return measuredAt;
    }

    private static bool IsSchemaOne(JsonElement root) =>
        root.TryGetProperty("schema", out JsonElement schema)
        && schema.ValueKind == JsonValueKind.Number
        && schema.TryGetInt32(out int version) && version == 1;

    private static bool HasExactFields(JsonElement element, string[] allowed)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (JsonProperty property in element.EnumerateObject())
        {
            if (!seen.Add(property.Name) || !allowed.Contains(property.Name, StringComparer.Ordinal))
            {
                return false;
            }
        }

        return seen.Count == allowed.Length;
    }

    private static bool TryGetString(JsonElement root, string name, out string? value)
    {
        value = null;
        if (!root.TryGetProperty(name, out JsonElement element) || element.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        value = element.GetString();
        return value is not null;
    }

    private static bool TryGetUtcZ(JsonElement root, string name, DateTimeOffset upperBound, out DateTimeOffset value)
    {
        value = default;
        if (!root.TryGetProperty(name, out JsonElement element) || element.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        string? text = element.GetString();
        if (text is null || !text.Contains('T') || !text.EndsWith('Z')
            || !element.TryGetDateTimeOffset(out DateTimeOffset parsed))
        {
            return false;
        }

        parsed = parsed.ToUniversalTime();
        if (parsed > upperBound)
        {
            return false;
        }

        value = parsed;
        return true;
    }

    private static double? ReadPositiveTarget(string? raw, double max) =>
        double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
        && double.IsFinite(value) && value > 0 && value <= max
            ? value
            : null;
}
