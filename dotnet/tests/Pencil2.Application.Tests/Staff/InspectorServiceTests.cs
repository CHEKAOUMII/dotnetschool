// Shared staff/students reconstruction (§5.3 / rebuild plan §6.2): InspectorService tests.
// Covers repository integration, school year binding, TimeProvider scoping,
// untrimmed search parity (PQ-6), input validation, spreadsheet junk sanitization,
// role-based authorization (InspectorsWrite capability), and soft deletion.
using System.Globalization;
using Pencil2.Application.Auth;
using Pencil2.Application.Staff;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Teachers;
using Xunit;

namespace Pencil2.Application.Tests.Staff;

public sealed class InspectorServiceTests
{
    private const string DefaultYear = "2025/2026";
    private static readonly DateOnly Today = new(2026, 10, 14);

    private static readonly ActorContext PrincipalActor =
        new(1, "collegial", new HashSet<string> { Roles.Directeur });
    private static readonly ActorContext TeacherActor =
        new(2, "collegial", new HashSet<string> { Roles.Specialiste });

    private sealed class FixedClock : TimeProvider
    {
        private readonly DateTimeOffset _now;

        public FixedClock(DateTimeOffset? now = null)
        {
            _now = now ?? new DateTimeOffset(Today, TimeOnly.MinValue, TimeSpan.Zero);
        }

        public override DateTimeOffset GetUtcNow() => _now;

        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private sealed class FixedSchoolYearProvider : ISchoolYearProvider
    {
        private readonly string? _activeYear;

        public FixedSchoolYearProvider(string? activeYear = DefaultYear)
        {
            _activeYear = activeYear;
        }

        public Task<string?> GetActiveAsync(CancellationToken ct = default) =>
            Task.FromResult<string?>(_activeYear);
    }

    private sealed class StubActorProvider(ActorContext actor) : IActorProvider
    {
        public ActorContext Current { get; } = actor;
    }

    private sealed class FakeInspectorRepository : IInspectorRepository
    {
        private int _nextId = 1;

        public List<Inspector> Inspectors { get; } = new();
        public List<Inspector> Added { get; } = new();
        public List<Inspector> Updated { get; } = new();
        public List<int> DeletedIds { get; } = new();
        public (string Year, DateOnly Today)? StatsCall { get; private set; }
        public string? SpecialtiesYearCall { get; private set; }
        public InspectorStats? NextStats { get; set; }
        public IReadOnlyList<string>? NextSpecialties { get; set; }

        public void Seed(Inspector inspector)
        {
            if (inspector.Id <= 0)
            {
                inspector.Id = _nextId++;
            }
            else if (inspector.Id >= _nextId)
            {
                _nextId = inspector.Id + 1;
            }

            Inspectors.Add(inspector);
        }

        public Task<IReadOnlyList<Inspector>> ListAsync(string schoolYear, CancellationToken ct = default)
        {
            List<Inspector> list = Inspectors
                .Where(i => i.SchoolYear == schoolYear && !i.DeletedAt.HasValue)
                .OrderBy(i => i.LastName)
                .ThenBy(i => i.FirstName)
                .ThenBy(i => i.Id)
                .ToList();
            return Task.FromResult<IReadOnlyList<Inspector>>(list);
        }

        public Task<InspectorStats> GetStatsAsync(string schoolYear, DateOnly today, CancellationToken ct = default)
        {
            StatsCall = (schoolYear, today);
            if (NextStats is not null)
            {
                return Task.FromResult(NextStats);
            }

            string monthPrefix = today.ToString("yyyy-MM", CultureInfo.InvariantCulture);
            List<Inspector> live = Inspectors
                .Where(i => i.SchoolYear == schoolYear && !i.DeletedAt.HasValue)
                .ToList();
            int total = live.Count;
            int active = live.Count(i => i.Status == "نشط");
            int specialties = live
                .Where(i => !string.IsNullOrEmpty(i.Specialty))
                .Select(i => i.Specialty)
                .Distinct()
                .Count();
            int visits = live
                .Count(i => i.LastVisitDate is not null && i.LastVisitDate.StartsWith(monthPrefix, StringComparison.Ordinal));
            return Task.FromResult(new InspectorStats(total, active, specialties, visits));
        }

