using System.Text.Json;
using System.Text.Json.Nodes;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Data;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.ImportCenter.Fet;
using Pencil2.Application.Staff;
using Pencil2.Application.Teachers;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Teachers;
using Xunit;

namespace Pencil2.Application.Tests.ImportCenter.Fet;

public sealed class FetSubjectMappingServiceTests
{
    private const string ActiveYear = "2025/2026";
    private const string ClosedYear = "2024/2025";
    private const string DefaultCycle = CycleCodes.Qualifiant;

    private sealed class ClosedCalendarSnapshot : ISchoolYearCalendarSnapshot
    {
        public bool IsClosed(string schoolYear) =>
            string.Equals(schoolYear, ClosedYear, StringComparison.OrdinalIgnoreCase);
    }

    private sealed class TestClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2025, 11, 5, 0, 0, 0, TimeSpan.Zero);
    }

    private sealed class FakeSubjectAliasStore : ISubjectAliasStore
    {
        public List<SubjectAlias> Aliases { get; } = [];

        public Task<IReadOnlyList<SubjectAlias>> ListByCycleAsync(string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<SubjectAlias>>(
                Aliases.Where(a => string.Equals(a.CycleCode, cycleCode, StringComparison.OrdinalIgnoreCase)).ToList());

        public Task UpsertAsync(string cycleCode, string rawAlias, string subjectCode, string source = "manual:fet", CancellationToken ct = default)
        {
            SubjectAlias? existing = Aliases.FirstOrDefault(a =>
                string.Equals(a.CycleCode, cycleCode, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(a.RawAlias, rawAlias, StringComparison.OrdinalIgnoreCase));

            if (existing is not null)
            {
                Aliases.Remove(existing);
            }

            Aliases.Add(new SubjectAlias
            {
                CycleCode = cycleCode,
                RawAlias = rawAlias,
                SubjectCode = subjectCode,
                Source = source
            });

            return Task.CompletedTask;
        }
    }

    private sealed class FakeTeacherImportStore : ITeacherImportStore
    {
        public IReadOnlyList<Teacher> Teachers { get; set; } = [];
        public IReadOnlyList<TeacherAlias> Aliases { get; set; } = [];
        public int ListCalls { get; private set; }

        public Task<IReadOnlyList<Teacher>> ListByYearAsync(string schoolYear, CancellationToken ct = default)
        {
            ListCalls++;
            return Task.FromResult<IReadOnlyList<Teacher>>(Teachers.Where(t => t.SchoolYear == schoolYear).ToList());
        }

        public Task<int> AddAsync(Teacher teacher, CancellationToken ct = default) => throw new NotImplementedException();
        public Task UpdateAsync(Teacher teacher, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<TeacherAlias>> ListAliasesAsync(string schoolYear, CancellationToken ct = default) =>
            Task.FromResult(Aliases);
        public Task UpsertAliasAsync(int teacherId, string schoolYear, string aliasName, string source, CancellationToken ct = default) =>
            throw new NotImplementedException();
    }

    private sealed class FakeTimetableStore : ITimetableDataStore
    {
        public string? Json { get; set; }
        public int GetCalls { get; private set; }
        public int Revision { get; set; } = 1;
        public string GenerationId { get; set; } = Guid.NewGuid().ToString();

        public Task<TimetableDataRow?> GetAsync(string schoolYear, string cycleCode, CancellationToken ct = default)
        {
            GetCalls++;
            return Task.FromResult(Json is null ? null : new TimetableDataRow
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
            var list = Json is null
                ? (IReadOnlyList<TimetableDataRow>)[]
                : [new TimetableDataRow { SchoolYear = schoolYear, CycleCode = DefaultCycle, DataJson = Json, Revision = Revision, GenerationId = GenerationId }];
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
            Revision++;
            Json = json;
            return Task.CompletedTask;
        }

        public Task UpsertAsync(string schoolYear, string cycleCode, string json, CancellationToken ct = default) =>
            UpsertAsync(schoolYear, cycleCode, json, null, null, null, ct);

        public Task DeleteAsync(string schoolYear, string cycleCode, CancellationToken ct = default)
        {
            Json = null;
            GenerationId = Guid.NewGuid().ToString();
            return Task.CompletedTask;
        }
    }

    private sealed class FakeSchoolYearProvider(string year = ActiveYear) : ISchoolYearProvider
    {
        public Task<string?> GetActiveAsync(CancellationToken ct = default) => Task.FromResult<string?>(year);
    }

    private sealed class FakeActorProvider(string role = Roles.Directeur, string cycle = DefaultCycle) : IActorProvider
    {
        public ActorContext Current { get; } = new(10, cycle, new HashSet<string>(StringComparer.Ordinal) { role });
    }

    private sealed class FakeUnitOfWork : IUnitOfWork
    {
        public int Calls { get; private set; }

        public async Task ExecuteAsync(Func<CancellationToken, Task> work, CancellationToken ct = default)
        {
            Calls++;
            await work(ct);
        }

        public async Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct = default)
        {
            Calls++;
            return await work(ct);
        }
    }

    private sealed class FakeAuditSink : IImportLifecycleAuditSink
    {
        public int SubjectMappingEvents { get; private set; }
        public int LastMappingCount { get; private set; }

        public Task RecordFetTeacherMappingsSavedAsync(int mappingCount, string schoolYear, string cycleCode, long actorUserId, CancellationToken ct = default) =>
            Task.CompletedTask;

        public Task RecordFetTimetableClearedAsync(string schoolYear, string cycleCode, long actorUserId, CancellationToken ct = default) =>
            Task.CompletedTask;

        public Task RecordFetSubjectMappingsSavedAsync(int mappingCount, string schoolYear, string cycleCode, long actorUserId, CancellationToken ct = default)
        {
            SubjectMappingEvents++;
            LastMappingCount = mappingCount;
            return Task.CompletedTask;
        }
    }

    private static FetSubjectMappingService CreateService(
        FakeSubjectAliasStore aliasStore,
        FakeTeacherImportStore teacherStore,
        FakeTimetableStore timetableStore,
        FakeAuditSink auditSink,
        FakeUnitOfWork unitOfWork,
        FakeActorProvider? actorProvider = null,
        FakeSchoolYearProvider? yearProvider = null,
        IAcademicWriteGuard? guard = null)
    {
        var actor = actorProvider ?? new FakeActorProvider();
        return new FetSubjectMappingService(
            aliasStore,
            teacherStore,
            timetableStore,
            yearProvider ?? new FakeSchoolYearProvider(),
            actor,
            unitOfWork,
            auditSink,
            guard ?? new AcademicWriteGuard(actor, () => new ClosedCalendarSnapshot(), new TestClock()));
    }

    private static string BuildSampleV3TimetableJson()
    {
        return """
        {
          "version": 3,
          "teachers": [
            {
              "key": "tafwij:ALAMI",
              "displayName": "محمد العلمي",
              "matchStatus": "cin",
              "teacherId": 1
            }
          ],
          "teacherMetaByKey": {
            "tafwij:ALAMI": {
              "displayName": "محمد العلمي"
            }
          },
          "subjectMetaBySource": {
            "علوم 4": {
              "sourceName": "علوم 4",
              "subjectCode": null,
              "matchStatus": "suggested",
              "suggestedCode": "EARTH_SCIENCES",
              "lessonCount": 4,
              "teacherKeys": ["tafwij:ALAMI"]
            },
            "الرياضيات": {
              "sourceName": "الرياضيات",
              "subjectCode": "MATH",
              "matchStatus": "catalog",
              "suggestedCode": null,
              "lessonCount": 8,
              "teacherKeys": ["tafwij:ALAMI"]
            }
          },
          "unresolvedSubjectSources": ["علوم 4"],
          "timetables": {
            "tafwij:ALAMI": {
              "الاثنين": {
                "morning": {
                  "H1": { "subject": "علوم 4", "subjectCode": null, "students": "TC1" },
                  "H2": { "subject": "الرياضيات", "subjectCode": "MATH", "students": "TC1" }
                }
              }
            }
          }
        }
        """;
    }

    private static string BuildSampleV2TimetableJson()
    {
        return """
        {
          "version": 2,
          "teachers": [
            {
              "key": "tafwij:IDRISSI",
              "displayName": "ليلى الإدريسي",
              "matchStatus": "manual",
              "teacherId": 2
            }
          ],
          "teacherMetaByKey": {
            "tafwij:IDRISSI": {
              "displayName": "ليلى الإدريسي"
            }
          },
          "timetables": {
            "tafwij:IDRISSI": {
              "الثلاثاء": {
                "morning": {
                  "H1": { "subject": "علوم 4", "students": "TC2" },
                  "H2": { "subject": "الرياضيات", "students": "TC2" }
                }
              }
            }
          }
        }
        """;
    }

    [Fact]
    public async Task GetAllAsyncLoadsReportWithCategorizedCatalogAndMetadata()
    {
        var aliasStore = new FakeSubjectAliasStore();
        var teacherStore = new FakeTeacherImportStore
        {
            Teachers =
            [
                new Teacher
                {
                    Id = 1,
                    SchoolYear = ActiveYear,
                    FullName = "محمد العلمي",
                    SpecialtySubject = "الرياضيات"
                }
            ]
        };
        var timetableStore = new FakeTimetableStore { Json = BuildSampleV3TimetableJson() };
        var auditSink = new FakeAuditSink();
        var unitOfWork = new FakeUnitOfWork();
        var service = CreateService(aliasStore, teacherStore, timetableStore, auditSink, unitOfWork);

        FetSubjectMappingReport report = await service.GetAllAsync();

        Assert.Equal(2, report.Items.Count);
        FetSubjectItem unmapped = Assert.Single(report.Items, i => i.SourceName == "علوم 4");
        Assert.Null(unmapped.SubjectCode);
        Assert.Equal("suggested", unmapped.MatchStatus);
        Assert.Equal("EARTH_SCIENCES", unmapped.SuggestedCode);
        Assert.Equal(4, unmapped.LessonCount);
        Assert.Single(unmapped.TeacherNames);
        Assert.Equal("محمد العلمي", unmapped.TeacherNames[0]);

        FetSubjectItem mapped = Assert.Single(report.Items, i => i.SourceName == "الرياضيات");
        Assert.Equal("MATH", mapped.SubjectCode);
        Assert.Equal("catalog", mapped.MatchStatus);

        Assert.Contains(report.InstitutionSubjects, o => o.Code == "MATH");
        Assert.DoesNotContain(report.OtherSubjects, o => o.Code == "MATH");
        Assert.Contains(report.OtherSubjects, o => o.Code == "EARTH_SCIENCES");
    }

    [Fact]
    public async Task SharedReadDataAvoidsRereadsAndStillChecksDestinationAndAuthorization()
    {
        var teachers = new FakeTeacherImportStore
        {
            Teachers = [new Teacher { Id = 1, SchoolYear = ActiveYear, FullName = "محمد العلمي", SpecialtySubject = "الرياضيات" }]
        };
        var timetable = new FakeTimetableStore { Json = BuildSampleV3TimetableJson() };
        var service = CreateService(new FakeSubjectAliasStore(), teachers, timetable, new FakeAuditSink(), new FakeUnitOfWork());
        FetMappingReadData snapshot = new(ActiveYear, DefaultCycle,
            new TimetableDataRow { SchoolYear = ActiveYear, CycleCode = DefaultCycle, DataJson = timetable.Json },
            teachers.Teachers);

        FetSubjectMappingReport shared = await service.GetAllAsync(snapshot);
        Assert.Equal(0, timetable.GetCalls);
        Assert.Equal(0, teachers.ListCalls);
        FetSubjectMappingReport direct = await service.GetAllAsync();
        Assert.Equal(direct.Items.Select(item => (item.SourceName, item.SubjectCode, item.LessonCount)),
            shared.Items.Select(item => (item.SourceName, item.SubjectCode, item.LessonCount)));
        Assert.Equal(direct.InstitutionSubjects, shared.InstitutionSubjects);
        Assert.Equal(1, timetable.GetCalls);
        Assert.Equal(1, teachers.ListCalls);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.GetAllAsync(snapshot with { SchoolYear = ClosedYear }));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.GetAllAsync(snapshot with { CycleCode = CycleCodes.Collegial }));
        var unauthorized = CreateService(
            new FakeSubjectAliasStore(), teachers, timetable, new FakeAuditSink(), new FakeUnitOfWork(),
            new FakeActorProvider(role: Roles.Specialiste));
        await Assert.ThrowsAsync<AuthorizationException>(() => unauthorized.GetAllAsync(snapshot));
    }

    [Fact]
    public async Task GetAllAsyncHandlesV2DocumentByResolvingOnTheFly()
    {
        var aliasStore = new FakeSubjectAliasStore();
        var teacherStore = new FakeTeacherImportStore();
        var timetableStore = new FakeTimetableStore { Json = BuildSampleV2TimetableJson() };
        var service = CreateService(aliasStore, teacherStore, timetableStore, new FakeAuditSink(), new FakeUnitOfWork());

        FetSubjectMappingReport report = await service.GetAllAsync();

        Assert.Equal(2, report.Items.Count);
        Assert.Contains(report.Items, i => i.SourceName == "علوم 4" && i.SuggestedCode == "EARTH_SCIENCES");
        Assert.Contains(report.Items, i => i.SourceName == "الرياضيات" && i.SubjectCode == "MATH");
    }

    [Fact]
    public async Task GetAllAsyncEnforcesReadCapability()
    {
        var service = CreateService(
            new FakeSubjectAliasStore(),
            new FakeTeacherImportStore(),
            new FakeTimetableStore { Json = BuildSampleV3TimetableJson() },
            new FakeAuditSink(),
            new FakeUnitOfWork(),
            new FakeActorProvider(role: Roles.Specialiste));

        await Assert.ThrowsAsync<AuthorizationException>(() => service.GetAllAsync());
    }

    [Fact]
    public async Task SaveAsyncPersistsAliasUpdatesDocumentAndAudits()
    {
        var aliasStore = new FakeSubjectAliasStore();
        var teacherStore = new FakeTeacherImportStore();
        var timetableStore = new FakeTimetableStore { Json = BuildSampleV3TimetableJson() };
        var auditSink = new FakeAuditSink();
        var unitOfWork = new FakeUnitOfWork();
        var service = CreateService(aliasStore, teacherStore, timetableStore, auditSink, unitOfWork);

        await service.SaveAsync([("علوم 4", "EARTH_SCIENCES")]);

        SubjectAlias alias = Assert.Single(aliasStore.Aliases);
        Assert.Equal(DefaultCycle, alias.CycleCode);
        Assert.Equal("علوم 4", alias.RawAlias);
        Assert.Equal("EARTH_SCIENCES", alias.SubjectCode);
        Assert.Equal("manual:fet", alias.Source);

        Assert.Equal(1, unitOfWork.Calls);
        Assert.Equal(1, auditSink.SubjectMappingEvents);
        Assert.Equal(1, auditSink.LastMappingCount);

        using JsonDocument document = JsonDocument.Parse(timetableStore.Json!);
        JsonElement root = document.RootElement;
        Assert.Equal(3, root.GetProperty("version").GetInt32());

        JsonElement meta = root.GetProperty("subjectMetaBySource").GetProperty("علوم 4");
        Assert.Equal("EARTH_SCIENCES", meta.GetProperty("subjectCode").GetString());
        Assert.Equal("manual", meta.GetProperty("matchStatus").GetString());

        Assert.Empty(root.GetProperty("unresolvedSubjectSources").EnumerateArray());

        JsonElement lessonSlot = root.GetProperty("timetables")
            .GetProperty("tafwij:ALAMI")
            .GetProperty("الاثنين")
            .GetProperty("morning")
            .GetProperty("H1");
        Assert.Equal("EARTH_SCIENCES", lessonSlot.GetProperty("subjectCode").GetString());
    }

    [Fact]
    public async Task SaveAsyncRejectsUnrecognizedSubjectCode()
    {
        var service = CreateService(
            new FakeSubjectAliasStore(),
            new FakeTeacherImportStore(),
            new FakeTimetableStore { Json = BuildSampleV3TimetableJson() },
            new FakeAuditSink(),
            new FakeUnitOfWork());

        var ex = await Assert.ThrowsAsync<ArgumentException>(
            () => service.SaveAsync([("علوم 4", "INVALID_CODE_999")]));

        Assert.Contains("INVALID_CODE_999", ex.Message);
    }

    [Fact]
    public async Task SaveAsyncPreservesVersion4AndUpdatesActivitiesSubjectCode()
    {
        string v4Json = """
        {
          "version": 4,
          "teachers": [
            {
              "key": "tafwij:ALAMI",
              "displayName": "محمد العلمي",
              "matchStatus": "cin",
              "teacherId": 1
            }
          ],
          "teacherMetaByKey": {
            "tafwij:ALAMI": {
              "displayName": "محمد العلمي"
            }
          },
          "subjectMetaBySource": {
            "اجتماعيات": {
              "sourceName": "اجتماعيات",
              "subjectCode": null,
              "matchStatus": "unmatched",
              "suggestedCode": null,
              "lessonCount": 2,
              "teacherKeys": ["tafwij:ALAMI"]
            }
          },
          "unresolvedSubjectSources": ["اجتماعيات"],
          "activities": [
            {
              "id": "a1",
              "teacherKey": "tafwij:ALAMI",
              "subject": "اجتماعيات",
              "subjectCode": null,
              "students": "TC1"
            }
          ],
          "timetables": {
            "tafwij:ALAMI": {
              "الاثنين": {
                "morning": {
                  "H1": { "subject": "اجتماعيات", "subjectCode": null, "students": "TC1" }
                }
              }
            }
          }
        }
        """;

        var aliasStore = new FakeSubjectAliasStore();
        var teacherStore = new FakeTeacherImportStore();
        var timetableStore = new FakeTimetableStore { Json = v4Json };
        var auditSink = new FakeAuditSink();
        var unitOfWork = new FakeUnitOfWork();
        var service = CreateService(aliasStore, teacherStore, timetableStore, auditSink, unitOfWork);

        await service.SaveAsync([("اجتماعيات", "HISTORY_GEOGRAPHY")]);

        SubjectAlias alias = Assert.Single(aliasStore.Aliases);
        Assert.Equal(DefaultCycle, alias.CycleCode);
        Assert.Equal("اجتماعيات", alias.RawAlias);
        Assert.Equal("HISTORY_GEOGRAPHY", alias.SubjectCode);
        Assert.Equal("manual:fet", alias.Source);

        using JsonDocument document = JsonDocument.Parse(timetableStore.Json!);
        JsonElement root = document.RootElement;
        Assert.Equal(4, root.GetProperty("version").GetInt32());

        JsonElement meta = root.GetProperty("subjectMetaBySource").GetProperty("اجتماعيات");
        Assert.Equal("HISTORY_GEOGRAPHY", meta.GetProperty("subjectCode").GetString());
        Assert.Equal("manual", meta.GetProperty("matchStatus").GetString());

        Assert.Empty(root.GetProperty("unresolvedSubjectSources").EnumerateArray());

        JsonElement activities = root.GetProperty("activities");
        JsonElement activity = activities[0];
        Assert.Equal("a1", activity.GetProperty("id").GetString());
        Assert.Equal("HISTORY_GEOGRAPHY", activity.GetProperty("subjectCode").GetString());

        JsonElement lessonSlot = root.GetProperty("timetables")
            .GetProperty("tafwij:ALAMI")
            .GetProperty("الاثنين")
            .GetProperty("morning")
            .GetProperty("H1");
        Assert.Equal("HISTORY_GEOGRAPHY", lessonSlot.GetProperty("subjectCode").GetString());
    }

    [Fact]
    public async Task SaveAsyncRejectsClosedYear()
    {
        var service = CreateService(
            new FakeSubjectAliasStore(),
            new FakeTeacherImportStore(),
            new FakeTimetableStore { Json = BuildSampleV3TimetableJson() },
            new FakeAuditSink(),
            new FakeUnitOfWork(),
            yearProvider: new FakeSchoolYearProvider(ClosedYear));

        var ex = await Assert.ThrowsAsync<BusinessRuleException>(
            () => service.SaveAsync([("علوم 4", "EARTH_SCIENCES")]));

        Assert.Equal(AcademicWriteGuardErrorCodes.YearClosed, ex.Code);
    }
}
