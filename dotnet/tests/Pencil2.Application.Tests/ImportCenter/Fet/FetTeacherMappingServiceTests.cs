using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Data;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.ImportCenter.Fet;
using Pencil2.Application.Staff;
using Pencil2.Application.Teachers;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Teachers;
using Xunit;

namespace Pencil2.Application.Tests.ImportCenter.Fet;

public sealed class FetTeacherMappingServiceTests
{
    [Fact]
    public async Task SaveAsyncPersistsAliasPatchesDocumentAndAuditsOnce()
    {
        FakeTeacherImportStore teachers = new()
        {
            Teachers =
            [
                new Teacher { Id = 12, SchoolYear = "2025/2026", FullName = "ليلى الإدريسي", SpecialtySubject = "الرياضيات" }
            ]
        };
        FakeTimetableStore timetable = new() { Json = UnresolvedTimetable("FET-LAILA") };
        FakeAuditSink audit = new();
        FakeUnitOfWork unit = new();
        FetTeacherMappingService service = CreateService(teachers, timetable, audit, unit);

        await service.SaveAsync([("tafwij:FET-LAILA", 12)], Review(timetable));

        TeacherAlias alias = Assert.Single(teachers.Aliases);
        Assert.Equal(12, alias.TeacherId);
        Assert.Equal("FET-LAILA", alias.AliasName);
        Assert.Equal("manual:fet", alias.Source);
        Assert.Equal("2025/2026", alias.SchoolYear);
        Assert.Equal(1, unit.Calls);
        Assert.Equal(1, audit.MappingEvents);

        using JsonDocument document = JsonDocument.Parse(timetable.Json);
        JsonElement root = document.RootElement;
        JsonElement metadata = root.GetProperty("teacherMetaByKey").GetProperty("tafwij:FET-LAILA");
        Assert.Equal(12, metadata.GetProperty("teacherId").GetInt32());
        Assert.Equal("ليلى الإدريسي", metadata.GetProperty("teacherName").GetString());
        Assert.Equal("ليلى الإدريسي", metadata.GetProperty("displayName").GetString());
        Assert.Equal("manual", metadata.GetProperty("matchStatus").GetString());
        Assert.Empty(root.GetProperty("unresolvedTeacherKeys").EnumerateArray());
        Assert.Equal(12, Assert.Single(root.GetProperty("teachers").EnumerateArray())
            .GetProperty("teacherId").GetInt32());

        FetTeacherResolution nextImport = FetTeacherResolver.Resolve(
            "FET-LAILA", teachers.Teachers, teachers.Aliases);
        Assert.True(nextImport.IsMatched);
        Assert.Equal(12, nextImport.TeacherId);
    }

    [Fact]
    public async Task SaveAsyncRejectsAliasOwnedByAnotherTeacherWithoutWriting()
    {
        FakeTeacherImportStore teachers = new()
        {
            Teachers =
            [
                new Teacher { Id = 7, SchoolYear = "2025/2026", FullName = "أستاذ آخر" },
                new Teacher { Id = 12, SchoolYear = "2025/2026", FullName = "ليلى الإدريسي" }
            ],
            Aliases =
            [
                new TeacherAlias
                {
                    TeacherId = 7,
                    SchoolYear = "2025/2026",
                    AliasName = "FET-LAILA",
                    AliasNormalized = TeacherNameKey.NormalizeIdentityKey("FET-LAILA")
                }
            ]
        };
        FakeTimetableStore timetable = new() { Json = UnresolvedTimetable("FET-LAILA") };
        FakeAuditSink audit = new();
        FakeUnitOfWork unit = new();
        FetTeacherMappingService service = CreateService(teachers, timetable, audit, unit);

        FetTeacherMappingConflictException error = await Assert.ThrowsAsync<FetTeacherMappingConflictException>(
            () => service.SaveAsync([("tafwij:FET-LAILA", 12)], Review(timetable)));

        Assert.Equal("FET-LAILA", error.SourceName);
        Assert.Equal("أستاذ آخر", error.ExistingTeacherName);
        Assert.Equal(1, unit.Calls);
        Assert.Equal(0, audit.MappingEvents);
        Assert.Equal("unmatched", ReadMatchStatus(timetable.Json));
    }

    [Fact]
    public async Task GetUnresolvedAsyncRequiresImportCenterReadAccess()
    {
        FakeTeacherImportStore teachers = new();
        FakeTimetableStore timetable = new() { Json = UnresolvedTimetable("FET-LAILA") };
        FetTeacherMappingService service = CreateService(
            teachers,
            timetable,
            new FakeAuditSink(),
            new FakeUnitOfWork(),
            new FakeActorProvider(Roles.Specialiste));

        AuthorizationException error = await Assert.ThrowsAsync<AuthorizationException>(
            () => service.GetUnresolvedAsync());

        Assert.Equal(AuthorizationErrorCodes.Forbidden, error.Code);
    }