        public Task<Inspector?> GetAsync(int id, CancellationToken ct = default)
        {
            Inspector? found = Inspectors.FirstOrDefault(i => i.Id == id && !i.DeletedAt.HasValue);
            return Task.FromResult(found);
        }

        public Task<IReadOnlyList<string>> GetSpecialtiesAsync(string schoolYear, CancellationToken ct = default)
        {
            SpecialtiesYearCall = schoolYear;
            if (NextSpecialties is not null)
            {
                return Task.FromResult(NextSpecialties);
            }

            List<string> list = Inspectors
                .Where(i => i.SchoolYear == schoolYear && !i.DeletedAt.HasValue && !string.IsNullOrEmpty(i.Specialty))
                .Select(i => i.Specialty)
                .Distinct()
                .OrderBy(s => s)
                .ToList();
            return Task.FromResult<IReadOnlyList<string>>(list);
        }

        public Task AddAsync(Inspector inspector, CancellationToken ct = default)
        {
            if (inspector.Id <= 0)
            {
                inspector.Id = _nextId++;
            }

            Added.Add(inspector);
            Inspectors.Add(inspector);
            return Task.CompletedTask;
        }

        public Task UpdateAsync(Inspector inspector, CancellationToken ct = default)
        {
            Updated.Add(inspector);
            int index = Inspectors.FindIndex(i => i.Id == inspector.Id);
            if (index >= 0)
            {
                Inspectors[index] = inspector;
            }

            return Task.CompletedTask;
        }

        public Task DeleteAsync(int id, CancellationToken ct = default)
        {
            DeletedIds.Add(id);
            Inspector? existing = Inspectors.FirstOrDefault(i => i.Id == id);
            if (existing is not null)
            {
                existing.DeletedAt = DateTime.UtcNow;
            }

            return Task.CompletedTask;
        }
    }

    private static InspectorService CreateService(
        FakeInspectorRepository repo,
        ActorContext actor,
        string? activeYear = DefaultYear,
        TimeProvider? clock = null) =>
        new(repo, new StubActorProvider(actor), new FixedSchoolYearProvider(activeYear), clock ?? new FixedClock());

    // ── 1. GetFilterSpecialtiesAsync ──

    [Fact]
    public async Task GetFilterSpecialtiesAsyncUsesActiveYearAndReturnsRepositorySpecialties()
    {
        FakeInspectorRepository repo = new();
        repo.NextSpecialties = ["رياضيات", "فيزياء"];
        InspectorService service = CreateService(repo, PrincipalActor, activeYear: "2025/2026");

        IReadOnlyList<string> specialties = await service.GetFilterSpecialtiesAsync();

        Assert.Equal(["رياضيات", "فيزياء"], specialties);
        Assert.Equal("2025/2026", repo.SpecialtiesYearCall);
    }

    [Fact]
    public async Task GetFilterSpecialtiesAsyncFiltersByActiveSchoolYear()
    {
        FakeInspectorRepository repo = new();
        repo.Seed(new Inspector { SchoolYear = "2025/2026", LastName = "المنصور", FirstName = "أحمد", Specialty = "رياضيات" });
        repo.Seed(new Inspector { SchoolYear = "2025/2026", LastName = "العلوي", FirstName = "فاطمة", Specialty = "فيزياء" });
        repo.Seed(new Inspector { SchoolYear = "2024/2025", LastName = "البركاني", FirstName = "سعيد", Specialty = "فلسفة" });
        InspectorService service = CreateService(repo, PrincipalActor, activeYear: "2025/2026");

        IReadOnlyList<string> specialties = await service.GetFilterSpecialtiesAsync();

        Assert.Equal(["رياضيات", "فيزياء"], specialties);
        Assert.Equal("2025/2026", repo.SpecialtiesYearCall);
    }

    // ── 2. QueryAsync PQ-6 untrimmed search ──

