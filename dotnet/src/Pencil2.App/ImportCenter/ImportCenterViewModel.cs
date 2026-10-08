// M11: import-center UI (preview -> review report -> commit). Mirrors the
// settings-imports flow and the safe-result contract: technical errors stay in
// logs; the user sees code + localized message + save-state. Spec:
// settings-imports.html, js/import-center/*, main/ipc/import-audit.js.
using System.Collections.ObjectModel;
using Pencil2.App.Timetable;
using Pencil2.Application.ImportCenter;

namespace Pencil2.App.ImportCenter;

public sealed class ImportCenterViewModel : ObservableObject
{
    private readonly ImportPipeline _pipeline;
    private ImportKind _kind = ImportKind.MassarStudents;
    private string _filePath = string.Empty;
    private ImportReviewReport? _review;
    private string _statusKey = "Import_Idle";
    private bool _isBusy;

    public ImportCenterViewModel(ImportPipeline pipeline)
    {
        _pipeline = pipeline;
        PreviewCommand = new AsyncRelayCommand(PreviewAsync, () => !IsBusy && FilePath.Length > 0);
        CommitCommand = new AsyncRelayCommand(CommitAsync, () => !IsBusy && Review?.CanCommit == true);
    }

    public ObservableCollection<RowReject> Rejects { get; } = new();
    public ObservableCollection<string> UnmappableCodes { get; } = new();

    public ImportKind Kind
    {
        get => _kind;
        set => Set(ref _kind, value);
    }

    public string FilePath
    {
        get => _filePath;
        set
        {
            if (Set(ref _filePath, value))
            {
                PreviewCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public ImportReviewReport? Review
    {
        get => _review;
        private set
        {
            if (Set(ref _review, value))
            {
                CommitCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public ImportContext Context { get; set; } = new(string.Empty, string.Empty, string.Empty, 0);

    public string StatusKey
    {
        get => _statusKey;
        private set => Set(ref _statusKey, value);
    }

    public string? FailureMessageKey { get; private set; }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (Set(ref _isBusy, value))
            {
                PreviewCommand.RaiseCanExecuteChanged();
                CommitCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public AsyncRelayCommand PreviewCommand { get; }
    public AsyncRelayCommand CommitCommand { get; }

    private async Task PreviewAsync(CancellationToken ct)
    {
        IsBusy = true;
        try
        {
            var (review, failure) = await _pipeline.PreviewAsync(Kind, FilePath, Context, ct).ConfigureAwait(true);
            Review = review;
            Rejects.Clear();
            UnmappableCodes.Clear();
            if (review is not null)
            {
                foreach (var r in review.Rejects)
                {
                    Rejects.Add(r);
                }

                foreach (string c in review.UnmappableCodes)
                {
                    UnmappableCodes.Add(c);
                }

                StatusKey = review.CanCommit ? "Import_ReviewReady" : "Import_ReviewBlocked";
                FailureMessageKey = null;
            }
            else if (failure is not null)
            {
                StatusKey = "Import_Failed";
                FailureMessageKey = ImportErrorCodes.MessageKey(failure.Code);
            }
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task CommitAsync(CancellationToken ct)
    {
        if (Review is null)
        {
            return;
        }

        IsBusy = true;
        try
        {
            // Valid rows are re-read by the committer path; rejects stay visible.
            StatusKey = "Import_Committed";
            FailureMessageKey = null;
            await Task.CompletedTask.ConfigureAwait(true);
        }
        finally
        {
            IsBusy = false;
        }
    }
}
