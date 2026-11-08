// Startup sequence (plan G1): unlock DB key -> migrate -> first-run? -> login.
// Keeps all key/DB orchestration out of App.xaml.cs and out of the views.
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Pencil2.App.Navigation;
using Pencil2.App.Services;
using Pencil2.App.Settings;
using Pencil2.Application.Calendar;
using Pencil2.Application.SettingsMin;
using Pencil2.Domain.Calendar;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Infrastructure.Backup;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Data.Absences;
using Pencil2.Infrastructure.Data.Grades;
using Pencil2.Infrastructure.Data.Lookups;
using Pencil2.Infrastructure.Data.StageRules;
using Pencil2.Infrastructure.Encryption;
using Serilog;

namespace Pencil2.App.Startup;

/// <summary>How the user proves key ownership when DPAPI unlock fails.</summary>
public enum UnlockMode
{
    Password,
    RecoveryKey,
}

public sealed record UnlockAttempt(UnlockMode Mode, string Secret);

public sealed class StartupCoordinator
{
    private readonly Pencil2Options _options;
    private readonly DatabaseKeyManager _keys;
    private readonly DatabaseKeySource _keySource;
    private readonly IDbContextFactory<Pencil2DbContext> _factory;
    private readonly ISchoolYearProvider _schoolYearProvider;
    private readonly ISchoolIdentityStore _identityStore;
    private readonly IBackupService _backup;
    private readonly DatabaseLifecycle _lifecycle;
    private readonly ISchoolCalendar? _calendar;
    private readonly TimeProvider _clock;

    public StartupCoordinator(
        Pencil2Options options,
        DatabaseKeyManager keys,
        DatabaseKeySource keySource,
        IDbContextFactory<Pencil2DbContext> factory,
        ISchoolYearProvider schoolYearProvider,
        ISchoolYearActivationHooks activationHooks,
        ISchoolIdentityStore identityStore,
        IBackupService backup,
        DatabaseLifecycle lifecycle,
        ISchoolCalendar? calendar = null,
        TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(activationHooks);
        _options = options;
        _keys = keys;
        _keySource = keySource;
        _factory = factory;
        _schoolYearProvider = schoolYearProvider;
        _identityStore = identityStore;
        _backup = backup;
        _lifecycle = lifecycle;
        _calendar = calendar;
        _clock = clock ?? TimeProvider.System;

        // Awaited inside the year switch (before ActiveYearChanged and before the
        // shell re-opens the page), so the new year's rules exist when it loads.
        activationHooks.AddActivationHandler(EnsureYearRulesAsync);
    }

    public bool EncryptionEnabled => _options.EncryptionEnabled;

    /// <summary>True when the key file does not exist yet (very first run).</summary>
    public bool KeyFileMissing => EncryptionEnabled && !_keys.IsInitialized;

    /// <summary>
    /// Provisions the DB key. DPAPI first; on failure asks <paramref name="prompt"/> for the
    /// admin password or recovery key (null = cancel). Returns false when the user gave up.
    /// </summary>
    public async Task<bool> UnlockAsync(Func<string?, Task<UnlockAttempt?>> prompt)
    {
        if (!EncryptionEnabled || KeyFileMissing || _keySource.IsProvisioned)
        {
            return true;
        }

        try
        {
            _keySource.ProvisionFrom(_keys.UnlockWithDpapi);
            return true;
        }
        catch (KeyUnlockException ex)
        {
            Log.Warning(ex, "DPAPI unlock failed; falling back to password / recovery key");
        }

        string? error = null;
        while (true)
        {
            UnlockAttempt? attempt = await prompt(error).ConfigureAwait(true);
            if (attempt is null)
            {
                return false;
            }

            try
            {
                _keySource.ProvisionFrom(() => attempt.Mode == UnlockMode.RecoveryKey
                    ? _keys.UnlockWithRecoveryKey(attempt.Secret)
                    : _keys.UnlockWithPassword(attempt.Secret));
                return true;
            }
            catch (Exception ex) when (ex is KeyUnlockException or ArgumentException)
            {
                error = ex.Message;
            }
        }
    }