    [Fact]
    public async Task QueryAsyncPreservesPQ6SearchStringUntrimmed()
    {
        FakeInspectorRepository repo = new();
        repo.Seed(new Inspector
        {
            SchoolYear = DefaultYear,
            LastName = "بن",
            FirstName = "سعيد",
            Specialty = "رياضيات",
            Email = "said.ben@school.ma",
        });
        InspectorService service = CreateService(repo, PrincipalActor);

        // Search string "بن" matches "بن سعيد"
        InspectorPage matchResult = await service.QueryAsync(new InspectorFilter(
            SchoolYear: DefaultYear,
            SearchText: "بن",
            Status: null,
            Specialty: null));
        Assert.Equal(1, matchResult.Total);
        Assert.Single(matchResult.Rows);

        // Untrimmed search string " بن " does not match because "بن سعيد" starts with "بن" without leading space (PQ-6)
        InspectorPage noMatchResult = await service.QueryAsync(new InspectorFilter(
            SchoolYear: DefaultYear,
            SearchText: " بن ",
            Status: null,
            Specialty: null));
        Assert.Equal(0, noMatchResult.Total);
        Assert.Empty(noMatchResult.Rows);
    }

    [Fact]
    public async Task QueryAsyncSearchMatchesFullNameSpecialtyOrEmailCaseInsensitive()
    {
        FakeInspectorRepository repo = new();
        repo.Seed(new Inspector
        {
            SchoolYear = DefaultYear,
            LastName = "العلوي",
            FirstName = "محمد",
            Specialty = "رياضيات",
            Email = "alaoui@school.ma",
        });
        repo.Seed(new Inspector
        {
            SchoolYear = DefaultYear,
            LastName = "الإدريسي",
            FirstName = "فاطمة",
            Specialty = "فيزياء",
            Email = "idrissi@school.ma",
        });
        InspectorService service = CreateService(repo, PrincipalActor);

        // Matches last name
        InspectorPage byLastName = await service.QueryAsync(new InspectorFilter(DefaultYear, "علوي", null, null));
        Assert.Single(byLastName.Rows);

        // Matches first name
        InspectorPage byFirstName = await service.QueryAsync(new InspectorFilter(DefaultYear, "فاطمة", null, null));
        Assert.Single(byFirstName.Rows);

        // Matches email uppercase
        InspectorPage byEmail = await service.QueryAsync(new InspectorFilter(DefaultYear, "ALAOUI", null, null));
        Assert.Single(byEmail.Rows);

        // Matches specialty
        InspectorPage bySpecialty = await service.QueryAsync(new InspectorFilter(DefaultYear, "فيزياء", null, null));
        Assert.Single(bySpecialty.Rows);
    }

    [Fact]
    public async Task QueryAsyncFiltersByStatusAndSpecialty()
    {
        FakeInspectorRepository repo = new();
        repo.Seed(new Inspector { SchoolYear = DefaultYear, LastName = "أ", FirstName = "1", Specialty = "رياضيات", Status = "نشط" });
        repo.Seed(new Inspector { SchoolYear = DefaultYear, LastName = "ب", FirstName = "2", Specialty = "رياضيات", Status = "غير نشط" });
        repo.Seed(new Inspector { SchoolYear = DefaultYear, LastName = "ج", FirstName = "3", Specialty = "فيزياء", Status = "نشط" });
        InspectorService service = CreateService(repo, PrincipalActor);

        InspectorPage activeOnly = await service.QueryAsync(new InspectorFilter(DefaultYear, null, "نشط", null));
        Assert.Equal(2, activeOnly.Total);

        InspectorPage mathOnly = await service.QueryAsync(new InspectorFilter(DefaultYear, null, null, "رياضيات"));
        Assert.Equal(2, mathOnly.Total);

        InspectorPage combined = await service.QueryAsync(new InspectorFilter(DefaultYear, null, "نشط", "فيزياء"));
        Assert.Equal(1, combined.Total);
        Assert.Equal("ج", combined.Rows[0].Inspector.LastName);
    }

