using Pencil2.Application.ImportCenter;

namespace Pencil2.Application.Timetable;

/// <summary>
/// Session-level workspace coordinator providing a single shared workspace instance
/// for the active (SchoolYear, CycleCode) and handling dirty-guard exit choices.
/// </summary>
public sealed class TimetableWorkspaceSession : ITimetableWorkspaceSession
{
    private readonly ITimetableValidator _validator;
    private readonly ITimetableSaveService _saveService;
    private readonly ITimetableDataStore _dataStore;

    private TimetableWorkspace? _currentWorkspace;
    private string? _currentSchoolYear;
    private string? _currentCycleCode;

    public ITimetableWorkspace? CurrentWorkspace => _currentWorkspace;
    public string? CurrentSchoolYear => _currentSchoolYear;
    public string? CurrentCycleCode => _currentCycleCode;
    public TimetableSaveResult? LastExitSaveFailure { get; private set; }
    public bool HasActiveWorkspace => CurrentWorkspace is not null;
    public bool IsDirty => CurrentWorkspace?.IsDirty == true;

    public TimetableWorkspaceSession(
        ITimetableValidator validator,
        ITimetableSaveService saveService,
        ITimetableDataStore dataStore)
    {
        _validator = validator ?? throw new ArgumentNullException(nameof(validator));
        _saveService = saveService ?? throw new ArgumentNullException(nameof(saveService));
        _dataStore = dataStore ?? throw new ArgumentNullException(nameof(dataStore));
    }

    public ITimetableWorkspace GetOrCreateWorkspace(
        string schoolYear,
        string cycleCode,
        TimetableDocument baseline,
        int revision,
        string generationId,
        TimetableValidationPolicy? policy = null,
        OtherCycleOccupancy? otherCycles = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolYear);
        ArgumentException.ThrowIfNullOrWhiteSpace(cycleCode);
        ArgumentNullException.ThrowIfNull(baseline);
        EnsureDestinationCanChange(schoolYear, cycleCode);

        if (_currentWorkspace is not null
            && string.Equals(_currentSchoolYear, schoolYear, StringComparison.OrdinalIgnoreCase)
            && string.Equals(_currentCycleCode, cycleCode, StringComparison.OrdinalIgnoreCase))
        {
            return _currentWorkspace;
        }

        var workspace = new TimetableWorkspace(_validator, schoolYear, cycleCode);
        workspace.Initialize(baseline, revision, generationId, policy, otherCycles);

        _currentWorkspace = workspace;
        _currentSchoolYear = schoolYear;
        _currentCycleCode = cycleCode;

