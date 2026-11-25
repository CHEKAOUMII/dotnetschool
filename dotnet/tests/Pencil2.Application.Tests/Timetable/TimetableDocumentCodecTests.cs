using System.Text.Json;
using Pencil2.Application.Timetable;
using Xunit;

namespace Pencil2.Application.Tests.Timetable;

public sealed class TimetableDocumentCodecTests
{
    [Fact]
    public void LegacyReadsHaveStableIdentitiesAndPreserveLessonMetadataAfterMove()
    {
        const string json = """
        {"version":3,"timetables":{"teacher":{"Monday":{"morning":{"H1":{"subject":"Math","students":"A","room":"R","custom":{"x":1},"sourceActivityId":"fet-1"},"H2":{"subject":"Math","students":"A","room":"R"}}}}}}
        """;
        var first = TimetableDocumentCodec.Decode(json);
        var second = TimetableDocumentCodec.Decode(json);
        Assert.Equal(first.Activities.Select(a => a.Id), second.Activities.Select(a => a.Id));
        Assert.Equal(2, first.Activities.Count);
        Assert.Equal("fet-1", first.Activities[0].SourceMetadata.SourceActivityId);
        Assert.Null(first.Activities[1].SourceMetadata.SourceActivityId);
        var moved = first.Activities[0].WithTeacher("other");
        first.Activities = [moved, first.Activities[1]];
        var saved = TimetableDocumentCodec.Decode(TimetableDocumentCodec.Encode(first.Clone()));
        Assert.Equal(1, saved.Activities[0].LegacyLessonExtensionData!["custom"].GetProperty("x").GetInt32());
    }

    private static string SampleV3Json() => """
    {
      "version": 3,
      "teachers": [
        {
          "key": "tafwij:ALAMI",
          "name": "tafwij:ALAMI",
          "displayName": "محمد العلمي",
          "sourceName": "ALAMI",
          "sourceDisplayName": "محمد العلمي",
          "teacherId": 12,
          "teacherName": "محمد العلمي",
          "matchStatus": "cin",
          "candidateTeacherIds": [12]
        },
        {
          "key": "tafwij:UNRESOLVED",
          "name": "tafwij:UNRESOLVED",
          "displayName": "أستاذ مؤقت",
          "sourceName": "UNRESOLVED",
          "sourceDisplayName": "أستاذ مؤقت",
          "teacherId": null,
          "teacherName": null,
          "matchStatus": "unmatched",
          "candidateTeacherIds": []
        }
      ],
      "teacherMetaByKey": {
        "tafwij:ALAMI": {
          "key": "tafwij:ALAMI",
          "name": "tafwij:ALAMI",
          "displayName": "محمد العلمي",
          "sourceName": "ALAMI",
          "sourceDisplayName": "محمد العلمي",
          "teacherId": 12,
          "teacherName": "محمد العلمي",
          "matchStatus": "cin",
          "candidateTeacherIds": [12]
        },
        "tafwij:UNRESOLVED": {
          "key": "tafwij:UNRESOLVED",
          "name": "tafwij:UNRESOLVED",
          "displayName": "أستاذ مؤقت",
          "sourceName": "UNRESOLVED",
          "sourceDisplayName": "أستاذ مؤقت",
          "teacherId": null,
          "teacherName": null,
          "matchStatus": "unmatched",
          "candidateTeacherIds": []
        }
      },
      "subjects": [
        "الرياضيات",
        "علوم 4"
      ],
      "classes": [
        "TCSF-1",
        "TCSF-2"
      ],
      "timetables": {
        "tafwij:ALAMI": {
          "الاثنين": {
            "morning": {
              "H1": {
                "subject": "الرياضيات",
                "students": "TCSF-1:G1",
                "room": "Salle 1",
                "subjectCode": "MATH"
              },
              "H2": {
                "subject": "الرياضيات",
                "students": "TCSF-1:G1",
                "room": "Salle 1",
                "subjectCode": "MATH"
              }
            },
            "afternoon": {
              "H1": {
                "subject": "علوم 4",
                "students": "TCSF-2",
                "room": "Salle 3",
                "subjectCode": null
              }
            }
          }
        }
      },
      "unresolvedTeacherKeys": [
        "tafwij:UNRESOLVED"
      ],
      "source": {
        "format": "fet",
        "sourceKind": "fet",
        "fetVersion": "5.27.3-morocco",
        "fileName": "timetable_data.fet",
        "sha256": "abcdef123456",
        "companionFileName": "activities.xml",
        "companionSha256": "fedcba654321",
        "schoolCode": "10401E",
        "cycleCode": "QUALIFIANT",
        "importedAt": "2026-10-26T22:00:00Z",
        "importedBy": 42
      },
      "subjectMetaBySource": {
        "الرياضيات": {
          "sourceName": "الرياضيات",
          "subjectCode": "MATH",
          "matchStatus": "catalog",
          "suggestedCode": null,
          "lessonCount": 2,
          "teacherKeys": [
            "tafwij:ALAMI"
          ]
        },
        "علوم 4": {
          "sourceName": "علوم 4",
          "subjectCode": null,
          "matchStatus": "suggested",
          "suggestedCode": "EARTH_SCIENCES",
          "lessonCount": 1,
          "teacherKeys": [
            "tafwij:ALAMI"
          ]
        }
      },
      "unresolvedSubjectSources": [
        "علوم 4"
      ],
      "customMetadataField": "custom-value-preserved",
      "extraSettings": {
        "allowSwap": true,
        "maxWorkload": 20
      }
    }
    """;