    [Fact]
    public async Task QueryAsyncPagingAssignsGlobalRowNumbersAndClampsPages()
    {
        FakeInspectorRepository repo = new();
        for (int i = 1; i <= 25; i++)
        {
            repo.Seed(new Inspector
            {
                SchoolYear = DefaultYear,
                LastName = $"اسم{i:D2}",
                FirstName = "مفتش",
                Specialty = "رياضيات",
            });
        }

        InspectorService service = CreateService(repo, PrincipalActor);

        InspectorPage page1 = await service.QueryAsync(new InspectorFilter(DefaultYear, null, null, null, Page: 1, PageSize: 10));
        Assert.Equal(25, page1.Total);
        Assert.Equal(10, page1.Rows.Count);
        Assert.Equal(1, page1.Rows[0].RowNumber);
        Assert.Equal(10, page1.Rows[9].RowNumber);

        InspectorPage page2 = await service.QueryAsync(new InspectorFilter(DefaultYear, null, null, null, Page: 2, PageSize: 10));
        Assert.Equal(25, page2.Total);
        Assert.Equal(10, page2.Rows.Count);
        Assert.Equal(11, page2.Rows[0].RowNumber);
        Assert.Equal(20, page2.Rows[9].RowNumber);

        InspectorPage page3 = await service.QueryAsync(new InspectorFilter(DefaultYear, null, null, null, Page: 3, PageSize: 10));
        Assert.Equal(25, page3.Total);
        Assert.Equal(5, page3.Rows.Count);
        Assert.Equal(21, page3.Rows[0].RowNumber);
        Assert.Equal(25, page3.Rows[4].RowNumber);

        // Clamps out-of-range page to total pages (page 3)
        InspectorPage clamped = await service.QueryAsync(new InspectorFilter(DefaultYear, null, null, null, Page: 99, PageSize: 10));
        Assert.Equal(25, clamped.Total);
        Assert.Equal(5, clamped.Rows.Count);
        Assert.Equal(21, clamped.Rows[0].RowNumber);
    }

    // ── 3. AddAsync blank required field validation ──

    [Theory]
    [InlineData(null, "محمد", "رياضيات", "الاسم الأخير مطلوب")]
    [InlineData("", "محمد", "رياضيات", "الاسم الأخير مطلوب")]
    [InlineData("   ", "محمد", "رياضيات", "الاسم الأخير مطلوب")]
    [InlineData("العلوي", null, "رياضيات", "الاسم الأول مطلوب")]
    [InlineData("العلوي", "", "رياضيات", "الاسم الأول مطلوب")]
    [InlineData("العلوي", "   ", "رياضيات", "الاسم الأول مطلوب")]
    [InlineData("العلوي", "محمد", null, "التخصص مطلوب")]
    [InlineData("العلوي", "محمد", "", "التخصص مطلوب")]
    [InlineData("العلوي", "محمد", "   ", "التخصص مطلوب")]
    public async Task AddAsyncBlankRequiredFieldReturnsArabicErrorAndDoesNotTouchRepository(
        string? lastName,
        string? firstName,
        string? specialty,
        string expectedError)
    {
        FakeInspectorRepository repo = new();
        InspectorService service = CreateService(repo, PrincipalActor);

        Inspector inspector = new()
        {
            LastName = lastName!,
            FirstName = firstName!,
            Specialty = specialty!,
        };

        InspectorSaveResult result = await service.AddAsync(inspector);

        Assert.Equal(expectedError, result.Error);
        Assert.Null(result.Saved);
        Assert.Empty(repo.Inspectors);
        Assert.Empty(repo.Added);
    }

    [Fact]
    public async Task AddAsyncTrimsInputsDefaultsStatusAndSetsTimestamps()
    {
        FakeInspectorRepository repo = new();
        DateTimeOffset now = new(2026, 10, 14, 12, 0, 0, TimeSpan.Zero);
        FixedClock clock = new(now);
        InspectorService service = CreateService(repo, PrincipalActor, activeYear: "2025/2026", clock: clock);

        Inspector input = new()
        {
            SchoolYear = "2024/2025",
            LastName = "  المنصور  ",
            FirstName = "  سعيد  ",
            Specialty = "  فيزياء  ",
            Phone = "  0612345678  ",
            Email = "  said@school.ma  ",
            Status = "   ",
            LastVisitDate = "2026-10-10",
            Notes = "  ملاحظات  ",
        };

        InspectorSaveResult result = await service.AddAsync(input);

        Assert.Null(result.Error);
        Assert.NotNull(result.Saved);
        Assert.Equal("2025/2026", result.Saved.SchoolYear);
        Assert.Equal("المنصور", result.Saved.LastName);
        Assert.Equal("سعيد", result.Saved.FirstName);
        Assert.Equal("فيزياء", result.Saved.Specialty);
        Assert.Equal("0612345678", result.Saved.Phone);
        Assert.Equal("said@school.ma", result.Saved.Email);
        Assert.Equal("نشط", result.Saved.Status);
        Assert.Equal("2026-10-10", result.Saved.LastVisitDate);
        Assert.Equal("ملاحظات", result.Saved.Notes);
        Assert.Equal(now.UtcDateTime, result.Saved.CreatedAt);
        Assert.Equal(now.UtcDateTime, result.Saved.UpdatedAt);
    }

