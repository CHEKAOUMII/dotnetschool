using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ClosedXML.Excel;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Pencil2.Application.Absences;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Data;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Staff;
using Pencil2.Application.Students;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Calendar;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Identity;
using Pencil2.Domain.Importing;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Repositories;
using Pencil2.Server.Endpoints;
using Pencil2.Server.ImportCenter;
using Pencil2.Server.Persistence;
using Pencil2.Server.Reliability;
using Pencil2.Server.Security;
using Pencil2.Server.Settings;
using Xunit;

namespace Pencil2.Server.Tests;

[Collection("MassarRosterPreviewWorkspace")]
public sealed class ImportCenterEndpointsTests : IAsyncLifetime
{
    private const string SchoolCode = "12345X";
    private const string InstitutionName = "Test School";
    private const string Password = "TestPassword#2026";
    private const string SectionCode = "1AC-1";
    private const string GradesStudentCode = "A123456789";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private string _dbPath = string.Empty;
    private string _stagedUploadsDir = string.Empty;
    private bool _failNextOutcomeWrite;
    private WebApplication? _app;
    private string _currentYear = SchoolYearCalendar.FromDateTime(DateTimeOffset.UtcNow);
    private string _historicalYear = SchoolYearCalendar.GetPreviousYear(
        SchoolYearCalendar.GetPreviousYear(
            SchoolYearCalendar.FromDateTime(DateTimeOffset.UtcNow)));

