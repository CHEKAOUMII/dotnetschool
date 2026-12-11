using Pencil2.Application.Auth;
using Pencil2.Application.Data;
using Pencil2.Application.Teachers;
using Pencil2.Domain.Common;
using Pencil2.Domain.Staff;
using Pencil2.Domain.Teachers;

namespace Pencil2.Application.Staff;

public sealed class WorkCertificateService(
    ITeacherRepository teachers,
    IWorkCertificateRepository certificates,
    IAcademicWriteGuard guard,
    IUnitOfWork unit)
{
    public AcademicWriteDecision GetWriteDecision(string schoolYear) =>
        guard.Evaluate(AcademicWriteIntent.ForYear(Capability.StaffWrite, schoolYear));

    public Task<IReadOnlyList<Teacher>> ListEmployeesAsync(string schoolYear, CancellationToken ct) =>
        Task.Run<IReadOnlyList<Teacher>>(() => teachers.List(schoolYear, ct)
            .Where(teacher => teacher.Active).ToArray(), ct);

    public Task<IReadOnlyList<WorkCertificate>> ListCertificatesAsync(string schoolYear, CancellationToken ct) =>
        certificates.ListAsync(schoolYear, ct);

    [ReadOnlyOperation]
    public Task<int> NextCertificateNumberAsync(string schoolYear, CancellationToken ct) =>
        certificates.NextNumberAsync(schoolYear, ct);

    public Task<WorkCertificate> IssueCertificateAsync(IssueWorkCertificateRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        guard.Require(AcademicWriteIntent.ForYear(Capability.StaffWrite, request.SchoolYear));
        if (request.Number is < 1 or > WorkCertificate.MaxNumber
            || request.IssueDate == default
            || !Enum.IsDefined(request.Language))
        {
            throw new BusinessRuleException("تحقق من رقم الشهادة وتاريخها ولغتها.");
        }

        return Task.Run(() => unit.ExecuteAsync(token =>
        {
            Teacher? teacher = teachers.Find(request.TeacherId, token);
            if (teacher is null || !teacher.Active || teacher.SchoolYear != request.SchoolYear)
            {
                throw new BusinessRuleException("اختر موظفًا مزاولًا في السنة الدراسية الحالية.");
            }

            bool isFrench = request.Language == WorkCertificateLanguage.French;
            WorkCertificateFrenchDetails? details = request.FrenchDetails;
            string? name = isFrench
                ? (details is null ? teacher.FullNameFr?.Trim() : details.Name?.Trim())
                : teacher.FullName?.Trim();
            if (string.IsNullOrWhiteSpace(name))
            {
                throw new BusinessRuleException(isFrench
                    ? "أدخل الاسم بالفرنسية كما سيظهر في شهادة العمل."
                    : "بيانات الموظف لا تتضمن اسمًا كاملاً.");
            }

            return certificates.IssueAsync(new WorkCertificate
            {
                SchoolYear = request.SchoolYear,
                TeacherId = teacher.Id,
                Number = request.Number,
                IssueDate = request.IssueDate,
                Language = request.Language,
                EmployeeName = name,
                Gender = teacher.Gender,
                Ppr = teacher.Ppr,
                Cin = teacher.Cin,
                Cadre = isFrench && details is not null ? TrimOrNull(details.Cadre) : teacher.Cadre,
                Function = isFrench && details is not null ? TrimOrNull(details.Function) : teacher.FunctionTitle,
                HireDate = teacher.HireDate,
            }, token);
        }, ct), ct);
    }

    public Task RemoveCertificatesAsync(string schoolYear, IReadOnlyList<int> ids, CancellationToken ct)
    {
        guard.Require(AcademicWriteIntent.ForYear(Capability.StaffWrite, schoolYear));
        return unit.ExecuteAsync(token => certificates.RemoveAsync(schoolYear, ids, token), ct);
    }

    private static string? TrimOrNull(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
