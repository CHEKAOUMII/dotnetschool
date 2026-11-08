// Slice 2 (staff detail/create/edit): pure client-side form validation for the
// teacher add/edit form. Mirrors the legacy teachers-list.js form contract:
// name required; subject, phone, email optional. Server-side rules stay in
// TeacherService.Validate; this only shapes per-field UI errors.

using Pencil2.Application.Teachers;

namespace Pencil2.App.Teachers;

/// <summary>One form field value set, as typed by the user (untrimmed).</summary>
public sealed record TeacherFormFields(
    string FullName,
    string? Ppr,
    string? Subject,
    string? FunctionCode,
    string? Phone,
    string? Email);

/// <summary>A single field-level validation message for inline display.</summary>
public sealed record TeacherFieldIssue(string Field, string Message);

public static class TeacherFormValidation
{
    public const string FullNameField = nameof(TeacherFormFields.FullName);
    public const string PprField = nameof(TeacherFormFields.Ppr);
    public const string EmailField = nameof(TeacherFormFields.Email);
    public const string PhoneField = nameof(TeacherFormFields.Phone);

    private const int PprMaxLength = 32;
    private const int PhoneMinDigits = 6;

    /// <summary>
    /// Validates the editor fields. Returns an empty list when the form may be
    /// submitted. Never throws on user input.
    /// </summary>
    public static IReadOnlyList<TeacherFieldIssue> Validate(TeacherFormFields fields)
    {
        ArgumentNullException.ThrowIfNull(fields);
        List<TeacherFieldIssue> issues = [];

        if (string.IsNullOrWhiteSpace(fields.FullName))
        {
            issues.Add(new TeacherFieldIssue(FullNameField, "اسم الأستاذ مطلوب"));
        }

        string? ppr = fields.Ppr?.Trim();
        if (!string.IsNullOrEmpty(ppr) && ppr.Length > PprMaxLength)
        {
            issues.Add(new TeacherFieldIssue(PprField, "رقم التأجير طويل جدا"));
        }

        if (!IsBlank(fields.Email) && !IsPlausibleEmail(fields.Email!))
        {
            issues.Add(new TeacherFieldIssue(EmailField, "البريد الإلكتروني غير صالح"));
        }

        if (!IsBlank(fields.Phone) && !IsPlausiblePhone(fields.Phone!))
        {
            issues.Add(new TeacherFieldIssue(PhoneField, "رقم الهاتف غير صالح"));
        }

        return issues;
    }

    /// <summary>Builds the service upsert from validated fields (blanks → null).</summary>
    public static TeacherUpsert ToUpsert(TeacherFormFields fields, string schoolYear)
    {
        ArgumentNullException.ThrowIfNull(fields);
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolYear);
        return new TeacherUpsert(
            fields.FullName.Trim(),
            schoolYear.Trim(),
            BlankToNull(fields.Ppr),
            BlankToNull(fields.Subject),
            BlankToNull(fields.FunctionCode),
            BlankToNull(fields.Phone),
            BlankToNull(fields.Email));
    }

    private static bool IsBlank(string? value) => string.IsNullOrWhiteSpace(value);

    private static string? BlankToNull(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static bool IsPlausibleEmail(string value)
    {
        string email = value.Trim();
        int at = email.IndexOf('@');
        if (at <= 0 || at != email.LastIndexOf('@'))
        {
            return false;
        }

        int dot = email.LastIndexOf('.');
        return dot > at + 1 && dot < email.Length - 1 && !email.Contains(' ', StringComparison.Ordinal);
    }

    private static bool IsPlausiblePhone(string value)
    {
        int digits = 0;
        foreach (char c in value.Trim())
        {
            if (char.IsDigit(c))
            {
                digits++;
            }
            else if (c is not (' ' or '+' or '-' or '.' or '(' or ')'))
            {
                return false;
            }
        }

        return digits >= PhoneMinDigits;
    }
}
