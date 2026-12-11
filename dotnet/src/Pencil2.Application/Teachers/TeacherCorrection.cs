using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Pencil2.Application.Auth;
using Pencil2.Domain.Teachers;

namespace Pencil2.Application.Teachers;

public sealed record TeacherFunctionMetadata(string? FunctionTitle, string ScopeType);

public sealed record TeacherCorrectionRequest(
    int TeacherId, TeacherUpsert Fields, DateTime ExpectedUpdatedAt,
    string CycleScope, string Reason)
{
    public TeacherFunctionMetadata? FunctionMetadata { get; init; }
}

public sealed record TeacherCorrectionSnapshot(
    int TeacherId, string SchoolYear, DateTime UpdatedAt, ImmutableArray<string> Cycles)
{
    public string? FunctionCode { get; init; }
}

public interface ITeacherCorrectionStore
{
    Task<TeacherCorrectionSnapshot?> ReadAsync(int teacherId, CancellationToken ct = default);
    Task UpdateAsync(TeacherCorrectionRequest request, CancellationToken ct = default);
}

public static class TeacherCorrection
{
    public const string Operation = "teacher.update";

    public static string CycleScope(IEnumerable<string> cycles) =>
        JsonSerializer.Serialize(cycles.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));

    public static CorrectionOperation For(TeacherCorrectionRequest request, string cycle)
    {
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(new
        {
            request.Fields,
            request.ExpectedUpdatedAt,
            request.CycleScope,
            request.FunctionMetadata,
        });
        return new CorrectionOperation(Operation, request.Fields.SchoolYear, cycle, Capability.TeachersWrite,
            new CorrectionTarget(nameof(Teacher), request.TeacherId.ToString(CultureInfo.InvariantCulture),
                InputDigest: Convert.ToHexString(SHA256.HashData(bytes))));
    }
}
