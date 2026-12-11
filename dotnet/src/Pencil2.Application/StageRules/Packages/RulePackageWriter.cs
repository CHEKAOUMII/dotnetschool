// Pencil2 — canonical rule-package writer + content hash (ticket 10).
// Writes properties in a fixed order with fixed encoding (UTF-8, unescaped non-ASCII),
// so identical models always produce identical bytes. The content hash is SHA-256 over
// the compact canonical bytes; it binds confirmation to what was actually reviewed,
// never to a file path or timestamp.
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Pencil2.Application.StageRules.Packages;

internal static class RulePackageWriter
{
    public static string Serialize(RulePackage package, bool indented)
    {
        ArgumentNullException.ThrowIfNull(package);
        using var stream = new MemoryStream();
        using (var writer = CreateWriter(stream, indented))
        {
            WritePackage(writer, package);
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    public static byte[] ToCanonicalBytes(RulePackage package)
    {
        ArgumentNullException.ThrowIfNull(package);
        using var stream = new MemoryStream();
        using (var writer = CreateWriter(stream, indented: false))
        {
            WritePackage(writer, package);
        }

        return stream.ToArray();
    }

    public static string ContentHash(RulePackage package)
    {
        ArgumentNullException.ThrowIfNull(package);
        return Convert.ToHexString(SHA256.HashData(ToCanonicalBytes(package))).ToLowerInvariant();
    }

    internal static string ContentHashOfCanonicalJson(string canonicalJson) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonicalJson))).ToLowerInvariant();

    private static Utf8JsonWriter CreateWriter(Stream stream, bool indented) =>
        new(stream, new JsonWriterOptions
        {
            Indented = indented,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        });

    private static void WritePackage(Utf8JsonWriter writer, RulePackage package)
    {
        writer.WriteStartObject();
        writer.WriteNumber("schemaVersion", package.SchemaVersion);
        writer.WriteString("algorithm", package.Algorithm);
        writer.WriteString("schoolYear", package.SchoolYear);
        writer.WriteString("cycleCode", package.CycleCode);

        writer.WriteStartObject("applicability");
        writer.WriteString("effectiveFrom", FormatDate(package.Applicability.EffectiveFrom));
        writer.WriteString("effectiveTo", FormatDate(package.Applicability.EffectiveTo));
        writer.WriteEndObject();

        writer.WriteStartObject("source");
        writer.WriteString("kind", package.Source.Kind);
        writer.WriteString("memoRef", package.Source.MemoRef);
        if (package.Source.Note is not null)
        {
            writer.WriteString("note", package.Source.Note);
        }

        writer.WriteEndObject();

        writer.WriteStartObject("grading");
        writer.WriteNumber("passMark", package.Grading.PassMark);
        writer.WriteNumber("scaleMax", package.Grading.ScaleMax);
        WriteBands(writer, "mentionBands", package.Grading.MentionBands);
        WriteBands(writer, "commentBands", package.Grading.CommentBands);
        writer.WriteEndObject();

        writer.WriteStartArray("coefficients");
        foreach (RulePackageCoefficient row in package.Coefficients)
        {
            writer.WriteStartObject();
            writer.WriteString("levelCode", row.LevelCode);
            writer.WriteString("streamCode", row.StreamCode);
            writer.WriteString("subjectCode", row.SubjectCode);
            writer.WriteNumber("coefficient", row.Coefficient);
            writer.WriteString("source", row.Source);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();

        writer.WriteStartArray("examCounts");
        foreach (RulePackageExamCount row in package.ExamCounts)
        {
            writer.WriteStartObject();
            writer.WriteString("levelCode", row.LevelCode);
            writer.WriteString("subjectCode", row.SubjectCode);
            writer.WriteNumber("examCount", row.ExamCount);
            writer.WriteString("source", row.Source);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();

        writer.WriteStartArray("weights");
        foreach (RulePackageSubjectWeight row in package.Weights)
        {
            writer.WriteStartObject();
            writer.WriteString("levelCode", row.LevelCode);
            writer.WriteString("subjectCode", row.SubjectCode);
            writer.WriteNumber("examWeightBps", row.ExamWeightBps);
            writer.WriteNumber("activityWeightBps", row.ActivityWeightBps);
            writer.WriteString("source", row.Source);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();

        if (package.AbsenceRisk is { } risk)
        {
            writer.WriteStartObject("absenceRisk");
            writer.WriteNumber("riskHours", risk.RiskHours);
            writer.WriteNumber("criticalHours", risk.CriticalHours);
            writer.WriteNumber("saturationHours", risk.SaturationHours);
            writer.WriteNumber("rateGain", risk.RateGain);
            writer.WriteNumber("absenceWeight", risk.AbsenceWeight);
            writer.WriteNumber("disciplineWeight", risk.DisciplineWeight);
            writer.WriteNumber("disciplineGain", risk.DisciplineGain);
            writer.WriteEndObject();
        }

        writer.WriteEndObject();
        writer.Flush();
    }

    private static void WriteBands(Utf8JsonWriter writer, string name, IReadOnlyList<RulePackageBand> bands)
    {
        writer.WriteStartArray(name);
        foreach (RulePackageBand band in bands)
        {
            writer.WriteStartObject();
            writer.WriteString("key", band.Key);
            writer.WriteString("label", band.Label);
            writer.WriteNumber("min", band.Min);
            writer.WriteNumber("max", band.Max);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }

    private static string FormatDate(DateOnly date) =>
        date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
