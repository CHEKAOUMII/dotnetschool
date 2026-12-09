using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Pencil2.Application.Grading;
using Pencil2.Application.ImportCenter.NotesCc;
using Pencil2.Application.StageRules;
using Pencil2.Domain.Grading;

namespace Pencil2.Application.Grades;

/// <summary>
/// Assessment identity for the marks page. Explicit codes win, then the current
/// suffix parser, then historical forms that parser does not recognize.
/// Identity strength still comes from the stored codes, not from a parsed suffix.
/// </summary>
internal static class ContinuousAssessmentMarkAssessment
{
    public const string Oral = "ORAL";
    public const string Activities = "ACTIVITIES";
    public const string UnspecifiedTitle = "تقييم غير محدد";

    private static readonly Regex ParentheticalExam = new(
        @"\(\s*(?:ال)?فرض\s*([0-9٠-٩]+|الأول|الاول|الثاني|الثالث|الرابع)\s*\)\s*$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex DashOral = new(
        @"[—–\-]\s*الفرض\s*الشفهي\s*$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex DashActivity = new(
        @"[—–\-]\s*الأنشطة\s*المندمجة\s*$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex DashExam = new(
        @"[—–\-]\s*الفرض\s*(الأول|الاول|الثاني|الثالث|الرابع|الخامس|السادس|السابع|الثامن|التاسع|العاشر|[0-9٠-٩]+)\s*$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public static ResolvedMark Resolve(GradeRecord grade, int position)
    {
        string rawSubject = (grade.Subject ?? string.Empty).Trim();
        (string? extendedCode, string? extendedBase) = ParseExtended(rawSubject);
        string legacySubject = extendedBase ?? SubjectAveraging.NormalizeSubjectName(rawSubject);
        SubjectIdentity subject = ResolveSubject(grade.SubjectCode, legacySubject);

        string? explicitAssessment = NormalizeCode(grade.Assessment);
        string? code = null;
        bool explicitUnknown = false;
        if (explicitAssessment is not null)
        {
            code = RecognizeExplicit(explicitAssessment);
            explicitUnknown = code is null;
        }
        else
        {
            string storedSubjectCode = grade.SubjectCode ?? string.Empty;
            code = LegacyAssessmentSuffix.Parse(rawSubject) ?? extendedCode
                ?? LegacyAssessmentSuffix.Parse(storedSubjectCode) ?? ParseExtended(storedSubjectCode).Code;
        }

        bool unrecognizedSuffix = code is null
            && !explicitUnknown
            && rawSubject.Length > legacySubject.Length;
        string unspecifiedLabel = explicitUnknown
            ? explicitAssessment ?? UnspecifiedTitle
            : rawSubject.Length > 0 ? rawSubject : UnspecifiedTitle;

        return new ResolvedMark
        {
            Grade = grade,
            SubjectKey = subject.Key,
            SubjectCode = subject.Code,
            DisplaySubject = subject.Label.Length == 0 ? UnspecifiedTitle : subject.Label,
            Semester = StudentGradeIdentity.NormalizeSemester(grade.Semester),
            Position = position,
            Code = code,
            ExplicitUnknown = explicitUnknown,
            UnrecognizedSuffix = unrecognizedSuffix,
            UnspecifiedLabel = unspecifiedLabel,
        };
    }

    public static SubjectIdentity ResolveReferenceSubject(string? code, string? label) =>
        ResolveSubject(code, BaseSubjectLabel(label));

    private static SubjectIdentity ResolveSubject(string? rawCode, string baseLabel)
    {
        string codeLabel = (rawCode ?? string.Empty).Trim();
        string baseCodeLabel = BaseSubjectLabel(codeLabel);
        string? canonical = MassarSubjectAliases.ResolveCode(codeLabel)
            ?? MassarSubjectAliases.ResolveCode(baseLabel)
            ?? MassarSubjectAliases.ResolveCode(baseCodeLabel);
        if (canonical is not null)
        {
            return new SubjectIdentity(canonical, SubjectCatalog.GetLabel(canonical) ?? baseLabel);
        }

        string display = baseLabel.Length > 0 ? baseLabel : baseCodeLabel;
        // Older imports used an assessment-suffixed label as the subject code.
        string? code = codeLabel == baseCodeLabel
            && (baseLabel.Length == 0 || !string.Equals(codeLabel, display, StringComparison.OrdinalIgnoreCase))
            ? NormalizeCode(codeLabel)
            : null;
        return new SubjectIdentity(code, display);
    }

    private static string BaseSubjectLabel(string? label)
    {
        string value = (label ?? string.Empty).Trim();
        return ParseExtended(value).BaseSubject ?? SubjectAveraging.NormalizeSubjectName(value);
    }

    public static string HeaderFor(string? code)
    {
        if (code is null)
        {
            return UnspecifiedTitle;
        }

        NotesCcAssessment? known = NotesCcAssessments.ResolveCode(code);
        if (known is not null)
        {
            return known.HeaderAr;
        }

        return TryExamNumber(code, out int number)
            ? "الفرض " + number.ToString(CultureInfo.InvariantCulture)
            : code;
    }

    public static bool TryExamNumber(string? code, out int number)
    {
        number = 0;
        if (code is null || !code.StartsWith("EXAM_", StringComparison.Ordinal))
        {
            return false;
        }

        return int.TryParse(code.AsSpan(5), NumberStyles.None, CultureInfo.InvariantCulture, out number)
            && number is >= StageRuleEditing.MinExamCount and <= StageRuleEditing.MaxExamCount;
    }

    public static int Family(string key) =>
        TryExamNumber(key, out _) ? 0
        : key == Oral ? 1
        : key == Activities ? 2
        : 3;

    public static bool SubjectMatches(ResolvedMark row, string requestedKey)
    {
        if (string.Equals(row.SubjectKey, requestedKey, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (row.SubjectCode is not null
            && string.Equals(row.SubjectCode, requestedKey, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return string.Equals(row.SubjectKey, "CODE:" + requestedKey, StringComparison.OrdinalIgnoreCase);
    }

    private static string? RecognizeExplicit(string code)
    {
        if (code is Oral or Activities)
        {
            return code;
        }

        return TryExamNumber(code, out int number) ? "EXAM_" + number.ToString(CultureInfo.InvariantCulture) : null;
    }

    private static (string? Code, string? BaseSubject) ParseExtended(string subject)
    {
        Match activity = DashActivity.Match(subject);
        if (activity.Success)
        {
            return (Activities, subject[..activity.Index].TrimEnd());
        }

        Match oral = DashOral.Match(subject);
        if (oral.Success)
        {
            return (Oral, subject[..oral.Index].TrimEnd());
        }

        Match exam = DashExam.Match(subject);
        if (!exam.Success)
        {
            exam = ParentheticalExam.Match(subject);
        }

        return exam.Success
            ? (TokenToExam(exam.Groups[1].Value), subject[..exam.Index].TrimEnd())
            : (null, null);
    }

    private static string? TokenToExam(string token)
    {
        int? ordinal = token switch
        {
            "الأول" or "الاول" => 1,
            "الثاني" => 2,
            "الثالث" => 3,
            "الرابع" => 4,
            "الخامس" => 5,
            "السادس" => 6,
            "السابع" => 7,
            "الثامن" => 8,
            "التاسع" => 9,
            "العاشر" => 10,
            _ => null,
        };
        if (ordinal is int named)
        {
            return "EXAM_" + named.ToString(CultureInfo.InvariantCulture);
        }

        string digits = new(token.Select(ToAsciiDigit).ToArray());
        return int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out int number)
            && number is >= StageRuleEditing.MinExamCount and <= StageRuleEditing.MaxExamCount
            ? "EXAM_" + number.ToString(CultureInfo.InvariantCulture)
            : null;
    }

    private static char ToAsciiDigit(char value) =>
        value is >= '٠' and <= '٩' ? (char)('0' + (value - '٠')) : value;

    private static string? NormalizeCode(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim().ToUpperInvariant();

    internal readonly record struct SubjectIdentity(string? Code, string Label)
    {
        public string Key => Code is not null ? "CODE:" + Code : "LEGACY:" + Label;
    }

    internal sealed class ResolvedMark
    {
        public required GradeRecord Grade { get; init; }
        public required string SubjectKey { get; init; }
        public string? SubjectCode { get; init; }
        public required string DisplaySubject { get; init; }
        public required string Semester { get; init; }
        public required int Position { get; init; }
        public string? Code { get; set; }
        public bool ExplicitUnknown { get; init; }
        public bool UnrecognizedSuffix { get; init; }
        public required string UnspecifiedLabel { get; init; }
        public string ColumnKey => Code ?? "U_" + Convert.ToHexString(Encoding.UTF8.GetBytes(UnspecifiedLabel.ToUpperInvariant()));
        public string Header => Code is null ? UnspecifiedLabel : HeaderFor(Code);
    }
}
