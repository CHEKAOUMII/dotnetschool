using Microsoft.Extensions.DependencyInjection;
using Pencil2.App.Common.Session;
using Pencil2.App.ImportCenter;
using Pencil2.App.Services;
using Pencil2.App.Settings;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.Application.Auth;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.ImportCenter.Absences;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Students;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Students;
using Xunit;

namespace Pencil2.App.Tests.ImportCenter;

/// <summary>
/// Absence batch with an identity probe (F09): files are grouped by
/// (data year, cycle), only the active group is staged/committed, duplicates
/// are scoped by the probed identity, and other-cycle files surface switch
/// guidance instead of being previewed one by one. Synthetic files only.
/// </summary>
public sealed class AbsencesBatchProbeFlowTests : IDisposable
{
    private const string Password = "Adm1n-passw0rd!";
    private const string Year = "2026/2027";

    private readonly string _folder = Path.Combine(
        Path.GetTempPath(), $"pencil2-absprobe-{Guid.NewGuid():N}");

    public AbsencesBatchProbeFlowTests() => Directory.CreateDirectory(_folder);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_folder, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public async Task ProbeFlowStagesOnlyActiveGroupAndGuidesOtherCycleFiles()
    {
        using TestHost host = await CreateSignedInHostWithStudentAsync();
        await host.Services.GetRequiredService<ISchoolYearProvider>().SetActiveAsync(Year);
        ILocalizer localizer = host.Services.GetRequiredService<ILocalizer>();

        string activePath = CreateFile("export_abs_mois_10.xlsx", "active");
        string duplicatePath = CreateFile("export_abs_mois_10_old.xlsx", "duplicate");
        string otherCyclePath = CreateFile("export_abs_mois_10_q.xlsx", "qualifiant");
        File.SetLastWriteTimeUtc(activePath, new DateTime(2026, 10, 2, 10, 0, 0, DateTimeKind.Utc));
        File.SetLastWriteTimeUtc(duplicatePath, new DateTime(2026, 10, 1, 10, 0, 0, DateTimeKind.Utc));
        File.SetLastWriteTimeUtc(otherCyclePath, new DateTime(2026, 10, 1, 12, 0, 0, DateTimeKind.Utc));

        MassarAbsenceIdentity collegial = Identity(
            level: "الأولى إعدادي عام", section: "1APIC-1");
        MassarAbsenceIdentity qualifiant = Identity(
            level: "الثانية ثانوي تأهيلي", section: "2BAC-1");
        var probe = new FakeAbsenceProbe(new Dictionary<string, MassarAbsenceIdentity>
        {
            [activePath] = collegial,
            [duplicatePath] = collegial,
            [otherCyclePath] = qualifiant,
        });

        var stages = new ImportStageStore();
        var committer = new RecordingAbsencesCommitter();
        ImportPipeline pipeline = CreateAbsencesPipeline(host, committer, stages);
        using ImportCenterViewModel vm = CreateVm(host, pipeline, probe);

        await vm.ActivateAsync();
        vm.SelectedCard = vm.Cards.Single(card => card.Kind == ImportKind.Absences);
        await vm.LoadAbsencesBatchAsync([activePath, duplicatePath, otherCyclePath]);

        AbsenceBatchItem active = vm.AbsenceBatchFiles.Single(f => f.Path == activePath);
        AbsenceBatchItem duplicate = vm.AbsenceBatchFiles.Single(f => f.Path == duplicatePath);
        AbsenceBatchItem other = vm.AbsenceBatchFiles.Single(f => f.Path == otherCyclePath);

        // Only the active group was previewed/staged.
        Assert.Equal(AbsenceBatchStatus.Ready, active.Status);
        Assert.NotNull(active.StageToken);
        Assert.True(active.IsInActiveGroup);
        Assert.Equal(1, stages.GetUsage().LiveStages);

        // Identity-aware duplicate kept the newest file only.
        Assert.Equal(AbsenceBatchStatus.Skipped, duplicate.Status);
        Assert.Null(duplicate.StageToken);

        // Other-cycle file was not staged; it carries switch guidance instead.
        Assert.Equal(AbsenceBatchStatus.Blocked, other.Status);
        Assert.Null(other.StageToken);
        Assert.False(other.IsInActiveGroup);
        Assert.Equal(CycleCodes.Qualifiant, other.SwitchTarget?.TargetCycleCode);
        Assert.Equal(
            localizer.GetString(
                "Import_Switch_Target", Year, ImportPreflight.CycleLabelAr(CycleCodes.Qualifiant)),
            other.Note);
        AbsenceBatchGroupSummary otherGroup = Assert.Single(vm.OtherAbsenceBatchGroups);
        Assert.Equal(other.Note, otherGroup.TargetText);
        Assert.Equal(localizer.GetString("Import_Batch_GroupFiles", 1), otherGroup.FilesText);

        await vm.CommitAllAbsencesAsync();

        Assert.Single(committer.Calls);
        Assert.Equal(Path.GetFileName(activePath), committer.Calls[0]);
        Assert.Equal(AbsenceBatchStatus.Committed, active.Status);
        Assert.Equal(AbsenceBatchStatus.Blocked, other.Status);
        Assert.Equal(AbsenceBatchStatus.Skipped, duplicate.Status);
        Assert.Equal(0, stages.GetUsage().LiveStages);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnknownCycleGroupIsPreviewedAndRequiredAcknowledgementPreventsBatchCommit(bool requiresAcknowledgement)
    {
        using TestHost host = await CreateSignedInHostWithStudentAsync();
        await host.Services.GetRequiredService<ISchoolYearProvider>().SetActiveAsync(Year);

        string path = CreateFile("export_abs_mois_10.xlsx", "unknown-cycle");
        // Valid file with insufficient cycle evidence: still previewed explicitly.
        var probe = new FakeAbsenceProbe(new Dictionary<string, MassarAbsenceIdentity>
        {
            [path] = Identity(level: "مستوى غامض", section: "X1"),
        });

        var committer = new RecordingAbsencesCommitter();
        var stages = new ImportStageStore();
        ImportPipeline pipeline = CreateAbsencesPipeline(host, committer, stages, requiresAcknowledgement);
        using ImportCenterViewModel vm = CreateVm(host, pipeline, probe);

        await vm.ActivateAsync();
        vm.SelectedCard = vm.Cards.Single(card => card.Kind == ImportKind.Absences);
        await vm.LoadAbsencesBatchAsync([path]);

        AbsenceBatchItem item = Assert.Single(vm.AbsenceBatchFiles);
        Assert.True(item.IsInActiveGroup);
        if (requiresAcknowledgement)
        {
            Assert.Equal(AbsenceBatchStatus.Blocked, item.Status);
            Assert.Equal(
                host.Services.GetRequiredService<ILocalizer>().GetString("Import_AbsenceBatch_ConfirmIndividually"),
                item.Note);
            Assert.Null(item.StageToken);
            Assert.Equal(0, stages.GetUsage().LiveStages);
        }
        else
        {
            Assert.Equal(AbsenceBatchStatus.Ready, item.Status);
            Assert.NotNull(item.StageToken);
        }
    }

    [Fact]
    public async Task ProbeWithoutFingerprintCannotStageAFile()
    {
        using TestHost host = await CreateSignedInHostWithStudentAsync();
        await host.Services.GetRequiredService<ISchoolYearProvider>().SetActiveAsync(Year);
        string path = CreateFile("export_abs_mois_10.xlsx", "unbound");
        var probe = new FakeAbsenceProbe(new Dictionary<string, MassarAbsenceIdentity>
        {
            [path] = Identity("الأولى إعدادي", "1APIC-1"),
        }, includeFingerprint: false);
        var stages = new ImportStageStore();
        ImportPipeline pipeline = CreateAbsencesPipeline(host, new RecordingAbsencesCommitter(), stages);
        using ImportCenterViewModel vm = CreateVm(host, pipeline, probe);

        await vm.ActivateAsync();
        vm.SelectedCard = vm.Cards.Single(card => card.Kind == ImportKind.Absences);
        await vm.LoadAbsencesBatchAsync([path]);

        AbsenceBatchItem item = Assert.Single(vm.AbsenceBatchFiles);
        Assert.Equal(AbsenceBatchStatus.Blocked, item.Status);
        Assert.Equal(ImportErrorCodes.SourceChanged, item.Failure?.Code);
        Assert.False(item.IsInActiveGroup);
        Assert.Equal(0, stages.GetUsage().LiveStages);
    }

    [Fact]
    public async Task ChangedNewestFileRestoresTheOlderDuplicateForPreview()
    {
        using TestHost host = await CreateSignedInHostWithStudentAsync();
        await host.Services.GetRequiredService<ISchoolYearProvider>().SetActiveAsync(Year);
        string newest = CreateFile("absence_new.xlsx", "newest");
        string older = CreateFile("absence_old.xlsx", "older");
        File.SetLastWriteTimeUtc(newest, new DateTime(2026, 10, 2, 10, 0, 0, DateTimeKind.Utc));
        File.SetLastWriteTimeUtc(older, new DateTime(2026, 10, 1, 10, 0, 0, DateTimeKind.Utc));

        MassarAbsenceIdentity identity = Identity("الأولى إعدادي", "1APIC-1");
        var identities = new Dictionary<string, MassarAbsenceIdentity>
        {
            [newest] = identity,
            [older] = identity,
        };
        var probe = new FakeAbsenceProbe(identities, onProbe: path =>
        {
            if (path == older)
            {
                File.WriteAllText(newest, "changed-section");
                identities[newest] = identity with { Section = "1APIC-2" };
            }
        });
        var stages = new ImportStageStore();
        ImportPipeline pipeline = CreateAbsencesPipeline(host, new RecordingAbsencesCommitter(), stages);
        using ImportCenterViewModel vm = CreateVm(host, pipeline, probe);

        await vm.ActivateAsync();
        vm.SelectedCard = vm.Cards.Single(card => card.Kind == ImportKind.Absences);
        await vm.LoadAbsencesBatchAsync([newest, older]);

        AbsenceBatchItem changed = vm.AbsenceBatchFiles.Single(item => item.Path == newest);
        Assert.Equal(ImportErrorCodes.SourceChanged, changed.Failure?.Code);
        Assert.False(changed.IsInActiveGroup);
        AbsenceBatchItem restored = vm.AbsenceBatchFiles.Single(item => item.Path == older);
        Assert.Equal(AbsenceBatchStatus.Ready, restored.Status);
        Assert.NotNull(restored.StageToken);
        Assert.Equal(1, stages.GetUsage().LiveStages);
    }

    private static MassarAbsenceIdentity Identity(string level, string section) => new(
        Layout: "L1",
        SchoolCode: "INST1",
        SchoolName: "Synthetic School",
        SchoolYear: Year,
        Level: level,
        Section: section,
        Month: "10",
        ClassGuid: "bc7abddf-5b85-4b5d-b848-15dfab6ef794",
        Nefstat: "",
        Session: "1");

    private string CreateFile(string fileName, string marker)
    {
        string path = Path.Combine(_folder, fileName);
        Directory.CreateDirectory(_folder);
        File.WriteAllText(path, $"synthetic-{marker}");
        return path;
    }

    private static ImportCenterViewModel CreateVm(
        TestHost host,
        ImportPipeline pipeline,
        IMassarAbsenceIdentityProbe absenceProbe) =>
        new(
            pipeline,
            host.Services.GetRequiredService<IStudentRepository>(),
            host.Services.GetRequiredService<IStudentYearClear>(),
            host.Services.GetRequiredService<ISchoolIdentityStore>(),
            host.Services.GetRequiredService<IActorProvider>(),
            host.Services.GetRequiredService<Pencil2.Infrastructure.Audit.IAuditReader>(),
            host.Services.GetRequiredService<IUserPrompts>(),
            host.Services.GetRequiredService<ILocalizer>(),
            host.Services.GetRequiredService<ISchoolYearProvider>(),
            new RecordingErrorSink(),
            cycleProvider: null,
            absenceIdentityProbe: absenceProbe);

    private static ImportPipeline CreateAbsencesPipeline(
        TestHost host,
        RecordingAbsencesCommitter committer,
        ImportStageStore stages,
        bool requiresAcknowledgement = false)
    {
        ILocalizer localizer = host.Services.GetRequiredService<ILocalizer>();
        return new ImportPipeline(
            [new PathAbsencesReader()],
            [new DiffAbsencesValidator(requiresAcknowledgement)],
            [committer],
            host.Services.GetRequiredService<IActorProvider>(),
            localizer.GetString,
            stages: stages);
    }

    private static async Task<TestHost> CreateSignedInHostWithStudentAsync()
    {
        TestHost host = new();
        await host.Services.GetRequiredService<IFirstRunSetup>()
            .CreateInitialAdminAsync("admin", string.Empty, Password);
        Assert.True((await host.Services.GetRequiredService<LoginService>().LoginAsync("admin", Password)).Succeeded);
        await host.Services.GetRequiredService<AppSession>().InitializeAfterLoginAsync();
        await host.Services.GetRequiredService<IStudentRepository>().InsertAsync(new Student
        {
            Code = "SYN-001",
            FullName = "Synthetic Student",
            SchoolYear = Year,
            CycleCode = CycleCodes.Collegial,
            Level = "1",
            SchoolName = "Synthetic School",
        });
        return host;
    }

    private sealed class FakeAbsenceProbe(
        IReadOnlyDictionary<string, MassarAbsenceIdentity> identities,
        bool includeFingerprint = true,
        Action<string>? onProbe = null) : IMassarAbsenceIdentityProbe
    {
        public Task<MassarAbsenceIdentityProbeResult> ReadIdentityAsync(string path, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            var result = new MassarAbsenceIdentityProbeResult(
                identities[path], includeFingerprint ? ComputeFingerprint(path) : null);
            onProbe?.Invoke(path);
            return Task.FromResult(result);
        }

        // Binds the fake probe to the real file bytes like the production probe,
        // so the preview fingerprint check behaves as in production.
        private static string? ComputeFingerprint(string path)
        {
            try
            {
                if (!File.Exists(path))
                {
                    return null;
                }

                using var stream = File.OpenRead(path);
                return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream));
            }
            catch (IOException)
            {
                return null;
            }
            catch (UnauthorizedAccessException)
            {
                return null;
            }
        }
    }

    private sealed class PathAbsencesReader : IKindImportReader
    {
        private static readonly IReadOnlyList<ImportRow> Rows =
        [
            new(11, new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
            {
                ["code"] = "SYN-001",
                ["month"] = "10",
            }),
        ];

        public ImportKind Kind => ImportKind.Absences;

        public bool CanRead(string fileName) => true;

        public Task<IReadOnlyList<ImportRow>> ReadAsync(
            string path, ImportKind kind, CancellationToken ct = default) =>
            Task.FromResult(Rows);

        public Task<ImportReadResult> ReadWithMetadataAsync(
            string path, CancellationToken ct = default) =>
            Task.FromResult(new ImportReadResult(
                Rows,
                new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
                {
                    ["section"] = "1APIC-1",
                    ["absence.month"] = Path.GetFileNameWithoutExtension(path),
                    ["absence.layout"] = "L1",
                }));
    }

    private sealed class DiffAbsencesValidator(bool requiresAcknowledgement) : IKindImportValidator
    {
        public ImportKind Kind => ImportKind.Absences;

        public Task<ImportReviewReport> ValidateAsync(
            IReadOnlyList<ImportRow> rows,
            string fileName,
            ImportContext context,
            CancellationToken ct = default) =>
            ValidateAsync(rows, fileName, context, new Dictionary<string, string?>(), ct);

        public Task<ImportReviewReport> ValidateAsync(
            IReadOnlyList<ImportRow> rows,
            string fileName,
            ImportContext context,
            IReadOnlyDictionary<string, string?> metadata,
            CancellationToken ct = default)
        {
            var diff = new AbsenceDiff(1, 0, 0, 0, 0, [])
            {
                Section = metadata.TryGetValue("section", out string? s) ? s : "1APIC-1",
                Month = metadata.TryGetValue("absence.month", out string? m) ? m : Path.GetFileNameWithoutExtension(fileName),
                Layout = metadata.TryGetValue("absence.layout", out string? l) ? l : "L1",
            };
            return Task.FromResult(new ImportReviewReport(
                ImportKind.Absences,
                fileName,
                rows.Count,
                rows.Count,
                Array.Empty<RowReject>(),
                Array.Empty<string>(),
                CanCommit: true)
            {
                AbsenceDiff = diff,
                Warnings = requiresAcknowledgement ? [new RowReject(-1, ImportErrorCodes.InstitutionCodeMismatch, "Review")] : [],
            });
        }
    }

    private sealed class RecordingAbsencesCommitter : IImportCommitter
    {
        public List<string> Calls { get; } = [];
        public ImportKind Kind => ImportKind.Absences;

        public Task<ImportCommitResult> CommitAsync(
            IReadOnlyList<ImportRow> validRows,
            ImportReviewReport review,
            ImportContext context,
            CancellationToken ct = default)
        {
            Calls.Add(review.FileName);
            return Task.FromResult(new ImportCommitResult(
                ImportKind.Absences,
                review.FileName,
                validRows.Count,
                0,
                Array.Empty<RowReject>(),
                ImportSaveState.FullySaved));
        }
    }
}