    [Fact]
    public void ReadAndResaveV3RetainsAllMetadataProvenanceAndUnknownFields()
    {
        string originalJson = SampleV3Json();

        // 1. Decode v3 JSON into typed TimetableDocument
        TimetableDocument document = TimetableDocumentCodec.Decode(originalJson);

        Assert.Equal(3, document.Version);
        Assert.Equal(2, document.Teachers.Count);
        Assert.Equal(2, document.TeacherMetaByKey.Count);
        Assert.Equal(2, document.Subjects.Count);
        Assert.Equal(2, document.Classes.Count);
        Assert.Equal("tafwij:UNRESOLVED", Assert.Single(document.UnresolvedTeacherKeys));
        Assert.Equal(2, document.SubjectMetaBySource.Count);
        Assert.Equal("علوم 4", Assert.Single(document.UnresolvedSubjectSources));

        // Verify Source provenance
        Assert.NotNull(document.Source);
        Assert.Equal("fet", document.Source.Format);
        Assert.Equal("timetable_data.fet", document.Source.FileName);
        Assert.Equal("abcdef123456", document.Source.Sha256);
        Assert.Equal("activities.xml", document.Source.CompanionFileName);
        Assert.Equal("fedcba654321", document.Source.CompanionSha256);
        Assert.Equal("10401E", document.Source.SchoolCode);
        Assert.Equal("QUALIFIANT", document.Source.CycleCode);
        Assert.Equal(42, document.Source.ImportedBy);

        // Verify ExtensionData contains unknown fields
        Assert.NotNull(document.ExtensionData);
        Assert.True(document.ExtensionData.ContainsKey("customMetadataField"));
        Assert.True(document.ExtensionData.ContainsKey("extraSettings"));

        // Verify decoded activities
        Assert.Equal(3, document.Activities.Count);

        // 2. Encode to Version 4
        string encodedV4Json = TimetableDocumentCodec.Encode(document);

        using JsonDocument rootDoc = JsonDocument.Parse(encodedV4Json);
        JsonElement root = rootDoc.RootElement;

        // Verify Version upgraded to 4
        Assert.Equal(4, root.GetProperty("version").GetInt32());

        // Verify unknown fields preserved at root
        Assert.Equal("custom-value-preserved", root.GetProperty("customMetadataField").GetString());
        Assert.True(root.GetProperty("extraSettings").GetProperty("allowSwap").GetBoolean());

        // Verify teachers and metadata preserved
        Assert.Equal(2, root.GetProperty("teachers").GetArrayLength());
        Assert.True(root.GetProperty("teacherMetaByKey").TryGetProperty("tafwij:ALAMI", out _));
        Assert.True(root.GetProperty("subjectMetaBySource").TryGetProperty("علوم 4", out _));
        Assert.Equal("علوم 4", root.GetProperty("unresolvedSubjectSources")[0].GetString());
        Assert.Equal("tafwij:UNRESOLVED", root.GetProperty("unresolvedTeacherKeys")[0].GetString());

        // Verify Source provenance preserved
        JsonElement source = root.GetProperty("source");
        Assert.Equal("timetable_data.fet", source.GetProperty("fileName").GetString());
        Assert.Equal("abcdef123456", source.GetProperty("sha256").GetString());

        // Verify additive activities array exists in v4
        Assert.True(root.TryGetProperty("activities", out JsonElement activities));
        Assert.Equal(3, activities.GetArrayLength());

        // Verify timetables projection exists and is compatible
        Assert.True(root.TryGetProperty("timetables", out JsonElement timetables));
        JsonElement morningSlots = timetables.GetProperty("tafwij:ALAMI").GetProperty("الاثنين").GetProperty("morning");
        Assert.Equal("الرياضيات", morningSlots.GetProperty("H1").GetProperty("subject").GetString());
        Assert.Equal("TCSF-1:G1", morningSlots.GetProperty("H1").GetProperty("students").GetString());
        Assert.Equal("Salle 1", morningSlots.GetProperty("H1").GetProperty("room").GetString());
        Assert.Equal("MATH", morningSlots.GetProperty("H1").GetProperty("subjectCode").GetString());
    }

