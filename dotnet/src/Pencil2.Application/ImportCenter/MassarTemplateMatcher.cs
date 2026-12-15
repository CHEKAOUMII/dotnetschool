// Matcher and parser for Massar student exports.
// Ported from js/import-center/students-import-parser.js and massar-templates.json.
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Pencil2.Application.ImportCenter;

public sealed class TemplateDefinition
{
    public string Id { get; set; } = string.Empty;
    public string Kind { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public List<string> SheetPatterns { get; set; } = new();
    public int MaxHeaderScanRows { get; set; } = 60;
    public Dictionary<string, List<string>> Metadata { get; set; } = new();
    public Dictionary<string, List<string>> Columns { get; set; } = new();
    public List<string> RequiredColumns { get; set; } = new();
}

public sealed class TemplatesCatalog
{
    public string Version { get; set; } = "1.0";
    public List<TemplateDefinition> Templates { get; set; } = new();
}

public sealed record HeaderBinding(
    int HeaderRowIndex,
    IReadOnlyDictionary<string, int> ColumnPositions,
    IReadOnlyList<string> MissingRequiredColumns,
    IReadOnlyList<(string Role, string Owner, int Index)> Collisions);

public sealed record SheetMetadata(
    string SchoolName,
    string Level,
    string Section,
    string SchoolYear)
{
    /// <summary>Optional official institution code read from sheet header metadata.</summary>
    public string SchoolCode { get; init; } = string.Empty;

    /// <summary>
    /// Kind-specific metadata (the NotesCC <c>massar.*</c> keys). Empty for the
    /// generic student template, so preflight can branch without a separate type.
    /// </summary>
    public IReadOnlyDictionary<string, string?> Extra { get; init; } =
        new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
}

public static partial class MassarTemplateMatcher
{
    private const int ExactMatchBonus = 1000;
    private const int MaxHeaderScanRowsDefault = 60;

    private static readonly Lazy<TemplatesCatalog> Catalog = new(LoadCatalog);

    private static readonly IReadOnlyList<string> ComposedNameRoles = new[] { "familyName", "firstName" };

    private static readonly Dictionary<string, string[]> DefaultMetadataAliases = new()
    {
        ["schoolCode"] = new[] { "رمز المؤسسة", "رمز المؤسسه", "الرمز المؤسسي", "code établissement", "code etablissement", "code_etab", "cd_etab", "school code", "schoolcode", "gresa", "رمز جريزا", "رمز كيزا", "رمز كيرزا" },
        ["schoolName"] = new[] { "المؤسسة", "اسم المؤسسة", "school", "school name", "institution", "établissement", "etablissement", "nom établissement" },
        ["level"] = new[] { "المستوى", "المستوى الدراسي", "level", "school level", "schoollevel", "niveau" },
        ["section"] = new[] { "القسم", "الفصل", "section", "class", "classe", "group" },
        ["schoolYear"] = new[] { "الموسم الدراسي", "السنة الدراسية", "السنة", "anné scolaire", "annee scolaire", "school year", "schoolyear" }
    };

    private static readonly Dictionary<string, string[]> DefaultColumnAliases = new()
    {
        ["code"] = new[] { "code", "studentcode", "massar", "massarcode", "codemassar", "codeeleve", "الرمز", "رمز", "رقم التلميذ", "cne" },
        ["familyName"] = new[] { "familyname", "lastname", "nom", "النسب", "العائلي", "الاسم العائلي" },
        ["firstName"] = new[] { "firstname", "name", "prenom", "الاسم", "الإسم", "الاسم الشخصي" },
        ["fullName"] = new[] { "fullname", "studentname", "nomcomplet", "الاسم الكامل", "الاسم والنسب" },
        ["gender"] = new[] { "gender", "sex", "genre", "النوع", "الجنس" },
        ["birthDate"] = new[] { "birthdate", "dateofbirth", "datedenaissance", "تاريخ الازدياد", "تاريخ الميلاد" },
        ["birthPlace"] = new[] { "birthplace", "placeofbirth", "lieudenaissance", "مكان الازدياد", "مكان الميلاد", "مسقط الرأس" },
        ["section"] = new[] { "القسم", "الفصل", "section", "class", "classe", "group" },
        ["level"] = new[] { "المستوى", "المستوى الدراسي", "level", "school level", "schoollevel", "niveau" },
        ["schoolName"] = new[] { "المؤسسة", "اسم المؤسسة", "school", "school name", "institution", "établissement", "etablissement", "nom établissement" }
    };

    private static readonly JsonSerializerOptions CatalogJsonOptions = new() { PropertyNameCaseInsensitive = true };
    private static readonly char[] ColonChars = new[] { ':', '：' };
    [GeneratedRegex(@"[-_\s]?\d+$")]
    private static partial Regex TrailingSectionNumber { get; }

