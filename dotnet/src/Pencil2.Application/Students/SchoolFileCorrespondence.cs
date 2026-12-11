using Pencil2.Application.Auth;
using Pencil2.Application.Data;
using Pencil2.Domain.Calendar;
using Pencil2.Domain.Students;

namespace Pencil2.Application.Students;

public sealed record SchoolFileLetterScope(string SchoolYear, string CycleCode, MovementType Direction);

public sealed record SchoolFileLetterRequest(
    string SchoolYear, MovementType Direction, IReadOnlyList<int> TransferIds, string Reference,
    DateOnly LetterDate, bool Renewal, string? IncomingRequestReference = null, DateOnly? IncomingRequestDate = null);

public sealed record SchoolFileCorrespondenceRegister(
    IReadOnlyList<StudentTransferRow> Transfers, IReadOnlyList<SchoolFileLetter> Letters)
{
    public IReadOnlyList<SchoolFileLetterVersion> Versions { get; init; } = [];
}

public interface ISchoolFileLetterStore
{
    Task<IReadOnlyList<SchoolFileLetter>> ListAsync(SchoolFileLetterScope scope, CancellationToken ct);
    Task InsertAsync(SchoolFileLetterScope scope, IReadOnlyList<SchoolFileLetter> letters, CancellationToken ct);
    Task RetireAuthoritativeAsync(SchoolFileLetterScope scope, IReadOnlyList<int> letterIds, CancellationToken ct);
    Task<bool> AdoptUnresolvedAsync(SchoolFileLetterScope scope, int letterId, DateTime expectedUpdatedAt, CancellationToken ct);
    Task<SchoolFileCorrectionResult> CommitCorrectionAsync(
        SchoolFileLetterScope scope, int letterId, DateTime expectedUpdatedAt, SchoolFileLetter successor, CancellationToken ct);
    Task RecordDispatchAsync(SchoolFileLetterScope scope, Guid batchId, string reference, DateOnly dispatchDate, CancellationToken ct);
    Task RecordReceiptAsync(SchoolFileLetterScope scope, int letterId, string? reference, DateOnly receiptDate, CancellationToken ct);
}

public interface ISchoolFileCorrespondence
{
    bool CanWrite(string schoolYear);
    Task<SchoolFileCorrespondenceRegister> ListAsync(string year, MovementType direction, CancellationToken ct = default);
    Task<SchoolFileCorrectionResult> CorrectAsync(SchoolFileCorrectionRequest request, CancellationToken ct = default);
    Task<bool> AdoptUnresolvedAsync(string year, MovementType direction, int letterId, DateTime expectedUpdatedAt, CancellationToken ct = default);
    Task<Guid> PrepareAsync(SchoolFileLetterRequest request, CancellationToken ct = default);
    Task RecordDispatchAsync(string year, MovementType direction, Guid batchId, string reference, DateOnly dispatchDate, CancellationToken ct = default);
    Task RecordReceiptAsync(string year, int letterId, string? reference, DateOnly receiptDate, CancellationToken ct = default);
}