    [Fact]
    public void DecodesV4WithStableKnownDurations()
    {
        string v4Json = """
        {
          "version": 4,
          "activities": [
            {
              "id": "act-multi-hour",
              "teacherKey": "tafwij:ALAMI",
              "subject": "الرياضيات",
              "subjectCode": "MATH",
              "students": "TCSF-1:G1",
              "classes": ["TCSF-1"],
              "room": "Salle 1",
              "day": "الاثنين",
              "period": "morning",
              "startSlot": "H1",
              "duration": 2,
              "sourceActivityId": "55",
              "sourceTag": "block"
            }
          ]
        }
        """;

        TimetableDocument doc = TimetableDocumentCodec.Decode(v4Json);
        Assert.Single(doc.Activities);

        TimetableActivity act = doc.Activities[0];
        Assert.Equal("act-multi-hour", act.Id);
        Assert.Equal("H1", act.Span.StartSlot);
        Assert.Equal(2, act.Span.Duration);
        Assert.Equal(2, act.Span.SlotKeys.Count);
        Assert.Equal(["H1", "H2"], act.Span.SlotKeys);
        Assert.Equal("55", act.SourceMetadata.SourceActivityId);
        Assert.Equal("block", act.SourceMetadata.SourceTag);

        // Re-encoding must produce projection containing both H1 and H2
        string reEncoded = TimetableDocumentCodec.Encode(doc);
        using JsonDocument parsed = JsonDocument.Parse(reEncoded);

        JsonElement morning = parsed.RootElement
            .GetProperty("timetables")
            .GetProperty("tafwij:ALAMI")
            .GetProperty("الاثنين")
            .GetProperty("morning");

        Assert.True(morning.TryGetProperty("H1", out _));
        Assert.True(morning.TryGetProperty("H2", out _));

        // Re-reading must retain duration = 2 without collapsing
        TimetableDocument roundTrip = TimetableDocumentCodec.Decode(reEncoded);
        Assert.Single(roundTrip.Activities);
        Assert.Equal(2, roundTrip.Activities[0].Span.Duration);
    }

    [Fact]
    public void InvalidSpansInV4FailVisiblyDuringDecode()
    {
        string invalidSpanJson = """
        {
          "version": 4,
          "activities": [
            {
              "id": "act-overflow",
              "teacherKey": "tafwij:T1",
              "subject": "MATH",
              "students": "TC1",
              "room": "S1",
              "day": "الاثنين",
              "period": "morning",
              "startSlot": "H4",
              "duration": 2
            }
          ]
        }
        """;

        TimetableSpanException ex = Assert.Throws<TimetableSpanException>(
            () => TimetableDocumentCodec.Decode(invalidSpanJson));
        Assert.Contains("overflows half-day", ex.Message);
    }

    [Fact]
    public void LegacyGlobalSlotsInTimetablesAreNormalizedAccurately()
    {
        string legacyJson = """
        {
          "version": 1,
          "timetables": {
            "tafwij:T1": {
              "الاثنين": {
                "afternoon": {
                  "h5": { "subject": "الفيزياء", "students": "TC1", "room": "Lab" },
                  "H8": { "subject": "الرياضيات", "students": "TC1", "room": "Lab" }
                }
              }
            }
          }
        }
        """;

        TimetableDocument doc = TimetableDocumentCodec.Decode(legacyJson);
        Assert.Equal(2, doc.Activities.Count);

        TimetableActivity act1 = Assert.Single(doc.Activities, a => a.Subject.SubjectName == "الفيزياء");
        TimetableActivity act2 = Assert.Single(doc.Activities, a => a.Subject.SubjectName == "الرياضيات");

        Assert.Equal(DayPeriod.Afternoon, act1.Span.Period);
        Assert.Equal("H1", act1.Span.StartSlot); // h5 -> H1
        Assert.Equal(DayPeriod.Afternoon, act2.Span.Period);
        Assert.Equal("H4", act2.Span.StartSlot); // H8 -> H4
    }

    [Fact]
    public void CorruptedOrInvalidSlotKeyInTimetablesFailsVisibly()
    {
        string corruptedSlotJson = """
        {
          "version": 2,
          "timetables": {
            "tafwij:T1": {
              "الاثنين": {
                "morning": {
                  "H9": { "subject": "MATH", "students": "TC1", "room": "S1" }
                }
              }
            }
          }
        }
        """;

        TimetableSlotException ex = Assert.Throws<TimetableSlotException>(
            () => TimetableDocumentCodec.Decode(corruptedSlotJson));
        Assert.Contains("H9", ex.Message);
    }

