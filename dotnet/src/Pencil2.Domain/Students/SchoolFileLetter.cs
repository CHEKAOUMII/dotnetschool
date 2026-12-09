using Pencil2.Domain.Common;

namespace Pencil2.Domain.Students;

/// <summary>Issuance kind of a school-file letter version. Stored as TEXT slugs.</summary>
public enum SchoolFileLetterIssuanceKind
{
    Initial,
    Renewal,
    Correction,
}

public static class SchoolFileLetterIssuanceKindCodes
{
    public const string Initial = "initial";
    public const string Renewal = "renewal";
    public const string Correction = "correction";

    public static readonly IReadOnlyList<string> All = [Initial, Renewal, Correction];

    public static string ToCode(SchoolFileLetterIssuanceKind kind) => kind switch
    {
        SchoolFileLetterIssuanceKind.Initial => Initial,
        SchoolFileLetterIssuanceKind.Renewal => Renewal,
        SchoolFileLetterIssuanceKind.Correction => Correction,
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    public static SchoolFileLetterIssuanceKind Parse(string? code) => code?.Trim() switch
    {
        Initial => SchoolFileLetterIssuanceKind.Initial,
        Renewal => SchoolFileLetterIssuanceKind.Renewal,
        Correction => SchoolFileLetterIssuanceKind.Correction,
        _ => throw new StudentValidationException($"نوع إصدار المراسلة غير صالح: {code}"),
    };

    public static bool IsValid(string? code) =>
        code is not null && All.Contains(code.Trim(), StringComparer.Ordinal);
}

/// <summary>One student's entry in an individual or group school-file letter.</summary>
public sealed class SchoolFileLetter : AuditableEntity, IAudited
{
    public int TransferId { get; set; }
    public Guid BatchId { get; set; }
    public SchoolFileLetterIssuanceKind IssuanceKind { get; set; } = SchoolFileLetterIssuanceKind.Initial;
    public bool IsAuthoritative { get; set; } = true;
    public int? SupersedesLetterId { get; set; }
    public string Reference { get; set; } = "";
    public DateOnly LetterDate { get; set; }
    public string RecipientSchool { get; set; } = "";
    public string RecipientDirectorate { get; set; } = "";
    public string RecipientAcademy { get; set; } = "";
    public string StudentCode { get; set; } = "";
    public string StudentName { get; set; } = "";
    public string Section { get; set; } = "";
    public string? IncomingRequestReference { get; set; }
    public DateOnly? IncomingRequestDate { get; set; }
    public string? DispatchReference { get; set; }
    public DateOnly? DispatchedOn { get; set; }
    public string? ReceiptReference { get; set; }
    public DateOnly? ReceivedOn { get; set; }
}