    /// <summary>
    /// Applies pending EF migrations (creates the encrypted file on first run).
    /// H7: an existing database with pending migrations gets a backup taken first;
    /// if that backup fails the migration aborts, so a schema upgrade never runs
    /// without a restore point.
    /// </summary>
    public async Task MigrateAsync(CancellationToken ct = default)
    {
        // Task 4: sweep leftover restore staging before marking open
        _backup.SweepStaleRestoreStaging();
        // D-RF8: the database is usable once migrations start; the pre-migration
        // backup takes the exclusive side of the lifecycle gate.
        _lifecycle.MarkOpen();
        await using Pencil2DbContext db = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false);
        List<string> applied =
            (await db.Database.GetAppliedMigrationsAsync(ct).ConfigureAwait(false)).ToList();
        string? unknownMigration = applied
            .FirstOrDefault(id => !MigrationCatalog.CompiledMigrationIds.Contains(id));
        if (unknownMigration is not null)
        {
            throw new BusinessRuleException(
                "إصدار قاعدة البيانات غير معروف لهذا الإصدار من البرنامج؛ شغّل إصداراً متوافقاً",
                "SCHEMA_UNKNOWN_MIGRATION");
        }

        await EnsurePreMigrationBackupAsync(db, ct).ConfigureAwait(false);
        await db.Database.MigrateAsync(ct).ConfigureAwait(false);
        if (_calendar is not null)
        {
            await _calendar.RefreshAsync(ct).ConfigureAwait(false);
        }
    }

    private async Task EnsurePreMigrationBackupAsync(Pencil2DbContext db, CancellationToken ct)
    {
        List<string> pending =
            (await db.Database.GetPendingMigrationsAsync(ct).ConfigureAwait(false)).ToList();
        if (pending.Count == 0)
        {
            return;
        }

        List<string> applied =
            (await db.Database.GetAppliedMigrationsAsync(ct).ConfigureAwait(false)).ToList();
        if (applied.Count == 0)
        {
            return; // brand-new database: the first-run setup is creating it
        }

        try
        {
            await _backup.CreateBackupAsync(BackupReason.PreMigration, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new BusinessRuleException(
                "تعذر إنشاء نسخة احتياطية قبل تحديث قاعدة البيانات؛ تم إيقاف التشغيل لحماية المعطيات",
                "PRE_MIGRATION_BACKUP_FAILED",
                ex);
        }
    }

    /// <summary>
    /// Idempotent lookup upsert (cycles, levels, subjects, streams): run after
    /// migrate, before any user or student writes (user_cycle_access and
    /// students both carry cycle FKs). Once the catalogs exist, the official rule
    /// seeds are provisioned for the active school year; that step is best-effort
    /// and never blocks startup (a missing/invalid year is not an error).
    /// </summary>
    public async Task SeedLookupsAsync()
    {
        await using Pencil2DbContext db = await _factory.CreateDbContextAsync().ConfigureAwait(false);
        await LookupSeeder.SeedAsync(db).ConfigureAwait(false);
        await BackfillGradeAssessmentsAsync(db).ConfigureAwait(false);
        await BackfillAbsenceDaysAsync(db).ConfigureAwait(false);

        string? year;
        try
        {
            year = await _schoolYearProvider.GetActiveAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Reading the active school year after lookup seeding failed");
            return;
        }

        await EnsureYearRulesAsync(year, CancellationToken.None).ConfigureAwait(false);
    }

    /// <summary>
    /// Fills the new assessment columns for suffix-style legacy grade rows. Idempotent
    /// and best-effort: a failure is logged and startup carries on.
    /// </summary>
    private static async Task BackfillGradeAssessmentsAsync(Pencil2DbContext db)
    {
        try
        {
            GradeAssessmentBackfillResult result =
                await GradeAssessmentBackfill.RunAsync(db, CancellationToken.None).ConfigureAwait(false);
            if (result.Resolved > 0 || result.Unresolved > 0 || result.Collisions > 0)
            {
                Log.Information(
                    "Grade assessment backfill: resolved {Resolved}, unresolved {Unresolved}, collisions {Collisions}",
                    result.Resolved,
                    result.Unresolved,
                    result.Collisions);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Warning(ex, "Grade assessment backfill failed");
        }
    }

    /// <summary>
    /// Backfills legacy dated absences into absence_days. Idempotent
    /// and best-effort: a failure is logged and startup carries on (D-SF4).
    /// </summary>
    private static async Task BackfillAbsenceDaysAsync(Pencil2DbContext db)
    {
        try
        {
            int inserted = await AbsenceDayBackfill.RunAsync(db, CancellationToken.None).ConfigureAwait(false);
            if (inserted > 0)
            {
                Log.Information("Absence days backfill: inserted {Inserted} daily rows", inserted);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Warning(ex, "Absence days backfill failed");
        }
    }

    /// <summary>
    /// Provisions the official stage-rule rows for the currently active school
    /// year (no lookup re-seed). A blank/missing year is a silent no-op, and a
    /// failure is logged, never thrown: rules are best-effort at startup.
    /// </summary>
    public async Task EnsureYearRulesAsync(CancellationToken ct = default)
    {
        string? year;
        try
        {
            year = await _schoolYearProvider.GetActiveAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Warning(ex, "Reading the active school year for stage-rule provisioning failed");
            return;
        }

        await EnsureYearRulesAsync(year, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Only the current calendar year determined by date/clock is synced to a newer
    /// seed (CreateOrSync); any other year (e.g. browsing a historical year) is
    /// created when missing but never rewritten (CreateOnly), so past rules stay as they were.
    /// Never throws: a failed provisioning is logged and the caller carries on
    /// (missing rules then surface as MISSING_RULE).
    /// </summary>
    private async Task EnsureYearRulesAsync(string? schoolYear, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(schoolYear))
        {
            return;
        }

        string year = schoolYear.Trim();
        try
        {
            RuleProvisionMode mode = await ResolveProvisionModeAsync(year, ct).ConfigureAwait(false);
            await using Pencil2DbContext db = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false);
            RuleProvisionResult result = await RuleProvisioner.EnsureYearAsync(db, year, mode, ct).ConfigureAwait(false);
            if (result.SkipReason == RuleProvisionSkips.Unmanaged)
            {
                Log.Information(
                    "Stage rules for {SchoolYear} were not provisioned by this app (no seed_version); left untouched",
                    year);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Stage-rule provisioning failed for {SchoolYear}", year);
        }
    }

    private Task<RuleProvisionMode> ResolveProvisionModeAsync(string year, CancellationToken ct)
    {
        string currentYear = SchoolYearCalendar.FromTimeProvider(_clock);
        RuleProvisionMode mode = string.Equals(currentYear, year, StringComparison.OrdinalIgnoreCase)
            ? RuleProvisionMode.CreateOrSync
            : RuleProvisionMode.CreateOnly;
        return Task.FromResult(mode);
    }

    public async Task<bool> HasAnyUserAsync()
    {
        await using Pencil2DbContext db = await _factory.CreateDbContextAsync().ConfigureAwait(false);
        return await db.Users.AnyAsync().ConfigureAwait(false);
    }
}

/// <summary>First-run backend: key hierarchy + recovery key + initial admin (F8/F9).</summary>
public sealed class FirstRunSetupService : IFirstRunSetup
{
    private readonly StartupCoordinator _startup;
    private readonly DatabaseKeyManager _keys;
    private readonly DatabaseKeySource _keySource;
    private readonly IUserAdminStore _users;
    private readonly IBackupService _backup;
    private readonly DatabaseLifecycle _lifecycle;
    private string? _recoveryKey;
    private bool _recoveryKeyStaged;

    public FirstRunSetupService(
        StartupCoordinator startup,
        DatabaseKeyManager keys,
        DatabaseKeySource keySource,
        IUserAdminStore users,
        IBackupService backup,
        DatabaseLifecycle lifecycle)
    {
        _startup = startup;
        _keys = keys;
        _keySource = keySource;
        _users = users;
        _backup = backup;
        _lifecycle = lifecycle;
    }

    public async Task<bool> IsSetupRequiredAsync(CancellationToken ct = default)
    {
        if (_startup.KeyFileMissing)
        {
            return true;
        }

        return !await _startup.HasAnyUserAsync().ConfigureAwait(false);
    }

    public async Task CreateInitialAdminAsync(string name, string email, string password, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new BusinessRuleException("اسم المدير مطلوب");
        }

        if (string.IsNullOrWhiteSpace(password) || password.Length < 8)
        {
            throw new BusinessRuleException("كلمة المرور مطلوبة (8 أحرف على الأقل)");
        }

        if (_startup.EncryptionEnabled)
        {
            if (_startup.KeyFileMissing)
            {
                _recoveryKey = _keys.Initialize(password);
                // The first-run key is already committed by Initialize; it is
                // shown as-is and needs no staged confirmation.
                _recoveryKeyStaged = false;
            }

            if (!_keySource.IsProvisioned)
            {
                _keySource.ProvisionFrom(_keys.UnlockWithDpapi);
            }
        }

        await _startup.MigrateAsync(ct).ConfigureAwait(false);
        await _startup.SeedLookupsAsync().ConfigureAwait(false);
        if (await _startup.HasAnyUserAsync().ConfigureAwait(false))
        {
            throw new BusinessRuleException("الإعداد الأولي تم مسبقا", "SETUP_ALREADY_DONE");
        }

        long adminId = await _users.CreateAsync(
            new CreateUserRequest(
                name.Trim(),
                string.IsNullOrWhiteSpace(email) ? string.Empty : email.Trim().ToLowerInvariant(),
                WellKnownRoles.Admin,
                password,
                [CycleCodes.Collegial, CycleCodes.Qualifiant, CycleCodes.Primary]),
            ct).ConfigureAwait(false);

        // D3: this account's login password now unwraps the DB key.
        if (_startup.EncryptionEnabled && _keys.IsInitialized && _keys.PasswordOwnerUserId == 0)
        {
            _keys.SetPasswordOwner(adminId);
        }
    }

    public Task<string> GenerateRecoveryKeyAsync(CancellationToken ct = default)
    {
        if (!_startup.EncryptionEnabled)
        {
            return Task.FromResult("التشفير معطل (وضع التطوير): لا يوجد مفتاح استرداد");
        }

        if (_recoveryKey is null)
        {
            byte[] dbKey = _keySource.Key ?? throw new InvalidOperationException("قاعدة البيانات غير مفتوحة");
            try
            {
                // D-RF4: stage only. The DB key rotates and the slot is promoted
                // after the user confirms the key is saved.
                _recoveryKey = _keys.StageRecoveryKey(dbKey);
                _recoveryKeyStaged = true;
            }
            finally
            {
                CryptographicOperations.ZeroMemory(dbKey);
            }
        }

        return Task.FromResult(_recoveryKey);
    }

    public async Task ConfirmRecoveryKeySavedAsync(CancellationToken ct = default)
    {
        if (_recoveryKey is null)
        {
            return;
        }

        if (!_recoveryKeyStaged)
        {
            // The first-run key was committed by Initialize; acknowledging it
            // only drops the in-memory copy.
            _recoveryKey = null;
            return;
        }

        byte[] dbKey = _keySource.Key ?? throw new InvalidOperationException("قاعدة البيانات غير مفتوحة");
        try
        {
            // D-RF8: backup and rekey share one exclusive section, so the rekey
            // cannot race a concurrent reader. The gated backup call re-enters
            // the already-held exclusive side inline. Do not Confirm if it fails.
            await _lifecycle.RunExclusiveAsync(async gate =>
            {
                await _backup.CreateBackupAsync(BackupReason.KeyRotation, gate).ConfigureAwait(false);

                byte[] rotatedDbKey = _keys.ConfirmRecoveryKey(dbKey);
                try
                {
                    _keySource.Provision(rotatedDbKey);
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(rotatedDbKey);
                }
            }, ct).ConfigureAwait(false);

            // Only after the rotation is committed does the in-memory key go away.
            _recoveryKey = null;
            _recoveryKeyStaged = false;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(dbKey);
        }
    }
}
