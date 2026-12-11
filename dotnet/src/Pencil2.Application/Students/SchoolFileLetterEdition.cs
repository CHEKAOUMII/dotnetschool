using Pencil2.Domain.Students;

namespace Pencil2.Application.Students;

/// <summary>How a school-file letter was issued. The schema owner stores this on the letter row.</summary>
public enum SchoolFileLetterEdition
{
    Initial,
    Renewal,
    Correction,
}

/// <summary>
/// One issued copy. <see cref="IsAuthoritative"/> is null until the schema owner classifies a historical letter.
/// Dispatch, receipt, and renewal stay available for an unclassified copy and are refused once another copy replaced it.
/// </summary>
public sealed record SchoolFileLetterVersion(
    int LetterId,
    int TransferId,
    Guid BatchId,
    SchoolFileLetterEdition? Edition,
    bool? IsAuthoritative,
    int? SupersedesLetterId,
    string Reference,
    DateOnly LetterDate,
    DateOnly? DispatchedOn,
    DateOnly? ReceivedOn);

public sealed record SchoolFileLetterAuthority(
    int LetterId,
    bool? IsAuthoritative,
    SchoolFileLetterEdition? Edition,
    int? SupersedesLetterId,
    DateTime UpdatedAt);

public enum SchoolFileCorrectionStatus
{
    Saved,
    Conflict,
    Unresolved,
    NotFound,
    Unavailable,
}

/// <summary>
/// Corrects one transfer's current letter. The new copy receives its own number.
/// Dispatch and receipt dates stay on the copy they were recorded on.
/// </summary>
public sealed record SchoolFileCorrectionRequest(
    string SchoolYear,
    MovementType Direction,
    int LetterId,
    DateTime? ExpectedUpdatedAt,
    string Reference,
    DateOnly LetterDate,
    string? IncomingRequestReference = null,
    DateOnly? IncomingRequestDate = null);

public sealed record SchoolFileCorrectionResult(
    SchoolFileCorrectionStatus Status,
    int? LetterId,
    Guid? BatchId,
    int? SupersedesLetterId)
{
    public string? Code => Status switch
    {
        SchoolFileCorrectionStatus.Conflict => RosterArchiveCodes.LetterConflict,
        SchoolFileCorrectionStatus.Unresolved => RosterArchiveCodes.LetterUnresolved,
        SchoolFileCorrectionStatus.Unavailable => RosterArchiveCodes.LetterSchemaPending,
        _ => null,
    };

    public string Message => Status switch
    {
        SchoolFileCorrectionStatus.Saved => "اعتُمد التصحيح. تبقى النسخة السابقة برقمها وتواريخ إرسالها وتوصّلها.",
        SchoolFileCorrectionStatus.Conflict => "تعذر اعتماد التصحيح لأن النسخة لم تعد المعتمدة أو تغيّرت. أعد تحميل سجل النسخ.",
        SchoolFileCorrectionStatus.Unresolved => "هذا التحويل بلا نسخة معتمدة محسومة. يُراجع قبل التصحيح.",
        SchoolFileCorrectionStatus.NotFound => "تعذر العثور على المراسلة في السنة والسلك المحددين.",
        _ => "حقول إصدار المراسلة غير جاهزة بعد.",
    };
}

/// <summary>Transfers whose letters are stored but none is marked authoritative.</summary>
public sealed record UnresolvedLetterTransfer(
    int TransferId,
    string StudentCode,
    string StudentName,
    int LetterCount);

public sealed record UnresolvedLetterReport(
    bool EditionsReady,
    IReadOnlyList<UnresolvedLetterTransfer> Transfers);