    [Fact]
    public void ResolveSubjectWithMatchedSubjectCodeSetsCanonicalSubjectNameAndPreservesSourceName()
    {
        var document = new TimetableDocument
        {
            SubjectMetaBySource = new Dictionary<string, TimetableSubjectMeta>(StringComparer.Ordinal)
            {
                ["اجتماعيات"] = new TimetableSubjectMeta
                {
                    SourceName = "اجتماعيات",
                    SubjectCode = "HISTORY_GEOGRAPHY",
                    MatchStatus = "catalog",
                    LessonCount = 4
                }
            }
        };

        SubjectIdentity subject = document.ResolveSubject("اجتماعيات");

        Assert.Equal("HISTORY_GEOGRAPHY", subject.SubjectCode);
        Assert.Equal("التاريخ والجغرافيا", subject.SubjectName);
        Assert.Equal("اجتماعيات", subject.SourceName);
        Assert.Equal("catalog", subject.MatchStatus);
        Assert.True(subject.IsResolved);
    }

    [Fact]
    public void DecodeUpdatesDocumentSubjectsToReplaceMatchedRawSubjectNamesWithCanonicalLabels()
    {
        string json = """
        {
          "version": 4,
          "subjects": [
            "اجتماعيات",
            "رياضيات",
            "علوم غير معروفة"
          ],
          "subjectMetaBySource": {
            "اجتماعيات": {
              "sourceName": "اجتماعيات",
              "subjectCode": "HISTORY_GEOGRAPHY",
              "matchStatus": "catalog"
            },
            "رياضيات": {
              "sourceName": "رياضيات",
              "subjectCode": "MATH",
              "matchStatus": "catalog"
            }
          },
          "activities": []
        }
        """;

        TimetableDocument document = TimetableDocumentCodec.Decode(json);

        Assert.Contains("التاريخ والجغرافيا", document.Subjects);
        Assert.Contains("الرياضيات", document.Subjects);
        Assert.Contains("علوم غير معروفة", document.Subjects);
        Assert.DoesNotContain("اجتماعيات", document.Subjects);
        Assert.DoesNotContain("رياضيات", document.Subjects);
        Assert.Equal(3, document.Subjects.Count);
    }

    [Fact]
    public void RoundTripEncodeDecodePreservesSubjectCodeSubjectNameAndSourceName()
    {
        var document = new TimetableDocument
        {
            Version = 4,
            SubjectMetaBySource = new Dictionary<string, TimetableSubjectMeta>(StringComparer.Ordinal)
            {
                ["اجتماعيات"] = new TimetableSubjectMeta
                {
                    SourceName = "اجتماعيات",
                    SubjectCode = "HISTORY_GEOGRAPHY",
                    MatchStatus = "catalog"
                }
            },
            Subjects = ["التاريخ والجغرافيا"],
            Activities =
            [
                new TimetableActivity(
                    id: "act-1",
                    teacherKey: "tafwij:T1",
                    subject: new SubjectIdentity("HISTORY_GEOGRAPHY", "التاريخ والجغرافيا", "اجتماعيات", "catalog"),
                    studentsLabel: "1AC-1",
                    room: RoomIdentity.Unassigned,
                    span: TimetableSpan.Create("الاثنين", DayPeriod.Morning, "H1", 1))
            ]
        };

        string encodedJson = TimetableDocumentCodec.Encode(document);
        TimetableDocument decoded = TimetableDocumentCodec.Decode(encodedJson);

        TimetableActivity decodedActivity = Assert.Single(decoded.Activities);
        Assert.Equal("HISTORY_GEOGRAPHY", decodedActivity.Subject.SubjectCode);
        Assert.Equal("التاريخ والجغرافيا", decodedActivity.Subject.SubjectName);
        Assert.Equal("اجتماعيات", decodedActivity.Subject.SourceName);
        Assert.Equal("catalog", decodedActivity.Subject.MatchStatus);
        Assert.Contains("التاريخ والجغرافيا", decoded.Subjects);
    }

    [Fact]
    public void TryDecodeReturnsCleanArabicReasonWithoutLeakingJsonExceptionDetails()
    {
        bool ok = TimetableDocumentCodec.TryDecode("{broken-raw-token", out TimetableDocument? doc, out string? error);

        Assert.False(ok);
        Assert.Null(doc);
        Assert.Equal("تعذر قراءة بيانات جدول الحصص المحفوظة.", error);
        Assert.DoesNotContain("broken-raw-token", error, StringComparison.OrdinalIgnoreCase);
    }
}
