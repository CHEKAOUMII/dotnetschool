using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Pencil2.App.Common.Errors;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.ImportCenter.Fet;
using Pencil2.Infrastructure.Reporting;
using Xunit;

namespace Pencil2.App.Tests.Resources;

/// <summary>M16: the French satellite must cover every key in the neutral file.</summary>
public sealed class LocalizationParityTests
{
    private static readonly Regex PlaceholderToken = new(
        @"(?<!\{)\{(\d+)(?:[,:][^}]*)?\}(?!\})",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    [Fact]
    public void FrenchCoversEveryKeyAndHasNoEmptyValues()
    {
        string resources = Path.Combine(
            Path.GetDirectoryName(ThisFile())!, "..", "..", "..", "src", "Pencil2.App", "Resources");
        Dictionary<string, string> neutral = Read(Path.Combine(resources, "Strings.resx"));
        Dictionary<string, string> french = Read(Path.Combine(resources, "Strings.fr.resx"));

        Assert.Empty(neutral.Keys.Except(french.Keys));
        Assert.Empty(french.Keys.Except(neutral.Keys));
        Assert.All(neutral, pair => Assert.False(string.IsNullOrWhiteSpace(pair.Value), pair.Key));
        Assert.All(french, pair => Assert.False(string.IsNullOrWhiteSpace(pair.Value), pair.Key));
    }

    [Fact]
    public void EveryKeyMaintainsPlaceholderParityAcrossLocales()
    {
        string resources = Path.Combine(
            Path.GetDirectoryName(ThisFile())!, "..", "..", "..", "src", "Pencil2.App", "Resources");
        Dictionary<string, string> neutral = Read(Path.Combine(resources, "Strings.resx"));
        Dictionary<string, string> french = Read(Path.Combine(resources, "Strings.fr.resx"));

        foreach ((string key, string neutralValue) in neutral)
        {
            Assert.True(french.TryGetValue(key, out string? frenchValue), $"Missing French key '{key}'");
            HashSet<string> neutralPlaceholders = ExtractPlaceholders(neutralValue);
            HashSet<string> frenchPlaceholders = ExtractPlaceholders(frenchValue!);

            Assert.True(
                neutralPlaceholders.SetEquals(frenchPlaceholders),
                $"Placeholder mismatch for key '{key}': neutral=[{string.Join(", ", neutralPlaceholders.OrderBy(p => p, StringComparer.Ordinal))}], french=[{string.Join(", ", frenchPlaceholders.OrderBy(p => p, StringComparer.Ordinal))}]");
        }
    }

    [Fact]
    public void KnownFailureAndImportErrorCodeConstantsExistInBothLocales()
    {
        string resources = Path.Combine(
            Path.GetDirectoryName(ThisFile())!, "..", "..", "..", "src", "Pencil2.App", "Resources");
        Dictionary<string, string> neutral = Read(Path.Combine(resources, "Strings.resx"));
        Dictionary<string, string> french = Read(Path.Combine(resources, "Strings.fr.resx"));

        string[] knownFailureKeys = ConstantStringFields(typeof(KnownFailureKeys)).ToArray();
        string[] importErrorKeys = ConstantStringFields(typeof(ImportErrorCodes))
            .Concat(ConstantStringFields(typeof(FetTimetableErrorCodes)))
            .Distinct(StringComparer.Ordinal)
            .Select(ImportErrorCodes.MessageKey)
            .ToArray();
        string[] reportCatalogKeys = ReportCatalog.All.Select(definition => definition.TitleKey).ToArray();

        Assert.NotEmpty(knownFailureKeys);
        Assert.NotEmpty(importErrorKeys);
        Assert.NotEmpty(reportCatalogKeys);

        foreach (string key in knownFailureKeys.Concat(importErrorKeys).Concat(reportCatalogKeys))
        {
            Assert.False(string.IsNullOrWhiteSpace(neutral.GetValueOrDefault(key)), $"Missing or empty neutral key '{key}'");
            Assert.False(string.IsNullOrWhiteSpace(french.GetValueOrDefault(key)), $"Missing or empty French key '{key}'");
        }
    }

    [Fact]
    public void PprAndFetCodesAndMappingLabelsExistInBothLocales()
    {
        string resources = Path.Combine(
            Path.GetDirectoryName(ThisFile())!, "..", "..", "..", "src", "Pencil2.App", "Resources");
        Dictionary<string, string> neutral = Read(Path.Combine(resources, "Strings.resx"));
        Dictionary<string, string> french = Read(Path.Combine(resources, "Strings.fr.resx"));
        string[] requiredKeys =
        [
            "Import_Error_TIMETABLE_UNAVAILABLE",
            "Import_Error_PPR_MISSING",
            "Import_Error_PPR_INVALID",
            "Import_Error_PPR_DUPLICATE",
            "Import_Error_TEACHER_NAME_MISSING",
            "Import_Error_PPR_NOT_MINISTRY_FILE",
            "Import_Error_PPR_CYCLE_EMPTY",
            "Import_Error_PPR_CYCLE_UNKNOWN",
            "Import_Error_PPR_CYCLE_NOT_IN_INSTITUTION",
            "Import_Error_PPR_FUNCTION_EMPTY",
            "Import_Error_PPR_TEACHER_NO_SERVICE",
            "Import_Error_PPR_DATE_OUT_OF_RANGE",
            "Import_Error_PPR_OTHER_SCHOOL",
            "Import_Error_PPR_NOT_IN_FILE",
            "Import_Error_FET_NOT_SOLVED",
            "Import_Error_FET_UNSUPPORTED_FILE",
            "Import_Error_FET_UNSUPPORTED_MODE",
            "Import_Error_FET_COMPANION_MISSING",
            "Import_Error_FET_COMPANION_MISMATCH",
            "Import_Error_FET_DAY_UNKNOWN",
            "Import_Error_FET_HOUR_OUT_OF_RANGE",
            "Import_Error_FET_SLOT_CONFLICT",
            "Import_Error_FET_ACTIVITY_NO_TEACHER",
            "Import_Error_FET_TEACHER_UNMATCHED",
            "Import_Error_FET_TEACHER_AMBIGUOUS",
            "Import_Error_FET_TEACHER_PLACEHOLDER",
            "Import_Error_FET_SUBJECT_CODE_UNKNOWN",
            "Import_Error_FET_CLASS_CYCLE_UNKNOWN",
            "Import_Error_FET_OTHER_CYCLE_SKIPPED",
            "Import_Error_FET_REPLACES_EXISTING",
            "Import_Error_FET_TIMETABLE_TOO_LARGE",
            "Import_Card_Fet_CountUnit",
            "Import_Card_Fet_NotLoaded",
            "Import_Card_Teachers_CountUnit",
            "Import_ConfirmFetReplacement",
            "Import_ConfirmInstitutionMismatch",
            "Import_Card_Fet_Status_Ready",
            "Import_Card_Fet_Status_NeedsReview",
            "Import_Card_Fet_Status_Unavailable",
            "Import_Fet_Mapping_Title",
            "Import_Fet_Mapping_Description",
            "Import_Fet_Mapping_Teachers",
            "Import_Fet_Mapping_Subjects",
            "Import_Fet_Mapping_Source",
            "Import_Fet_Mapping_Target",
            "Import_Fet_Mapping_Status",
            "Import_Fet_Mapping_ReviewHint",
            "Import_Fet_Mapping_Confirm",
            "Import_Fet_Mapping_Cancel",
            "Import_Fet_Status_Matched",
            "Import_Fet_Status_Unmatched",
            "Import_Fet_Status_Ambiguous",
            "Import_Fet_Status_Placeholder",
            "Import_Fet_Status_UnknownSubject",
            "Import_Fet_Status_CycleUnknown",
            "Import_Fet_Status_OtherCycle",
            "Import_Fet_Status_ReplacesExisting",
            "Import_Fet_CandidateGroup_Automatic",
            "Import_Fet_CandidateGroup_Other",
            "Import_Fet_CandidateGroup_SameSubject",
            "Import_Fet_CandidateGroup_Subject",
            "Import_Fet_Cleared",
            "Import_Fet_MappingConflict",
            "Import_Fet_MappingSaved",
            "Import_Fet_Mapping_AutomationName",
            "Import_Fet_Mapping_Context",
            "Import_Fet_Mapping_ReviewButton",
            "Import_Fet_Mapping_Skip",
            "Import_Fet_UnresolvedBanner",
            "Import_Fet_Summary_Teachers",
            "Import_Fet_Summary_Slots",
            "Import_Fet_Summary_Subjects",
            "Import_Fet_Summary_Classes",
            "Import_History_ImportKind",
            "Import_ReviewWarningsCount",
        ];

        foreach (string key in requiredKeys)
        {
            Assert.False(string.IsNullOrWhiteSpace(neutral.GetValueOrDefault(key)), key);
            Assert.False(string.IsNullOrWhiteSpace(french.GetValueOrDefault(key)), key);
        }

        Assert.Contains("{0}", neutral["Import_Error_FET_OTHER_CYCLE_SKIPPED"]);
        Assert.Contains("{0}", french["Import_Error_FET_OTHER_CYCLE_SKIPPED"]);

        (string Key, string Placeholder)[] placeholders =
        [
            ("Import_Card_Fet_CountUnit", "{0}"),
            ("Import_Fet_CandidateGroup_SameSubject", "{0}"),
            ("Import_Fet_CandidateGroup_Subject", "{0}"),
            ("Import_Fet_MappingConflict", "{0}"),
            ("Import_Fet_MappingConflict", "{1}"),
            ("Import_Fet_Mapping_AutomationName", "{0}"),
            ("Import_Fet_Mapping_Context", "{0}"),
            ("Import_Fet_Mapping_Context", "{1}"),
            ("Import_Fet_UnresolvedBanner", "{0}"),
            ("Import_Fet_Summary_Teachers", "{0}"),
            ("Import_Fet_Summary_Teachers", "{1}"),
            ("Import_Fet_Summary_Teachers", "{2}"),
            ("Import_Fet_Summary_Teachers", "{3}"),
            ("Import_Fet_Summary_Teachers", "{4}"),
            ("Import_Fet_Summary_Teachers", "{5}"),
            ("Import_Fet_Summary_Slots", "{0}"),
            ("Import_Fet_Summary_Slots", "{1}"),
            ("Import_Fet_Summary_Subjects", "{0}"),
            ("Import_Fet_Summary_Subjects", "{1}"),
            ("Import_Fet_Summary_Classes", "{0}"),
            ("Import_Fet_Summary_Classes", "{1}"),
            ("Import_ReviewWarningsCount", "{0}"),
        ];

        foreach ((string key, string placeholder) in placeholders)
        {
            Assert.Contains(placeholder, neutral[key]);
            Assert.Contains(placeholder, french[key]);
        }
    }

    [Fact]
    public void ScannedLiteralKeysInAppSourceExistInBothLocales()
    {
        string resources = Path.Combine(
            Path.GetDirectoryName(ThisFile())!, "..", "..", "..", "src", "Pencil2.App", "Resources");
        Dictionary<string, string> neutral = Read(Path.Combine(resources, "Strings.resx"));
        Dictionary<string, string> french = Read(Path.Combine(resources, "Strings.fr.resx"));

        string appDir = Path.GetFullPath(Path.Combine(
            Path.GetDirectoryName(ThisFile())!, "..", "..", "..", "src", "Pencil2.App"));

        Regex csharpRegex = new(@"(?:\.GetString|\.TryGetString)\(\s*""([A-Za-z0-9_.-]+)""", RegexOptions.Compiled);
        Regex xamlRegex = new(@"(?:x:Static\s+(?:[A-Za-z0-9_]+:)?Strings\.([A-Za-z0-9_]+))", RegexOptions.Compiled);

        HashSet<string> scannedKeys = [];

        foreach (string file in Directory.EnumerateFiles(appDir, "*.*", SearchOption.AllDirectories))
        {
            string[] segments = file.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (segments.Contains("bin") || segments.Contains("obj"))
            {
                continue;
            }

            string ext = Path.GetExtension(file);
            if (ext.Equals(".cs", StringComparison.OrdinalIgnoreCase))
            {
                string text = File.ReadAllText(file);
                foreach (Match match in csharpRegex.Matches(text))
                {
                    scannedKeys.Add(match.Groups[1].Value);
                }
            }
            else if (ext.Equals(".xaml", StringComparison.OrdinalIgnoreCase))
            {
                string text = File.ReadAllText(file);
                foreach (Match match in csharpRegex.Matches(text))
                {
                    scannedKeys.Add(match.Groups[1].Value);
                }

                foreach (Match match in xamlRegex.Matches(text))
                {
                    scannedKeys.Add(match.Groups[1].Value);
                }
            }
        }

        Assert.NotEmpty(scannedKeys);
        Assert.Empty(scannedKeys.Except(neutral.Keys));
        Assert.Empty(scannedKeys.Except(french.Keys));

        foreach (string key in scannedKeys)
        {
            Assert.False(string.IsNullOrWhiteSpace(neutral.GetValueOrDefault(key)), $"Neutral key '{key}' has empty value");
            Assert.False(string.IsNullOrWhiteSpace(french.GetValueOrDefault(key)), $"French key '{key}' has empty value");
        }
    }

    private static HashSet<string> ExtractPlaceholders(string value) =>
        PlaceholderToken.Matches(value)
            .Select(match => match.Groups[1].Value)
            .ToHashSet(StringComparer.Ordinal);

    private static IEnumerable<string> ConstantStringFields(Type type) =>
        type.GetFields(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly)
            .Where(field => field.IsLiteral && field.FieldType == typeof(string))
            .Select(field => (string)field.GetRawConstantValue()!);

    private static Dictionary<string, string> Read(string path) =>
        XDocument.Load(path).Root!
            .Elements("data")
            .ToDictionary(
                e => e.Attribute("name")!.Value,
                e => e.Element("value")?.Value ?? string.Empty);

    private static string ThisFile([CallerFilePath] string path = "") => path;
}