    [Fact]
    public async Task AddAsyncUsesFallbackSchoolYearWhenProviderReturnsNull()
    {
        FakeInspectorRepository repo = new();
        InspectorService service = CreateService(repo, PrincipalActor, activeYear: null);

        Inspector input = new()
        {
            SchoolYear = "2024/2025",
            LastName = "المنصور",
            FirstName = "سعيد",
            Specialty = "فيزياء",
        };

        InspectorSaveResult result = await service.AddAsync(input);

        Assert.Null(result.Error);
        Assert.NotNull(result.Saved);
        Assert.Equal("2024/2025", result.Saved.SchoolYear);
    }

    // ── 4. AddAsync and DeleteAsync authorization ──

    [Fact]
    public async Task AddAsyncAndDeleteAsyncAsTeacherThrowAuthorizationException()
    {
        FakeInspectorRepository repo = new();
        InspectorService teacherService = CreateService(repo, TeacherActor);

        Inspector inspector = new()
        {
            LastName = "العلوي",
            FirstName = "محمد",
            Specialty = "رياضيات",
        };

        await Assert.ThrowsAsync<AuthorizationException>(() => teacherService.AddAsync(inspector));
        await Assert.ThrowsAsync<AuthorizationException>(() => teacherService.DeleteAsync(1));

        Assert.Empty(repo.Inspectors);
        Assert.Empty(repo.Added);
        Assert.Empty(repo.DeletedIds);
    }

    [Fact]
    public async Task AddAsyncAndDeleteAsyncAsPrincipalSucceed()
    {
        FakeInspectorRepository repo = new();
        InspectorService principalService = CreateService(repo, PrincipalActor);

        Inspector inspector = new()
        {
            LastName = "العلوي",
            FirstName = "محمد",
            Specialty = "رياضيات",
        };

        InspectorSaveResult result = await principalService.AddAsync(inspector);
        Assert.Null(result.Error);
        Assert.NotNull(result.Saved);
        Assert.Single(repo.Added);

        int savedId = result.Saved.Id;
        await principalService.DeleteAsync(savedId);
        Assert.Contains(savedId, repo.DeletedIds);
    }

    // ── 5. GetStatsAsync passes active year and local today ──

    [Fact]
    public async Task GetStatsAsyncPassesActiveYearAndLocalTodayFromTimeProvider()
    {
        FakeInspectorRepository repo = new();
        repo.NextStats = new InspectorStats(Total: 10, Active: 8, Specialties: 4, VisitsThisMonth: 3);

        DateTimeOffset fixedTime = new(2026, 11, 25, 14, 30, 0, TimeSpan.Zero);
        FixedClock clock = new(fixedTime);
        InspectorService service = CreateService(repo, PrincipalActor, activeYear: "2025/2026", clock: clock);

        InspectorStats stats = await service.GetStatsAsync();

        Assert.Equal(new InspectorStats(10, 8, 4, 3), stats);
        Assert.NotNull(repo.StatsCall);
        Assert.Equal("2025/2026", repo.StatsCall.Value.Year);
        Assert.Equal(new DateOnly(2026, 11, 25), repo.StatsCall.Value.Today);
    }

