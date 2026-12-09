using Pencil2.Application.Absences;

namespace Pencil2.App.Absences;

public sealed partial class DailyAbsencesViewModel
{
    private readonly record struct DateValidationScope(string SchoolYear, DateOnly Date);

    private int _dateValidationGeneration;
    private bool _isDateValidationPending;
    private CancellationTokenSource? _dateValidationCts;
    private Task _dateValidationTask = Task.CompletedTask;
    private DateValidationScope? _dateValidationScope;
    private DateValidationScope? _validatedDateScope;
    private string? _dateValidationError;
    private bool _dateValidationFailed;

    public string? DateValidationError
    {
        get => _dateValidationError;
        private set
        {
            if (SetProperty(ref _dateValidationError, value))
            {
                OnPropertyChanged(nameof(IsDateValid));
                OnPropertyChanged(nameof(NeedsSection));
                OnPropertyChanged(nameof(CanShowRoster));
                OnPropertyChanged(nameof(RefreshText));
                RefreshCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public bool IsDateValidationPending => _isDateValidationPending;

    public bool IsDateValid =>
        !_isDateValidationPending
        && _validatedDateScope == CurrentDateValidationScope()
        && DateValidationError == null;

    public async Task ValidateDateAsync(CancellationToken ct = default)
    {
        Task validation;
        CancellationTokenSource? validationCts;
        DateValidationScope scope = CurrentDateValidationScope();
        if (_isDateValidationPending && _dateValidationScope == scope)
        {
            validation = _dateValidationTask;
            validationCts = _dateValidationCts;
        }
        else
        {
            validation = RestartDateValidation(ct);
            validationCts = _dateValidationCts;
        }

        using CancellationTokenRegistration cancellation =
            validationCts is not null && ct.CanBeCanceled
                ? ct.Register(static state => ((CancellationTokenSource)state!).Cancel(), validationCts)
                : default;
        await validation.WaitAsync(ct).ConfigureAwait(true);
    }

    private DateValidationScope CurrentDateValidationScope() => new(SchoolYear, Date);

    private Task RestartDateValidation(CancellationToken ct = default)
    {
        int generation = InvalidateDateValidation();
        DateValidationScope scope = CurrentDateValidationScope();
        if (_correctionDisposed || string.IsNullOrWhiteSpace(scope.SchoolYear))
        {
            _dateValidationTask = Task.CompletedTask;
            return _dateValidationTask;
        }

        CancellationTokenSource operation = CancellationTokenSource.CreateLinkedTokenSource(ct, PageToken);
        _dateValidationCts = operation;
        _dateValidationScope = scope;
        SetDateValidationPending(true);
        _dateValidationTask = RunDateValidationAsync(scope, generation, operation);
        return _dateValidationTask;
    }

    private async Task RunDateValidationAsync(
        DateValidationScope scope,
        int generation,
        CancellationTokenSource operation)
    {
        CancellationToken token = operation.Token;
        try
        {
            // Microsoft.Data.Sqlite executes synchronous queries; keep the provider's
            // own database lease off the UI thread and publish only on the caller context.
            await Task.Run(() =>
            {
                token.ThrowIfCancellationRequested();
                _service.ValidateDailyDate(scope.Date);
                token.ThrowIfCancellationRequested();
            }, token).ConfigureAwait(true);

            token.ThrowIfCancellationRequested();
            if (IsCurrentDateValidation(scope, generation, operation))
            {
                _validatedDateScope = scope;
                DateValidationError = null;
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            if (IsCurrentDateValidation(scope, generation, operation) && !_correctionDisposed)
            {
                _validatedDateScope = scope;
                _dateValidationFailed = true;
                DateValidationError = _localizer.GetString("Absence_Daily_DateReadFailed");
            }

            throw;
        }
        catch (AbsenceValidationException ex)
        {
            token.ThrowIfCancellationRequested();
            if (IsCurrentDateValidation(scope, generation, operation))
            {
                _validatedDateScope = scope;
                // Shown inline: the error sink resolves the localized message without a toast.
                DateValidationError = DescribeError(ex).Message;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            token.ThrowIfCancellationRequested();
            if (IsCurrentDateValidation(scope, generation, operation))
            {
                _validatedDateScope = scope;
                // Failed holiday validation must disable saving, including when the page first opens.
                _dateValidationFailed = true;
                DateValidationError = _localizer.GetString("Absence_Daily_DateReadFailed")
                    + DescribeError(ex).ReferenceSuffix;
            }
        }
        finally
        {
            if (IsCurrentDateValidation(scope, generation, operation))
            {
                _dateValidationCts = null;
                _dateValidationScope = null;
                operation.Dispose();
                SetDateValidationPending(false);
            }
        }
    }

    private async Task AwaitCurrentDateValidationAsync(CancellationToken ct)
    {
        while (!_correctionDisposed)
        {
            ct.ThrowIfCancellationRequested();
            DateValidationScope scope = CurrentDateValidationScope();
            if (string.IsNullOrWhiteSpace(scope.SchoolYear))
            {
                return;
            }

            Task validation;
            if (_isDateValidationPending && _dateValidationScope == scope)
            {
                validation = _dateValidationTask;
            }
            else if (_validatedDateScope != scope)
            {
                validation = RestartDateValidation(ct);
            }
            else
            {
                return;
            }

            try
            {
                await validation.WaitAsync(ct).ConfigureAwait(true);
            }
            catch (OperationCanceledException) when (
                !ct.IsCancellationRequested
                && !ReferenceEquals(validation, _dateValidationTask))
            {
                continue;
            }

            if (CurrentDateValidationScope() != scope)
            {
                continue;
            }

            return;
        }
    }

    private int InvalidateDateValidation()
    {
        int generation = ++_dateValidationGeneration;
        _dateValidationCts?.Cancel();
        _dateValidationCts?.Dispose();
        _dateValidationCts = null;
        _dateValidationScope = null;
        _validatedDateScope = null;
        _dateValidationFailed = false;
        DateValidationError = null;
        SetDateValidationPending(false);
        return generation;
    }

    internal void RejectUnparseableDate()
    {
        InvalidateDateValidation();
        CancelRosterLoad();
        InvalidateAbsenceCorrection();
        if (!IsDirty)
        {
            ClearRoster();
        }
        _validatedDateScope = CurrentDateValidationScope();
        DateValidationError = _localizer.GetString("Absence_Daily_InvalidDate");
    }

    private bool IsCurrentDateValidation(
        DateValidationScope scope,
        int generation,
        CancellationTokenSource operation) =>
        !_correctionDisposed
        && generation == _dateValidationGeneration
        && _dateValidationScope == scope
        && ReferenceEquals(_dateValidationCts, operation)
        && CurrentDateValidationScope() == scope;

    private void SetDateValidationPending(bool value)
    {
        if (_isDateValidationPending == value)
        {
            return;
        }

        _isDateValidationPending = value;
        OnPropertyChanged(nameof(IsDateValidationPending));
        OnPropertyChanged(nameof(IsDateValid));
        OnPropertyChanged(nameof(IsEmpty));
    }
}
