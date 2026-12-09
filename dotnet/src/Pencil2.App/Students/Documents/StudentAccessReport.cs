using System.Globalization;
using Pencil2.Application.Students;

namespace Pencil2.App.Students.Documents;

internal sealed record NumberedEntry(int Number, StudentAccessEntry Student);

internal sealed class StudentAccessReport(
    IReadOnlyList<NumberedEntry> rows, bool cards, bool includePasswords,
    bool printDate, bool pageNumbers, IReadOnlyDictionary<string, byte[]>? photos = null)
{
    internal const string Portal = "https://moutamadris.men.gov.ma";
    internal const string MissingPassword = "غير متوفر";
    internal const string MaskedPassword = "••••••••";
    internal static readonly string[] Headers =
        ["الرقم", "رمز مسار", "النسب", "الاسم", "الاسم الكامل", "الجنس", "تاريخ الازدياد", "القسم", "اسم المستخدم", "كلمة المرور"];

    internal bool Cards { get; } = cards;
    internal bool PrintDate { get; } = printDate;
    internal bool PageNumbers { get; } = pageNumbers;
    internal string Title => Cards ? "بطاقات الولوج إلى متمدرس" : "لائحة القن السري للتلاميذ";
    internal DateTimeOffset CapturedAt { get; } = DateTimeOffset.Now;
    internal IReadOnlyList<StudentAccessScope> Scopes { get; } = rows.Select(row => row.Student.Scope).ToArray();
    internal string SchoolYear { get; } = JoinScopes(rows.Select(row => row.Student.Scope.SchoolYear));
    internal string Level { get; } = JoinScopes(rows.Select(row => row.Student.Scope.Level));
    internal string Section { get; } = JoinScopes(rows.Select(row => row.Student.Scope.Section));
    internal string Statistics { get; } =
        $"عدد التلاميذ: {rows.Count}   |   ذكور: {rows.Count(r => r.Student.Gender is "ذكر" or "M" or "m")}   |   إناث: {rows.Count(r => r.Student.Gender is "أنثى" or "انثى" or "F" or "f")}   |   بلا رمز: {rows.Count(r => r.Student.Password.Length == 0)}";
    internal string[][] Values { get; } = rows.Select(row => new[]
    {
        row.Number.ToString(CultureInfo.InvariantCulture), row.Student.Code, row.Student.FamilyName, row.Student.GivenName, row.Student.Name,
        row.Student.Gender, row.Student.BirthDate, row.Student.Scope.Section, row.Student.Username, PasswordText(row.Student.Password, includePasswords),
    }).ToArray();
    internal int[] ListColumns { get; } =
        rows.All(row => row.Student.FamilyName.Length > 0 && row.Student.GivenName.Length > 0)
            ? [0, 1, 2, 3, 5, 6, 7, 8, 9] : [0, 1, 4, 5, 6, 7, 8, 9];
    private readonly Dictionary<string, byte[]>? _photos = cards && photos is not null
        ? rows.Select(row => row.Student.Code).Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(photos.ContainsKey).ToDictionary(code => code, code => photos[code], StringComparer.OrdinalIgnoreCase)
        : null;

    internal byte[]? PhotoFor(string[] row) => _photos?.GetValueOrDefault(row[1]);

    internal static string PasswordText(string password, bool visible) => password.Length == 0
        ? MissingPassword
        : visible ? password : MaskedPassword;

    internal string ScopeText => string.Join("   |   ", new[]
    {
        Section.Length > 0 ? $"القسم: {Section}" : "",
        Level.Length > 0 ? $"المستوى: {Level}" : "",
    }.Where(value => value.Length > 0));

    internal IEnumerable<string> ContextLines()
    {
        if (SchoolYear.Length > 0)
        {
            yield return $"السنة الدراسية: {SchoolYear}";
        }
        if (ScopeText.Length > 0)
        {
            yield return ScopeText;
        }
        yield return Statistics;
        if (PrintDate)
        {
            yield return $"تاريخ الطباعة: {CapturedAt.ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture)}";
        }
    }

    internal static string[] CardLines(string[] row) =>
        [$"{row[0]}   |   {row[4]}   |   {row[7]}", Portal, $"اسم المستخدم: {row[8]}", $"كلمة المرور: {row[9]}"];

    private static string JoinScopes(IEnumerable<string> values) =>
        string.Join("، ", values.Where(value => value.Length > 0).Distinct());
}
