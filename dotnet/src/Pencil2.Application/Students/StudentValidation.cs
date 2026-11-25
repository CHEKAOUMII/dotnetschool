// M1 Students — input validation, ported from main/ipc/validation.js.
// Error contracts preserved: Arabic messages, INVALID_SCHOOL_YEAR code,
// pagination defaults (page 1, size 20, max 500), totalPages=1 when empty (PQ-4).

using System.Text.RegularExpressions;
using Pencil2.Domain.Students;

namespace Pencil2.Application.Students;

public static partial class StudentValidation
{
    public const int DefaultPageSize = 20;
    public const int MaxPageSize = 500;

    [GeneratedRegex(@"^[0-9]{4}/[0-9]{4}$")]
    private static partial Regex SchoolYearRegex();

    [GeneratedRegex(@"^(?:\d{4}[-/]\d{1,2}[-/]\d{1,2}|\d{1,2}[-/]\d{1,2}[-/]\d{4})$")]
    private static partial Regex DateRegex();

    private static string FieldLabel(string fieldName) => fieldName switch
    {
        "code" or "massar_code" => "رمز مسار",
        "full_name" => "الاسم الكامل",
        "family_name" => "النسب",
        "school_year" => "السنة الدراسية",
        "birth_date" => "تاريخ الازدياد",
        "movement_date" => "تاريخ الحركة",
        "section" or "class_name" => "القسم",
        _ => fieldName,
    };

    /// <summary>requireFields: every named field present and non-blank.</summary>
    public static void RequireFields(
        IReadOnlyDictionary<string, object?> data, params string[] fields)
    {
        var missing = fields
            .Where(f => !data.TryGetValue(f, out object? v) || v is null
                || (v is string s && string.IsNullOrWhiteSpace(s)))
            .ToList();
        if (missing.Count > 0)
        {
            throw new StudentValidationException($"الحقول المطلوبة ناقصة: {string.Join("، ", missing.Select(FieldLabel))}");
        }
    }

    /// <summary>validateSchoolYear: YYYY/YYYY, code INVALID_SCHOOL_YEAR.</summary>
    public static string RequireSchoolYear(string? value)
    {
        string str = value?.Trim() ?? string.Empty;
        if (str.Length == 0)
        {
            throw new StudentValidationException("السنة الدراسية مطلوبة", "INVALID_SCHOOL_YEAR");
        }

        if (!SchoolYearRegex().IsMatch(str))
        {
            throw new StudentValidationException(
                "السنة الدراسية يجب أن تكون بصيغة YYYY/YYYY (مثال: 2024/2025)", "INVALID_SCHOOL_YEAR");
        }

        return str;
    }

    /// <summary>normalizeYear: trim, empty stays empty (caller decides).</summary>
    public static string NormalizeYear(string? value) => value?.Trim() ?? string.Empty;

    /// <summary>validateDate: structural check only (dd/MM/yyyy or yyyy-MM-dd).</summary>
    public static DateOnly RequireDate(string fieldName, string? value)
    {
        string label = FieldLabel(fieldName);
        string str = value?.Trim() ?? string.Empty;
        if (str.Length == 0)
        {
            throw new StudentValidationException($"{label}: التاريخ مطلوب.");
        }

        if (!DateRegex().IsMatch(str))
        {
            throw new StudentValidationException($"{label}: صيغة التاريخ غير صحيحة (dd/MM/yyyy).");
        }

        string normalized = str.Replace('/', '-');
        // M3: the date is written invariantly; parse it invariantly too. Under
        // ar-SA the current-calendar overload rejects a Gregorian year.
        if (!DateOnly.TryParseExact(normalized, ["yyyy-M-d", "d-M-yyyy"],
                System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out var date))
        {
            throw new StudentValidationException($"{label}: صيغة التاريخ غير صحيحة (dd/MM/yyyy).");
        }

        return date;
    }

    public static DateOnly? OptionalDate(string fieldName, string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return RequireDate(fieldName, value);
    }

    /// <summary>normalizePagination port.</summary>
    public static (int Page, int PageSize, int Offset) NormalizePagination(int page, int pageSize)
    {
        int p = Math.Max(1, page <= 0 ? 1 : page);
        int raw = pageSize <= 0 ? DefaultPageSize : pageSize;
        int size = Math.Min(MaxPageSize, Math.Max(1, raw));
        return (p, size, (p - 1) * size);
    }

    /// <summary>buildPaginatedResult port (PQ-4: totalPages is 1 when total is 0).</summary>
    public static PagedResult<T> BuildPaged<T>(IReadOnlyList<T> rows, int total, int page, int pageSize)
    {
        int safeTotal = Math.Max(0, total);
        return new PagedResult<T>(rows, safeTotal, page, pageSize,
            safeTotal == 0 ? 1 : (int)Math.Ceiling(safeTotal / (double)pageSize));
    }

    /// <summary>
    /// Renderer alias normalization for inbound payloads: massar_code -> code,
    /// class_name -> section (inverse of mapStudentAliases).
    /// </summary>
    public static Dictionary<string, object?> NormalizeAliases(IReadOnlyDictionary<string, object?> data)
    {
        var copy = new Dictionary<string, object?>(data, StringComparer.Ordinal);
        if (copy.TryGetValue("massar_code", out object? code) && !copy.ContainsKey("code"))
        {
            copy["code"] = code;
        }

        if (copy.TryGetValue("class_name", out object? cls) && !copy.ContainsKey("section"))
        {
            copy["section"] = cls;
        }

        return copy;
    }
}