public sealed class SchoolFileCorrespondenceService(
    ISchoolFileLetterStore store, IStudentTransferStore transfers, IUnitOfWork unit, IActorProvider actor, IAcademicWriteGuard guard)
    : ISchoolFileCorrespondence
{
    [ReadOnlyOperation]
    public bool CanWrite(string schoolYear) => !string.IsNullOrWhiteSpace(schoolYear)
        && !guard.Evaluate(AcademicWriteIntent.ForYear(Capability.CorrespondenceWrite, schoolYear)).IsRefused;

    public async Task<SchoolFileCorrespondenceRegister> ListAsync(string year, MovementType direction, CancellationToken ct = default)
    {
        var scope = CreateScope(year, direction, AccessPolicy.RequireCycle(actor.Current));
        var candidates = await transfers.ListAsync(scope.SchoolYear, scope.CycleCode, direction, ct).ConfigureAwait(false);
        var letters = await store.ListAsync(scope, ct).ConfigureAwait(false);
        return new SchoolFileCorrespondenceRegister(candidates, letters)
        {
            Versions = letters.Select(ToVersion).ToArray(),
        };
    }

    public async Task<UnresolvedLetterReport> ListUnresolvedAsync(
        string year, MovementType direction, CancellationToken ct = default)
    {
        SchoolFileCorrespondenceRegister register = await ListAsync(year, direction, ct).ConfigureAwait(false);
        UnresolvedLetterTransfer[] transfers = register.Letters
            .GroupBy(letter => letter.TransferId)
            .Where(group => group.All(letter => !letter.IsAuthoritative))
            .Select(group =>
            {
                SchoolFileLetter sample = group.OrderBy(letter => letter.Id).First();
                return new UnresolvedLetterTransfer(group.Key, sample.StudentCode, sample.StudentName, group.Count());
            })
            .ToArray();
        return new UnresolvedLetterReport(true, transfers);
    }

    public Task<SchoolFileCorrectionResult> CorrectAsync(SchoolFileCorrectionRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var scope = RequireLetterWriteScope(request.SchoolYear, request.Direction);
        string reference = RequireReference(request.Reference);
        if (SchoolYearCalendar.FromDate(request.LetterDate) != scope.SchoolYear)
        {
            throw new StudentValidationException("تاريخ المراسلة خارج سنة البيانات المحددة.");
        }

        ValidateIncomingRequest(new SchoolFileLetterRequest(
            request.SchoolYear, request.Direction, [0], reference, request.LetterDate, false,
            request.IncomingRequestReference, request.IncomingRequestDate));
        return unit.ExecuteImmediateAsync(token => CorrectCoreAsync(scope, request, reference, token), ct);
    }

    public Task<bool> AdoptUnresolvedAsync(string year, MovementType direction, int letterId, DateTime expectedUpdatedAt, CancellationToken ct = default)
    {
        var scope = RequireLetterWriteScope(year, direction);
        return unit.ExecuteImmediateAsync(token => store.AdoptUnresolvedAsync(scope, letterId, expectedUpdatedAt, token), ct);
    }

    public Task<Guid> PrepareAsync(SchoolFileLetterRequest request, CancellationToken ct = default)
    {
        var scope = RequireLetterWriteScope(request.SchoolYear, request.Direction);
        string reference = RequireReference(request.Reference);
        if (SchoolYearCalendar.FromDate(request.LetterDate) != scope.SchoolYear)
        {
            throw new StudentValidationException("تاريخ المراسلة خارج سنة البيانات المحددة.");
        }
        ValidateIncomingRequest(request);

        return unit.ExecuteImmediateAsync(async token =>
        {
            var ids = request.TransferIds.ToHashSet();
            var candidates = await transfers.ListAsync(scope.SchoolYear, scope.CycleCode, scope.Direction, token).ConfigureAwait(false);
            StudentTransferRow[] selection = candidates.Where(row => ids.Contains(row.Transfer.Id)).ToArray();
            if (ids.Count == 0 || ids.Count != selection.Length)
            {
                throw new StudentValidationException("حدد تلميذاً من لائحة التحويلات في السنة والسلك النشطين.");
            }

            TransferInstitution recipient = selection[0].OtherInstitution;
            if (string.IsNullOrWhiteSpace(recipient.Name)
                || selection.Any(row => row.OtherInstitution != recipient))
            {
                throw new StudentValidationException("حدد تلاميذ من المؤسسة نفسها لإعداد مراسلة جماعية.");
            }
            if (selection.Any(row => request.LetterDate < row.Transfer.TransferDate))
            {
                throw new StudentValidationException("تاريخ المراسلة يسبق تاريخ أحد التحويلات المحددة.");
            }

            var history = await store.ListAsync(scope, token).ConfigureAwait(false);
            if (history.Any(letter => string.Equals(letter.Reference, reference, StringComparison.OrdinalIgnoreCase)))
            {
                throw new StudentValidationException("رقم المراسلة مستعمل في هذه السنة والسلك.");
            }
            ValidateRequestHistory(request, ids, history);
            var prior = history.Where(letter => ids.Contains(letter.TransferId) && letter.IsAuthoritative)
                .ToDictionary(letter => letter.TransferId);
            if (request.Renewal)
            {
                await store.RetireAuthoritativeAsync(scope, prior.Values.Select(letter => letter.Id).ToArray(), token)
                    .ConfigureAwait(false);
            }

            Guid batchId = Guid.NewGuid();
            SchoolFileLetter[] entries = selection.Select(row => new SchoolFileLetter
            {
                BatchId = batchId, TransferId = row.Transfer.Id, Reference = reference, LetterDate = request.LetterDate,
                RecipientSchool = recipient.Name, RecipientDirectorate = recipient.Directorate,
                RecipientAcademy = recipient.Academy, StudentCode = row.Transfer.StudentCode,
                StudentName = row.FullName, Section = row.Section,
                IncomingRequestReference = OptionalReference(request.IncomingRequestReference), IncomingRequestDate = request.IncomingRequestDate,
                IssuanceKind = request.Renewal ? SchoolFileLetterIssuanceKind.Renewal : SchoolFileLetterIssuanceKind.Initial,
                IsAuthoritative = true,
                SupersedesLetterId = request.Renewal ? prior[row.Transfer.Id].Id : null,
            }).ToArray();
            await store.InsertAsync(scope, entries, token).ConfigureAwait(false);
            return batchId;
        }, ct);
    }

    public Task RecordDispatchAsync(string year, MovementType direction, Guid batchId, string reference, DateOnly dispatchDate, CancellationToken ct = default)
    {
        var scope = RequireLetterWriteScope(year, direction);
        string dispatchReference = RequireReference(reference);
        return unit.ExecuteAsync(async token =>
        {
            var letters = await store.ListAsync(scope, token).ConfigureAwait(false);
            SchoolFileLetter[] batch = letters.Where(letter => letter.BatchId == batchId).ToArray();
            if (batch.Any(letter => !letter.IsAuthoritative))
            {
                throw new StudentValidationException("هذه النسخة حلّت أخرى محلها. لا يُسجل الإرسال إلا للنسخة المعتمدة.");
            }
            if (batch.Length == 0 || dispatchDate < batch[0].LetterDate
                || batch.Any(letter => letter.ReceivedOn is DateOnly received && dispatchDate > received))
            {
                throw new StudentValidationException("تحقق من أن تاريخ الإرسال يقع بين تاريخ إعداد المراسلة وتاريخ التوصل أو التجديد.");
            }
            await store.RecordDispatchAsync(scope, batchId, dispatchReference, dispatchDate, token).ConfigureAwait(false);
        }, ct);
    }

    public Task RecordReceiptAsync(string year, int letterId, string? reference, DateOnly receiptDate, CancellationToken ct = default)
    {
        var scope = RequireLetterWriteScope(year, MovementType.Arrival);
        string? receiptReference = OptionalReference(reference);
        return unit.ExecuteAsync(async token =>
        {
            var letters = await store.ListAsync(scope, token).ConfigureAwait(false);
            SchoolFileLetter? letter = letters.FirstOrDefault(item => item.Id == letterId);
            if (letter is { IsAuthoritative: false })
            {
                throw new StudentValidationException("هذه النسخة حلّت أخرى محلها. لا يُسجل التوصل إلا للنسخة المعتمدة.");
            }
            if (letter?.DispatchedOn is not DateOnly sent || receiptDate < sent)
            {
                throw new StudentValidationException("سجّل التوصل لأحدث طلب بعد تسجيل إرساله، وتحقق من التاريخ.");
            }
            await store.RecordReceiptAsync(scope, letterId, receiptReference, receiptDate, token).ConfigureAwait(false);
        }, ct);
    }

    private SchoolFileLetterScope RequireLetterWriteScope(string year, MovementType direction) =>
        CreateScope(year, direction, guard.Require(AcademicWriteIntent.ForYear(Capability.CorrespondenceWrite, StudentValidation.RequireSchoolYear(year))));

    private static SchoolFileLetterScope CreateScope(string year, MovementType direction, string cycle)
    {
        if (direction is not (MovementType.Arrival or MovementType.Departure))
        {
            throw new StudentValidationException("نوع التحويل غير صالح لهذه المراسلة.");
        }
        string schoolYear = StudentValidation.RequireSchoolYear(year);
        return new SchoolFileLetterScope(schoolYear, cycle, direction);
    }

    private static void ValidateIncomingRequest(SchoolFileLetterRequest request)
    {
        bool hasNumber = !string.IsNullOrWhiteSpace(request.IncomingRequestReference);
        if (hasNumber != request.IncomingRequestDate.HasValue
            || request.IncomingRequestDate > request.LetterDate
            || (hasNumber && request.Direction != MovementType.Departure))
        {
            throw new StudentValidationException("أدخل رقم وتاريخ الطلب الوارد معًا وتأكد من أن التاريخ يسبق تاريخ المراسلة أو يوافقه.");
        }
    }

    private static void ValidateRequestHistory(
        SchoolFileLetterRequest request, HashSet<int> ids, IReadOnlyList<SchoolFileLetter> history)
    {
        var prior = history.Where(letter => ids.Contains(letter.TransferId)).GroupBy(letter => letter.TransferId).ToArray();
        if (!request.Renewal)
        {
            if (prior.Length > 0)
            {
                throw new StudentValidationException("توجد مراسلة مسجلة لبعض الملفات المحددة. اختر الملفات التي لم تُحرر بعد.");
            }
            return;
        }
        if (request.Direction != MovementType.Arrival || prior.Length != ids.Count || prior.Any(group =>
            group.SingleOrDefault(letter => letter.IsAuthoritative) is not { DispatchedOn: DateOnly sent, ReceivedOn: null }
            || sent > request.LetterDate))
        {
            throw new StudentValidationException("التجديد متاح للطلبات المرسلة التي لم يُسجل التوصل بملفاتها.");
        }
    }

    private async Task<SchoolFileCorrectionResult> CorrectCoreAsync(
        SchoolFileLetterScope scope, SchoolFileCorrectionRequest request, string reference, CancellationToken ct)
    {
        var history = await store.ListAsync(scope, ct).ConfigureAwait(false);
        SchoolFileLetter? letter = history.FirstOrDefault(item => item.Id == request.LetterId);
        if (letter is null)
        {
            return new SchoolFileCorrectionResult(SchoolFileCorrectionStatus.NotFound, null, null, null);
        }

        SchoolFileLetter[] family = history.Where(item => item.TransferId == letter.TransferId).ToArray();
        int authoritative = family.Count(item => item.IsAuthoritative);
        if (authoritative == 0)
        {
            return new SchoolFileCorrectionResult(SchoolFileCorrectionStatus.Unresolved, letter.Id, null, null);
        }
        if (!letter.IsAuthoritative || authoritative != 1)
        {
            return new SchoolFileCorrectionResult(SchoolFileCorrectionStatus.Conflict, letter.Id, null, null);
        }
        if (request.ExpectedUpdatedAt is DateTime expected && expected != letter.UpdatedAt)
        {
            return new SchoolFileCorrectionResult(SchoolFileCorrectionStatus.Conflict, letter.Id, null, null);
        }
        if (history.Any(item => string.Equals(item.Reference, reference, StringComparison.OrdinalIgnoreCase)))
        {
            throw new StudentValidationException("رقم المراسلة مستعمل في هذه السنة والسلك.");
        }

        var candidates = await transfers.ListAsync(scope.SchoolYear, scope.CycleCode, scope.Direction, ct).ConfigureAwait(false);
        StudentTransferRow? row = candidates.FirstOrDefault(item => item.Transfer.Id == letter.TransferId);
        if (row is null || request.LetterDate < row.Transfer.TransferDate)
        {
            throw new StudentValidationException("تاريخ المراسلة يسبق تاريخ التحويل أو التحويل خارج السنة والسلك.");
        }

        var successor = new SchoolFileLetter
        {
            BatchId = Guid.NewGuid(),
            TransferId = letter.TransferId,
            Reference = reference,
            LetterDate = request.LetterDate,
            RecipientSchool = row.OtherInstitution.Name,
            RecipientDirectorate = row.OtherInstitution.Directorate,
            RecipientAcademy = row.OtherInstitution.Academy,
            StudentCode = row.Transfer.StudentCode,
            StudentName = row.FullName,
            Section = row.Section,
            IncomingRequestReference = OptionalReference(request.IncomingRequestReference),
            IncomingRequestDate = request.IncomingRequestDate,
        };
        return await store.CommitCorrectionAsync(scope, letter.Id, request.ExpectedUpdatedAt ?? letter.UpdatedAt, successor, ct)
            .ConfigureAwait(false);
    }

    private static SchoolFileLetterVersion ToVersion(SchoolFileLetter letter) => new(
        letter.Id,
        letter.TransferId,
        letter.BatchId,
        letter.IssuanceKind switch
        {
            SchoolFileLetterIssuanceKind.Renewal => SchoolFileLetterEdition.Renewal,
            SchoolFileLetterIssuanceKind.Correction => SchoolFileLetterEdition.Correction,
            _ => SchoolFileLetterEdition.Initial,
        },
        letter.IsAuthoritative,
        letter.SupersedesLetterId,
        letter.Reference,
        letter.LetterDate,
        letter.DispatchedOn,
        letter.ReceivedOn);

    private static string RequireReference(string? value) => OptionalReference(value)
        ?? throw new StudentValidationException("رقم المراسلة مطلوب.");

    private static string? OptionalReference(string? value) => value?.Trim() switch
    {
        { Length: > 80 } => throw new StudentValidationException("رقم المراسلة يتجاوز 80 حرفًا."),
        { Length: > 0 } reference => reference,
        _ => null,
    };
}