    [Fact]
    public async Task GetStatsAsyncComputesStatsFromLiveInspectors()
    {
        FakeInspectorRepository repo = new();
        repo.Seed(new Inspector { SchoolYear = "2025/2026", LastName = "أ", FirstName = "ب", Specialty = "رياضيات", Status = "نشط", LastVisitDate = "2026-10-05" });
        repo.Seed(new Inspector { SchoolYear = "2025/2026", LastName = "ج", FirstName = "د", Specialty = "فيزياء", Status = "نشط", LastVisitDate = "2026-10-12" });
        repo.Seed(new Inspector { SchoolYear = "2025/2026", LastName = "هـ", FirstName = "و", Specialty = "رياضيات", Status = "غير نشط", LastVisitDate = "2026-09-20" });

        DateTimeOffset fixedTime = new(2026, 10, 15, 8, 0, 0, TimeSpan.Zero);
        FixedClock clock = new(fixedTime);
        InspectorService service = CreateService(repo, PrincipalActor, activeYear: "2025/2026", clock: clock);

        InspectorStats stats = await service.GetStatsAsync();

        Assert.Equal(3, stats.Total);
        Assert.Equal(2, stats.Active);
        Assert.Equal(2, stats.Specialties);
        Assert.Equal(2, stats.VisitsThisMonth);
    }

    // ── 6. GetSpecialtyOptionsAsync and SanitizeSpecialties ──