    [GeneratedRegex(@"[\s\-_]+")]
    private static partial Regex CompactSeparatorRegex { get; }

    private static readonly (string Code, string Name)[] NonQualifiantLevels =
    {
        ("1APIC", "الأولى إعدادي مسار دولي"),
        ("2APIC", "الثانية إعدادي مسار دولي"),
        ("3APIC", "الثالثة إعدادي مسار دولي"),
        ("1AC", "الأولى ثانوي إعدادي"),
        ("2AC", "الثانية ثانوي إعدادي"),
        ("3AC", "الثالثة ثانوي إعدادي"),
        ("1AP", "الأولى ابتدائي"),
        ("2AP", "الثانية ابتدائي"),
        ("3AP", "الثالثة ابتدائي"),
        ("4AP", "الرابعة ابتدائي"),
        ("5AP", "الخامسة ابتدائي"),
        ("6AP", "السادسة ابتدائي"),
    };

    private static TemplatesCatalog LoadCatalog()
    {
        try
        {
            var assembly = typeof(MassarTemplateMatcher).Assembly;
            using var stream = assembly.GetManifestResourceStream("Pencil2.Application.ImportCenter.massar-templates.json");
            if (stream is not null)
            {
                var loaded = JsonSerializer.Deserialize<TemplatesCatalog>(stream, CatalogJsonOptions);
                if (loaded is not null)
                {
                    return loaded;
                }
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException or NotSupportedException)
        {
            // fallback to built-in dictionary
        }

        return new TemplatesCatalog();
    }

    public static TemplateDefinition GetStudentTemplate()
    {
        return Catalog.Value.Templates.FirstOrDefault(t => t.Kind == "MassarStudents")
            ?? new TemplateDefinition
            {
                Id = "default",
                Kind = "MassarStudents",
                MaxHeaderScanRows = MaxHeaderScanRowsDefault,
                Columns = DefaultColumnAliases.ToDictionary(k => k.Key, v => v.Value.ToList()),
                Metadata = DefaultMetadataAliases.ToDictionary(k => k.Key, v => v.Value.ToList()),
                RequiredColumns = new List<string> { "code" }
            };
    }

    /// <summary>
    /// Template for an import kind. Kinds without a dedicated template fall back to the
    /// student-list template (header detection is anchored on the student code column).
    /// </summary>
    public static TemplateDefinition GetTemplate(ImportKind kind)
    {
        string name = kind.ToString();
        return Catalog.Value.Templates.FirstOrDefault(t => t.Kind == name) ?? GetStudentTemplate();
    }

    public static int AliasScore(string? value, IEnumerable<string> aliases)
    {
        string key = ImportNormalizer.NormalizeKey(value);
        if (string.IsNullOrEmpty(key))
        {
            return 0;
        }

        int best = 0;
        foreach (string alias in aliases)
        {
            string aliasKey = ImportNormalizer.NormalizeKey(alias);
            if (string.IsNullOrEmpty(aliasKey))
            {
                continue;
            }

            if (key == aliasKey)
            {
                best = Math.Max(best, ExactMatchBonus + aliasKey.Length);
            }
            else if (key.Contains(aliasKey, StringComparison.Ordinal))
            {
                best = Math.Max(best, aliasKey.Length);
            }
        }

        return best;
    }

    public static bool MatchesAlias(string? value, IEnumerable<string> aliases) =>
        AliasScore(value, aliases) > 0;

    public static bool IsOnlyAlias(string? value, IEnumerable<string> aliases)
    {
        string key = Regex.Replace(ImportNormalizer.NormalizeKey(value), @"[:：]+$", string.Empty);
        return aliases.Any(alias => key == ImportNormalizer.NormalizeKey(alias));
    }

    public static int FindHeaderIndex(IReadOnlyList<string?> row, IEnumerable<string> aliases)
    {
        int bestIndex = -1;
        int bestScore = 0;
        for (int i = 0; i < row.Count; i++)
        {
            int score = AliasScore(row[i], aliases);
            if (score > bestScore)
            {
                bestScore = score;
                bestIndex = i;
            }
        }
        return bestIndex;
    }

    public static (int RowIndex, IReadOnlyList<string?> Headers) FindHeaderRow(
        IReadOnlyList<IReadOnlyList<string?>> rows,
        int maxScanRows = MaxHeaderScanRowsDefault)
    {
        int limit = Math.Min(rows.Count, maxScanRows);
        int bestIndex = -1;
        int bestScore = -1;
        IReadOnlyList<string?> bestHeaders = Array.Empty<string?>();

        string[] codeAliases = DefaultColumnAliases["code"];
        string[] fullNameAliases = DefaultColumnAliases["fullName"];
        string[] firstNameAliases = DefaultColumnAliases["firstName"];

        for (int i = 0; i < limit; i++)
        {
            var row = rows[i] ?? Array.Empty<string?>();
            int codeIdx = FindHeaderIndex(row, codeAliases);
            if (codeIdx == -1)
            {
                continue;
            }

            bool hasName = FindHeaderIndex(row, fullNameAliases) != -1 ||
                           FindHeaderIndex(row, firstNameAliases) != -1;
            int score = 1 + (hasName ? 1 : 0);
            if (score > bestScore)
            {
                bestScore = score;
                bestIndex = i;
                bestHeaders = row;
            }
        }

        return (bestIndex, bestHeaders);
    }

    public static HeaderBinding MapHeaderPositions(IReadOnlyList<string?> headers, TemplateDefinition template)
    {
        var columnAliases = template.Columns.Count > 0 ? template.Columns : DefaultColumnAliases.ToDictionary(k => k.Key, v => v.Value.ToList());
        var roles = columnAliases.Keys.ToList();

        var candidates = new List<(string Role, int Index, int Score, int RoleOrder)>();
        for (int r = 0; r < roles.Count; r++)
        {
            string role = roles[r];
            var aliases = columnAliases[role];
            for (int col = 0; col < headers.Count; col++)
            {
                int score = AliasScore(headers[col], aliases);
                if (score > 0)
                {
                    candidates.Add((role, col, score, r));
                }
            }
        }

        candidates.Sort((a, b) =>
        {
            int diff = b.Score.CompareTo(a.Score);
            if (diff != 0)
            {
                return diff;
            }
            diff = a.Index.CompareTo(b.Index);
            if (diff != 0)
            {
                return diff;
            }
            return a.RoleOrder.CompareTo(b.RoleOrder);
        });

        var positions = roles.ToDictionary(role => role, _ => -1);
        var columnOwner = new Dictionary<int, string>();
        var blocked = new Dictionary<string, (string Owner, int Index)>();

        foreach (var c in candidates)
        {
            if (positions[c.Role] != -1)
            {
                continue;
            }

            if (columnOwner.TryGetValue(c.Index, out string? owner))
            {
                if (!blocked.ContainsKey(c.Role))
                {
                    blocked[c.Role] = (owner, c.Index);
                }
                continue;
            }

            positions[c.Role] = c.Index;
            columnOwner[c.Index] = c.Role;
        }

        var collisions = blocked
            .Where(b => positions[b.Key] == -1 &&
                        ComposedNameRoles.Contains(b.Key) &&
                        ComposedNameRoles.Contains(b.Value.Owner))
            .Select(b => (b.Key, b.Value.Owner, b.Value.Index))
            .ToList();

        var missing = new List<string>();
        foreach (string req in template.RequiredColumns)
        {
            if (!positions.TryGetValue(req, out int idx) || idx == -1)
            {
                missing.Add(req);
            }
        }

        return new HeaderBinding(
            HeaderRowIndex: -1,
            ColumnPositions: positions,
            MissingRequiredColumns: missing,
            Collisions: collisions);
    }

    public static string ReadInlineValue(string? value, IEnumerable<string> aliases)
    {
        string raw = ImportNormalizer.Text(value);
        int colonIndex = raw.IndexOfAny(ColonChars);
        if (string.IsNullOrEmpty(raw) || colonIndex == -1)
        {
            return string.Empty;
        }

        string prefix = raw.Substring(0, colonIndex);
        if (!MatchesAlias(prefix, aliases))
        {
            return string.Empty;
        }

        return ImportNormalizer.Text(raw.Substring(colonIndex + 1));
    }

    public static string ReadLabeledValue(
        IReadOnlyList<IReadOnlyList<string?>> rows,
        IEnumerable<string> aliases,
        int rowLimit) =>
        ReadLabeledValue(rows, aliases, rowLimit, excludeAliases: null);

    public static string ReadLabeledValue(
        IReadOnlyList<IReadOnlyList<string?>> rows,
        IEnumerable<string> aliases,
        int rowLimit,
        IEnumerable<string>? excludeAliases)
    {
        IReadOnlyList<string>? excluded = excludeAliases as IReadOnlyList<string> ?? excludeAliases?.ToArray();
        int limit = Math.Min(rows.Count, rowLimit);
        for (int r = 0; r < limit; r++)
        {
            var row = rows[r] ?? Array.Empty<string?>();
            for (int col = 0; col < row.Count; col++)
            {
                string raw = ImportNormalizer.Text(row[col]);
                if (string.IsNullOrEmpty(raw) || !MatchesAlias(raw, aliases))
                {
                    continue;
                }

                if (excluded is not null && MatchesExcludedLabel(raw, excluded))
                {
                    continue;
                }

                string inline = ReadInlineValue(raw, aliases);
                if (!string.IsNullOrEmpty(inline))
                {
                    return inline;
                }

                if (!IsOnlyAlias(raw, aliases))
                {
                    continue;
                }

                int[] offsets = { 1, -1, 2, -2, 3, -3, 4, -4 };
                foreach (int offset in offsets)
                {
                    int targetCol = col + offset;
                    if (targetCol >= 0 && targetCol < row.Count)
                    {
                        string candidate = ImportNormalizer.Text(row[targetCol]);
                        if (!string.IsNullOrEmpty(candidate) &&
                            !MatchesAlias(candidate, aliases) &&
                            (excluded is null || !MatchesExcludedLabel(candidate, excluded)) &&
                            !Regex.IsMatch(candidate, @"^[:：—\-]+$"))
                        {
                            return candidate;
                        }
                    }
                }

                for (int rowOffset = 1; rowOffset <= 2; rowOffset++)
                {
                    int targetRow = r + rowOffset;
                    if (targetRow < limit)
                    {
                        var targetRowCells = rows[targetRow];
                        if (col < targetRowCells.Count)
                        {
                            string candidate = ImportNormalizer.Text(targetRowCells[col]);
                            if (!string.IsNullOrEmpty(candidate) &&
                                !MatchesAlias(candidate, aliases) &&
                                (excluded is null || !MatchesExcludedLabel(candidate, excluded)) &&
                                !Regex.IsMatch(candidate, @"^[:：—\-]+$"))
                            {
                                return candidate;
                            }
                        }
                    }
                }
            }
        }

        return string.Empty;
    }

    private static bool MatchesExcludedLabel(string raw, IReadOnlyList<string> excluded)
    {
        int colonIndex = raw.IndexOfAny(ColonChars);
        string labelPart = colonIndex >= 0 ? raw[..colonIndex] : raw;
        return MatchesAlias(labelPart, excluded);
    }

    public static SheetMetadata ExtractMetadata(
        IReadOnlyList<IReadOnlyList<string?>> rows,
        int headerIndex,
        TemplateDefinition template)
    {
        int limit = headerIndex == -1 ? Math.Min(rows.Count, template.MaxHeaderScanRows) : headerIndex;
        var metadataAliases = template.Metadata.Count > 0 ? template.Metadata : DefaultMetadataAliases.ToDictionary(k => k.Key, v => v.Value.ToList());

        List<string> schoolCodeAliases = metadataAliases.TryGetValue("schoolCode", out List<string>? configuredCodeAliases) && configuredCodeAliases.Count > 0
            ? configuredCodeAliases
            : DefaultMetadataAliases["schoolCode"].ToList();
        string schoolCode = ReadLabeledValue(rows, schoolCodeAliases, limit);
        string schoolName = ReadLabeledValue(rows, metadataAliases.GetValueOrDefault("schoolName", new List<string>()), limit, schoolCodeAliases);
        string level = ReadLabeledValue(rows, metadataAliases.GetValueOrDefault("level", new List<string>()), limit);
        string section = ReadLabeledValue(rows, metadataAliases.GetValueOrDefault("section", new List<string>()), limit);
        string year = ReadLabeledValue(rows, metadataAliases.GetValueOrDefault("schoolYear", new List<string>()), limit);

        return new SheetMetadata(schoolName, level, section, year)
        {
            SchoolCode = schoolCode,
        };
    }

    public static string NormalizeLevel(string? value)
    {
        string raw = ImportNormalizer.ToLatinDigits(value);
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        string upper = TrailingSectionNumber.Replace(raw.Trim().ToUpperInvariant(), string.Empty).Trim();

        foreach (var (code, name) in NonQualifiantLevels)
        {
            if (upper == code || upper.StartsWith(code, StringComparison.OrdinalIgnoreCase))
            {
                return name;
            }
        }

        var qualifiant = Levels.QualifiantLevels.MatchLevelFromSection(raw);
        if (qualifiant.Code is "tc" or "1bac" or "2bac" or "other")
        {
            string compact = CompactSeparatorRegex.Replace(upper, string.Empty);
            if (!string.Equals(compact, upper, StringComparison.Ordinal))
            {
                var compactMatch = Levels.QualifiantLevels.MatchLevelFromSection(compact);
                if (!string.Equals(compactMatch.Code, "other", StringComparison.Ordinal))
                {
                    qualifiant = compactMatch;
                }
            }
        }

        return string.Equals(qualifiant.Code, "other", StringComparison.Ordinal)
            ? raw.Trim()
            : qualifiant.Name;
    }
}
