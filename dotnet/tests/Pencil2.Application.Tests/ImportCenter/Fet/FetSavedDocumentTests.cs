using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using Pencil2.Application.ImportCenter.Fet;
using Pencil2.TestSupport;
using Xunit;

namespace Pencil2.Application.Tests.ImportCenter.Fet;

/// <summary>
/// Direct coverage for the saved FET document component extracted from
/// <see cref="FetTeacherMappingService"/>: parsing/validation, resolved
/// patching, slot reading, and its store/authorization/audit-free boundary.
/// </summary>
public sealed class FetSavedDocumentTests
{
    [Fact]
    public void ParseAndValidateCarriesRevisionAndPatchResolvedTeacherPreservesUnknownFields()
    {
        JsonObject document = JsonNode.Parse(ValidDocument("FET_LAILA"))!.AsObject();
        document["schoolCode"] = "14007Z";
        document["teacherMetaByKey"]!["tafwij:FET_LAILA"]!["legacyNote"] = "ميتا";
        document["teachers"]![0]!["arrayNote"] = "مصفوفة";
        document["timetables"]!["tafwij:FET_LAILA"]!["الاثنين"]!["morning"]!["H1"]!["marker"] = "حصة";

        FetSavedDocument parsed = FetSavedDocument.ParseAndValidate(
            document.ToJsonString(), revision: 7, generationId: "gen-7", policyJson: "{}");
        // MetadataByKey/UnresolvedTeacherKeys are the parse-time snapshot the
        // review and mapping builders read; patching updates the JSON nodes
        // (and the unresolved-key set), exactly as before the extraction.
        Assert.Equal("FET_LAILA", parsed.MetadataByKey["tafwij:FET_LAILA"].SourceName);
        Assert.Equal("unmatched", parsed.MetadataByKey["tafwij:FET_LAILA"].MatchStatus);
        Assert.Null(parsed.MetadataByKey["tafwij:FET_LAILA"].TeacherId);
        Assert.Equal(["tafwij:FET_LAILA"], parsed.UnresolvedTeacherKeys);

        parsed.PatchResolvedTeacher("tafwij:FET_LAILA", "FET_LAILA", 12, "ليلى الإدريسي");

        Assert.Equal(7, parsed.Revision);
        Assert.Equal("gen-7", parsed.GenerationId);
        Assert.Equal("{}", parsed.PolicyJson);
        Assert.Empty(parsed.UnresolvedKeySet);

        string json = parsed.ToJsonString();
        Assert.DoesNotContain('\n', json);
        using JsonDocument saved = JsonDocument.Parse(json);
        JsonElement root = saved.RootElement;
        Assert.Equal("14007Z", root.GetProperty("schoolCode").GetString());
        JsonElement metadata = root.GetProperty("teacherMetaByKey").GetProperty("tafwij:FET_LAILA");
        Assert.Equal("ميتا", metadata.GetProperty("legacyNote").GetString());
        Assert.Equal("FET LAILA", metadata.GetProperty("sourceDisplayName").GetString());
        Assert.Equal("ليلى الإدريسي", metadata.GetProperty("displayName").GetString());
        Assert.Equal("ليلى الإدريسي", metadata.GetProperty("teacherName").GetString());
        Assert.Equal(12, metadata.GetProperty("teacherId").GetInt32());
        Assert.Equal(12, metadata.GetProperty("candidateTeacherIds")[0].GetInt32());
        JsonElement teacher = Assert.Single(root.GetProperty("teachers").EnumerateArray());
        Assert.Equal("مصفوفة", teacher.GetProperty("arrayNote").GetString());
        Assert.Equal(12, teacher.GetProperty("teacherId").GetInt32());
        Assert.Equal(
            "حصة",
            root.GetProperty("timetables").GetProperty("tafwij:FET_LAILA")
                .GetProperty("الاثنين").GetProperty("morning").GetProperty("H1")
                .GetProperty("marker").GetString());
        Assert.Empty(root.GetProperty("unresolvedTeacherKeys").EnumerateArray());
    }