    [Fact]
    public void SanitizeSpecialtiesFiltersJunkTrimsDedupesAndSortsArabic()
    {
        string?[] input =
        [
            "  رياضيات  ",
            "sheet",
            "SHEET1",
            "feuil1",
            "notes",
            "NOTESCC",
            "note",
            "ورقة1",
            " ورقة ",
            "",
            "   ",
            null,
            "فيزياء",
            "رياضيات",
            "لغة عربية",
            "تربية إسلامية",
            "اجتماعيات",
        ];

        IReadOnlyList<string> result = InspectorService.SanitizeSpecialties(input);

        Assert.DoesNotContain("sheet", result, StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain("sheet1", result, StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain("feuil1", result, StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain("notes", result, StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain("notescc", result, StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain("note", result, StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain("ورقة1", result, StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain("ورقة", result, StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain("", result);

        Assert.Equal(1, result.Count(s => s == "رياضيات"));

        string[] rawExpected = ["اجتماعيات", "تربية إسلامية", "رياضيات", "فيزياء", "لغة عربية"];
        List<string> expected = rawExpected
            .OrderBy(s => s, StringComparer.Create(CultureInfo.GetCultureInfo("ar"), ignoreCase: false))
            .ToList();
        Assert.Equal(expected, result);
    }

    [Fact]
    public async Task GetSpecialtyOptionsAsyncReturnsSanitizedSubjectCatalogLabels()
    {
        FakeInspectorRepository repo = new();
        InspectorService service = CreateService(repo, PrincipalActor);

        IReadOnlyList<string> options = await service.GetSpecialtyOptionsAsync();

        Assert.NotEmpty(options);
        Assert.DoesNotContain("sheet", options, StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain("ورقة", options, StringComparer.OrdinalIgnoreCase);
        Assert.Contains("الرياضيات", options);
        Assert.Contains("اللغة العربية", options);

        List<string> sorted = options
            .OrderBy(s => s, StringComparer.Create(CultureInfo.GetCultureInfo("ar"), ignoreCase: false))
            .ToList();
        Assert.Equal(sorted, options);
    }

    // ── 7. Soft delete and DeleteAsync ──

    [Fact]
    public async Task DeleteAsyncCallsRepositoryDeleteWithCapabilityCheck()
    {
        FakeInspectorRepository repo = new();
        repo.Seed(new Inspector
        {
            Id = 15,
            SchoolYear = DefaultYear,
            LastName = "العلوي",
            FirstName = "محمد",
            Specialty = "رياضيات",
        });

        InspectorService principalService = CreateService(repo, PrincipalActor);
        await principalService.DeleteAsync(15);

        Assert.Contains(15, repo.DeletedIds);
        Inspector? deleted = repo.Inspectors.First(i => i.Id == 15);
        Assert.NotNull(deleted.DeletedAt);

        InspectorService teacherService = CreateService(repo, TeacherActor);
        await Assert.ThrowsAsync<AuthorizationException>(() => teacherService.DeleteAsync(15));
    }

    // ── UpdateAsync tests ──

    [Fact]
    public async Task UpdateAsyncAsTeacherThrowsAuthorizationException()
    {
        FakeInspectorRepository repo = new();
        repo.Seed(new Inspector { Id = 1, SchoolYear = DefaultYear, LastName = "أ", FirstName = "ب", Specialty = "ج" });
        InspectorService service = CreateService(repo, TeacherActor);

        await Assert.ThrowsAsync<AuthorizationException>(() => service.UpdateAsync(new Inspector
        {
            Id = 1,
            LastName = "ت",
            FirstName = "ث",
            Specialty = "ج",
        }));
    }

    [Fact]
    public async Task UpdateAsyncValidatesRequiredFields()
    {
        FakeInspectorRepository repo = new();
        repo.Seed(new Inspector { Id = 1, SchoolYear = DefaultYear, LastName = "أ", FirstName = "ب", Specialty = "ج" });
        InspectorService service = CreateService(repo, PrincipalActor);

        InspectorSaveResult result = await service.UpdateAsync(new Inspector
        {
            Id = 1,
            LastName = "",
            FirstName = "ب",
            Specialty = "ج",
        });

        Assert.Equal("الاسم الأخير مطلوب", result.Error);
        Assert.Null(result.Saved);
        Assert.Empty(repo.Updated);
    }

    [Fact]
    public async Task UpdateAsyncReturnsErrorWhenInspectorNotFound()
    {
        FakeInspectorRepository repo = new();
        InspectorService service = CreateService(repo, PrincipalActor);

        InspectorSaveResult result = await service.UpdateAsync(new Inspector
        {
            Id = 999,
            LastName = "المنصور",
            FirstName = "سعيد",
            Specialty = "فيزياء",
        });

        Assert.Equal("المفتش غير موجود", result.Error);
        Assert.Null(result.Saved);
        Assert.Empty(repo.Updated);
    }

    [Fact]
    public async Task UpdateAsyncUpdatesWhitelistedFieldsAndPreservesYearAndCreatedStamp()
    {
        FakeInspectorRepository repo = new();
        DateTime createdTime = new(2026, 9, 1, 10, 0, 0, DateTimeKind.Utc);
        repo.Seed(new Inspector
        {
            Id = 5,
            SchoolYear = DefaultYear,
            LastName = "القديم",
            FirstName = "الأول",
            Specialty = "رياضيات",
            Phone = "0600000000",
            Email = "old@school.ma",
            Status = "نشط",
            LastVisitDate = "2026-09-15",
            Notes = "قديمة",
            CreatedAt = createdTime,
            UpdatedAt = createdTime,
        });

        DateTimeOffset updatedTime = new(2026, 10, 20, 15, 0, 0, TimeSpan.Zero);
        FixedClock clock = new(updatedTime);
        InspectorService service = CreateService(repo, PrincipalActor, clock: clock);

        Inspector toUpdate = new()
        {
            Id = 5,
            SchoolYear = "2099/3000",
            LastName = "  الجديد  ",
            FirstName = "  الثاني  ",
            Specialty = "  فيزياء  ",
            Phone = "  0611111111  ",
            Email = "  new@school.ma  ",
            Status = "  غير نشط  ",
            LastVisitDate = "2026-10-18",
            Notes = "  جديدة  ",
        };

        InspectorSaveResult result = await service.UpdateAsync(toUpdate);

        Assert.Null(result.Error);
        Assert.NotNull(result.Saved);
        Assert.Equal("الجديد", result.Saved.LastName);
        Assert.Equal("الثاني", result.Saved.FirstName);
        Assert.Equal("فيزياء", result.Saved.Specialty);
        Assert.Equal("0611111111", result.Saved.Phone);
        Assert.Equal("new@school.ma", result.Saved.Email);
        Assert.Equal("غير نشط", result.Saved.Status);
        Assert.Equal("2026-10-18", result.Saved.LastVisitDate);
        Assert.Equal("جديدة", result.Saved.Notes);
        Assert.Equal(DefaultYear, result.Saved.SchoolYear);
        Assert.Equal(createdTime, result.Saved.CreatedAt);
        Assert.Equal(updatedTime.UtcDateTime, result.Saved.UpdatedAt);
    }
}