    public async Task InitializeAsync()
    {
        _dbPath = Path.Combine(Path.GetTempPath(), $"pencil2-ic-server-tests-{Guid.NewGuid():N}.db");
        _stagedUploadsDir = Path.Combine(Path.GetTempPath(), $"pencil2-ic-staged-{Guid.NewGuid():N}");

        WebApplicationBuilder builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = "Testing",
        });
        builder.WebHost.UseTestServer();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Database:Provider"] = "Sqlite",
            ["Database:ConnectionString"] = _dbPath,
            ["Database:AutoCreateOperationalSchema"] = "true",
            ["Server:MinClientVersion"] = "0.1.0",
            ["StagedUploads:RootDirectory"] = _stagedUploadsDir,
        });

        builder.Services.Configure<ServerOptions>(
            builder.Configuration.GetSection(ServerOptions.SectionName));
        builder.Services.Configure<StagedUploadOptions>(
            builder.Configuration.GetSection(StagedUploadOptions.SectionName));
        builder.Services.Configure<StructuredDatabaseOptions>(
            builder.Configuration.GetSection(StructuredDatabaseOptions.SectionName));
        builder.Services.AddSingleton(sp =>
            sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<StructuredDatabaseOptions>>().Value);

        builder.Services.AddSingleton<AmbientCurrentUser>();
        builder.Services.AddSingleton<ICurrentUser>(sp => sp.GetRequiredService<AmbientCurrentUser>());
        builder.Services.AddPencil2Data(_dbPath, static () => null, encryptionEnabled: false);

        StructuredDatabaseOptions dbOptions = new()
        {
            Provider = DatabaseProvider.Sqlite,
            ConnectionString = _dbPath,
        };

        builder.Services.TryAddSingleton<ISchoolCalendar>(sp => new SchoolCalendar(
            () => sp.GetRequiredService<ISchoolYearCalendarRepository>(),
            sp.GetService<TimeProvider>()));
        builder.Services.AddSingleton<IHolidayProvider, DatabaseHolidayProvider>();
        builder.Services.AddSingleton<ServerRequestContextAccessor>();
        builder.Services.AddSingleton<ServerActorProvider>();
        builder.Services.AddSingleton<IActorProvider>(sp => sp.GetRequiredService<ServerActorProvider>());
        builder.Services.AddSingleton<ICorrectionSession>(sp => sp.GetRequiredService<ServerActorProvider>());
        builder.Services.AddTransient<IAcademicWriteGuard>(sp => new AcademicWriteGuard(
            sp.GetRequiredService<IActorProvider>(),
            sp.GetRequiredService<ISchoolCalendar>(),
            sp.GetService<TimeProvider>()));
        builder.Services.AddTransient<AcademicWriteGuard>(sp => new AcademicWriteGuard(
            sp.GetRequiredService<IActorProvider>(),
            sp.GetRequiredService<ISchoolCalendar>(),
            sp.GetService<TimeProvider>()));
        builder.Services.AddTransient<IAbsenceCorrectionStore, EfAbsenceCorrectionStore>();
        builder.Services.AddTransient<AbsenceService>();
        builder.Services.AddTransient<StudentQueryService>();
        builder.Services.AddTransient<SettingsMinService>();
        builder.Services.AddTransient<UserAdminService>();
        builder.Services.AddTransient<IUserAdminOperations>(sp => sp.GetRequiredService<UserAdminService>());
        builder.Services.AddTransient<ISchoolIdentityService, SchoolIdentityService>();
        builder.Services.AddSingleton<ISchoolIdentityImageNormalizer, NoOpImageNormalizer>();
        builder.Services.AddTransient<SchoolCalendarService>();
        builder.Services.AddSingleton<Pencil2.Application.Staff.ISchoolYearProvider, SelectedYearProvider>();

        builder.Services.AddPencil2ServerOperationalPersistence(dbOptions);
        builder.Services.AddSingleton<IOperationIdempotencyStore>(sp =>
            new FailNextCompletion(
                sp.GetRequiredService<DbOperationIdempotencyStore>(),
                () => _failNextOutcomeWrite));
        builder.Services.AddSingleton<IImportLeaseManager, DbImportLeaseManager>();
        builder.Services.AddSingleton<IServerStagedUploadStore, FileSystemStagedUploadStore>();
        builder.Services.AddMassarRosterStagedPreview();
        builder.Services.AddImportCenterServerServices();
        builder.Services.AddSingleton<IServerCorrectionTokenService, ServerCorrectionTokenService>();
        builder.Services.AddTransient<IdempotencyEndpointFilter>();
        builder.Services.AddExceptionHandler<ApiExceptionHandler>();
        builder.Services.AddProblemDetails();

        _app = builder.Build();
        _app.UseExceptionHandler();
        _app.UseMiddleware<ServerContextMiddleware>();
        _app.MapAuthEndpoints();
        _app.MapImportStagingEndpoints();
        _app.MapMassarRosterPreviewEndpoints();
        _app.MapImportCenterEndpoints();
        _app.MapCalendarAndSettingsEndpoints();

        await SeedDatabaseAsync(_app.Services);
        await _app.StartAsync();
    }

    public async Task DisposeAsync()
    {
        if (_app is not null)
        {
            await _app.DisposeAsync();
        }

        SqliteConnection.ClearAllPools();
        DeleteFileIfExists(_dbPath);
        DeleteFileIfExists(_dbPath + "-wal");
        DeleteFileIfExists(_dbPath + "-shm");
        if (Directory.Exists(_stagedUploadsDir))
        {
            Directory.Delete(_stagedUploadsDir, recursive: true);
        }
    }

    [Fact]
    public async Task EndpointsEnforceAuthCapabilityAndSchoolYearHeaderScope()
    {
        using HttpClient http = _app!.GetTestClient();
        LoginResponse principal = await LoginAsync(http, "principal");
        LoginResponse viewer = await LoginAsync(http, "viewer");

        using (HttpRequestMessage anon = new(HttpMethod.Get, $"/api/v1/imports/state?schoolYear={Uri.EscapeDataString(_currentYear)}"))
        {
            using HttpResponseMessage response = await http.SendAsync(anon);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }

        using (HttpRequestMessage forbidden = new(HttpMethod.Get, $"/api/v1/imports/state?schoolYear={Uri.EscapeDataString(_currentYear)}"))
        {
            ApplyHeaders(forbidden, viewer.SessionToken, CycleCodes.Collegial, _currentYear);
            using HttpResponseMessage response = await http.SendAsync(forbidden);
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }

        using (HttpRequestMessage mismatched = new(HttpMethod.Get, $"/api/v1/imports/state?schoolYear={Uri.EscapeDataString(_historicalYear)}"))
        {
            ApplyHeaders(mismatched, principal.SessionToken, CycleCodes.Collegial, _currentYear);
            using HttpResponseMessage response = await http.SendAsync(mismatched);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }
    }

    [Fact]
    public async Task StatePreviewCommitIdempotencyAndDepartedStatusWorkEndToEnd()
    {
        using HttpClient http = _app!.GetTestClient();
        LoginResponse principal = await LoginAsync(http, "principal");
        ImportCenterPilotClient client = new(http);
        PilotImportCallScope scope = new(principal.SessionToken, CycleCodes.Collegial, _currentYear, "0.1.0")
        {
            InstitutionCode = SchoolCode,
            InstitutionName = InstitutionName,
        };

        ImportCenterStateResponse initial = await client.GetStateAsync(_currentYear, scope);
        Assert.Equal(_currentYear, initial.SchoolYear);
        Assert.Equal(CycleCodes.Collegial, initial.CycleCode);
        Assert.Equal(2, initial.StudentsCount);
        Assert.Contains(ImportKind.MassarStudents, initial.AvailableKinds);
        Assert.Contains(ImportKind.Grades, initial.AvailableKinds);

        // Stage + preview via Massar roster preview client, then commit via /api/v1/imports/massar-roster/commit.
        PilotMassarRosterPreviewClient previewClient = new(http);
        using MemoryStream rosterStream = new(CreateRosterWorkbook(_currentYear, includeDepartedMissingStudent: true));
        MassarRosterStagedPreviewResponse preview = await previewClient.PreviewAsync(
            rosterStream,
            "massar-roster.xlsx",
            new PilotMassarRosterPreviewScope(principal.SessionToken, CycleCodes.Collegial, _currentYear, "0.1.0")
            {
                InstitutionCode = SchoolCode,
                InstitutionName = InstitutionName,
            });

        Assert.Equal(MassarRosterStagedPreviewResponse.PreviewOutcome, preview.Outcome);
        Assert.False(string.IsNullOrWhiteSpace(preview.StageToken));

        string operationId = Guid.NewGuid().ToString("N");
        MassarRosterStagedCommitRequest commitRequest = new(
            preview.StageToken,
            preview.UploadId,
            ChangesConfirmed: true);

        ImportCenterCommitOutcome firstCommit = await client.TryCommitMassarRosterAsync(commitRequest, operationId, scope);
        Assert.Null(firstCommit.Failure);
        Assert.NotNull(firstCommit.Commit);
        Assert.True(firstCommit.Commit!.Result.CommittedRows >= 1);

        // Same X-Operation-Id replays the idempotent response without failure.
        ImportCenterCommitOutcome replayCommit = await client.TryCommitMassarRosterAsync(commitRequest, operationId, scope);
        Assert.Null(replayCommit.Failure);
        Assert.NotNull(replayCommit.Commit);
        Assert.Equal(firstCommit.Commit.Result.CommittedRows, replayCommit.Commit!.Result.CommittedRows);

        // New X-Operation-Id with already-consumed stage token refuses cleanly.
        ImportCenterCommitOutcome consumedCommit = await client.TryCommitMassarRosterAsync(
            commitRequest,
            Guid.NewGuid().ToString("N"),
            scope);
        Assert.NotNull(consumedCommit.Failure);

        // Departed student (DEP-001 was in 1AC-1 before import, missing from roster) should be reported.
        ImportDepartedStudentDto departed = Assert.Single(firstCommit.Commit.DepartedStudents, s => s.Code == "DEP-001");
        ImportDepartedStatusResponse departedResult = await client.UpdateDepartedStatusAsync(
            new ImportDepartedStatusRequest(
                _currentYear,
                [new ImportDepartedStatusItemDto(departed.Id, StudentStatusCodes.Dropout)]),
            Guid.NewGuid().ToString("N"),
            scope);
        Assert.Equal(1, departedResult.UpdatedCount);

        ImportCenterStateResponse after = await client.GetStateAsync(_currentYear, scope);
        Assert.True(after.StudentsCount >= 2);
        Assert.NotEmpty(after.Attempts);
        Assert.NotEmpty(after.AuditLogs);
    }

    [Fact]
    public async Task GradesPreviewCommitUndoAndHistoricalYearTransitionWorkOverServerHttp()
    {
        using HttpClient http = _app!.GetTestClient();
        LoginResponse principal = await LoginAsync(http, "principal");
        ImportCenterPilotClient client = new(http);
        PilotImportCallScope currentScope = new(principal.SessionToken, CycleCodes.Collegial, _currentYear, "0.1.0")
        {
            InstitutionCode = SchoolCode,
            InstitutionName = InstitutionName,
        };

        // Preview + commit NotesCC grades for current year.
        byte[] gradesBytes = CreateNotesCcWorkbook(_currentYear, mark1: 12, mark2: 14, mark3: 16);
        using MemoryStream gradesStream = new(gradesBytes);
        ImportCenterPreviewOutcome previewOutcome = await client.TryPreviewAsync(
            gradesStream,
            "NotesCC.xlsx",
            ImportKind.Grades,
            currentScope);

        Assert.Null(previewOutcome.Failure);
        Assert.NotNull(previewOutcome.Preview);
        Assert.NotNull(previewOutcome.Preview!.Review.Diff);
        Assert.True(previewOutcome.Preview.Review.Diff!.New > 0);

        ImportCenterCommitOutcome commitOutcome = await client.TryCommitAsync(
            new ImportCenterCommitRequest(
                previewOutcome.Preview.StageToken,
                ImportKind.Grades,
                previewOutcome.Preview.UploadId,
                ChangesConfirmed: false),
            Guid.NewGuid().ToString("N"),
            currentScope);

        Assert.Null(commitOutcome.Failure);
        Assert.NotNull(commitOutcome.Commit);
        int batchId = Assert.IsType<int>(commitOutcome.Commit!.Result.BatchId);

        ImportCenterStateResponse afterGrades = await client.GetStateAsync(_currentYear, currentScope);
        Assert.True(afterGrades.GradesCount >= 3);
        Assert.Contains(batchId, afterGrades.UndoableGradeBatchIds);

        // Undo the grade import batch via server endpoint.
        GradeUndoResult undo = await client.UndoGradeImportAsync(batchId, Guid.NewGuid().ToString("N"), currentScope);
        Assert.True(undo.Undone);
        Assert.Equal(batchId, undo.BatchId);

        ImportCenterStateResponse afterUndo = await client.GetStateAsync(_currentYear, currentScope);
        Assert.Equal(0, afterUndo.GradesCount);

        // Historical closed year refuses commit until reopened via /api/v1/calendar/years/{year}/transition.
        PilotImportCallScope historicalScope = new(principal.SessionToken, CycleCodes.Collegial, _historicalYear, "0.1.0")
        {
            InstitutionCode = SchoolCode,
            InstitutionName = InstitutionName,
        };

        ImportCenterStateResponse closedState = await client.GetStateAsync(_historicalYear, historicalScope);
        Assert.Equal("closed", closedState.SchoolYearState);

        CalendarYearTransitionResponse reopened = await client.TransitionSchoolYearAsync(
            _historicalYear,
            new CalendarYearTransitionRequest("reopened", "مراجعة إدارية"),
            Guid.NewGuid().ToString("N"),
            historicalScope);
        Assert.Equal("reopened", reopened.CurrentState);

        ImportCenterStateResponse reopenedState = await client.GetStateAsync(_historicalYear, historicalScope);
        Assert.Equal("reopened", reopenedState.SchoolYearState);

        using MemoryStream histRoster = new(CreateRosterWorkbook(_historicalYear, includeDepartedMissingStudent: false));
        ImportCenterPreviewOutcome histPreview = await client.TryPreviewAsync(
            histRoster,
            "hist-roster.xlsx",
            ImportKind.MassarStudents,
            historicalScope);
        Assert.Null(histPreview.Failure);
        Assert.NotNull(histPreview.Preview);

        ImportCenterCommitOutcome histCommit = await client.TryCommitAsync(
            new ImportCenterCommitRequest(
                histPreview.Preview!.StageToken,
                ImportKind.MassarStudents,
                histPreview.Preview.UploadId,
                ChangesConfirmed: false),
            Guid.NewGuid().ToString("N"),
            historicalScope);
        Assert.Null(histCommit.Failure);
        Assert.NotNull(histCommit.Commit);
        Assert.True(histCommit.Commit!.Result.CommittedRows >= 1);
    }

    [Fact]
    public async Task GradesCommitRollsBackWhenRecordingTheOutcomeFailsAndCanRetryWithTheSameOperation()
    {
        using HttpClient http = _app!.GetTestClient();
        LoginResponse principal = await LoginAsync(http, "principal");
        ImportCenterPilotClient client = new(http);
        PilotImportCallScope scope = new(principal.SessionToken, CycleCodes.Collegial, _currentYear, "0.1.0")
        {
            InstitutionCode = SchoolCode,
            InstitutionName = InstitutionName,
        };

        byte[] gradesBytes = CreateNotesCcWorkbook(_currentYear, mark1: 12, mark2: 14, mark3: 16);
        using MemoryStream gradesStream = new(gradesBytes);
        ImportCenterPreviewOutcome previewOutcome = await client.TryPreviewAsync(
            gradesStream,
            "NotesCC.xlsx",
            ImportKind.Grades,
            scope);

        Assert.Null(previewOutcome.Failure);
        Assert.NotNull(previewOutcome.Preview);

        ImportCenterCommitRequest commitRequest = new(
            previewOutcome.Preview.StageToken,
            ImportKind.Grades,
            previewOutcome.Preview.UploadId,
            ChangesConfirmed: false);
        const string operationId = "op-grades-commit-durable-replay";

        _failNextOutcomeWrite = true;
        Pencil2ApiException failed = await Assert.ThrowsAsync<Pencil2ApiException>(() =>
            client.TryCommitAsync(commitRequest, operationId, scope));
        Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);

        // The failed outcome write must roll the data transaction back with it: no
        // grades committed, the attempt ends Failed (not Succeeded), and neither the
        // stage nor the staged upload was consumed, so the same operation can retry.
        ImportCenterStateResponse afterFault = await client.GetStateAsync(_currentYear, scope);
        Assert.Equal(0, afterFault.GradesCount);
        Assert.Contains(
            afterFault.Attempts,
            attempt => attempt.Kind == nameof(ImportKind.Grades)
                && attempt.Status == ImportBatchStatus.Failed);
        Assert.DoesNotContain(
            afterFault.Attempts,
            attempt => attempt.Kind == nameof(ImportKind.Grades)
                && attempt.Status == ImportBatchStatus.Succeeded);

        ImportCenterCommitOutcome commitOutcome = await client.TryCommitAsync(
            commitRequest,
            operationId,
            scope);

        Assert.Null(commitOutcome.Failure);
        Assert.NotNull(commitOutcome.Commit);
        int batchId = Assert.IsType<int>(commitOutcome.Commit!.Result.BatchId);

        ImportCenterStateResponse afterRetry = await client.GetStateAsync(_currentYear, scope);
        Assert.True(afterRetry.GradesCount >= 3);
        Assert.Equal([batchId], afterRetry.UndoableGradeBatchIds);
        Assert.Single(
            afterRetry.Attempts,
            attempt => attempt.Kind == nameof(ImportKind.Grades)
                && attempt.Status == ImportBatchStatus.Succeeded);

        // A retry with the same operation id after a lost response replays the
        // durable outcome instead of committing the staged grades a second time.
        ImportCenterCommitOutcome replayOutcome = await client.TryCommitAsync(
            commitRequest,
            operationId,
            scope);

        Assert.Null(replayOutcome.Failure);
        Assert.NotNull(replayOutcome.Commit);
        Assert.Equal(batchId, replayOutcome.Commit!.Result.BatchId);

        ImportCenterStateResponse afterReplay = await client.GetStateAsync(_currentYear, scope);
        Assert.Equal(afterRetry.GradesCount, afterReplay.GradesCount);
        Assert.Single(
            afterReplay.Attempts,
            attempt => attempt.Kind == nameof(ImportKind.Grades)
                && attempt.Status == ImportBatchStatus.Succeeded);
    }

    private sealed class FailNextCompletion(
        Pencil2.Server.Reliability.IOperationIdempotencyStore inner,
        Func<bool> armed) : Pencil2.Server.Reliability.IOperationIdempotencyStore
    {
        private int _faultConsumed;

        public Task<Pencil2.Server.Reliability.IdempotencyClaimResult> TryBeginAsync(
            string operationId, long userId, string routeKey, string requestHash, CancellationToken ct = default) =>
            inner.TryBeginAsync(operationId, userId, routeKey, requestHash, ct);

        public Task CompleteAsync(
            string operationId, long userId, string routeKey,
            Pencil2.Server.Reliability.StoredIdempotentOutcome outcome, CancellationToken ct = default) =>
            armed() && Interlocked.Exchange(ref _faultConsumed, 1) == 0
                ? Task.FromException(new InvalidOperationException("Simulated outcome persistence failure."))
                : inner.CompleteAsync(operationId, userId, routeKey, outcome, ct);

        public Task AbandonAsync(
            string operationId, long userId, string routeKey, CancellationToken ct = default) =>
            inner.AbandonAsync(operationId, userId, routeKey, ct);
    }

    private async Task SeedDatabaseAsync(IServiceProvider services)
    {
        DbContextOptions<Pencil2DbContext> unguardedOptions = new DbContextOptionsBuilder<Pencil2DbContext>()
            .UseSqlite($"Data Source={_dbPath}")
            .Options;
        IPasswordHasher hasher = services.GetRequiredService<IPasswordHasher>();
        ISchoolCalendar calendar = services.GetRequiredService<ISchoolCalendar>();

        await using Pencil2DbContext db = new(
            unguardedOptions,
            TimeProvider.System,
            Pencil2.Domain.Common.SystemCurrentUser.Instance);
        await db.Database.EnsureCreatedAsync();

        IDbContextFactory<ServerOperationalDbContext> opFactory =
            services.GetRequiredService<IDbContextFactory<ServerOperationalDbContext>>();
        await using (ServerOperationalDbContext opDb = await opFactory.CreateDbContextAsync())
        {
            await opDb.EnsureOperationalSchemaAsync();
        }

        db.Cycles.AddRange(
            new Cycle
            {
                Code = CycleCodes.Primary,
                LabelAr = "الابتدائي",
                SortOrder = 1,
                IsActive = true,
            },
            new Cycle
            {
                Code = CycleCodes.Collegial,
                LabelAr = "الثانوي الإعدادي",
                SortOrder = 2,
                IsActive = true,
            },
            new Cycle
            {
                Code = CycleCodes.Qualifiant,
                LabelAr = "الثانوي التأهيلي",
                SortOrder = 3,
                IsActive = true,
            });

        db.EducationLevels.AddRange(
            new EducationLevel
            {
                LevelCode = "1AC",
                CycleCode = CycleCodes.Collegial,
                LabelAr = "الأولى إعدادي",
                SortOrder = 1,
                IsActive = true,
            },
            new EducationLevel
            {
                LevelCode = "2BAC",
                CycleCode = CycleCodes.Qualifiant,
                LabelAr = "الثانية بكالوريا",
                SortOrder = 1,
                IsActive = true,
            });

        db.EducationSubjects.Add(new EducationSubject
        {
            SubjectCode = "ARABIC",
            LabelAr = "اللغة العربية",
            LabelFr = "Arabe",
            SortOrder = 1,
            IsActive = true,
        });

        SchoolYearCalendar currentCal = SchoolYearCalendar.CreateDefault(_currentYear);
        SchoolYearCalendar historicalCal = SchoolYearCalendar.CreateDefault(_historicalYear);
        db.SchoolYears.AddRange(
            new SchoolYearRow
            {
                SchoolYear = currentCal.SchoolYear,
                State = SchoolYearState.Active,
                StartDate = currentCal.StartDate,
                EndDate = currentCal.EndDate,
            },
            new SchoolYearRow
            {
                SchoolYear = historicalCal.SchoolYear,
                State = SchoolYearState.Closed,
                StartDate = historicalCal.StartDate,
                EndDate = historicalCal.EndDate,
                ClosedAt = DateTime.UtcNow.AddYears(-1),
            });

        db.SchoolIdentity.AddRange(
            new SchoolIdentityRow { Key = SchoolIdentityKeys.SchoolCode, Value = SchoolCode },
            new SchoolIdentityRow { Key = SchoolIdentityKeys.SchoolName, Value = InstitutionName });

        await db.SaveChangesAsync();
        await calendar.RefreshAsync();

        db.Sections.AddRange(
            new Section
            {
                SectionCode = SectionCode,
                RawName = SectionCode,
                NormalizedName = "1ac-1",
                CycleCode = CycleCodes.Collegial,
                LevelCode = "1AC",
                SchoolYear = _currentYear,
                IsActive = true,
            },
            new Section
            {
                SectionCode = SectionCode,
                RawName = SectionCode,
                NormalizedName = "1ac-1",
                CycleCode = CycleCodes.Collegial,
                LevelCode = "1AC",
                SchoolYear = _historicalYear,
                IsActive = true,
            });

        string hash = hasher.Hash(Password);
        UserAccount principal = new()
        {
            Name = "principal",
            FullName = "principal",
            Email = "principal@school.local",
            Role = Roles.Directeur,
            PasswordHash = hash,
            Disabled = false,
            MustChangePassword = false,
            CreatedAt = DateTime.UtcNow,
        };
        // The former read-only viewer now holds the Spécialiste placeholder role:
        // still denied import state, because Spécialiste has no ImportWrite.
        UserAccount viewer = new()
        {
            Name = "viewer",
            FullName = "viewer",
            Email = "viewer@school.local",
            Role = Roles.Specialiste,
            PasswordHash = hash,
            Disabled = false,
            MustChangePassword = false,
            CreatedAt = DateTime.UtcNow,
        };
        db.Users.AddRange(principal, viewer);
        await db.SaveChangesAsync();

        db.Students.AddRange(
            new Student
            {
                Code = GradesStudentCode,
                FullName = "تلميذ النقط",
                FamilyName = "النقط",
                Section = SectionCode,
                Level = "1AC",
                SchoolName = InstitutionName,
                SchoolYear = _currentYear,
                Status = StudentStatus.Active,
                RegistrationType = "new",
                CycleCode = CycleCodes.Collegial,
            },
            new Student
            {
                Code = "DEP-001",
                FullName = "تلميذ سيغادر",
                FamilyName = "مغادر",
                Section = SectionCode,
                Level = "1AC",
                SchoolName = InstitutionName,
                SchoolYear = _currentYear,
                Status = StudentStatus.Active,
                RegistrationType = "new",
                CycleCode = CycleCodes.Collegial,
            });

        await db.SaveChangesAsync();
    }

    private static async Task<LoginResponse> LoginAsync(HttpClient http, string userName)
    {
        using HttpRequestMessage request = new(HttpMethod.Post, "/api/v1/auth/login")
        {
            Content = JsonContent.Create(new LoginRequest(userName, Password)),
        };
        using HttpResponseMessage response = await http.SendAsync(request);
        response.EnsureSuccessStatusCode();
        LoginResponse? login = await response.Content.ReadFromJsonAsync<LoginResponse>(JsonOptions);
        Assert.NotNull(login);
        return login;
    }

    private static void ApplyHeaders(HttpRequestMessage request, string sessionToken, string cycleCode, string schoolYear)
    {
        request.Headers.Add(Pencil2HttpHeaders.SessionToken, sessionToken);
        request.Headers.Add(Pencil2HttpHeaders.CycleCode, cycleCode);
        request.Headers.Add(Pencil2HttpHeaders.SchoolYear, schoolYear);
        request.Headers.Add(Pencil2HttpHeaders.AppVersion, "0.1.0");
    }

    private static byte[] CreateRosterWorkbook(string schoolYear, bool includeDepartedMissingStudent)
    {
        using XLWorkbook workbook = new();
        IXLWorksheet sheet = workbook.AddWorksheet("roster");
        sheet.Cell(1, 1).Value = "السنة الدراسية";
        sheet.Cell(1, 2).Value = schoolYear;
        sheet.Cell(2, 1).Value = "المؤسسة";
        sheet.Cell(2, 2).Value = InstitutionName;

        string[] headers = ["code", "familyName", "firstName", "section", "level"];
        for (int i = 0; i < headers.Length; i++)
        {
            sheet.Cell(3, i + 1).Value = headers[i];
        }

        sheet.Cell(4, 1).Value = GradesStudentCode;
        sheet.Cell(4, 2).Value = "النقط";
        sheet.Cell(4, 3).Value = "تلميذ";
        sheet.Cell(4, 4).Value = SectionCode;
        sheet.Cell(4, 5).Value = "1AC";

        sheet.Cell(5, 1).Value = "NEW-1AC-099";
        sheet.Cell(5, 2).Value = "الجديد";
        sheet.Cell(5, 3).Value = "سعيد";
        sheet.Cell(5, 4).Value = SectionCode;
        sheet.Cell(5, 5).Value = "1AC";

        if (!includeDepartedMissingStudent)
        {
            sheet.Cell(6, 1).Value = "DEP-001";
            sheet.Cell(6, 2).Value = "مغادر";
            sheet.Cell(6, 3).Value = "تلميذ";
            sheet.Cell(6, 4).Value = SectionCode;
            sheet.Cell(6, 5).Value = "1AC";
        }

        using MemoryStream stream = new();
        workbook.SaveAs(stream);
        return stream.ToArray();
    }

    private static byte[] CreateNotesCcWorkbook(string schoolYear, double mark1, double mark2, double mark3)
    {
        using XLWorkbook workbook = new();
        IXLWorksheet sheet = workbook.AddWorksheet("NotesCC");
        for (int column = 1; column <= 11; column++)
        {
            sheet.Cell(2, column).Value = "sgs";
        }

        sheet.Cell("G2").Value = 10;
        sheet.Cell("C5").Value = SchoolCode;
        sheet.Cell("E5").Value = "00000000-0000-4000-8000-000000000001";
        sheet.Cell("G5").Value = 1;
        sheet.Cell("I5").Value = 1;
        sheet.Cell("K5").Value = "#0011#";
        sheet.Cell("M5").Value = 18;
        sheet.Cell("O5").Value = "2A31101110";
        sheet.Cell("D9").Value = "الأولى إعدادي";
        sheet.Cell("I9").Value = SectionCode;
        sheet.Cell("D11").Value = "الدورة الأولى";
        sheet.Cell("O11").Value = "اللغة العربية";
        sheet.Cell("D13").Value = schoolYear;
        sheet.Cell("G15").Value = "#1#";
        sheet.Cell("I15").Value = "#2#";
        sheet.Cell("K15").Value = "#3#";
        sheet.Cell("G16").Value = "الفرض الأول";
        sheet.Cell("I16").Value = "الفرض الثاني";
        sheet.Cell("K16").Value = "الفرض الثالث";
        sheet.Cell("C18").Value = GradesStudentCode;
        sheet.Cell("D18").Value = "تلميذ النقط";
        sheet.Cell("G18").Value = mark1;
        sheet.Cell("I18").Value = mark2;
        sheet.Cell("K18").Value = mark3;

        using MemoryStream stream = new();
        workbook.SaveAs(stream);
        return stream.ToArray();
    }

    private static void DeleteFileIfExists(string path)
    {
        if (File.Exists(path))
        {
            File.Delete(path);
        }
    }

    private sealed class NoOpImageNormalizer : ISchoolIdentityImageNormalizer
    {
        public SchoolIdentityImageResult ValidateAndNormalizeToPng(ReadOnlySpan<byte> rawBytes) =>
            new(true, string.Empty, [], 0, 0, null);
    }

    private sealed class SelectedYearProvider(ServerRequestContextAccessor accessor)
        : Pencil2.Application.Staff.ISchoolYearProvider
    {
        public Task<string?> GetActiveAsync(CancellationToken ct = default) =>
            Task.FromResult(accessor.Current?.SelectedSchoolYear);
    }
}