    [Theory]
    [InlineData("corrupt-json")]
    [InlineData("corrupt-root")]
    [InlineData("missing-teachers")]
    [InlineData("duplicate-unresolved-key")]
    [InlineData("inconsistent-status")]
    [InlineData("empty-source")]
    public void ParseAndValidateRejectsDefectiveDocuments(string defect)
    {
        Assert.Throws<InvalidDataException>(() =>
            FetSavedDocument.ParseAndValidate(DefectiveDocument(defect)));
    }

    [Fact]
    public void ReadSlotContextCollectsSubjectsAndClassesAndStripsSubgroupSuffixes()
    {
        FetSavedDocument parsed = FetSavedDocument.ParseAndValidate(
            ValidDocument("FET-LAILA", subject: "الرياضيات", students: "TC-2:G2, TC-1:G1"));

        FetSlotContext context = parsed.ReadSlotContext("tafwij:FET-LAILA");

        Assert.Equal(["الرياضيات"], context.Subjects);
        Assert.Equal(["TC-1", "TC-2"], context.Classes);
    }

    [Fact]
    public void ComponentSourceHasNoStoreAuthorizationTransactionOrAuditDependency()
    {
        string path = Path.Combine(
            SolutionDirectory.Root,
            "src", "Pencil2.Application", "ImportCenter", "Fet", "FetSavedDocument.cs");
        string source = File.ReadAllText(path);

        Assert.DoesNotContain("ITimetableDataStore", source, StringComparison.Ordinal);
        Assert.DoesNotContain("ITeacherImportStore", source, StringComparison.Ordinal);
        Assert.DoesNotContain("ISubjectAliasStore", source, StringComparison.Ordinal);
        Assert.DoesNotContain("IUnitOfWork", source, StringComparison.Ordinal);
        Assert.DoesNotContain("IImportLifecycleAuditSink", source, StringComparison.Ordinal);
        Assert.DoesNotContain("AccessPolicy", source, StringComparison.Ordinal);
    }

    private static string DefectiveDocument(string defect)
    {
        if (defect == "corrupt-json")
        {
            return "{";
        }

        if (defect == "corrupt-root")
        {
            return "[1]";
        }

        JsonObject document = JsonNode.Parse(ValidDocument("FET-LAILA"))!.AsObject();
        const string key = "tafwij:FET-LAILA";
        switch (defect)
        {
            case "missing-teachers":
                document.Remove("teachers");
                break;
            case "duplicate-unresolved-key":
                document["unresolvedTeacherKeys"]!.AsArray().Add(key);
                break;
            case "inconsistent-status":
                document["teachers"]![0]!["matchStatus"] = "manual";
                break;
            case "empty-source":
                document["teacherMetaByKey"]![key]!["sourceName"] = "";
                document["teacherMetaByKey"]![key]!["sourceDisplayName"] = "";
                document["teachers"]![0]!["sourceName"] = "";
                document["teachers"]![0]!["sourceDisplayName"] = "";
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(defect), defect, "Unknown FET document defect.");
        }

        return document.ToJsonString();
    }

    private static string ValidDocument(
        string sourceName,
        string subject = "رياضيات",
        string students = "TC-1")
    {
        string key = $"tafwij:{sourceName}";
        return $$"""
        {
          "version": 2,
          "teachers": [
            {
              "key": "{{key}}",
              "name": "{{key}}",
              "displayName": "{{sourceName}}",
              "sourceName": "{{sourceName}}",
              "sourceDisplayName": "{{sourceName}}",
              "teacherId": null,
              "teacherName": null,
              "matchStatus": "unmatched",
              "candidateTeacherIds": []
            }
          ],
          "teacherMetaByKey": {
            "{{key}}": {
              "key": "{{key}}",
              "name": "{{key}}",
              "displayName": "{{sourceName}}",
              "sourceName": "{{sourceName}}",
              "sourceDisplayName": "{{sourceName}}",
              "teacherId": null,
              "teacherName": null,
              "matchStatus": "unmatched",
              "candidateTeacherIds": []
            }
          },
          "timetables": {
            "{{key}}": {
              "الاثنين": {
                "morning": {
                  "H1": { "subject": "{{subject}}", "students": "{{students}}", "room": "" }
                }
              }
            }
          },
          "unresolvedTeacherKeys": ["{{key}}"]
        }
        """;
    }
}
