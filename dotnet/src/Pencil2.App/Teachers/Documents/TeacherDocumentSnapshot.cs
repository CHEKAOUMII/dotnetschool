// Shared snapshot for the two individual teacher documents. Values are copied at
// capture time; the PDF/print renderers never read a live query or the window.
using Pencil2.App.Common.Documents;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Teachers;
using Pencil2.Domain.Teachers;

namespace Pencil2.App.Teachers.Documents;

public enum TeacherCardScope
{
    Concise,
    Comprehensive,
}

/// <summary>Selectable supporting sections of the comprehensive information card.</summary>
public sealed record TeacherDocumentOptions(
    TeacherCardScope CardScope,
    bool IncludeContact,
    bool IncludeQualifications,
    bool IncludeFamily,
    bool IncludeService,
    bool IncludeTeaching);

public sealed record TeacherDocumentSnapshot : IDocumentOutputSnapshot
{
    public required string DocumentSchoolYear { get; init; }
    public required string Cycle { get; init; }
    public required string Context { get; init; }
    public required DateTimeOffset CapturedAt { get; init; }
    public required bool IsPersonalForm { get; init; }
    public required Teacher Teacher { get; init; }
    public TeacherProfileDetailsSnapshot? Profile { get; init; }
    public IReadOnlyList<string> Affiliations { get; init; } = [];
    public IReadOnlyList<TeacherSectionSummary> TeachingRows { get; init; } = [];
    public IReadOnlyList<TeacherInstitutionStructureRow> StructureRows { get; init; } = [];
    public IReadOnlyList<TeacherLessonRow> Lessons { get; init; } = [];
    public required TeacherWorkloadSummary Workload { get; init; }
    public TeacherDocumentOptions Options { get; init; } = new(
        TeacherCardScope.Comprehensive, true, true, true, true, true);
    public string? DataSourceNote { get; init; }
    public bool ShowSeal { get; init; }
    public DocumentBrandingSnapshot? Branding { get; init; }
    public PdfInputSize InputSize { get; init; } = new(1, 0);

    public int RowCount => 1;

    public string Title => IsPersonalForm ? "الورقة الشخصية للأستاذ" : "بطاقة معلومات الأستاذ";

    public string SuggestedFileName => IsPersonalForm ? "teacher-personal-form.pdf" : "teacher-card.pdf";

    public string DocumentKind => IsPersonalForm ? "teacher-personal-form" : "teacher-card";
    public PdfDocumentMetadata ToPdfMetadata() => new()
    {
        Kind = DocumentKind,
        Title = Title,
        SchoolYear = DocumentSchoolYear,
        Context = Context,
        Cycle = TeacherDocumentLabels.Cycle(Cycle),
        CapturedAt = CapturedAt,
        RowCount = null,
        SuggestedFileName = SuggestedFileName,
        Branding = Branding,
        ShowSeal = ShowSeal,
    };

    public TeacherDocumentPdf ToPdfDocument() => new(this);

    public TeacherDocumentSnapshot WithBranding(DocumentBrandingSnapshot? branding) =>
        this with { Branding = branding };

    public TeacherDocumentSnapshot WithComputedInputSize() =>
        this with { InputSize = new PdfInputSize(1, Math.Max(1, CountCharacters())) };

    private int CountCharacters()
    {
        int count = DocumentSchoolYear.Length + Cycle.Length + Context.Length
            + Teacher.FullName.Length + (Teacher.Ppr?.Length ?? 0) + (Teacher.FullNameFr?.Length ?? 0)
            + (Teacher.Cin?.Length ?? 0) + (Teacher.Address?.Length ?? 0) + (Teacher.Phone?.Length ?? 0);
        TeacherProfileDetailsData? d = Profile?.Data;
        if (d is not null)
        {
            count += (d.Nationality?.Length ?? 0) + (d.SalaryScale?.Length ?? 0)
                + (d.LastAcademicQualificationTitle?.Length ?? 0)
                + (d.LastProfessionalQualificationTitle?.Length ?? 0)
                + (d.Notes?.Length ?? 0);
        }
        count += Profile?.Qualifications.Sum(q => (q.Title?.Length ?? 0) + (q.Specialty?.Length ?? 0)
            + (q.AwardingInstitution?.Length ?? 0) + (q.Year?.Length ?? 0)) ?? 0;
        count += Profile?.ServiceHistory.Sum(s => (s.Task?.Length ?? 0) + (s.Institution?.Length ?? 0)
            + (s.Locality?.Length ?? 0) + (s.Directorate?.Length ?? 0) + (s.FromDate?.Length ?? 0)
            + (s.ToDate?.Length ?? 0)) ?? 0;
        count += TeachingRows.Sum(r => r.Section.Length + r.Subject.Length + (r.LevelLabel?.Length ?? 0));
        count += Lessons.Sum(l => l.Section.Length + l.Subject.Length + (l.Room?.Length ?? 0));
        count += StructureRows.Sum(r => r.LevelLabel.Length + r.Sections.Length);
        count += Affiliations.Sum(a => a.Length);
        return count;
    }

    /// <summary>
    /// Copy the teacher row so a later EF/window mutation cannot change a captured
    /// document. The snapshot owns only copied values.
    /// </summary>
    public static Teacher CloneTeacher(Teacher source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return new Teacher
        {
            Id = source.Id,
            CreatedAt = source.CreatedAt,
            UpdatedAt = source.UpdatedAt,
            DeletedAt = source.DeletedAt,
            SchoolYear = source.SchoolYear,
            FullName = source.FullName,
            Ppr = source.Ppr,
            Subject = source.Subject,
            FunctionCode = source.FunctionCode,
            Phone = source.Phone,
            Email = source.Email,
            FullNameFr = source.FullNameFr,
            Cin = source.Cin,
            Gender = source.Gender,
            Cadre = source.Cadre,
            Grade = source.Grade,
            Echelon = source.Echelon,
            FunctionTitle = source.FunctionTitle,
            SpecialtySubject = source.SpecialtySubject,
            BirthDate = source.BirthDate,
            BirthPlace = source.BirthPlace,
            HireDate = source.HireDate,
            MaritalStatus = source.MaritalStatus,
            Address = source.Address,
            Source = source.Source,
            IsSurplus = source.IsSurplus,
            Position = source.Position,
            Statut = source.Statut,
            ScopeType = source.ScopeType,
            IsAssigned = source.IsAssigned,
            Active = source.Active,
        };
    }

    public static TeacherProfileDetailsSnapshot? CloneProfile(TeacherProfileDetailsSnapshot? source) =>
        source is null ? null : source with
        {
            Qualifications = source.Qualifications.ToList(),
            ServiceHistory = source.ServiceHistory.ToList(),
        };
}