using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.ImportCenter.Ministry;
using Pencil2.Application.Teachers;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Teachers;

namespace Pencil2.Infrastructure.ImportCenter.Readers;

public sealed class PprXmlReader : IKindImportReader
{
    private static readonly Regex ExportFileName = new(
        @"^\d{5}[A-Z]_(?<date>\d{8})",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly string[] ServiceJsonFields =
    [
        "CD_NIVENS",
        "CD_DISCIP",
        "CD_FILIERE",
        "NBR_HEURE_ENS",
        "NBR_CLASSE",
        "NEFSTAT10",
    ];

    private static readonly IReadOnlyDictionary<string, LookupDefinition> LookupDefinitions =
        new Dictionary<string, LookupDefinition>(StringComparer.OrdinalIgnoreCase)
        {
            ["R_GRADE"] = new(["CD_GRADE"], ["LL_GRADE"], ["LA_GRADE"]),
            ["R_CADRE"] = new(["CD_CADRE"], ["LL_CADRE"], ["LA_CADRE"]),
            ["R_DISCIP"] = new(["CD_DISCIP"], ["LL_DISCIP"], ["LA_DISCIP"]),
            ["R_FONCT"] = new(["CD_FONC"], ["LL_FONC"], ["LA_FONC"]),
            ["R_SITFAM"] = new(
                ["SIT_FAM", "CD_SITFAM", "CD_SIT_FAM"],
                ["LL_SITFAM", "LL_SIT_FAM"],
                ["LA_SITFAM", "LA_SIT_FAM"]),
            ["R_POSITION"] = new(
                ["CD_POSITION", "POSITION"],
                ["LL_POSITION"],
                ["LA_POSITION"]),
            ["R_STATUT"] = new(
                ["CD_STATUT", "STATUT"],
                ["LL_STATUT"],
                ["LA_STATUT"]),
            ["R_DIPSCOL"] = new(["CD_DIPS"], ["LL_DIPS"], ["LA_DIPS"]),
            ["R_DIPPROF"] = new(["CD_DIPP"], ["LL_DIPP"], ["LA_DIPP"]),
        };

    private static readonly HashSet<string> TableNames = new(
        ["DATAIDENTIFPERSONNEL", "ACTIVITE", "R_TABSERV", .. LookupDefinitions.Keys],
        StringComparer.OrdinalIgnoreCase);

    public ImportKind Kind => ImportKind.PprTeachers;

    public bool CanRead(string fileName) =>
        IsXmlFileName(fileName);

    private static bool IsXmlFileName(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return false;
        }

        string name = Path.GetFileName(fileName);
        return !name.StartsWith("~$", StringComparison.Ordinal)
            && string.Equals(Path.GetExtension(name), ".xml", StringComparison.OrdinalIgnoreCase);
    }

    public Task<IReadOnlyList<ImportRow>> ReadAsync(
        string path,
        ImportKind kind,
        CancellationToken ct = default)
    {
        if (kind != Kind)
        {
            throw new ArgumentException(
                $"The PPR reader only serves {nameof(ImportKind.PprTeachers)}.", nameof(kind));
        }

        return ReadAsync(path, ct);
    }

    public async Task<IReadOnlyList<ImportRow>> ReadAsync(
        string path,
        CancellationToken ct = default)
    {
        ImportReadResult readResult = await ReadWithMetadataAsync(path, ct).ConfigureAwait(false);
        return readResult.Rows;
    }

    public async Task<ImportReadResult> ReadWithMetadataAsync(
        string path,
        CancellationToken ct = default)
    {
        EnsureReadable(path);
        XDocument document = await SafeXml.LoadAsync(path, "DsAgentExport", ct).ConfigureAwait(false);
        return ReadDocument(path, document, ct);
    }

    private static void EnsureReadable(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        if (!IsXmlFileName(path))
        {
            throw new InvalidDataException("The PPR reader accepts .xml files only.");
        }
    }

    private static ImportReadResult ReadDocument(string path, XDocument document, CancellationToken ct)
    {
        PprTables tables = ReadTables(document, ct);
        IReadOnlyDictionary<string, Dictionary<string, MinistryLabels>> lookups =
            BuildLookups(tables);
        IReadOnlyList<ImportRow> rows = BuildRows(tables, lookups, ct);
        var metadata = BuildMetadata(path, tables);
        return new ImportReadResult(rows, metadata);
    }

