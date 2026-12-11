using System.Globalization;
using System.Text;
using System.Text.Json;
using Pencil2.Application.StageRules.Packages;
using Pencil2.Domain.Calendar;
using Pencil2.Domain.Grading;

namespace Pencil2.Application.StageRules;

public sealed record CalculationPolicy(
    int RuleSetId, int Revision, string CycleCode, string Algorithm,
    DateOnly? EffectiveFrom, DateOnly? EffectiveTo, string? SourceKind,
    string? MemoRef, bool IsLegacy, RulePackageGrading Grading, DateOnly? ReferenceDate = null)
{
    public bool IsPassing(double average) =>
        GradeValues.IsInRange(average, CycleCode) && average >= Grading.PassMark;

    public ThresholdBandResult Mention(double average) =>
        IsLegacy ? StageThresholds.ResolveMentionBand(average, CycleCode) : Match(Grading.MentionBands, average);

    public ThresholdBandResult Comment(double average) =>
        IsLegacy ? StageThresholds.ResolveGradeComment(average, CycleCode) : Match(Grading.CommentBands, average);

    private ThresholdBandResult Match(IReadOnlyList<RulePackageBand> bands, double average)
    {
        if (StageThresholds.IsValidAverage(average))
        {
            foreach (RulePackageBand band in bands)
            {
                if (average >= band.Min && (average < band.Max || band.Max == Grading.ScaleMax && average <= band.Max))
                {
                    return new ThresholdBandResult(true, null, CycleCode, band.Key, band.Label, band.Min, band.Max);
                }
            }
        }

        return new ThresholdBandResult(false, StageRuleErrorCodes.InvalidAverage, CycleCode);
    }

    public static CalculationPolicy Legacy(int id, int revision, string cycle) =>
        new(id, revision, cycle, RulePackageFormat.SupportedAlgorithm, null, null, null, null, true,
            RulePackageDefaults.Grading().ForCycle(cycle));
}

public sealed record CalculationReferenceDateSelection(
    DateOnly Date,
    string SourceKind,
    string LabelAr,
    bool IsExplicit,
    bool IsHistoricalDefault)
{
    public string DisplayText =>
        $"{Date.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture)} ({LabelAr})";
}

public static class CalculationReferenceDate
{
    public const string SourceExplicit = "explicit";
    public const string SourceCurrentDate = "current_date";
    public const string SourceYearEndDefault = "year_end_default";

    public const string LabelExplicit = "تاريخ محدد";
    public const string LabelCurrentDate = "تاريخ اليوم";
    public const string LabelYearEndDefault = "نهاية السنة الدراسية (افتراضي)";

    public static DateOnly? CurrentYear(string schoolYear, TimeProvider clock)
    {
        DateOnly today = DateOnly.FromDateTime(clock.GetLocalNow().DateTime);
        return SchoolYearCalendar.FromDate(today) == schoolYear ? today : null;
    }

