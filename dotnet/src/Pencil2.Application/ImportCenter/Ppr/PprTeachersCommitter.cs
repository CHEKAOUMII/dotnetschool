using System.Globalization;
using Pencil2.Application.Auth;
using Pencil2.Application.Data;
using Pencil2.Application.Teachers;
using Pencil2.Domain.Common;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Teachers;

namespace Pencil2.Application.ImportCenter.Ppr;

/// <summary>Persists validated PPR teacher rows and their ministry affiliations.</summary>
public sealed class PprTeachersCommitter : IImportCommitter
{
    private const string ImportSource = "agent_xml";
    private const string RenameAliasSource = "agent_xml:rename";

    private readonly ITeacherImportStore _store;
    private readonly AffiliationService _affiliations;
    private readonly IAffiliationRepository _affiliationRepository;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IActorProvider _actor;

    public PprTeachersCommitter(
        ITeacherImportStore store,
        AffiliationService affiliations,
        IAffiliationRepository affiliationRepository,
        IUnitOfWork unitOfWork,
        IActorProvider actor)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(affiliations);
        ArgumentNullException.ThrowIfNull(affiliationRepository);
        ArgumentNullException.ThrowIfNull(unitOfWork);
        ArgumentNullException.ThrowIfNull(actor);
        _store = store;
        _affiliations = affiliations;
        _affiliationRepository = affiliationRepository;
        _unitOfWork = unitOfWork;
        _actor = actor;
    }

    public ImportKind Kind => ImportKind.PprTeachers;

    public Task<ImportCommitResult> CommitAsync(
        IReadOnlyList<ImportRow> validRows,
        ImportReviewReport review,
        ImportContext context,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(validRows);
        ArgumentNullException.ThrowIfNull(review);
        ArgumentNullException.ThrowIfNull(context);

        // The pipeline already requires ImportWrite; the committer also needs the
        // teacher-write capability because it edits teachers and affiliations.
        AccessPolicy.Require(_actor.Current, Capability.TeachersWrite);

        return _unitOfWork.ExecuteAsync(
            token => CommitCoreAsync(validRows, review, context, token),
            ct);
    }

    private async Task<ImportCommitResult> CommitCoreAsync(
        IReadOnlyList<ImportRow> validRows,
        ImportReviewReport review,
        ImportContext context,
        CancellationToken ct)
    {
        string year = ImportNormalizer.Text(context.SchoolYear);
        _affiliations.RequireMinistryWriteYear(year);
        PprCommitState state = await LoadCommitStateAsync(year, ct).ConfigureAwait(false);
        foreach (ImportRow row in validRows)
        {
            await CommitRowAsync(row, state, ct).ConfigureAwait(false);
        }

        return CreateCommitResult(review, validRows.Count, state);
    }

    private async Task<PprCommitState> LoadCommitStateAsync(string year, CancellationToken ct)
    {
        List<Teacher> teachers = (await _store.ListByYearAsync(year, ct).ConfigureAwait(false)).ToList();
        IReadOnlyList<TeacherAlias> aliases =
            await _store.ListAliasesAsync(year, ct).ConfigureAwait(false);
        return new PprCommitState(
            year,
            PprTeacherIndex.Create(teachers),
            BuildAliasOwners(teachers, aliases),
            BuildExistingAliases(teachers, aliases));
    }

    private async Task CommitRowAsync(ImportRow row, PprCommitState state, CancellationToken ct)
    {
        PprTeacherInput input = ParseTeacherInput(row);
        TeacherChange change = PrepareTeacherChange(input, state);
        ApplyRow(change.Teacher, input);
        bool teacherChanged = await PersistTeacherAsync(change, state, ct).ConfigureAwait(false);
        bool aliasChanged = await SeedTeacherAliasesAsync(change, state, ct).ConfigureAwait(false);
        bool affiliationChanged = await ApplyMinistryAffiliationsAsync(change, state, ct)
            .ConfigureAwait(false);
        if (teacherChanged || aliasChanged || affiliationChanged)
        {
            state.RecordChangedTeacher(change.Teacher.Id);
        }
    }

    private static PprTeacherInput ParseTeacherInput(ImportRow row)
    {
        string ppr = PprNormalizer.Normalize(ReadField(row, "ppr"));
        // French-only rows are valid (the validator and reader accept either
        // name). Keep the two source names separate here: the French fallback
        // fills a new teacher's display name in ApplyNamesAndIdentity, but it
        // must never overwrite an existing teacher's authoritative Arabic name
        // merely because the Arabic source name is absent.
        string? arabicFullName = NonEmpty(PprTeacherNameResolver.SourceFullName(row.Values));
        string? frenchFullName = NonEmpty(ReadField(row, "full_name_fr"));
        if (ppr.Length == 0 || !PprTeacherNameResolver.HasAnyName(
                arabicFullName, PprTeacherNameResolver.FallbackFullName(row.Values)))
        {
            throw new InvalidOperationException(
                "The PPR validator must exclude rows without a PPR and teacher name.");
        }

        return new PprTeacherInput(ppr, arabicFullName, frenchFullName, row.Values);
    }

    private static TeacherChange PrepareTeacherChange(PprTeacherInput input, PprCommitState state)
    {
        if (state.TeachersByPpr.TryGetValue(input.Ppr, out Teacher? existing))
        {
            if (existing is null)
            {
                throw new ImportCommitException(ImportErrorCodes.PprStoredConflict,
                    PprTeacherIndex.ConflictMessage(input.Ppr));
            }

            return new TeacherChange(input, existing, TeacherSnapshot.From(existing));
        }

        return new TeacherChange(input, new Teacher { SchoolYear = state.SchoolYear }, null);
    }

    private static void ApplyRow(Teacher teacher, PprTeacherInput row)
    {
        ApplyNamesAndIdentity(teacher, row);
        ApplyPersonalDetails(teacher, row);
        ApplyContactDetails(teacher, row);
        ApplyMinistryDetails(teacher, row);
        ApplySubjectPolicy(teacher, row);
        ApplyImportState(teacher, row);
    }

    private static void ApplyNamesAndIdentity(Teacher teacher, PprTeacherInput row)
    {
        teacher.Ppr = row.Ppr;
        teacher.FullName = PprTeacherNameResolver.ResolveFullName(
            teacher.FullName, row.ArabicFullName, PprTeacherNameResolver.FallbackFullName(row.Values));
        teacher.FullNameFr = Merge(teacher.FullNameFr, row.FrenchFullName);
        teacher.Cin = Merge(teacher.Cin, row.Get("cin"));
    }

    private static void ApplyPersonalDetails(Teacher teacher, PprTeacherInput row)
    {
        teacher.Gender = Merge(teacher.Gender, row.Get("gender"));
        teacher.Cadre = Merge(teacher.Cadre, row.Get("cadre"));
        teacher.Grade = Merge(teacher.Grade, row.Get("grade"));
        teacher.Echelon = ParseEchelon(row.Get("echelon")) ?? teacher.Echelon;
        teacher.BirthDate = Merge(teacher.BirthDate, row.Get("birth_date"));
        teacher.BirthPlace = Merge(teacher.BirthPlace, row.Get("birth_place"));
        teacher.HireDate = Merge(teacher.HireDate, row.Get("hire_date"));
        teacher.MaritalStatus = Merge(teacher.MaritalStatus, row.Get("marital_status"));
    }

    private static void ApplyContactDetails(Teacher teacher, PprTeacherInput row)
    {
        teacher.Address = Merge(teacher.Address, row.Get("address"));
        teacher.Phone = Merge(teacher.Phone, row.Get("phone"));
        teacher.Email = Merge(teacher.Email, row.Get("email"));
    }

    private static void ApplyMinistryDetails(Teacher teacher, PprTeacherInput row)
    {
        teacher.FunctionTitle = Merge(teacher.FunctionTitle, row.Get("function_title"));
        teacher.SpecialtySubject = Merge(teacher.SpecialtySubject, row.Get("specialty_subject"));
        teacher.Position = Merge(teacher.Position, row.Get("position"));
        teacher.Statut = Merge(teacher.Statut, row.Get("statut"));
        teacher.FunctionCode = Merge(teacher.FunctionCode, row.Get("function_code"));
        // Persist the derived scope on every import so a stale institution-wide
        // value cannot survive after the function code becomes empty or teaches.
        teacher.ScopeType = MinistryFunctionClassifier.Classify(teacher.FunctionCode).ScopeType
            == TeacherScopeType.InstitutionWide
                ? "institution_wide"
                : "teaching_assignment";
    }

    private static void ApplySubjectPolicy(Teacher teacher, PprTeacherInput row)
    {
        if (!string.IsNullOrWhiteSpace(teacher.Subject))
        {
            return;
        }

        teacher.Subject = Merge(null, row.Get("subject"))
            ?? Merge(null, row.Get("specialty_subject"));
    }

    private static void ApplyImportState(Teacher teacher, PprTeacherInput row)
    {
        teacher.IsSurplus = ParseBoolean(row.Get("is_surplus"));
        teacher.Active = true;
        teacher.Source = ImportSource;
    }

    private async Task<bool> PersistTeacherAsync(
        TeacherChange change, PprCommitState state, CancellationToken ct)
    {
        if (change.Before is null)
        {
            change.Teacher.Id = await _store.AddAsync(change.Teacher, ct).ConfigureAwait(false);
            state.TrackTeacher(change.Teacher);
            return true;
        }

        if (change.Before.Equals(TeacherSnapshot.From(change.Teacher)))
        {
            return false;
        }

        await _store.UpdateAsync(change.Teacher, ct).ConfigureAwait(false);
        state.TrackTeacher(change.Teacher);
        return true;
    }

    private async Task<bool> SeedTeacherAliasesAsync(
        TeacherChange change, PprCommitState state, CancellationToken ct)
    {
        bool changed = false;
        string? previousName = change.Before?.Identity.FullName;
        string sourceKey = TeacherNameKey.NormalizeIdentityKey(change.Teacher.FullName);
        if (!string.IsNullOrWhiteSpace(previousName)
            && !string.Equals(TeacherNameKey.NormalizeIdentityKey(previousName), sourceKey, StringComparison.Ordinal))
        {
            changed |= await SeedAliasAsync(
                state,
                new AliasSeed(change.Teacher.Id, previousName, RenameAliasSource),
                ct).ConfigureAwait(false);
        }

        changed |= await SeedAliasAsync(
            state, new AliasSeed(change.Teacher.Id, change.Teacher.FullName, ImportSource), ct)
            .ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(change.Teacher.FullNameFr)
            && !string.Equals(TeacherNameKey.NormalizeIdentityKey(change.Teacher.FullNameFr), sourceKey, StringComparison.Ordinal))
        {
            changed |= await SeedAliasAsync(
                state, new AliasSeed(change.Teacher.Id, change.Teacher.FullNameFr, ImportSource), ct)
                .ConfigureAwait(false);
        }

        return changed;
    }

    private async Task<bool> SeedAliasAsync(PprCommitState state, AliasSeed seed, CancellationToken ct)
    {
        string alias = ImportNormalizer.Text(seed.AliasName);
        string key = TeacherNameKey.NormalizeIdentityKey(alias);
        if (alias.Length == 0 || key.Length == 0 || state.IsAliasOwnedByAnother(key, seed.TeacherId))
        {
            return false;
        }

        TeacherAlias? existing = state.FindExistingAlias(seed.TeacherId, key);
        if (existing is not null
            && (IsManualAliasSource(existing.Source)
                || (string.Equals(existing.AliasName, alias, StringComparison.Ordinal)
                    && string.Equals(existing.Source, seed.Source, StringComparison.Ordinal))))
        {
            // Already stored exactly as seeded (or a manual alias the store
            // would leave untouched): no write, so this cannot turn an
            // otherwise unchanged import into a committed change.
            return false;
        }

        await _store.UpsertAliasAsync(
            seed.TeacherId, state.SchoolYear, alias, seed.Source, ct).ConfigureAwait(false);
        state.RecordAlias(key, seed.TeacherId);
        state.RecordExistingAlias(seed.TeacherId, key, alias, seed.Source);
        return true;
    }

    private static bool IsManualAliasSource(string? source) =>
        source?.StartsWith("manual:", StringComparison.OrdinalIgnoreCase) == true;

    private async Task<bool> ApplyMinistryAffiliationsAsync(
        TeacherChange change, PprCommitState state, CancellationToken ct)
    {
        // Central map: ministry aliases normalize to canonical codes while
        // configured institution codes pass through for the check below.
        IReadOnlyList<string> candidates = PprCycleMap.ParseCandidates(change.Input.Get("cycle_codes"));
        List<string> institutionCycles = await GetInstitutionCyclesAsync(candidates, state, ct)
            .ConfigureAwait(false);
        if (institutionCycles.Count == 0)
        {
            // No usable cycle means "nothing to import", not "the teacher lost every
            // cycle": passing an empty set would deactivate all ministry rows.
            return false;
        }

        string reason = NonEmpty(change.Input.Get("affiliation_reason")) ?? "ministry_primary";
        var import = new MinistryAffiliationImport(
            change.Teacher.Id,
            state.SchoolYear,
            institutionCycles,
            reason);
        (AffiliationFailure? failure, bool changed) = await _affiliations
            .ApplyMinistryImportAsync(import, auditUnchanged: false, ct)
            .ConfigureAwait(false);
        if (failure is not null)
        {
            throw new BusinessRuleException(failure.Message, failure.Code);
        }

        return changed;
    }

    private async Task<List<string>> GetInstitutionCyclesAsync(
        IReadOnlyList<string> requestedCycles, PprCommitState state, CancellationToken ct)
    {
        // Cached per commit operation in state: repeat rows reuse the first
        // institution answer instead of re-querying per teacher and cycle.
        var institutionCycles = new List<string>(requestedCycles.Count);
        foreach (string cycle in requestedCycles)
        {
            if (!state.TryGetInstitutionCycle(cycle, out bool isInstitution))
            {
                isInstitution = await _affiliationRepository
                    .IsInstitutionCycleAsync(cycle, ct)
                    .ConfigureAwait(false);
                state.RecordInstitutionCycle(cycle, isInstitution);
            }

            if (isInstitution)
            {
                institutionCycles.Add(cycle);
            }
        }

        return institutionCycles;
    }

    private static ImportCommitResult CreateCommitResult(
        ImportReviewReport review, int validRowCount, PprCommitState state)
    {
        // A teacher counts once when any of its writes persisted (teacher row,
        // alias, or ministry affiliation), even if the teacher fields alone
        // were unchanged. Rejected rows keep the outcome from being a no-op
        // and downgrade a partial save, matching the pipeline's IsNoOp guard.
        int committedRows = state.ChangedTeacherCount;
        bool hasRejects = review.Rejects.Count > 0;
        ImportSaveState saveState = committedRows > 0
            ? hasRejects ? ImportSaveState.PartiallySaved : ImportSaveState.FullySaved
            : ImportSaveState.NoneSaved;
        return new ImportCommitResult(
            ImportKind.PprTeachers,
            review.FileName,
            CommittedRows: committedRows,
            SkippedRows: review.Rejects.Count,
            Rejects: review.Rejects,
            SaveState: saveState)
        {
            IsNoOp = committedRows == 0 && !hasRejects && validRowCount > 0,
        };
    }

    private static Dictionary<int, Dictionary<string, TeacherAlias>> BuildExistingAliases(
        IReadOnlyCollection<Teacher> teachers, IReadOnlyList<TeacherAlias> aliases)
    {
        var liveTeacherIds = teachers.Select(teacher => teacher.Id).ToHashSet();
        var existing = new Dictionary<int, Dictionary<string, TeacherAlias>>();
        foreach (TeacherAlias alias in aliases.Where(alias => liveTeacherIds.Contains(alias.TeacherId)))
        {
            string key = TeacherNameKey.NormalizeIdentityKey(alias.AliasName);
            if (key.Length == 0)
            {
                continue;
            }

            if (!existing.TryGetValue(alias.TeacherId, out Dictionary<string, TeacherAlias>? byKey))
            {
                byKey = new Dictionary<string, TeacherAlias>(StringComparer.Ordinal);
                existing.Add(alias.TeacherId, byKey);
            }

            byKey[key] = alias;
        }

        return existing;
    }

    private static Dictionary<string, HashSet<int>> BuildAliasOwners(
        IReadOnlyCollection<Teacher> teachers, IReadOnlyList<TeacherAlias> aliases)
    {
        var owners = new Dictionary<string, HashSet<int>>(StringComparer.Ordinal);
        var liveTeacherIds = teachers.Select(teacher => teacher.Id).ToHashSet();
        foreach (Teacher teacher in teachers)
        {
            AddOwner(owners, teacher.FullName, teacher.Id);
            AddOwner(owners, teacher.FullNameFr, teacher.Id);
        }

        foreach (TeacherAlias alias in aliases.Where(alias => liveTeacherIds.Contains(alias.TeacherId)))
        {
            AddOwner(owners, alias.AliasName, alias.TeacherId);
        }

        return owners;
    }

    private static void AddOwner(
        Dictionary<string, HashSet<int>> owners, string? name, int teacherId)
    {
        string key = TeacherNameKey.NormalizeIdentityKey(name);
        if (key.Length == 0)
        {
            return;
        }

        if (!owners.TryGetValue(key, out HashSet<int>? ownerIds))
        {
            ownerIds = [];
            owners.Add(key, ownerIds);
        }

        ownerIds.Add(teacherId);
    }

    private static string? ReadField(ImportRow row, string key) =>
        row.Values.TryGetValue(key, out string? value) ? value : null;

    private static string? NonEmpty(string? value)
    {
        string text = ImportNormalizer.Text(value);
        return text.Length == 0 ? null : text;
    }

    private static string? Merge(string? existing, string? incoming) =>
        NonEmpty(incoming) ?? existing;

    private static int? ParseEchelon(string? value) =>
        int.TryParse(
            ImportNormalizer.ToLatinDigits(value),
            NumberStyles.Integer,
            CultureInfo.InvariantCulture,
            out int parsed)
                ? parsed
                : null;

    private static bool ParseBoolean(string? value)
    {
        string normalized = ImportNormalizer.Text(value);
        return normalized.Equals("true", StringComparison.OrdinalIgnoreCase)
            || normalized.Equals("1", StringComparison.Ordinal)
            || normalized.Equals("yes", StringComparison.OrdinalIgnoreCase);
    }

    private sealed record PprTeacherInput(
        string Ppr,
        string? ArabicFullName,
        string? FrenchFullName,
        IReadOnlyDictionary<string, string?> Values)
    {
        public string? Get(string key) =>
            Values.TryGetValue(key, out string? value) ? value : null;
    }

    private sealed record TeacherChange(
        PprTeacherInput Input, Teacher Teacher, TeacherSnapshot? Before);

    private sealed record AliasSeed(int TeacherId, string AliasName, string Source);

    private sealed record TeacherSnapshot(
        (string FullName, string? Ppr, string? FullNameFr, string? Cin, string? Gender) Identity,
        (string? BirthDate, string? BirthPlace, string? MaritalStatus, string? Address,
            string? Phone, string? Email, string? HireDate) Personal,
        (string? FunctionCode, string? FunctionTitle, string? Grade, string? Cadre, int? Echelon,
            string? SpecialtySubject, string? Subject) Ministry,
        (string? Position, string? Statut, string? ScopeType, string? Source, bool IsSurplus,
            bool Active) ImportState)
    {
        public static TeacherSnapshot From(Teacher teacher) =>
            new(
                (teacher.FullName, teacher.Ppr, teacher.FullNameFr, teacher.Cin, teacher.Gender),
                (teacher.BirthDate, teacher.BirthPlace, teacher.MaritalStatus, teacher.Address,
                    teacher.Phone, teacher.Email, teacher.HireDate),
                (teacher.FunctionCode, teacher.FunctionTitle, teacher.Grade, teacher.Cadre, teacher.Echelon,
                    teacher.SpecialtySubject, teacher.Subject),
                (teacher.Position, teacher.Statut, teacher.ScopeType, teacher.Source, teacher.IsSurplus,
                    teacher.Active));
    }

    private sealed class PprCommitState(
        string schoolYear,
        Dictionary<string, Teacher?> teachersByPpr,
        Dictionary<string, HashSet<int>> aliasOwners,
        Dictionary<int, Dictionary<string, TeacherAlias>> existingAliases)
    {
        public string SchoolYear { get; } = schoolYear;
        public Dictionary<string, Teacher?> TeachersByPpr { get; } = teachersByPpr;
        private Dictionary<string, HashSet<int>> AliasOwners { get; } = aliasOwners;
        private Dictionary<int, Dictionary<string, TeacherAlias>> ExistingAliases { get; } =
            existingAliases;
        private Dictionary<string, bool> InstitutionCycles { get; } =
            new(StringComparer.OrdinalIgnoreCase);
        private HashSet<int> ChangedTeacherIds { get; } = new();

        public int ChangedTeacherCount => ChangedTeacherIds.Count;

        public void RecordChangedTeacher(int teacherId) => ChangedTeacherIds.Add(teacherId);

        public bool TryGetInstitutionCycle(string cycle, out bool isInstitution) =>
            InstitutionCycles.TryGetValue(cycle, out isInstitution);

        public void RecordInstitutionCycle(string cycle, bool isInstitution) =>
            InstitutionCycles[cycle] = isInstitution;

        public TeacherAlias? FindExistingAlias(int teacherId, string key) =>
            ExistingAliases.TryGetValue(teacherId, out Dictionary<string, TeacherAlias>? byKey)
            && byKey.TryGetValue(key, out TeacherAlias? alias)
                ? alias
                : null;

        public void RecordExistingAlias(int teacherId, string key, string aliasName, string source)
        {
            if (!ExistingAliases.TryGetValue(teacherId, out Dictionary<string, TeacherAlias>? byKey))
            {
                byKey = new Dictionary<string, TeacherAlias>(StringComparer.Ordinal);
                ExistingAliases.Add(teacherId, byKey);
            }

            byKey[key] = new TeacherAlias
            {
                TeacherId = teacherId,
                SchoolYear = SchoolYear,
                AliasName = aliasName,
                AliasNormalized = key,
                Source = source,
                NormalizerVersion = 1,
            };
        }

        public bool IsAliasOwnedByAnother(string key, int teacherId) =>
            AliasOwners.TryGetValue(key, out HashSet<int>? owners)
            && owners.Any(ownerId => ownerId != teacherId);

        public void RecordAlias(string key, int teacherId) =>
            AddOwner(AliasOwners, key, teacherId);

        public void TrackTeacher(Teacher teacher)
        {
            string ppr = PprNormalizer.Normalize(teacher.Ppr);
            if (ppr.Length > 0)
            {
                TeachersByPpr[ppr] = teacher;
            }

            AddOwner(AliasOwners, teacher.FullName, teacher.Id);
            AddOwner(AliasOwners, teacher.FullNameFr, teacher.Id);
        }
    }
}
