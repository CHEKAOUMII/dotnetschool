// Startup sequence (plan G1): unlock DB key -> migrate -> first-run? -> login.
// Keeps all key/DB orchestration out of App.xaml.cs and out of the views.
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Pencil2.App.Navigation;
using Pencil2.App.Services;
using Pencil2.App.Settings;
using Pencil2.Application.Calendar;
using Pencil2.Application.Auth;
using Pencil2.Application.SettingsMin;
using Pencil2.Domain.Calendar;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Identity;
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
    private readonly ILocalizer? _localizer;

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
        TimeProvider? clock = null,
        ILocalizer? localizer = null)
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
        _localizer = localizer;

        // Awaited before the shell reopens the page; current year syncs, non-current years use CreateOnly.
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
        ArgumentNullException.ThrowIfNull(prompt);
        if (!EncryptionEnabled || KeyFileMissing || _keySource.IsProvisioned)
        {
            return true;
        }

        try
        {
            _keySource.ProvisionFrom(_keys.UnlockWithDpapi);
            return true;
        }
        catch (KeyUnlockException ex) when (ex.Code == "KEY_FILE_CORRUPT")
        {
            Log.Error(ex, "Database key file is corrupt");
            throw new BusinessRuleException(
                "ملف مفاتيح التشفير تالف ولا يمكن فتح قاعدة البيانات.",
                "KEY_FILE_CORRUPT",
                ex);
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
                error = DescribeUnlockFailure(ex, _localizer);
            }
        }
    }

    internal static string DescribeUnlockFailure(Exception failure, ILocalizer? localizer)
    {
        ArgumentNullException.ThrowIfNull(failure);
        (string key, string fallback) = failure switch
        {
            ArgumentException => ("Unlock.EmptySecret", "أدخل كلمة المرور أو مفتاح الاسترداد."),
            KeyUnlockException { Code: "NO_PASSWORD_SLOT" } =>
                ("Unlock.NoPasswordSlot", "لا توجد خانة كلمة مرور مفعّلة لقاعدة البيانات هذه؛ استخدم مفتاح الاسترداد."),
            KeyUnlockException { Code: "WRONG_PASSWORD" } =>
                ("Unlock.WrongPassword", "كلمة المرور غير صحيحة."),
            KeyUnlockException { Code: "MALFORMED_RECOVERY_KEY" } =>
                ("Unlock.MalformedRecoveryKey", "صيغة مفتاح الاسترداد غير صحيحة."),
            KeyUnlockException { Code: "RECOVERY_NOT_CONFIRMED" } =>
                ("Unlock.RecoveryNotConfirmed", "مفتاح الاسترداد هذا لم يتم تأكيد حفظه بعد؛ استخدم المفتاح السابق المؤكد."),
            KeyUnlockException { Code: "WRONG_RECOVERY_KEY" } =>
                ("Unlock.WrongRecoveryKey", "مفتاح الاسترداد غير صحيح."),
            KeyUnlockException { Code: "KEY_FILE_CORRUPT" } =>
                ("Unlock.KeyFileCorrupt", "ملف مفاتيح التشفير تالف ولا يمكن فتح قاعدة البيانات."),
            _ => ("Unlock.WrongPassword", "تعذر فتح قاعدة البيانات بالبيانات المدخلة."),
        };

        return localizer is not null && localizer.TryGetString(key, out string localized)
            ? localized
            : fallback;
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
            if (MigrationCatalog.IsSupersededSchemaIntegrityMigration(unknownMigration))
            {
                throw new BusinessRuleException(
                    "تحتوي قاعدة البيانات على ترحيل سابق لسلامة المخطط. استعد نسخة احتياطية أُنشئت قبل الترحيل 0025، أو اطلب إصلاحًا مخصصًا لقاعدة البيانات.",
                    "SCHEMA_SUPERSEDED_INTEGRITY_MIGRATION");
            }

            throw new BusinessRuleException(
                "إصدار قاعدة البيانات غير معروف لهذا الإصدار من البرنامج؛ شغّل إصداراً متوافقاً",
                "SCHEMA_UNKNOWN_MIGRATION");
        }

        try
        {
            await SqliteMigrationRunner.ValidateMigrationLockAsync(db, ct).ConfigureAwait(false);
            await EnsurePreMigrationBackupAsync(db, ct).ConfigureAwait(false);
            await SqliteMigrationRunner.MigrateAsync(db, ct).ConfigureAwait(false);
        }
        catch (SqliteMigrationLockException ex)
        {
            string code = ex.State == SqliteMigrationLockState.Occupied
                ? "SCHEMA_MIGRATION_LOCKED"
                : "SCHEMA_MIGRATION_LOCK_UNKNOWN";
            string fallback = ex.State == SqliteMigrationLockState.Occupied
                ? "قاعدة البيانات مقفلة لعملية ترحيل أخرى أو سابقة. أغلق نوافذ Pencil2 وتحقق من القفل قبل إعادة التشغيل."
                : "تعذر التحقق من قفل ترحيل قاعدة البيانات بأمان. تم إيقاف التحديث دون تعديل القفل.";
            Log.Error(ex, "SQLite migration did not start because the migration lock is {LockState}", ex.State);
            throw new BusinessRuleException(DescribeMigrationLockFailure(code, fallback), code, ex);
        }

        if (_calendar is not null)
        {
            await _calendar.RefreshAsync(ct).ConfigureAwait(false);
        }
    }

    private string DescribeMigrationLockFailure(string code, string fallback) =>
        _localizer is not null
        && _localizer.TryGetString($"Errors.{code}", out string localized)
            ? localized
            : fallback;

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
            Log.Error(ex, "Pre-migration backup failed");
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
        await BackfillQualifiantSectionLevelsAsync(db).ConfigureAwait(false);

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
    /// Upgrades current-year qualifiant sections whose level_code collapsed to a
    /// coarse fallback (TC / 1BAC / 2BAC) when the section code identifies a track.
    /// Idempotent and best-effort.
    /// </summary>
    private async Task BackfillQualifiantSectionLevelsAsync(Pencil2DbContext db)
    {
        try
        {
            string currentYear = SchoolYearCalendar.FromTimeProvider(_clock);
            int updated = await QualifiantSectionLevelBackfill
                .RunAsync(db, currentYear, CancellationToken.None)
                .ConfigureAwait(false);
            if (updated > 0)
            {
                Log.Information(
                    "Qualifiant section level backfill: updated {Updated} sections for {SchoolYear}",
                    updated,
                    currentYear);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Warning(ex, "Qualifiant section level backfill failed");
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
    /// The date-derived current school year creates or syncs official seed rules;
    /// historical and future years create official seed rules only when the year has
    /// no active (or closed) rule set yet (CreateOnly), leaving any existing rules untouched.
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
        RuleProvisionMode mode = string.Equals(year, SchoolYearCalendar.FromTimeProvider(_clock), StringComparison.Ordinal)
            ? RuleProvisionMode.CreateOrSync
            : RuleProvisionMode.CreateOnly;
        try
        {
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
    private readonly IDbContextFactory<Pencil2DbContext> _factory;
    private readonly IPasswordHasher _hasher;
    private readonly IBackupService _backup;
    private readonly DatabaseLifecycle _lifecycle;
    private string? _recoveryKey;
    private bool _recoveryKeyStaged;

    public FirstRunSetupService(
        StartupCoordinator startup,
        DatabaseKeyManager keys,
        DatabaseKeySource keySource,
        IDbContextFactory<Pencil2DbContext> factory,
        IPasswordHasher hasher,
        IBackupService backup,
        DatabaseLifecycle lifecycle)
    {
        _startup = startup;
        _keys = keys;
        _keySource = keySource;
        _factory = factory;
        _hasher = hasher;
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

        // Bootstrap path: the account store requires an already-active Directeur
        // actor, and there is none on first run. The initial Directeur signs in
        // with the password chosen here, so no forced change is flagged.
        string userName = name.Trim();
        await using Pencil2DbContext db = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false);
        UserAccount admin = new()
        {
            Name = userName,
            FullName = userName,
            Email = AccountIdentifier.NormalizeOptional(email)?.ToLowerInvariant(),
            Role = Roles.Directeur,
            PasswordHash = _hasher.Hash(password),
            MustChangePassword = false,
            Disabled = false,
            Revision = 0,
        };
        db.Users.Add(admin);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        long adminId = admin.Id;

        // D3: this account's login password now unwraps the DB key.
        if (_startup.EncryptionEnabled && _keys.IsInitialized && _keys.PasswordOwnerUserId == 0)
        {
            _keys.SetInitialPasswordOwner(adminId, password);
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