    private static PprTables ReadTables(XDocument document, CancellationToken ct)
    {
        var tables = new PprTables();
        var pendingElements = new Stack<XElement>(document.Root!.Elements().Reverse());
        while (pendingElements.TryPop(out XElement? element))
        {
            ct.ThrowIfCancellationRequested();
            if (SafeXml.HasLocalName(element, "schema"))
            {
                continue;
            }

            if (TableNames.Contains(element.Name.LocalName))
            {
                tables.Add(element.Name.LocalName, element);
                continue;
            }

            foreach (XElement child in element.Elements().Reverse())
            {
                pendingElements.Push(child);
            }
        }

        return tables;
    }

    private static Dictionary<string, Dictionary<string, MinistryLabels>> BuildLookups(
        PprTables tables)
    {
        var lookups = new Dictionary<string, Dictionary<string, MinistryLabels>>(
            StringComparer.OrdinalIgnoreCase);

        foreach ((string tableName, LookupDefinition definition) in LookupDefinitions)
        {
            lookups[tableName] = BuildLookup(tables.Get(tableName), definition);
        }

        return lookups;
    }

    private static Dictionary<string, MinistryLabels> BuildLookup(
        IReadOnlyList<XElement> rows,
        LookupDefinition definition)
    {
        var lookup = new Dictionary<string, MinistryLabels>(StringComparer.OrdinalIgnoreCase);
        foreach (XElement row in rows)
        {
            AddLookupLabel(lookup, row, definition);
        }

        return lookup;
    }

    private static void AddLookupLabel(
        Dictionary<string, MinistryLabels> lookup,
        XElement row,
        LookupDefinition definition)
    {
        string? code = ReadField(row, definition.CodeFields);
        if (code is not null)
        {
            lookup.TryAdd(
                NormalizeLookupCode(code),
                new MinistryLabels(
                    ReadField(row, definition.FrenchFields) ?? string.Empty,
                    ReadField(row, definition.ArabicFields) ?? string.Empty));
        }
    }

    private static List<ImportRow> BuildRows(
        PprTables tables,
        IReadOnlyDictionary<string, Dictionary<string, MinistryLabels>> lookups,
        CancellationToken ct)
    {
        PprReadContext context = BuildReadContext(tables, lookups);
        var rows = new List<ImportRow>();
        List<XElement> people = tables.Get("DATAIDENTIFPERSONNEL").ToList();
        for (int index = 0; index < people.Count; index++)
        {
            ct.ThrowIfCancellationRequested();
            rows.Add(BuildImportRow(index + 1, people[index], context));
        }

        return rows;
    }

    private static PprReadContext BuildReadContext(
        PprTables tables,
        IReadOnlyDictionary<string, Dictionary<string, MinistryLabels>> lookups) =>
        new(
            GroupActivitiesByPpr(tables.Get("ACTIVITE")),
            GroupServicesByActivity(tables.Get("R_TABSERV")),
            lookups);

    private static ImportRow BuildImportRow(int rowNumber, XElement person, PprReadContext context)
    {
        string? ppr = NormalizePpr(ReadField(person, "PPR"));
        IReadOnlyList<XElement> activities = ppr is not null
            && context.ActivitiesByPpr.TryGetValue(ppr, out IReadOnlyList<XElement>? matchedActivities)
                ? matchedActivities
                : Array.Empty<XElement>();
        IReadOnlyList<XElement> services = GetServices(activities, context.ServicesByActivity);
        var source = new PprPersonSource(person, activities, services, context.Lookups)
        {
            BestActivity = BestActivity(activities, context.Lookups),
            IsSurplus = activities.Any(activity => IsSurplusActivity(activity, context.Lookups)),
        };
        return new ImportRow(rowNumber, BuildValues(source));
    }

    private static Dictionary<string, IReadOnlyList<XElement>> GroupActivitiesByPpr(
        IReadOnlyList<XElement> activities) =>
        activities
            .Select(activity => (Activity: activity, Ppr: NormalizePpr(ReadField(activity, "PPR"))))
            .Where(entry => entry.Ppr is not null)
            .GroupBy(entry => entry.Ppr!, StringComparer.Ordinal)
            .ToDictionary(
                group => group.Key,
                group => (IReadOnlyList<XElement>)group.Select(entry => entry.Activity).ToList(),
                StringComparer.Ordinal);