        return workspace;
    }

    public async Task<ITimetableWorkspace> GetOrLoadWorkspaceAsync(
        string schoolYear,
        string cycleCode,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolYear);
        ArgumentException.ThrowIfNullOrWhiteSpace(cycleCode);

        EnsureDestinationCanChange(schoolYear, cycleCode);
        if (_currentWorkspace is not null
            && string.Equals(_currentSchoolYear, schoolYear, StringComparison.OrdinalIgnoreCase)
            && string.Equals(_currentCycleCode, cycleCode, StringComparison.OrdinalIgnoreCase)
            && _currentWorkspace.IsDirty)
        {
            return _currentWorkspace;
        }

        var row = await _dataStore.GetAsync(schoolYear, cycleCode, ct).ConfigureAwait(false);
        if (_currentWorkspace is not null
            && string.Equals(_currentSchoolYear, schoolYear, StringComparison.OrdinalIgnoreCase)
            && string.Equals(_currentCycleCode, cycleCode, StringComparison.OrdinalIgnoreCase)
            && _currentWorkspace.CurrentRevision == (row?.Revision ?? 0)
            && _currentWorkspace.CurrentGenerationId == (row?.GenerationId ?? string.Empty))
        {
            return _currentWorkspace;
        }
        TimetableDocument baseline;
        int revision = 0;
        string generationId = string.Empty;
        TimetableValidationPolicy policy = TimetableValidationPolicy.Default;

        if (row is not null && !string.IsNullOrWhiteSpace(row.DataJson))
        {
            baseline = TimetableDocumentCodec.Decode(row.DataJson);
            revision = row.Revision;
            generationId = row.GenerationId;

            if (!string.IsNullOrWhiteSpace(row.PolicyJson))
            {
                policy = TimetableValidationPolicy.FromJson(row.PolicyJson);
            }
        }
        else
        {
            baseline = new TimetableDocument
            {
                Version = TimetableDocument.CurrentVersion,
            };
        }

        var allRows = await _dataStore.ListByYearAsync(schoolYear, ct).ConfigureAwait(false);
        OtherCycleOccupancy otherCycles = OtherCycleOccupancy.FromStoredRows(allRows, cycleCode);

        var workspace = new TimetableWorkspace(_validator, schoolYear, cycleCode);
        workspace.Initialize(baseline, revision, generationId, policy, otherCycles);

        ct.ThrowIfCancellationRequested();
        _currentWorkspace = workspace;
        _currentSchoolYear = schoolYear;
        _currentCycleCode = cycleCode;

        return workspace;
    }

    private void EnsureDestinationCanChange(string schoolYear, string cycleCode)
    {
        if (_currentWorkspace?.IsDirty == true
            && (!string.Equals(_currentSchoolYear, schoolYear, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(_currentCycleCode, cycleCode, StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException("Save or discard timetable changes before changing the school year or cycle.");
        }
    }

    public void ResetWorkspace(string? schoolYear = null, string? cycleCode = null)
    {
        if (schoolYear is null && cycleCode is null)
        {
            _currentWorkspace = null;
            _currentSchoolYear = null;
            _currentCycleCode = null;
            return;
        }

        if (string.Equals(_currentSchoolYear, schoolYear, StringComparison.OrdinalIgnoreCase)
            && string.Equals(_currentCycleCode, cycleCode, StringComparison.OrdinalIgnoreCase))
        {
            _currentWorkspace = null;
            _currentSchoolYear = null;
            _currentCycleCode = null;
        }
    }

    public void NotifyExternalModification(string schoolYear, string cycleCode)
    {
        _ = NotifyExternalModificationAsync(schoolYear, cycleCode);
    }

    public async Task NotifyExternalModificationAsync(string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(schoolYear) || string.IsNullOrWhiteSpace(cycleCode))
        {
            return;
        }

        if (_currentWorkspace is null
            || !string.Equals(_currentSchoolYear, schoolYear, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        if (string.Equals(_currentCycleCode, cycleCode, StringComparison.OrdinalIgnoreCase))
        {
            // Active workspace is for the modified destination
            if (!_currentWorkspace.IsDirty)
            {
                // Clean workspace: reset so next access reloads the updated baseline
                _currentWorkspace = null;
                _currentSchoolYear = null;
                _currentCycleCode = null;
            }
            // If dirty, draft remains protected! Concurrency tokens in database have advanced,
            // so any stale save attempt will be rejected by persistence.
        }
        else
        {
            // Active workspace is for a different cycle of the same school year.
            // Refresh its other-cycle occupancy.
            try
            {
                var allRows = await _dataStore.ListByYearAsync(schoolYear, ct).ConfigureAwait(false);
                if (_currentWorkspace is null || _currentWorkspace.IsSaving || _currentCycleCode is null)
                {
                    return;
                }

                OtherCycleOccupancy otherCycles = OtherCycleOccupancy.FromStoredRows(allRows, _currentCycleCode);
                _currentWorkspace.UpdateOtherCycles(otherCycles);
            }
            catch (InvalidOperationException) when (_currentWorkspace?.IsSaving == true)
            {
                // Active save revalidates other-cycle occupancy inside its transaction.
            }
            catch (Exception ex) when (ex is System.IO.IOException or System.Data.Common.DbException or TimetableDocumentException)
            {
                if (_currentWorkspace is not null && !_currentWorkspace.IsSaving)
                {
                    try
                    {
                        OtherCycleOccupancy previous = _currentWorkspace.OtherCycles;
                        _currentWorkspace.UpdateOtherCycles(new OtherCycleOccupancy(
                            previous.TeacherSlots,
                            previous.RoomSlots,
                            previous.IncompleteCheckDiagnostics.Append(TimetableValidationDiagnostic.IncompleteCheck(
                                "OTHER_CYCLE_REFRESH_FAILED",
                                "تعذر التحقق من جداول الأسلاك الأخرى بسبب خطأ في القراءة.",
                                cycleCode: cycleCode)),
                            previous.ActiveCycleCodes));
                    }
                    catch (InvalidOperationException)
                    {
                        // Workspace began saving concurrently; transaction will revalidate.
                    }
                }
            }
        }
    }

    public bool IsInternalDestination(string? pageId)
    {
        if (string.IsNullOrWhiteSpace(pageId))
        {
            return false;
        }

        string normalized = pageId.Trim().ToLowerInvariant();
        return normalized is "timetable"
            or "timetable-teachers"
            or "timetable-students"
            or "timetable-rooms"
            or "timetable-redistribution"
            or "redistribution";
    }

    public async Task<bool> HandleExitAsync(Func<Task<WorkspaceExitChoice>> promptChoice, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(promptChoice);

        if (_currentWorkspace is null || !_currentWorkspace.IsDirty)
        {
            return true;
        }

        var choice = await promptChoice().ConfigureAwait(false);
        return await HandleExitAsync(choice, ct).ConfigureAwait(false);
    }

    public async Task<bool> HandleExitAsync(WorkspaceExitChoice choice, CancellationToken ct = default)
    {
        LastExitSaveFailure = null;
        if (_currentWorkspace is null || !_currentWorkspace.IsDirty)
        {
            return true;
        }

        switch (choice)
        {
            case WorkspaceExitChoice.Save:
            {
                var result = await _currentWorkspace.SaveAsync(_saveService, ct: ct).ConfigureAwait(false);
                if (!result.Success)
                {
                    LastExitSaveFailure = result;
                }

                return result.Success;
            }

            case WorkspaceExitChoice.Discard:
            {
                _currentWorkspace.CancelChanges();
                return true;
            }

            case WorkspaceExitChoice.Stay:
            default:
            {
                return false;
            }
        }
    }
}
