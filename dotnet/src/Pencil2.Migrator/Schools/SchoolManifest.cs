using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Pencil2.Contracts.Tenancy;

namespace Pencil2.Migrator.Schools;

// Only non-secret, synthetic metadata belongs here. Resource names are bound
// to a stable identifier, never derived from a user-supplied school code.
internal sealed record SchoolManifest(Guid TenantId, Guid OperationId, string Code, string Name,
    string SchoolCode, string Year, string Director, string Actor, string Reason, string Kind)
{
    internal string DatabaseName => $"p2_school_{TenantId:N}";
    internal string RuntimeRole => $"p2_run_{TenantId:N}";
    internal string OwnerRole => $"p2_owner_{TenantId:N}";
    internal string CredentialRef => $"school/{TenantId:N}/runtime";

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.General)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
    };

    internal static SchoolManifest Parse(string json)
    {
        var value = JsonSerializer.Deserialize<SchoolManifest>(json, Options)
            ?? throw new InvalidDataException();
        if (value.TenantId == Guid.Empty || value.OperationId == Guid.Empty ||
            value.Kind is not ("Demo" or "Training" or "Trial") ||
            new[] { value.Name, value.Director, value.Actor, value.Reason, value.SchoolCode }.Any(
                text => string.IsNullOrWhiteSpace(text) || text.Length > 160 || text.Any(char.IsControl) || text.Trim() != text) ||
            value.Year.Length != 9 || value.Year[4] != '/' ||
            !int.TryParse(value.Year.AsSpan(0, 4), NumberStyles.None, CultureInfo.InvariantCulture, out int start) ||
            !int.TryParse(value.Year.AsSpan(5), NumberStyles.None, CultureInfo.InvariantCulture, out int end) ||
            start < 2000 || end != start + 1 || value.Code.Length > 64)
        {
            throw new InvalidDataException();
        }

        return value with { Code = LoginCode.Normalize(value.Code) };
    }
}