    private static Dictionary<string, IReadOnlyList<XElement>> GroupServicesByActivity(
        IReadOnlyList<XElement> services) =>
        services
            .Select(service => (Service: service, Code: ReadField(service, "CD_ACTIVITES")))
            .Where(entry => entry.Code is not null)
            .GroupBy(entry => entry.Code!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                group => group.Key,
                group => (IReadOnlyList<XElement>)group.Select(entry => entry.Service).ToList(),
                StringComparer.OrdinalIgnoreCase);

    private static XElement? BestActivity(
        IReadOnlyList<XElement> activities,
        IReadOnlyDictionary<string, Dictionary<string, MinistryLabels>> lookups) =>
        activities
            .OrderByDescending(activity => IsSurplusActivity(activity, lookups))
            .ThenByDescending(activity => DatePrefix(ReadField(activity, "DATEAFFECT")))
            .FirstOrDefault();

    private static bool IsSurplusActivity(
        XElement activity,
        IReadOnlyDictionary<string, Dictionary<string, MinistryLabels>> lookups)
    {
        if (string.Equals(ReadField(activity, "CD_FONC"), "E002", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        string? code = ReadField(activity, "CD_FONC");
        MinistryLabels? label = FindLookup(lookups, "R_FONCT", code);
        return ContainsSurplus(ReadField(activity, "LA_FONC"))
            || ContainsSurplus(ReadField(activity, "LL_FONC"))
            || ContainsSurplus(label?.Arabic)
            || ContainsSurplus(label?.French);
    }

    private static List<XElement> GetServices(
        IReadOnlyList<XElement> activities,
        IReadOnlyDictionary<string, IReadOnlyList<XElement>> servicesByActivity) =>
        activities
            .SelectMany(activity => FindActivityServices(activity, servicesByActivity))
            .Distinct()
            .ToList();

    private static IReadOnlyList<XElement> FindActivityServices(
        XElement activity,
        IReadOnlyDictionary<string, IReadOnlyList<XElement>> servicesByActivity)
    {
        string? activityCode = ReadField(activity, "CD_ACTIVITES");
        return activityCode is not null
            && servicesByActivity.TryGetValue(activityCode, out IReadOnlyList<XElement>? services)
                ? services
                : Array.Empty<XElement>();
    }

    private static Dictionary<string, string?> BuildValues(PprPersonSource person) =>
        new[]
        {
            BuildIdentityValues(person.Person),
            BuildBirthValues(person.Person),
            BuildContactValues(person.Person),
            BuildHireDateValues(person.Person),
            BuildClassificationValues(person.Person, person.Lookups),
            BuildAssignmentValues(person),
            BuildCycleValues(person),
            BuildServiceValues(person.Services),
        }
        .SelectMany(fields => fields)
        .ToDictionary(
            field => field.Key,
            field => field.Value,
            StringComparer.OrdinalIgnoreCase);

    private static Dictionary<string, string?> BuildIdentityValues(XElement person) =>
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["ppr"] = NormalizePpr(ReadField(person, "PPR")),
            ["full_name"] = ReadFullName(person),
            ["full_name_fr"] = ComposeName(
                ReadField(person, "PRENOML"),
                ReadField(person, "NOML")),
            ["cin"] = BuildCin(ReadField(person, "CINA"), ReadField(person, "CINN")),
        };

    private static Dictionary<string, string?> BuildBirthValues(XElement person)
    {
        BirthDateValue birthDate = ReadBirthDate(person);
        return new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            ["gender"] = NormalizeGender(ReadField(person, "SEXE", "GENRE")),
            ["birth_date"] = birthDate.Date,
            ["birth_date_out_of_range"] = birthDate.OutOfRange ? "true" : null,
            ["birth_date_raw"] = birthDate.OutOfRange ? birthDate.Raw : null,
            ["birth_place"] = ReadField(person, "LIEU_NAIS"),
        };
    }