    public static DateOnly? HistoricalYearEnd(string schoolYear)
    {
        if (string.IsNullOrWhiteSpace(schoolYear))
        {
            return null;
        }

        try
        {
            var (_, endYear) = SchoolYearCalendar.ParseYears(schoolYear);
            return new DateOnly(endYear, 7, 31);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    public static DateOnly? ResolveDate(string schoolYear, DateOnly? explicitDate = null, TimeProvider? clock = null) =>
        Resolve(schoolYear, explicitDate, clock)?.Date;

    public static CalculationReferenceDateSelection? Resolve(
        string schoolYear,
        DateOnly? explicitDate = null,
        TimeProvider? clock = null)
    {
        if (string.IsNullOrWhiteSpace(schoolYear))
        {
            return null;
        }

        string normalizedYear;
        try
        {
            normalizedYear = SchoolYearCalendar.ValidateSchoolYear(schoolYear);
        }
        catch (ArgumentException)
        {
            return null;
        }
        TimeProvider time = clock ?? TimeProvider.System;
        DateOnly today = DateOnly.FromDateTime(time.GetLocalNow().DateTime);

        if (string.CompareOrdinal(normalizedYear, SchoolYearCalendar.FromDate(today)) > 0)
        {
            return null;
        }

        if (explicitDate is { } explicitValue)
        {
            try
            {
                if (SchoolYearCalendar.FromDate(explicitValue) != normalizedYear)
                {
                    return null;
                }

                return new CalculationReferenceDateSelection(
                    explicitValue,
                    SourceExplicit,
                    LabelExplicit,
                    IsExplicit: true,
                    IsHistoricalDefault: false);
            }
            catch (ArgumentException)
            {
                return null;
            }
        }

        try
        {
            var (startYear, endYear) = SchoolYearCalendar.ParseYears(normalizedYear);
            string currentYear = SchoolYearCalendar.FromDate(today);

            if (string.Equals(normalizedYear, currentYear, StringComparison.OrdinalIgnoreCase))
            {
                return new CalculationReferenceDateSelection(
                    today,
                    SourceCurrentDate,
                    LabelCurrentDate,
                    IsExplicit: false,
                    IsHistoricalDefault: false);
            }

            DateOnly yearEnd = new(endYear, 7, 31);
            if (today > yearEnd)
            {
                return new CalculationReferenceDateSelection(
                    yearEnd,
                    SourceYearEndDefault,
                    LabelYearEndDefault,
                    IsExplicit: false,
                    IsHistoricalDefault: true);
            }

            return null;
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    public static DateOnly? TryParseDate(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        string trimmed = text.Trim();
        string[] formats = ["yyyy-MM-dd", "yyyy/MM/dd", "dd-MM-yyyy", "dd/MM/yyyy"];
        if (DateOnly.TryParseExact(trimmed, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly exactDate))
        {
            return exactDate;
        }

        if (DateOnly.TryParse(trimmed, CultureInfo.CurrentCulture, DateTimeStyles.None, out DateOnly parsedDate))
        {
            return parsedDate;
        }

        return null;
    }
}

public static class PersistedCalculationPolicy
{
    public static CalculationPolicy? Parse(PersistedPolicyRecord record)
    {
        if (record.GradingJson.Length > RulePackageFormat.MaxInputChars)
        {
            return null;
        }

        try
        {
            using JsonDocument grading = JsonDocument.Parse(record.GradingJson);
            using var stream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(stream))
            {
                WritePackage(writer, record, grading.RootElement);
            }

            var context = new RulePackageValidationContext(record.SchoolYear, record.CycleCode, [], [], [], []);
            RulePackageResult parsed = RulePackageCodec.Parse(Encoding.UTF8.GetString(stream.ToArray()), context);
            if (!parsed.Ok)
            {
                return null;
            }

            RulePackage package = parsed.Package!;
            return new CalculationPolicy(record.RuleSetId, record.Revision, record.CycleCode, package.Algorithm,
                package.Applicability.EffectiveFrom, package.Applicability.EffectiveTo, package.Source.Kind,
                package.Source.MemoRef, false, package.Grading);
        }
        catch (JsonException)
        {
            return null;
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private static void WritePackage(Utf8JsonWriter writer, PersistedPolicyRecord record, JsonElement grading)
    {
        writer.WriteStartObject();
        writer.WriteNumber("schemaVersion", RulePackageFormat.SupportedSchemaVersion);
        writer.WriteString("algorithm", record.Algorithm);
        writer.WriteString("schoolYear", record.SchoolYear);
        writer.WriteString("cycleCode", record.CycleCode);
        writer.WriteStartObject("applicability");
        writer.WriteString("effectiveFrom", record.EffectiveFrom);
        writer.WriteString("effectiveTo", record.EffectiveTo);
        writer.WriteEndObject();
        writer.WriteStartObject("source");
        writer.WriteString("kind", record.SourceKind);
        writer.WriteString("memoRef", record.MemoRef);
        if (record.SourceNote is not null)
        {
            writer.WriteString("note", record.SourceNote);
        }
        writer.WriteEndObject();
        writer.WritePropertyName("grading");
        WriteCamelCase(writer, grading);
        foreach (string name in new[] { "coefficients", "examCounts", "weights" })
        {
            writer.WriteStartArray(name);
            writer.WriteEndArray();
        }
        writer.WriteEndObject();
    }

    private static void WriteCamelCase(Utf8JsonWriter writer, JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            writer.WriteStartObject();
            foreach (JsonProperty property in element.EnumerateObject())
            {
                string name = property.Name;
                writer.WritePropertyName(name.Length == 0 ? name : char.ToLowerInvariant(name[0]) + name[1..]);
                WriteCamelCase(writer, property.Value);
            }
            writer.WriteEndObject();
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            writer.WriteStartArray();
            foreach (JsonElement item in element.EnumerateArray())
            {
                WriteCamelCase(writer, item);
            }
            writer.WriteEndArray();
        }
        else
        {
            element.WriteTo(writer);
        }
    }
}

public sealed record PersistedPolicyRecord(
    int RuleSetId, int Revision, string SchoolYear, string CycleCode, string Algorithm,
    string EffectiveFrom, string EffectiveTo, string SourceKind, string MemoRef,
    string? SourceNote, string GradingJson);
