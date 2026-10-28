using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using Pencil2.Application.Auth;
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

        await service.SaveAsync([("tafwij:FET-LAILA", 12)]);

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
            () => service.SaveAsync([("tafwij:FET-LAILA", 12)]));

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
            new FakeActorProvider(Roles.Teacher));

        AuthorizationException error = await Assert.ThrowsAsync<AuthorizationException>(
            () => service.GetUnresolvedAsync());

        Assert.Equal(AuthorizationErrorCodes.Forbidden, error.Code);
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
            () => service.SaveAsync([("tafwij:FET-LAILA", 12)]));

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
            () => service.SaveAsync([("tafwij:!!!", 12)]));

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

        Assert.Contains(unresolved.Candidates.Skip(1), candidate => candidate.TeacherId == 22 && candidate.Group == "subject");
        Assert.Contains(unresolved.Candidates.Skip(1), candidate => candidate.TeacherId == 23 && candidate.Group == "subject");
    }

    private static FetTeacherMappingService CreateService(
        FakeTeacherImportStore teachers,
        FakeTimetableStore timetable,
        FakeAuditSink audit,
        FakeUnitOfWork unit,
        FakeActorProvider? actor = null) =>
        new(
            teachers,
            timetable,
            new FakeSchoolYearProvider(),
            actor ?? new FakeActorProvider(),
            unit,
            audit);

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

        public Task<IReadOnlyList<Teacher>> ListByYearAsync(string schoolYear, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<Teacher>>(
                Teachers.Where(teacher => teacher.SchoolYear == schoolYear).ToArray());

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

        public Task<TimetableDataRow?> GetAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<TimetableDataRow?>(new TimetableDataRow { SchoolYear = schoolYear, DataJson = Json });

        public Task UpsertAsync(
            string schoolYear, string cycleCode, string json, CancellationToken ct = default)
        {
            Json = json;
            return Task.CompletedTask;
        }

        public Task DeleteAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.CompletedTask;
    }

    private sealed class FakeSchoolYearProvider : ISchoolYearProvider
    {
        public Task<string?> GetActiveAsync(CancellationToken ct = default) =>
            Task.FromResult<string?>("2025/2026");
    }

    private sealed class FakeActorProvider : IActorProvider
    {
        public FakeActorProvider(string role = Roles.Admin)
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

        public Task RecordFetTeacherMappingsSavedAsync(
            int mappingCount,
            string schoolYear,
            string cycleCode,
            long actorUserId,
            CancellationToken ct = default)
        {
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