    private static Dictionary<string, string?> BuildContactValues(XElement person) =>
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["email"] = ReadField(person, "ADRESSE_ELEC"),
            ["phone"] = ReadPhone(person),
            ["address"] = ReadAddress(person),
        };

    private static Dictionary<string, string?> BuildHireDateValues(XElement person)
    {
        HireDateValue hireDate = ReadHireDate(person);
        return new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            ["hire_date"] = hireDate.Date,
            ["hire_date_out_of_range"] = hireDate.OutOfRange ? "true" : null,
            ["hire_date_raw"] = hireDate.OutOfRange ? hireDate.Raw : null,
        };
    }

    private static Dictionary<string, string?> BuildClassificationValues(
        XElement person,
        IReadOnlyDictionary<string, Dictionary<string, MinistryLabels>> lookups)
    {
        string? position = ReadField(person, "CD_POSITION", "POSITION");
        string? status = ReadField(person, "CD_STATUT", "STATUT");
        return new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            ["grade"] = LookupValue(lookups, "R_GRADE", ReadField(person, "CD_GRADE", "GRADE")),
            ["cadre"] = LookupValue(lookups, "R_CADRE", ReadField(person, "CD_CADRE", "CADRE")),
            ["marital_status"] = LookupValue(
                lookups,
                "R_SITFAM",
                ReadField(person, "SIT_FAM", "CD_SITFAM", "CD_SIT_FAM")),
            ["position"] = LookupValue(lookups, "R_POSITION", position) ?? position,
            ["statut"] = LookupValue(lookups, "R_STATUT", status) ?? status,
            ["echelon"] = NormalizeInteger(ReadField(person, "ECHELON")),
        };
    }

    private static Dictionary<string, string?> BuildAssignmentValues(PprPersonSource person)
    {
        string? functionCode = ReadFunctionCode(person);
        string? disciplineCode = ReadDisciplineCode(person);
        return new(StringComparer.OrdinalIgnoreCase)
        {
            ["specialty_subject"] = ReadSpecialtySubject(person, disciplineCode),
            ["discipline_code"] = disciplineCode,
            ["function_code"] = functionCode,
            ["function_title"] = ReadFunctionTitle(person, functionCode),
            ["is_surplus"] = person.IsSurplus ? "true" : "false",
            ["scope_type"] = ReadScopeType(functionCode),
        };
    }

    private static Dictionary<string, string?> BuildCycleValues(PprPersonSource person)
    {
        (string? cycleCodes, string? unknownCycleCodes) = MapCycles(person.Activities);
        return new(StringComparer.OrdinalIgnoreCase)
        {
            ["cycle_codes"] = cycleCodes,
            ["unknown_cycle_codes"] = unknownCycleCodes,
            ["affiliation_reason"] = ReadAffiliationReason(person.Activities),
            ["last_etab"] = ReadField(person.Person, "CD_LAST_ETAB"),
        };
    }

    private static string? ReadFunctionCode(PprPersonSource person) =>
        ReadField(person.BestActivity, "CD_FONC")?.ToUpperInvariant();

    private static string? ReadDisciplineCode(PprPersonSource person) =>
        ReadField(person.BestActivity, "CD_DISCIP")
        ?? ReadField(person.Person, "CD_DISCIP");

    private static string ReadScopeType(string? functionCode) =>
        MinistryFunctionClassifier.Classify(functionCode).ScopeType == TeacherScopeType.InstitutionWide
            ? "institution_wide"
            : "teaching_assignment";

    private static Dictionary<string, string?> BuildServiceValues(IReadOnlyList<XElement> services) =>
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["has_service"] = services.Count > 0 ? "true" : "false",
            ["service_hours"] = SumServiceField(services, "NBR_HEURE_ENS"),
            ["service_overtime_hours"] = SumServiceField(services, "NBR_HEURE_SUP"),
            ["service_class_count"] = SumServiceField(services, "NBR_CLASSE"),
            ["service_json"] = services.Count == 0 ? null : SerializeServices(services),
        };

    private static string? ReadFullName(XElement person) =>
        ComposeName(ReadField(person, "NOMA"), ReadField(person, "PRENOMA"))
        ?? ComposeName(ReadField(person, "NOML"), ReadField(person, "PRENOML"));

    private static string? ReadPhone(XElement person) =>
        ReadField(person, "TEL_PORTABLE") ?? ReadField(person, "TEL_FIXE");

    private static string? ReadAddress(XElement person) =>
        JoinAddress(
            ReadField(person, "ADRESSE"),
            ReadField(person, "VILLE"),
            ReadField(person, "CODE_POSTAL"));

    private static string? ReadSpecialtySubject(PprPersonSource person, string? disciplineCode)
    {
        MinistryLabels? ministryLabel = MinistryDisciplines.GetLabels(disciplineCode);
        MinistryLabels? fileLabel = FindLookup(person.Lookups, "R_DISCIP", disciplineCode);
        return NormalizeOptional(ministryLabel?.Arabic)
            ?? ReadField(person.BestActivity, "LA_DISCIP")
            ?? ReadField(person.Person, "LA_DISCIP")
            ?? NormalizeOptional(fileLabel?.Arabic)
            ?? NormalizeOptional(ministryLabel?.French)
            ?? NormalizeOptional(fileLabel?.French);
    }

    private static string? ReadFunctionTitle(PprPersonSource person, string? functionCode)
    {
        if (person.IsSurplus)
        {
            return "مدرس (فائض)";
        }

        MinistryLabels? functionLabel = FindLookup(person.Lookups, "R_FONCT", functionCode);
        return ReadField(person.BestActivity, "LA_FONC")
            ?? NormalizeOptional(functionLabel?.Arabic)
            ?? ReadField(person.BestActivity, "LL_FONC")
            ?? NormalizeOptional(functionLabel?.French);
    }

    private static string ReadAffiliationReason(IReadOnlyList<XElement> activities) =>
        activities.Any(activity => ReadField(activity, "CD_MODAFFE") == "17")
            ? "ministry_assignment"
            : "ministry_primary";

    private static Dictionary<string, string?> BuildMetadata(string path, PprTables tables) =>
        new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            ["school_code"] = MostCommonValue(
                tables.Get("ACTIVITE").Select(row => ReadField(row, "CD_ETAB"))),
            ["export_date"] = ReadExportDate(path),
            ["ministry_year"] = ReadMinistryYear(tables),
            ["persons"] = FormatCount(tables, "DATAIDENTIFPERSONNEL"),
            ["activities"] = FormatCount(tables, "ACTIVITE"),
            ["service_rows"] = FormatCount(tables, "R_TABSERV"),
        };

    private static string? ReadExportDate(string path)
    {
        Match match = ExportFileName.Match(Path.GetFileName(path));
        return match.Success
            && DateOnly.TryParseExact(
                match.Groups["date"].Value,
                "yyyyMMdd",
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out DateOnly date)
                ? date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                : null;
    }

    private static string? ReadMinistryYear(PprTables tables)
    {
        IEnumerable<string?> years = tables.Get("DATAIDENTIFPERSONNEL")
            .Select(row => ReadField(row, "ID_LAST_ANNEE"))
            .Concat(tables.Get("ACTIVITE").Select(row => ReadField(row, "ID_LAST_ANNEE")));
        return FormatMinistryYear(MostCommonValue(years));
    }

    private static string FormatCount(PprTables tables, string tableName) =>
        tables.Get(tableName).Count.ToString(CultureInfo.InvariantCulture);

    private static (string? Known, string? Unknown) MapCycles(IReadOnlyList<XElement> activities)
    {
        var known = new List<string>();
        var unknown = new List<string>();
        foreach (XElement activity in activities)
        {
            string? cycle = ReadField(activity, "CD_CYCLE")?.ToUpperInvariant();
            if (cycle is not null)
            {
                string? mapped = MapCycle(cycle);
                AddDistinct(mapped is null ? unknown : known, mapped ?? cycle);
            }
        }

        return (JoinOrNull(known), JoinOrNull(unknown));
    }

    private static string? MapCycle(string cycle) =>
        cycle switch
        {
            "2A" => CycleCodes.Collegial,
            "3A" => CycleCodes.Qualifiant,
            "00" or "10" => CycleCodes.Primary,
            _ => null,
        };

    private static BirthDateValue ReadBirthDate(XElement person) =>
        BuildBirthDate(
            ReadField(person, "AN_NAIS"),
            ReadField(person, "MOIS_NAIS"),
            ReadField(person, "JOUR_NAIS"));

    private static BirthDateValue BuildBirthDate(string? year, string? month, string? day)
    {
        if (!int.TryParse(year, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsedYear)
            || !int.TryParse(month, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsedMonth)
            || !int.TryParse(day, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsedDay))
        {
            return new BirthDateValue(null, false, null);
        }

        try
        {
            string date = new DateOnly(parsedYear, parsedMonth, parsedDay)
                .ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            bool outOfRange = IsBirthDateOutOfRange(parsedYear);
            return new BirthDateValue(outOfRange ? null : date, outOfRange, outOfRange ? date : null);
        }
        catch (ArgumentOutOfRangeException)
        {
            return new BirthDateValue(null, false, null);
        }
    }

    private static bool IsBirthDateOutOfRange(int year) =>
        year is < 1900 or > 2100;

    private static string? BuildCin(string? letters, string? digits)
    {
        string? prefix = NormalizeOptional(letters)?.ToUpperInvariant();
        string? rawNumber = NormalizeOptional(digits);
        string? number = rawNumber is null ? null : ImportNormalizer.ToLatinDigits(rawNumber);
        return prefix is null || number is null ? null : prefix + number;
    }

    private static string? NormalizeGender(string? raw)
    {
        string? genderCode = NormalizeOptional(raw);
        return genderCode?.ToUpperInvariant() switch
        {
            "M" or "1" => "ذكر",
            "F" or "2" => "أنثى",
            _ => genderCode,
        };
    }

    private static string? LookupValue(
        IReadOnlyDictionary<string, Dictionary<string, MinistryLabels>> lookups,
        string tableName,
        string? code)
    {
        MinistryLabels? label = FindLookup(lookups, tableName, code);
        string? french = NormalizeOptional(label?.French);
        string? translated = tableName switch
        {
            "R_GRADE" => MinistryLabelTranslator.TranslateGrade(french),
            "R_CADRE" => MinistryLabelTranslator.TranslateCadre(french),
            "R_SITFAM" => MinistryLabelTranslator.TranslateMaritalStatus(french),
            _ => null,
        };
        return NormalizeOptional(label?.Arabic) ?? NormalizeOptional(translated) ?? french;
    }

    private static MinistryLabels? FindLookup(
        IReadOnlyDictionary<string, Dictionary<string, MinistryLabels>> lookups,
        string tableName,
        string? code)
    {
        if (code is null
            || !lookups.TryGetValue(tableName, out Dictionary<string, MinistryLabels>? lookup)
            || !lookup.TryGetValue(NormalizeLookupCode(code), out MinistryLabels? label))
        {
            return null;
        }

        return label;
    }

    private static string? SerializeServices(IReadOnlyList<XElement> services)
    {
        var rows = services.Select(service =>
        {
            var fields = new Dictionary<string, string?>(StringComparer.Ordinal);
            foreach (string field in ServiceJsonFields)
            {
                fields[field] = ReadField(service, field);
            }

            return fields;
        });
        return JsonSerializer.Serialize(rows);
    }

    private static string? SumServiceField(IReadOnlyList<XElement> services, string field)
    {
        if (services.Count == 0)
        {
            return null;
        }

        decimal total = services.Sum(service => ParseServiceNumber(ReadField(service, field)));
        return total.ToString(CultureInfo.InvariantCulture);
    }

    private static decimal ParseServiceNumber(string? raw) =>
        decimal.TryParse(
            raw,
            NumberStyles.Number,
            CultureInfo.InvariantCulture,
            out decimal parsed)
            ? parsed
            : 0;

    private static string? NormalizeInteger(string? raw) =>
        int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed)
            ? parsed.ToString(CultureInfo.InvariantCulture)
            : null;

    private static string? FormatMinistryYear(string? raw)
    {
        if (raw is null)
        {
            return null;
        }

        if (raw.Length == 4
            && int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out int year)
            && year is >= 1900 and < 9999)
        {
            return year.ToString(CultureInfo.InvariantCulture)
                + "/"
                + (year + 1).ToString(CultureInfo.InvariantCulture);
        }

        return raw;
    }

    private static string? MostCommonValue(IEnumerable<string?> source)
    {
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (string? raw in source)
        {
            string? normalized = NormalizeOptional(raw);
            if (normalized is null)
            {
                continue;
            }

            counts[normalized] = counts.GetValueOrDefault(normalized) + 1;
        }

        return counts
            .OrderByDescending(pair => pair.Value)
            .ThenBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => pair.Key)
            .FirstOrDefault();
    }

    private static string? ReadField(XElement? row, params string[] aliases) =>
        aliases
            .Select(alias => ReadChildField(row, alias) ?? ReadAttribute(row, alias))
            .FirstOrDefault(field => field is not null);

    private static string? ReadChildField(XElement? row, string name) =>
        NormalizeOptional(
            row?.Elements()
                .FirstOrDefault(child => SafeXml.HasLocalName(child, name))
                ?.Value);

    private static string? ReadAttribute(XElement? row, string name) =>
        NormalizeOptional(
            row?.Attributes()
                .FirstOrDefault(attribute => string.Equals(
                    attribute.Name.LocalName,
                    name,
                    StringComparison.OrdinalIgnoreCase))
                ?.Value);

    private static string? ComposeName(string? firstNamePart, string? secondNamePart)
    {
        string normalizedName = ImportNormalizer.Text(string.Join(
            " ",
            new[] { NormalizeOptional(firstNamePart), NormalizeOptional(secondNamePart) }
                .Where(namePart => namePart is not null)));
        return normalizedName.Length == 0 ? null : normalizedName;
    }

    private static string? JoinAddress(params string?[] parts)
    {
        string[] values = parts
            .Select(NormalizeOptional)
            .OfType<string>()
            .ToArray();
        return values.Length == 0 ? null : string.Join(", ", values);
    }

    private static string? DatePrefix(string? dateTimeText)
    {
        string? trimmed = NormalizeOptional(dateTimeText);
        return trimmed is null ? null : trimmed[..Math.Min(trimmed.Length, 10)];
    }

    private static HireDateValue ReadHireDate(XElement person)
    {
        string? raw = ReadField(person, "DATE_REC");
        string? date = DatePrefix(raw);
        bool outOfRange = IsHireDateOutOfRange(date);
        return new HireDateValue(outOfRange ? null : date, outOfRange, raw);
    }

    private static bool IsHireDateOutOfRange(string? date) =>
        date is { Length: >= 4 }
        && int.TryParse(
            date.AsSpan(0, 4),
            NumberStyles.None,
            CultureInfo.InvariantCulture,
            out int year)
        && year is < 1900 or > 2100;

    private static string? NormalizePpr(string? raw)
    {
        string ppr = ImportNormalizer.ToLatinDigits(raw);
        return ppr.Length == 0 ? null : ppr;
    }

    private static string? NormalizeOptional(string? text)
    {
        string normalized = ImportNormalizer.Text(text);
        return normalized.Length == 0 ? null : normalized;
    }

    private static string NormalizeLookupCode(string code) =>
        ImportNormalizer.ToLatinDigits(code).ToUpperInvariant();

    private static bool ContainsSurplus(string? label) =>
        label?.Contains("surnombre", StringComparison.OrdinalIgnoreCase) == true;

    private static void AddDistinct(List<string> codes, string code)
    {
        if (!codes.Contains(code, StringComparer.Ordinal))
        {
            codes.Add(code);
        }
    }

    private static string? JoinOrNull(IEnumerable<string> codes)
    {
        string joinedCodes = string.Join(",", codes);
        return joinedCodes.Length == 0 ? null : joinedCodes;
    }

    private sealed class PprTables
    {
        private readonly Dictionary<string, List<XElement>> _tables =
            new(StringComparer.OrdinalIgnoreCase);

        public IReadOnlyList<XElement> Get(string name) =>
            _tables.TryGetValue(name, out List<XElement>? rows) ? rows : Array.Empty<XElement>();

        public void Add(string name, XElement row)
        {
            if (!_tables.TryGetValue(name, out List<XElement>? rows))
            {
                rows = [];
                _tables.Add(name, rows);
            }

            rows.Add(row);
        }
    }

    private sealed record LookupDefinition(
        string[] CodeFields,
        string[] FrenchFields,
        string[] ArabicFields);

    private sealed record PprReadContext(
        IReadOnlyDictionary<string, IReadOnlyList<XElement>> ActivitiesByPpr,
        IReadOnlyDictionary<string, IReadOnlyList<XElement>> ServicesByActivity,
        IReadOnlyDictionary<string, Dictionary<string, MinistryLabels>> Lookups);

    private sealed record PprPersonSource(
        XElement Person,
        IReadOnlyList<XElement> Activities,
        IReadOnlyList<XElement> Services,
        IReadOnlyDictionary<string, Dictionary<string, MinistryLabels>> Lookups)
    {
        public XElement? BestActivity { get; init; }

        public bool IsSurplus { get; init; }
    }

    private sealed record BirthDateValue(string? Date, bool OutOfRange, string? Raw);

    private sealed record HireDateValue(string? Date, bool OutOfRange, string? Raw);
}
