using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using ExcelDataReader;
using ExcelDataReader.Exceptions;
using Pencil2.Application.Students;

namespace Pencil2.Infrastructure.ImportCenter.Readers;

public sealed partial class MassarStudentAccessWorkbook : IStudentAccessWorkbook
{
    static MassarStudentAccessWorkbook() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    public Task<IReadOnlyList<StudentAccessEntry>> ReadAsync(string path, CancellationToken ct = default) =>
        Task.Run<IReadOnlyList<StudentAccessEntry>>(() => ReadWorkbook(path, ct), ct);

    private static List<StudentAccessEntry> ReadWorkbook(string path, CancellationToken ct)
    {
        var entries = new List<StudentAccessEntry>();
        try
        {
            using var stream = File.OpenRead(path);
            using var workbook = ExcelReaderFactory.CreateReader(stream);
            do
            {
                if (workbook.VisibleState is null or "" or "visible")
                {
                    ReadSheet(workbook, entries, ct);
                }
            } while (workbook.NextResult());
        }
        catch (Exception exception) when (exception is ExcelReaderException or InvalidDataException or System.Xml.XmlException)
        {
            throw new InvalidDataException("تعذرت قراءة ملف Excel. اختر ملف الرموز السرية المصدّر من مسار.");
        }

        return entries.Count > 0
            ? entries
            : throw new InvalidDataException("لم يتضمن الملف سجلات للرمز السري للتلاميذ.");
    }

    private static void ReadSheet(IExcelDataReader sheet, List<StudentAccessEntry> entries, CancellationToken ct)
    {
        var metadata = new Dictionary<string, string>();
        Dictionary<string, int>? columns = null;
        int rowNumber = 0;
        while (sheet.Read())
        {
            ct.ThrowIfCancellationRequested();
            rowNumber++;
            if (columns is null)
            {
                if (rowNumber > 50)
                {
                    return;
                }

                var headings = new Dictionary<string, int>();
                for (int column = 0; column < sheet.FieldCount; column++)
                {
                    string? key = Heading(CellText(sheet, column));
                    if (key is not null)
                    {
                        headings.TryAdd(key, column);
                    }
                }
                if (headings.ContainsKey("code") && headings.ContainsKey("password")
                    && (headings.ContainsKey("name") || headings.ContainsKey("givenName") || headings.ContainsKey("familyName")))
                {
                    columns = headings;
                    continue;
                }

                ReadMetadata(sheet, metadata);
                continue;
            }

            string Get(string key) => columns.TryGetValue(key, out int index) ? CellText(sheet, index).Trim() : "";
            string WithMetadata(string key) => NonEmpty(Get(key), metadata.GetValueOrDefault(key, ""));
            string code = Get("code");
            string familyName = Get("familyName");
            string givenName = Get("givenName");
            string name = NonEmpty(Get("name"), $"{givenName} {familyName}".Trim());
            if (code.Length == 0 || name.Length == 0 || Heading(code) == "code")
            {
                continue;
            }

            var scope = new StudentAccessScope(
                WithMetadata("year"), WithMetadata("level"), WithMetadata("section"));
            string username = NonEmpty(Get("username"), code.Contains('@') ? code : $"{code}@taalim.ma");
            string password = CellText(sheet, columns["password"]);
            entries.Add(new StudentAccessEntry(scope, code, name, Get("birth"), Get("gender"), username,
                string.IsNullOrWhiteSpace(password) ? "" : password, familyName, givenName));
        }
    }

    private static void ReadMetadata(IExcelDataReader sheet, Dictionary<string, string> metadata)
    {
        string? pending = null;
        for (int column = 0; column < sheet.FieldCount; column++)
        {
            string text = CellText(sheet, column).Trim();
            if (text.Length == 0)
            {
                continue;
            }

            int separator = text.IndexOf(':');
            string? key = Heading(separator < 0 ? text : text[..separator]);
            if (key is "year" or "section" or "level")
            {
                pending = key;
                if (separator >= 0 && text[(separator + 1)..].Trim() is { Length: > 0 } inline)
                {
                    metadata[key] = inline;
                    pending = null;
                }
            }
            else if (pending is not null)
            {
                metadata[pending] = text;
                pending = null;
            }
        }
    }

    private static string NonEmpty(string value, string fallback) => value.Length > 0 ? value : fallback;

    private static string CellText(IExcelDataReader sheet, int index) => sheet.GetValue(index) switch
    {
        null => "",
        DateTime date => date.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture),
        double number when sheet.GetNumberFormatString(index, CultureInfo.InvariantCulture) is { Length: > 0 } format
            && format.All(c => c == '0')
            => number.ToString(format, CultureInfo.InvariantCulture),
        object value => Convert.ToString(value, CultureInfo.InvariantCulture) ?? "",
    };

    private static string? Heading(string text) =>
        HeadingSeparators().Replace(text.Normalize().ToLowerInvariant()
            .Replace('أ', 'ا').Replace('إ', 'ا').Replace('آ', 'ا'), "") switch
        {
            "رقمالتلميذ" or "رمزالتلميذ" or "رمزمسار" or "مسار" or "الرمز" or "codemassar" or "cne" => "code",
            "الاسموالنسب" or "النسبوالاسم" or "الاسمالكامل" or "nometprenom" or "nomcomplet" => "name",
            "الاسم" or "prenom" or "prénom" => "givenName",
            "النسب" or "nom" => "familyName",
            "تاريخالازدياد" or "تاريخالميلاد" or "datedenaissance" => "birth",
            "الجنس" or "النوع" or "sexe" => "gender",
            "اسمالمستخدم" or "البريدالالكتروني" or "utilisateur" or "username" or "login" => "username",
            "الرمزالسري" or "القنالسري" or "القينالسري" or "كلمةالمرور" or "motdepasse" or "password" => "password",
            "السنةالدراسية" or "anneescolaire" or "annéescolaire" => "year",
            "المستوى" or "المستوىالدراسي" or "niveau" => "level",
            "القسم" or "classe" => "section",
            _ => null,
        };

    [GeneratedRegex(@"[\s\p{Mn}\p{Cf}:ـ_/\-]+")]
    private static partial Regex HeadingSeparators();
}