    [Fact]
    public async Task SharedReadDataAvoidsRereadsAndStillChecksDestinationAndAuthorization()
    {
        FakeTeacherImportStore teachers = new()
        {
            Teachers = [new Teacher { Id = 12, SchoolYear = "2025/2026", FullName = "مدرسة رياضيات", SpecialtySubject = "الرياضيات" }]
        };
        FakeTimetableStore timetable = new() { Json = UnresolvedTimetable("FET-LAILA") };
        FetTeacherMappingService service = CreateService(teachers, timetable, new FakeAuditSink(), new FakeUnitOfWork());
        FetMappingReadData snapshot = new("2025/2026", CycleCodes.Collegial,
            new TimetableDataRow { SchoolYear = "2025/2026", CycleCode = CycleCodes.Collegial, DataJson = timetable.Json },
            teachers.Teachers);

        FetUnresolvedTeacher shared = Assert.Single(await service.GetUnresolvedAsync(snapshot));
        Assert.Equal(0, timetable.GetCalls);
        Assert.Equal(0, teachers.ListCalls);
        FetUnresolvedTeacher direct = Assert.Single(await service.GetUnresolvedAsync());
        Assert.Equal(direct.Key, shared.Key);
        Assert.Equal(direct.Candidates.Select(item => item.TeacherId), shared.Candidates.Select(item => item.TeacherId));
        Assert.Equal(1, timetable.GetCalls);
        Assert.Equal(1, teachers.ListCalls);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.GetUnresolvedAsync(snapshot with { SchoolYear = "2024/2025" }));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.GetUnresolvedAsync(snapshot with { CycleCode = CycleCodes.Qualifiant }));
        FetTeacherMappingService unauthorized = CreateService(
            teachers, timetable, new FakeAuditSink(), new FakeUnitOfWork(), new FakeActorProvider(Roles.Specialiste));
        await Assert.ThrowsAsync<AuthorizationException>(() => unauthorized.GetUnresolvedAsync(snapshot));
    }

    [Fact]
    public async Task GetUnresolvedAsyncRejectsMalformedCandidateTeacherArray()
    {
        JsonObject document = JsonNode.Parse(UnresolvedTimetable("FET-LAILA"))!.AsObject();
        document["teacherMetaByKey"]!["tafwij:FET-LAILA"]!["candidateTeacherIds"] = JsonValue.Create("invalid");
        FetTeacherMappingService service = CreateService(
            new FakeTeacherImportStore(),
            new FakeTimetableStore { Json = document.ToJsonString() },
            new FakeAuditSink(),
            new FakeUnitOfWork());

        await Assert.ThrowsAsync<InvalidDataException>(() => service.GetUnresolvedAsync());
    }

    [Fact]
    public async Task SaveAsyncRejectsMissingTeacherArrayBeforeWriting()
    {
        JsonObject document = JsonNode.Parse(UnresolvedTimetable("FET-LAILA"))!.AsObject();
        document.Remove("teachers");
        FakeTeacherImportStore teachers = new();
        FakeTimetableStore timetable = new() { Json = document.ToJsonString() };
        FakeAuditSink audit = new();
        FakeUnitOfWork unit = new();
        FetTeacherMappingService service = CreateService(teachers, timetable, audit, unit);

        await Assert.ThrowsAsync<InvalidDataException>(
            () => service.SaveAsync([("tafwij:FET-LAILA", 12)], Review(timetable)));

        Assert.Empty(teachers.Aliases);
        Assert.Equal(0, audit.MappingEvents);
        Assert.Equal(1, unit.Calls);
    }

    [Fact]
    public async Task SaveAsyncRejectsAliasThatNormalizesToEmptyBeforeWriting()
    {
        FakeTeacherImportStore teachers = new()
        {
            Teachers = [new Teacher { Id = 12, SchoolYear = "2025/2026", FullName = "ليلى الإدريسي" }]
        };
        FakeTimetableStore timetable = new() { Json = UnresolvedTimetable("!!!") };
        FakeAuditSink audit = new();
        FetTeacherMappingService service = CreateService(teachers, timetable, audit, new FakeUnitOfWork());

        await Assert.ThrowsAsync<InvalidDataException>(
            () => service.SaveAsync([("tafwij:!!!", 12)], Review(timetable)));

        Assert.Empty(teachers.Aliases);
        Assert.Equal(0, audit.MappingEvents);
        Assert.Equal("unmatched", ReadMatchStatus(timetable.Json, "tafwij:!!!"));
    }

    [Fact]
    public async Task GetUnresolvedAsyncSuggestsCINlessTeachersOfTheSameSubject()
    {
        FakeTeacherImportStore teachers = new()
        {
            Teachers =
            [
                new Teacher { Id = 12, SchoolYear = "2025/2026", FullName = "مدرسة رياضيات", SpecialtySubject = "الرياضيات" },
                new Teacher { Id = 13, SchoolYear = "2025/2026", FullName = "مدرس رياضيات برقم", Cin = "AB123", SpecialtySubject = "الرياضيات" },
                new Teacher { Id = 14, SchoolYear = "2025/2026", FullName = "مدرس علوم", SpecialtySubject = "علوم الحياة" },
                new Teacher
                {
                    Id = 15,
                    SchoolYear = "2025/2026",
                    FullName = "مدرس رياضيات محذوف",
                    SpecialtySubject = "الرياضيات",
                    DeletedAt = DateTime.UtcNow
                }
            ]
        };
        FakeTimetableStore timetable = new()
        {
            Json = UnresolvedTimetable("AB999", subject: "الرياضيات", students: "TC-1:G1")
        };
        FetTeacherMappingService service = CreateService(
            teachers, timetable, new FakeAuditSink(), new FakeUnitOfWork());

        FetUnresolvedTeacher unresolved = Assert.Single(await service.GetUnresolvedAsync());

        Assert.Equal("AB999", unresolved.SourceName);
        Assert.Equal("الرياضيات", Assert.Single(unresolved.Subjects));
        Assert.Equal("TC-1", Assert.Single(unresolved.Classes));

        Assert.NotEmpty(unresolved.Candidates);
        FetTeacherCandidate firstCandidate = unresolved.Candidates[0];
        Assert.Equal(12, firstCandidate.TeacherId);
        Assert.Equal("same-subject", firstCandidate.Group);
        Assert.Equal("الرياضيات", firstCandidate.GroupSubject);

        Assert.Contains(unresolved.Candidates.Skip(1), candidate => candidate.TeacherId == 13);
        Assert.Contains(unresolved.Candidates.Skip(1), candidate => candidate.TeacherId == 14);
        Assert.DoesNotContain(unresolved.Candidates, candidate => candidate.TeacherId == 15);
    }

    [Fact]
    public async Task GetUnresolvedAsyncReturnsCandidatesWhenNoCINlessTeacherSharesSubject()
    {
        FakeTeacherImportStore teachers = new()
        {
            Teachers =
            [
                new Teacher { Id = 21, SchoolYear = "2025/2026", FullName = "مدرس رياضيات برقم", Cin = "AB123", SpecialtySubject = "الرياضيات" },
                new Teacher { Id = 22, SchoolYear = "2025/2026", FullName = "مدرس علوم برقم", Cin = "CD456", SpecialtySubject = "علوم الحياة" },
                new Teacher { Id = 23, SchoolYear = "2025/2026", FullName = "مدرس فيزياء بدون رقم", SpecialtySubject = "الفيزياء والكيمياء" }
            ]
        };
        FakeTimetableStore timetable = new()
        {
            Json = UnresolvedTimetable("AB999", subject: "الرياضيات", students: "TC-1:G1")
        };
        FetTeacherMappingService service = CreateService(
            teachers, timetable, new FakeAuditSink(), new FakeUnitOfWork());

        FetUnresolvedTeacher unresolved = Assert.Single(await service.GetUnresolvedAsync());

        Assert.NotEmpty(unresolved.Candidates);
        FetTeacherCandidate sameSubjectCandidate = Assert.Single(unresolved.Candidates, c => c.TeacherId == 21);
        Assert.Equal("same-subject", sameSubjectCandidate.Group);
        Assert.Equal("الرياضيات", sameSubjectCandidate.GroupSubject);
        Assert.Equal(21, unresolved.Candidates[0].TeacherId);

        Assert.Contains(unresolved.Candidates.Skip(1), candidate => candidate.TeacherId == 22 && candidate.Group == "other");
        Assert.Contains(unresolved.Candidates.Skip(1), candidate => candidate.TeacherId == 23 && candidate.Group == "other");
    }

    [Fact]
    public async Task GetUnresolvedAsyncProvidesSuggestedCandidateAndPreselectsWhenScoreAboveThreshold()
    {
        FakeTeacherImportStore teachers = new()
        {
            Teachers =
            [
                new Teacher { Id = 31, SchoolYear = "2025/2026", FullName = "أحمد الدمسيري", SpecialtySubject = "الرياضيات" },
                new Teacher { Id = 32, SchoolYear = "2025/2026", FullName = "خالد الناصري", SpecialtySubject = "الرياضيات" }
            ]
        };
        FakeTimetableStore timetable = new()
        {
            Json = UnresolvedTimetable("دمسيري أحمد", subject: "الرياضيات", students: "TC-1:G1")
        };
        FetTeacherMappingService service = CreateService(
            teachers, timetable, new FakeAuditSink(), new FakeUnitOfWork());

        FetUnresolvedTeacher unresolved = Assert.Single(await service.GetUnresolvedAsync());

        Assert.Equal(31, unresolved.PreselectedTeacherId);
        Assert.False(unresolved.IsTemporaryName);
        FetTeacherCandidate suggested = Assert.Single(unresolved.Candidates, c => c.Group == "suggested");
        Assert.Equal(31, suggested.TeacherId);
        Assert.NotNull(suggested.Score);
        Assert.True(suggested.Score >= 0.85);

        FetTeacherCandidate sameSubject = Assert.Single(unresolved.Candidates, c => c.Group == "same-subject");
        Assert.Equal(32, sameSubject.TeacherId);
    }

    [Fact]
    public async Task GetUnresolvedAsyncDetectsTemporaryNameAndSuppressesSuggestions()
    {
        FakeTeacherImportStore teachers = new()
        {
            Teachers =
            [
                new Teacher { Id = 41, SchoolYear = "2025/2026", FullName = "رياض البوصيري", SpecialtySubject = "الرياضيات" }
            ]
        };
        FakeTimetableStore timetable = new()
        {
            Json = UnresolvedTimetable("رياضيات6", subject: "الرياضيات", students: "TC-1:G1")
        };
        FetTeacherMappingService service = CreateService(
            teachers, timetable, new FakeAuditSink(), new FakeUnitOfWork());

        FetUnresolvedTeacher unresolved = Assert.Single(await service.GetUnresolvedAsync());

        Assert.True(unresolved.IsTemporaryName);
        Assert.Null(unresolved.PreselectedTeacherId);
        Assert.DoesNotContain(unresolved.Candidates, c => c.Group == "suggested");
        Assert.Contains(unresolved.Candidates, c => c.TeacherId == 41 && c.Group == "same-subject");
    }

    [Fact]
    public async Task GetUnresolvedAsyncCategorizesUnclassifiedTeachers()
    {
        FakeTeacherImportStore teachers = new()
        {
            Teachers =
            [
                new Teacher { Id = 51, SchoolYear = "2025/2026", FullName = "أستاذ بدون مادة", SpecialtySubject = null, Subject = null }
            ]
        };
        FakeTimetableStore timetable = new()
        {
            Json = UnresolvedTimetable("أستاذ جديد", subject: "الرياضيات", students: "TC-1:G1")
        };
        FetTeacherMappingService service = CreateService(
            teachers, timetable, new FakeAuditSink(), new FakeUnitOfWork());

        FetUnresolvedTeacher unresolved = Assert.Single(await service.GetUnresolvedAsync());

        FetTeacherCandidate unclassified = Assert.Single(unresolved.Candidates, c => c.TeacherId == 51);
        Assert.Equal("unclassified", unclassified.Group);
        Assert.Null(unclassified.SubjectCode);
    }

    [Fact]
    public async Task GetUnresolvedAsyncDetectsTemporaryNameForShorthandSubjectAndInfersPrimarySubject()
    {
        FakeTeacherImportStore teachers = new()
        {
            Teachers =
            [
                new Teacher { Id = 61, SchoolYear = "2025/2026", FullName = "خديجة الدنا", SpecialtySubject = "علوم الحياة والأرض" }
            ]
        };
        FakeTimetableStore timetable = new()
        {
            Json = UnresolvedTimetable("علوم 4", subject: "علوم 4", students: "1APIC-1")
        };
        FetTeacherMappingService service = CreateService(
            teachers, timetable, new FakeAuditSink(), new FakeUnitOfWork());

        FetUnresolvedTeacher unresolved = Assert.Single(await service.GetUnresolvedAsync());

        Assert.True(unresolved.IsTemporaryName);
        Assert.Equal("EARTH_SCIENCES", unresolved.PrimarySubjectCode);
        Assert.Null(unresolved.PreselectedTeacherId);
        Assert.DoesNotContain(unresolved.Candidates, c => c.Group == "suggested");
        Assert.Contains(unresolved.Candidates, c => c.TeacherId == 61 && c.Group == "same-subject");
    }

    [Fact]
    public async Task SaveAsyncRejectsDuplicateTeacherIdInSameBatch()
    {
        FakeTeacherImportStore teachers = new()
        {
            Teachers =
            [
                new Teacher { Id = 12, SchoolYear = "2025/2026", FullName = "ليلى الإدريسي" }
            ]
        };
        FakeTimetableStore timetable = new() { Json = UnresolvedTimetable("FET-LAILA") };
        FetTeacherMappingService service = CreateService(
            teachers, timetable, new FakeAuditSink(), new FakeUnitOfWork());

        await Assert.ThrowsAsync<ArgumentException>(
            () => service.SaveAsync([("tafwij:FET-LAILA", 12), ("tafwij:FET-OTHER", 12)], Review(timetable)));
    }

    [Fact]
    public async Task SaveAsyncRejectsDuplicateOrBlankMappingKeysBeforeWriting()
    {
        FakeTeacherImportStore teachers = new()
        {
            Teachers = [new Teacher { Id = 12, SchoolYear = "2025/2026", FullName = "ليلى الإدريسي" }]
        };
        FakeTimetableStore timetable = new() { Json = UnresolvedTimetable("FET-LAILA") };
        FakeAuditSink audit = new();
        FakeUnitOfWork unit = new();
        FetTeacherMappingService service = CreateService(teachers, timetable, audit, unit);

        ArgumentException duplicate = await Assert.ThrowsAsync<ArgumentException>(() => service.SaveAsync(
            [("tafwij:FET-LAILA", 12), (" tafwij:FET-LAILA ", 13)], Review(timetable)));
        ArgumentException blank = await Assert.ThrowsAsync<ArgumentException>(() => service.SaveAsync(
            [("   ", 12)], Review(timetable)));

        Assert.Equal("mappings", duplicate.ParamName);
        Assert.Equal("mappings", blank.ParamName);
        Assert.Equal(0, unit.Calls);
        Assert.Equal(0, audit.MappingEvents);
        Assert.Equal(0, timetable.UpsertCalls);
        Assert.Empty(teachers.Aliases);
        Assert.Equal("unmatched", ReadMatchStatus(timetable.Json));
    }

    [Theory]
    [InlineData("missing-meta")]
    [InlineData("empty-source")]
    [InlineData("duplicate-teacher-key")]
    [InlineData("duplicate-unresolved-key")]
    [InlineData("inconsistent-status")]
    [InlineData("missing-timetable")]
    [InlineData("corrupt-json")]
    [InlineData("corrupt-root")]
    public async Task GetUnresolvedAsyncRejectsDefectiveDocumentBeforeLoadingTeachers(string defect)
    {
        FakeTeacherImportStore teachers = new()
        {
            Teachers = [new Teacher { Id = 12, SchoolYear = "2025/2026", FullName = "ليلى الإدريسي" }]
        };
        FakeTimetableStore timetable = new() { Json = DefectiveTimetable(defect) };
        FetTeacherMappingService service = CreateService(
            teachers, timetable, new FakeAuditSink(), new FakeUnitOfWork());

        await Assert.ThrowsAsync<InvalidDataException>(() => service.GetUnresolvedAsync());

        Assert.Equal(0, teachers.ListCalls);
    }

    [Theory]
    [InlineData("missing-meta")]
    [InlineData("empty-source")]
    [InlineData("duplicate-teacher-key")]
    [InlineData("duplicate-unresolved-key")]
    [InlineData("inconsistent-status")]
    [InlineData("missing-timetable")]
    [InlineData("corrupt-json")]
    [InlineData("corrupt-root")]
    public async Task SaveAsyncRejectsDefectiveDocumentWithoutAliasAuditOrReplacement(string defect)
    {
        FakeTeacherImportStore teachers = new()
        {
            Teachers = [new Teacher { Id = 12, SchoolYear = "2025/2026", FullName = "ليلى الإدريسي" }]
        };
        string original = DefectiveTimetable(defect);
        FakeTimetableStore timetable = new() { Json = original };
        FakeAuditSink audit = new();
        FakeUnitOfWork unit = new();
        FetTeacherMappingService service = CreateService(teachers, timetable, audit, unit);

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            service.SaveAsync([("tafwij:FET-LAILA", 12)], Review(timetable)));

        Assert.Equal(1, unit.Calls);
        Assert.Equal(0, audit.MappingEvents);
        Assert.Equal(0, timetable.UpsertCalls);
        Assert.Empty(teachers.Aliases);
        Assert.Equal(original, timetable.Json);
    }

    [Fact]
    public async Task SaveAsyncPreservesUnknownFieldsWhenItPatchesAValidDocument()
    {
        JsonObject document = JsonNode.Parse(UnresolvedTimetable("FET_LAILA"))!.AsObject();
        document["schoolCode"] = "14007Z";
        document["teacherMetaByKey"]!["tafwij:FET_LAILA"]!["legacyNote"] = "ميتا";
        document["teachers"]![0]!["arrayNote"] = "مصفوفة";
        document["timetables"]!["tafwij:FET_LAILA"]!["الاثنين"]!["morning"]!["H1"]!["marker"] = "حصة";
        FakeTeacherImportStore teachers = new()
        {
            Teachers = [new Teacher { Id = 12, SchoolYear = "2025/2026", FullName = "ليلى الإدريسي" }]
        };
        FakeTimetableStore timetable = new() { Json = document.ToJsonString() };
        FakeAuditSink audit = new();
        FetTeacherMappingService service = CreateService(teachers, timetable, audit, new FakeUnitOfWork());

        await service.SaveAsync([("tafwij:FET_LAILA", 12)], Review(timetable));

        Assert.DoesNotContain('\n', timetable.Json);
        Assert.Contains("ليلى الإدريسي", timetable.Json);
        using JsonDocument saved = JsonDocument.Parse(timetable.Json);
        JsonElement root = saved.RootElement;
        Assert.Equal("14007Z", root.GetProperty("schoolCode").GetString());
        JsonElement metadata = root.GetProperty("teacherMetaByKey").GetProperty("tafwij:FET_LAILA");
        Assert.Equal("ميتا", metadata.GetProperty("legacyNote").GetString());
        Assert.Equal("FET LAILA", metadata.GetProperty("sourceDisplayName").GetString());
        Assert.Equal("manual", metadata.GetProperty("matchStatus").GetString());
        Assert.Equal(12, metadata.GetProperty("teacherId").GetInt32());
        JsonElement teacher = Assert.Single(root.GetProperty("teachers").EnumerateArray());
        Assert.Equal("مصفوفة", teacher.GetProperty("arrayNote").GetString());
        Assert.Equal("FET LAILA", teacher.GetProperty("sourceDisplayName").GetString());
        Assert.Equal(
            "حصة",
            root.GetProperty("timetables").GetProperty("tafwij:FET_LAILA")
                .GetProperty("الاثنين").GetProperty("morning").GetProperty("H1")
                .GetProperty("marker").GetString());
        Assert.Empty(root.GetProperty("unresolvedTeacherKeys").EnumerateArray());
        Assert.Equal(1, audit.MappingEvents);
    }

    [Fact]
    public async Task GetUnresolvedAsyncKeepsStoredAmbiguousStatusAndListsDuplicateNames()
    {
        JsonObject document = JsonNode.Parse(UnresolvedTimetable("ليلى الإدريسي"))!.AsObject();
        const string key = "tafwij:ليلى الإدريسي";
        document["teacherMetaByKey"]![key]!["matchStatus"] = "ambiguous";
        document["teachers"]![0]!["matchStatus"] = "ambiguous";
        FakeTeacherImportStore teachers = new()
        {
            Teachers =
            [
                new Teacher { Id = 8, SchoolYear = "2025/2026", FullName = "ليلى الإدريسي" },
                new Teacher { Id = 3, SchoolYear = "2025/2026", FullName = "ليلى الإدريسي" },
            ]
        };
        FetTeacherMappingService service = CreateService(
            teachers,
            new FakeTimetableStore { Json = document.ToJsonString() },
            new FakeAuditSink(),
            new FakeUnitOfWork());

        FetUnresolvedTeacher unresolved = Assert.Single(await service.GetUnresolvedAsync());

        Assert.Equal("ambiguous", unresolved.MatchStatus);
        Assert.Equal("ليلى الإدريسي", unresolved.SourceName);
        Assert.Equal([3, 8], unresolved.Candidates.Select(candidate => candidate.TeacherId).ToArray());
        Assert.All(unresolved.Candidates, candidate => Assert.Equal("automatic", candidate.Group));
        Assert.Null(unresolved.PreselectedTeacherId);
    }

    [Fact]
    public async Task GetUnresolvedAsyncKeepsDuplicateSourceNamesOnDistinctKeys()
    {
        JsonObject document = JsonNode.Parse(UnresolvedTimetable("اسم مشترك"))!.AsObject();
        const string firstKey = "tafwij:اسم مشترك";
        const string secondKey = "tafwij:مفتاح-آخر";
        JsonObject secondTeacher = JsonNode.Parse(document["teachers"]![0]!.ToJsonString())!.AsObject();
        secondTeacher["key"] = secondKey;
        secondTeacher["name"] = secondKey;
        document["teachers"]!.AsArray().Add(secondTeacher);
        JsonObject secondMeta = JsonNode.Parse(document["teacherMetaByKey"]![firstKey]!.ToJsonString())!.AsObject();
        secondMeta["key"] = secondKey;
        secondMeta["name"] = secondKey;
        document["teacherMetaByKey"]!.AsObject()[secondKey] = secondMeta;
        JsonObject secondTimetable = JsonNode.Parse(document["timetables"]![firstKey]!.ToJsonString())!.AsObject();
        secondTimetable["الاثنين"]!["morning"]!["H1"]!["students"] = "TC-2";
        document["timetables"]!.AsObject()[secondKey] = secondTimetable;
        document["unresolvedTeacherKeys"]!.AsArray().Add(secondKey);
        FetTeacherMappingService service = CreateService(
            new FakeTeacherImportStore(),
            new FakeTimetableStore { Json = document.ToJsonString() },
            new FakeAuditSink(),
            new FakeUnitOfWork());

        IReadOnlyList<FetUnresolvedTeacher> items = await service.GetUnresolvedAsync();

        Assert.Equal(2, items.Count);
        Assert.All(items, item => Assert.Equal("اسم مشترك", item.SourceName));
        Assert.Contains(items, item => item.Key == firstKey && item.Classes.Single() == "TC-1");
        Assert.Contains(items, item => item.Key == secondKey && item.Classes.Single() == "TC-2");
    }

    [Fact]
    public async Task SaveAsyncRejectsActorWithoutImportWriteBeforeWriting()
    {
        FakeTeacherImportStore teachers = new()
        {
            Teachers = [new Teacher { Id = 12, SchoolYear = "2025/2026", FullName = "ليلى الإدريسي" }]
        };
        string original = UnresolvedTimetable("FET-LAILA");
        FakeTimetableStore timetable = new() { Json = original };
        FakeAuditSink audit = new();
        FakeUnitOfWork unit = new();
        FetTeacherMappingService service = CreateService(
            teachers, timetable, audit, unit, new FakeActorProvider(Roles.Specialiste));

        AuthorizationException error = await Assert.ThrowsAsync<AuthorizationException>(() =>
            service.SaveAsync([("tafwij:FET-LAILA", 12)], Review(timetable)));

        Assert.Equal(AuthorizationErrorCodes.Forbidden, error.Code);
        Assert.Equal(0, unit.Calls);
        Assert.Equal(0, audit.MappingEvents);
        Assert.Equal(0, timetable.GetCalls);
        Assert.Equal(0, timetable.UpsertCalls);
        Assert.Empty(teachers.Aliases);
        Assert.Equal(original, timetable.Json);
    }

    [Fact]
    public async Task SaveAsyncRejectsReviewThatDoesNotMatchTheActiveDestination()
    {
        FakeTeacherImportStore teachers = new()
        {
            Teachers = [new Teacher { Id = 12, SchoolYear = "2025/2026", FullName = "ليلى الإدريسي" }]
        };
        string original = UnresolvedTimetable("FET-LAILA");
        FakeTimetableStore timetable = new() { Json = original };
        FakeAuditSink audit = new();
        FakeUnitOfWork unit = new();
        FetTeacherMappingService service = CreateService(teachers, timetable, audit, unit);
        FetTeacherReview review = Review(timetable);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.SaveAsync([("tafwij:FET-LAILA", 12)], review with { SchoolYear = "2024/2025" }));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.SaveAsync([("tafwij:FET-LAILA", 12)], review with { CycleCode = CycleCodes.Qualifiant }));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.SaveAsync([("tafwij:FET-LAILA", 12)], review with { ActorUserId = 99 }));

        Assert.Equal(0, unit.Calls);
        Assert.Equal(0, audit.MappingEvents);
        Assert.Equal(0, timetable.UpsertCalls);
        Assert.Empty(teachers.Aliases);
        Assert.Equal(original, timetable.Json);
    }

    [Fact]
    public async Task SaveAsyncDoesNotReplaceDocumentOrAuditWhenAliasWriteFails()
    {
        FakeTeacherImportStore teachers = new()
        {
            Teachers = [new Teacher { Id = 12, SchoolYear = "2025/2026", FullName = "ليلى الإدريسي" }],
            AliasFailure = new InvalidOperationException("alias store failed"),
        };
        string original = UnresolvedTimetable("FET-LAILA");
        FakeTimetableStore timetable = new() { Json = original };
        FakeAuditSink audit = new();
        FakeUnitOfWork unit = new();
        FetTeacherMappingService service = CreateService(teachers, timetable, audit, unit);

        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.SaveAsync([("tafwij:FET-LAILA", 12)], Review(timetable)));

        Assert.Equal("alias store failed", error.Message);
        Assert.Equal(1, unit.Calls);
        Assert.Equal(0, audit.MappingEvents);
        Assert.Equal(0, timetable.UpsertCalls);
        Assert.Empty(teachers.Aliases);
        Assert.Equal(original, timetable.Json);
        Assert.Equal("unmatched", ReadMatchStatus(timetable.Json));
    }

    [Fact]
    public async Task SaveAsyncDoesNotAuditWhenDocumentUpsertFailsInsideTheUnitOfWork()
    {
        FakeTeacherImportStore teachers = new()
        {
            Teachers = [new Teacher { Id = 12, SchoolYear = "2025/2026", FullName = "ليلى الإدريسي" }]
        };
        string original = UnresolvedTimetable("FET-LAILA");
        FakeTimetableStore timetable = new()
        {
            Json = original,
            UpsertFailure = new InvalidOperationException("timetable store failed"),
        };
        FakeAuditSink audit = new();
        FakeUnitOfWork unit = new();
        FetTeacherMappingService service = CreateService(teachers, timetable, audit, unit);

        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.SaveAsync([("tafwij:FET-LAILA", 12)], Review(timetable)));

        Assert.Equal("timetable store failed", error.Message);
        Assert.Equal(1, unit.Calls);
        Assert.Equal(0, audit.MappingEvents);
        Assert.Equal(1, timetable.UpsertCalls);
        Assert.Equal(original, timetable.Json);
        Assert.Equal("unmatched", ReadMatchStatus(timetable.Json));
        Assert.Single(teachers.Aliases);
    }

    [Fact]
    public async Task SaveAsyncKeepsAuditInsideTheUnitOfWorkWhenTheAuditSinkFails()
    {
        FakeTeacherImportStore teachers = new()
        {
            Teachers = [new Teacher { Id = 12, SchoolYear = "2025/2026", FullName = "ليلى الإدريسي" }]
        };
        FakeTimetableStore timetable = new() { Json = UnresolvedTimetable("FET-LAILA") };
        FakeAuditSink audit = new() { SaveFailure = new InvalidOperationException("audit store failed") };
        FakeUnitOfWork unit = new();
        FetTeacherMappingService service = CreateService(teachers, timetable, audit, unit);

        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.SaveAsync([("tafwij:FET-LAILA", 12)], Review(timetable)));

        Assert.Equal("audit store failed", error.Message);
        Assert.Equal(1, unit.Calls);
        Assert.Equal(0, audit.MappingEvents);
        Assert.Equal(1, timetable.UpsertCalls);
        Assert.Equal("manual", ReadMatchStatus(timetable.Json));
    }

    private static string DefectiveTimetable(string defect)
    {
        if (defect == "corrupt-json")
        {
            return "{";
        }

        if (defect == "corrupt-root")
        {
            return "[1]";
        }

        JsonObject document = JsonNode.Parse(UnresolvedTimetable("FET-LAILA"))!.AsObject();
        const string key = "tafwij:FET-LAILA";
        switch (defect)
        {
            case "missing-meta":
                document.Remove("teacherMetaByKey");
                break;
            case "empty-source":
                document["teacherMetaByKey"]![key]!["sourceName"] = "";
                document["teacherMetaByKey"]![key]!["sourceDisplayName"] = "";
                document["teachers"]![0]!["sourceName"] = "";
                document["teachers"]![0]!["sourceDisplayName"] = "";
                break;
            case "duplicate-teacher-key":
                document["teachers"]!.AsArray().Add(
                    JsonNode.Parse(document["teachers"]![0]!.ToJsonString())!);
                break;
            case "duplicate-unresolved-key":
                document["unresolvedTeacherKeys"]!.AsArray().Add(key);
                break;
            case "inconsistent-status":
                document["teachers"]![0]!["matchStatus"] = "manual";
                break;
            case "missing-timetable":
                document.Remove("timetables");
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(defect), defect, "Unknown FET document defect.");
        }

        return document.ToJsonString();
    }

    private static FetTeacherReview Review(FakeTimetableStore timetable) =>
        new("2025/2026", CycleCodes.Collegial, 4, timetable.Revision, timetable.GenerationId, null);

    [Fact]
    public async Task SaveAsyncRejectsTimetableChangedAfterTeacherReview()
    {
        FakeTeacherImportStore teachers = new()
        {
            Teachers = [new Teacher { Id = 12, SchoolYear = "2025/2026", FullName = "Teacher" }]
        };
        FakeTimetableStore timetable = new() { Json = UnresolvedTimetable("FET-LAILA") };
        FakeAuditSink audit = new();
        FetTeacherMappingService service = CreateService(teachers, timetable, audit, new FakeUnitOfWork());
        FetTeacherReview review = Assert.IsType<FetTeacherReview>((await service.GetReviewAsync()).Review);
        timetable.Revision++;

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.SaveAsync([("tafwij:FET-LAILA", 12)], review));

        Assert.Empty(teachers.Aliases);
        Assert.Equal(0, audit.MappingEvents);
        Assert.Equal("unmatched", ReadMatchStatus(timetable.Json));
    }

    private static FetTeacherMappingService CreateService(
        FakeTeacherImportStore teachers,
        FakeTimetableStore timetable,
        FakeAuditSink audit,
        FakeUnitOfWork unit,
        FakeActorProvider? actor = null)
    {
        actor ??= new FakeActorProvider();
        return new FetTeacherMappingService(
            teachers,
            timetable,
            new FakeSchoolYearProvider(),
            actor,
            unit,
            audit,
            guard: new AcademicWriteGuard(actor, PermissiveSchoolYearCalendarSnapshot.Instance, new TestClock()));
    }

    private sealed class TestClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2025, 11, 5, 0, 0, 0, TimeSpan.Zero);
    }

    private static string UnresolvedTimetable(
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

    private static string ReadMatchStatus(string json, string key = "tafwij:FET-LAILA")
    {
        using JsonDocument document = JsonDocument.Parse(json);
        return document.RootElement.GetProperty("teacherMetaByKey")
            .GetProperty(key)
            .GetProperty("matchStatus")
            .GetString()!;
    }

    private sealed class FakeTeacherImportStore : ITeacherImportStore
    {
        public IReadOnlyList<Teacher> Teachers { get; init; } = [];
        public List<TeacherAlias> Aliases { get; init; } = [];
        public Exception? AliasFailure { get; init; }
        public int ListCalls { get; private set; }

        public Task<IReadOnlyList<Teacher>> ListByYearAsync(string schoolYear, CancellationToken ct = default)
        {
            ListCalls++;
            return Task.FromResult<IReadOnlyList<Teacher>>(
                Teachers.Where(teacher => teacher.SchoolYear == schoolYear).ToArray());
        }

        public Task<int> AddAsync(Teacher teacher, CancellationToken ct = default) =>
            Task.FromResult(teacher.Id);

        public Task UpdateAsync(Teacher teacher, CancellationToken ct = default) =>
            Task.CompletedTask;

        public Task<IReadOnlyList<TeacherAlias>> ListAliasesAsync(string schoolYear, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<TeacherAlias>>(
                Aliases.Where(alias => alias.SchoolYear == schoolYear).ToArray());

        public Task UpsertAliasAsync(
            int teacherId,
            string schoolYear,
            string aliasName,
            string source,
            CancellationToken ct = default)
        {
            if (AliasFailure is not null)
            {
                throw AliasFailure;
            }

            string normalized = TeacherNameKey.NormalizeIdentityKey(aliasName);
            TeacherAlias? existing = Aliases.FirstOrDefault(alias =>
                alias.TeacherId == teacherId
                && alias.SchoolYear == schoolYear
                && alias.AliasNormalized == normalized);
            if (existing is null)
            {
                Aliases.Add(new TeacherAlias
                {
                    TeacherId = teacherId,
                    SchoolYear = schoolYear,
                    AliasName = aliasName,
                    AliasNormalized = normalized,
                    Source = source
                });
            }
            else
            {
                existing.Source = source;
            }

            return Task.CompletedTask;
        }
    }

    private sealed class FakeTimetableStore : ITimetableDataStore
    {
        public string Json { get; set; } = string.Empty;
        public int GetCalls { get; private set; }
        public int UpsertCalls { get; private set; }
        public Exception? UpsertFailure { get; init; }
        public int Revision { get; set; } = 1;
        public string GenerationId { get; set; } = Guid.NewGuid().ToString();

        public Task<TimetableDataRow?> GetAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default)
        {
            GetCalls++;
            return Task.FromResult<TimetableDataRow?>(new TimetableDataRow
            {
                SchoolYear = schoolYear,
                CycleCode = cycleCode,
                DataJson = Json,
                Revision = Revision,
                GenerationId = GenerationId,
            });
        }

        public Task<IReadOnlyList<TimetableDataRow>> ListByYearAsync(string schoolYear, CancellationToken ct = default)
        {
            IReadOnlyList<TimetableDataRow> list = [new TimetableDataRow { SchoolYear = schoolYear, CycleCode = CycleCodes.Collegial, DataJson = Json, Revision = Revision, GenerationId = GenerationId }];
            return Task.FromResult(list);
        }

        public Task UpsertAsync(
            string schoolYear,
            string cycleCode,
            string json,
            int? expectedRevision = null,
            string? expectedGenerationId = null,
            string? policyJson = null,
            CancellationToken ct = default)
        {
            UpsertCalls++;
            if (UpsertFailure is not null)
            {
                throw UpsertFailure;
            }

            Revision++;
            Json = json;
            return Task.CompletedTask;
        }

        public Task UpsertAsync(string schoolYear, string cycleCode, string json, CancellationToken ct = default) =>
            UpsertAsync(schoolYear, cycleCode, json, null, null, null, ct);

        public Task DeleteAsync(string schoolYear, string cycleCode, CancellationToken ct = default)
        {
            Json = string.Empty;
            GenerationId = Guid.NewGuid().ToString();
            return Task.CompletedTask;
        }
    }

    private sealed class FakeSchoolYearProvider : ISchoolYearProvider
    {
        public Task<string?> GetActiveAsync(CancellationToken ct = default) =>
            Task.FromResult<string?>("2025/2026");
    }

    private sealed class FakeActorProvider : IActorProvider
    {
        public FakeActorProvider(string role = Roles.Directeur)
        {
            Current = new ActorContext(
                4,
                CycleCodes.Collegial,
                new HashSet<string>(StringComparer.Ordinal) { role });
        }

        public ActorContext Current { get; }
    }

    private sealed class FakeUnitOfWork : IUnitOfWork
    {
        public int Calls { get; private set; }

        public async Task ExecuteAsync(Func<CancellationToken, Task> work, CancellationToken ct = default)
        {
            Calls++;
            await work(ct);
        }

        public async Task<T> ExecuteAsync<T>(
            Func<CancellationToken, Task<T>> work, CancellationToken ct = default)
        {
            Calls++;
            return await work(ct);
        }
    }

    private sealed class FakeAuditSink : IImportLifecycleAuditSink
    {
        public int MappingEvents { get; private set; }
        public Exception? SaveFailure { get; init; }

        public Task RecordFetTeacherMappingsSavedAsync(
            int mappingCount,
            string schoolYear,
            string cycleCode,
            long actorUserId,
            CancellationToken ct = default)
        {
            if (SaveFailure is not null)
            {
                throw SaveFailure;
            }

            MappingEvents++;
            return Task.CompletedTask;
        }

        public Task RecordFetTimetableClearedAsync(
            string schoolYear,
            string cycleCode,
            long actorUserId,
            CancellationToken ct = default) =>
            Task.CompletedTask;
    }
}
