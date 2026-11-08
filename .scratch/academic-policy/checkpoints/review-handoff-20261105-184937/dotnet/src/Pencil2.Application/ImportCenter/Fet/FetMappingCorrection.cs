using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Pencil2.Application.Auth;
using Pencil2.Domain.Calendar;

namespace Pencil2.Application.ImportCenter.Fet;

public sealed record FetTeacherMappingEntry(
    string Key,
    string SourceName,
    int TeacherId,
    string TeacherName,
    int? PreviousTeacherId = null,
    string? PreviousTeacherName = null,
    int? ExistingAliasId = null,
    string? ExistingAliasName = null,
    string? ExistingAliasNormalized = null,
    string? ExistingAliasSource = null,
    int? ExistingAliasNormalizerVersion = null,
    bool ExistingAliasDeleted = false,
    int? ExistingAliasTeacherId = null,
    DateTime? ExistingAliasCreatedAt = null,
    DateTime? ExistingAliasUpdatedAt = null,
    DateTime? ExistingAliasDeletedAt = null);

public sealed record FetTeacherCorrectionRequest(
    string SchoolYear,
    string CycleCode,
    IReadOnlyList<FetTeacherMappingEntry> Mappings,
    int ExpectedRevision,
    string ExpectedGenerationId,
    string ExpectedDataHash,
    string Reason,
    DateTime? ExpectedTimetableUpdatedAt = null)
{
    public string SchoolYear { get; init; } = SchoolYearCalendar.ValidateSchoolYear(SchoolYear);
}

public sealed record FetSectionMappingEntry(
    string SourceName,
    string SectionCode,
    string? PreviousSectionCode = null,
    int? ExistingMappingId = null,
    string? ExistingSectionCode = null,
    string? ExistingSchoolYear = null,
    string? ExistingCycleCode = null,
    DateTime? ExistingMappingCreatedAt = null,
    DateTime? ExistingMappingUpdatedAt = null,
    DateTime? ExistingMappingDeletedAt = null);

public sealed record FetSectionCorrectionRequest(
    string SchoolYear,
    string CycleCode,
    IReadOnlyList<FetSectionMappingEntry> Mappings,
    int ExpectedRevision,
    string ExpectedGenerationId,
    string ExpectedDataHash,
    string Reason,
    DateTime? ExpectedTimetableUpdatedAt = null)
{
    public string SchoolYear { get; init; } = SchoolYearCalendar.ValidateSchoolYear(SchoolYear);
}

public static class FetMappingCorrection
{
    public const string TeacherOperation = "fet.teacher_mapping";
    public const string SectionOperation = "fet.section_mapping";

    public static bool IsMappingOperation(string? operation) =>
        operation is TeacherOperation or SectionOperation;

    public static CorrectionOperation ForTeacher(
        FetTeacherCorrectionRequest request,
        string cycleCode)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(cycleCode);

        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(new
        {
            Operation = TeacherOperation,
            request.SchoolYear,
            CycleCode = cycleCode,
            request.ExpectedRevision,
            request.ExpectedGenerationId,
            request.ExpectedDataHash,
            Mappings = request.Mappings
                .OrderBy(m => m.Key, StringComparer.Ordinal)
                .Select(m => new { m.Key, m.SourceName, m.TeacherId, m.TeacherName, m.PreviousTeacherId, m.PreviousTeacherName, m.ExistingAliasId, m.ExistingAliasName, m.ExistingAliasNormalized, m.ExistingAliasSource, m.ExistingAliasNormalizerVersion, m.ExistingAliasDeleted, m.ExistingAliasTeacherId, m.ExistingAliasCreatedAt, m.ExistingAliasUpdatedAt, m.ExistingAliasDeletedAt })
                .ToArray(),
            request.ExpectedTimetableUpdatedAt,
        });

        return new CorrectionOperation(
            TeacherOperation,
            request.SchoolYear,
            cycleCode,
            Capability.ImportWrite,
            new CorrectionTarget(
                "FetTeacherMapping",
                $"{request.SchoolYear}:{cycleCode}",
                InputDigest: Convert.ToHexString(SHA256.HashData(bytes))));
    }

    public static CorrectionOperation ForSection(
        FetSectionCorrectionRequest request,
        string cycleCode)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(cycleCode);

        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(new
        {
            Operation = SectionOperation,
            request.SchoolYear,
            CycleCode = cycleCode,
            request.ExpectedRevision,
            request.ExpectedGenerationId,
            request.ExpectedDataHash,
            Mappings = request.Mappings
                .OrderBy(m => m.SourceName, StringComparer.Ordinal)
                .Select(m => new { m.SourceName, SectionCode = m.SectionCode.ToUpperInvariant(), m.PreviousSectionCode, m.ExistingMappingId, m.ExistingSectionCode, m.ExistingSchoolYear, m.ExistingCycleCode, m.ExistingMappingCreatedAt, m.ExistingMappingUpdatedAt, m.ExistingMappingDeletedAt })
                .ToArray(),
            request.ExpectedTimetableUpdatedAt,
        });

        return new CorrectionOperation(
            SectionOperation,
            request.SchoolYear,
            cycleCode,
            Capability.ImportWrite,
            new CorrectionTarget(
                "FetSectionMapping",
                $"{request.SchoolYear}:{cycleCode}",
                InputDigest: Convert.ToHexString(SHA256.HashData(bytes))));
    }
}
