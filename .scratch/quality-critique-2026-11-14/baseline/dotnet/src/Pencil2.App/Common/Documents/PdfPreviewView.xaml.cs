using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;
using QuestPDF.Fluent;
using QuestPDF.Infrastructure;
using Serilog;

namespace Pencil2.App.Common.Documents;

public partial class PdfPreviewView : UserControl, IDisposable
{
    private readonly PdfDocumentMetadata _metadata;
    private readonly Window _ownerWindow;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Action<PendingStageCleanup> _rememberCleanup;
    private IDocument? _document;
    private ISealToggleablePdfDocument? _sealDocument;
    private RetainedPdf? _pdf;
    private PdfViewerHost? _viewer;
    private Task _preparation = Task.CompletedTask;
    private Task _saving = Task.CompletedTask;
    private Task? _closing;
    private bool _ready;
    private bool _closeStarted;

    internal bool IsClosing => _closeStarted;
    internal Task Preparation => _preparation;
    internal RetainedPdf? RetainedOutput => _pdf;
    internal event Action? Released;
    internal event Action? CloseRequested;

    internal PdfPreviewView(PdfPreviewRequest request, Window owner, Action<PendingStageCleanup> rememberCleanup)
    {
        _metadata = request.Metadata;
        _document = request.Document;
        _sealDocument = request.Document is ISealToggleablePdfDocument { CanToggleSeal: true } sealDocument
            ? sealDocument : null;
        _rememberCleanup = rememberCleanup;
        _ownerWindow = owner;
        InitializeComponent();
        DocumentTitle.Text = _metadata.Title;
        DocumentYear.Text = "سنة الوثيقة: " + _metadata.SchoolYear;
        DocumentScope.Text = _metadata.Context;
        DocumentScope.ToolTip = _metadata.Context;
        CapturedTime.Text = _metadata.CapturedAt.ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture);
        RowCount.Text = _metadata.RowCount is int count ? $"{count} سجل" : string.Empty;
        RowCount.Visibility = _metadata.RowCount.HasValue ? Visibility.Visible : Visibility.Collapsed;
        DraftBadge.Visibility = _metadata.IsDraft ? Visibility.Visible : Visibility.Collapsed;

        if (_sealDocument is { CanToggleSeal: true })
        {
            ShowSealCheckBox.Visibility = Visibility.Visible;
            ShowSealCheckBox.IsChecked = _metadata.ShowSeal;
            ShowSealCheckBox.IsEnabled = false;
            ShowSealCheckBox.Checked += ShowSeal_Changed;
            ShowSealCheckBox.Unchecked += ShowSeal_Changed;
        }
    }

    internal void Start() => _preparation = PrepareAsync();

    private void ShowSeal_Changed(object sender, RoutedEventArgs e)
    {
        if (IsClosing || _sealDocument is null || !_saving.IsCompleted || !_preparation.IsCompleted)
        {
            return;
        }

        bool showSeal = ShowSealCheckBox.IsChecked == true;
        _sealDocument = _sealDocument.WithSeal(showSeal);
        _preparation = RegenerateSealAsync(_sealDocument);
    }

    private async Task RegenerateSealAsync(IDocument updatedDocument)
    {
        ShowSealCheckBox.IsEnabled = false;
        SaveButton.IsEnabled = false;
        RetryButton.IsEnabled = false;
        RetryButton.Visibility = Visibility.Collapsed;
        _ready = false;
        // The new selection must never offer the previously reviewed PDF for saving.
        _pdf = null;
        BrowserHost.Visibility = Visibility.Hidden;
        try
        {
            _lifetime.Token.ThrowIfCancellationRequested();
            // Release response streams and the old browser group before retaining another PDF.
            await RestartViewerAsync().ConfigureAwait(true);
            PdfFontRegistry.EnsureRegistered();
            byte[] bytes = await Task.Run(updatedDocument.GeneratePdf).ConfigureAwait(true);
            _lifetime.Token.ThrowIfCancellationRequested();
            if (bytes.Length > DocumentOutputService.MaxPdfBytes)
            {
                throw new InvalidOperationException("PDF output exceeded the supported limit.");
            }

            _pdf = new RetainedPdf(bytes);
            await LoadViewerAsync().ConfigureAwait(true);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception error)
        {
            ShowFailure("generation", error);
        }
        finally
        {
            ShowSealCheckBox.IsEnabled = !IsClosing;
            RetryButton.IsEnabled = !IsClosing;
        }
    }

    internal void ActivateExisting()
    {
        StatusText.Text = "توجد معاينة مفتوحة. أغلق هذه الوثيقة قبل معاينة وثيقة أخرى.";
        Focus();
    }

    private async Task PrepareAsync()
    {
        string stage = "runtime";
        IDocument? document = null;
        try
        {
            await WaitUntilLoadedAsync().ConfigureAwait(true);
            _lifetime.Token.ThrowIfCancellationRequested();
            _ = CoreWebView2Environment.GetAvailableBrowserVersionString();
            _viewer = new PdfViewerHost();
            BrowserHost.Content = _viewer.View;
            _viewer.Failed += ViewerFailed;
            await _viewer.InitializeAsync().ConfigureAwait(true);
            _lifetime.Token.ThrowIfCancellationRequested();
            stage = "generation";
            PdfFontRegistry.EnsureRegistered();
            document = _document!;
            _document = null;
            byte[] bytes = await Task.Run(document.GeneratePdf).ConfigureAwait(true);
            document = null;
            _lifetime.Token.ThrowIfCancellationRequested();
            if (bytes.Length > DocumentOutputService.MaxPdfBytes)
            {
                throw new InvalidOperationException("PDF output exceeded the supported limit.");
            }
            _pdf = new RetainedPdf(bytes);
            stage = "viewer";
            await LoadViewerAsync().ConfigureAwait(true);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception error)
        {
            ShowFailure(stage, error);
        }
        finally
        {
            document = null;
            _document = null;
        }
    }

    private async Task WaitUntilLoadedAsync()
    {
        if (IsLoaded)
        {
            return;
        }
        var loaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void LoadedView(object sender, RoutedEventArgs args) => loaded.TrySetResult();
        Loaded += LoadedView;
        try
        {
            await loaded.Task.WaitAsync(_lifetime.Token).ConfigureAwait(true);
        }
        finally
        {
            Loaded -= LoadedView;
        }
    }

    private async Task LoadViewerAsync()
    {
        _ready = false;
        SaveButton.IsEnabled = false;
        RetryButton.Visibility = Visibility.Collapsed;
        StatusText.Text = "جار تحميل المعاينة…";
        await _viewer!.NavigateAsync(_pdf!, _lifetime.Token).ConfigureAwait(true);
        _lifetime.Token.ThrowIfCancellationRequested();
        _ready = true;
        BrowserHost.Visibility = Visibility.Visible;
        PreparingText.Visibility = Visibility.Collapsed;
        StatusText.Text = "راجع الوثيقة ثم احفظ PDF.";
        SaveButton.IsEnabled = true;
        ShowSealCheckBox.IsEnabled = !IsClosing;
    }

    private void ViewerFailed()
    {
        if (!IsClosing)
        {
            ShowFailure("viewer", new InvalidOperationException("PDF viewer process failed."));
        }
    }

    private void ShowFailure(string stage, Exception error)
    {
        Log.Warning("PDF {Stage} failed: {FailureType} ({FailureCode})", stage, error.GetType().Name, error.HResult);
        _ready = false;
        SaveButton.IsEnabled = false;
        if (IsClosing)
        {
            return;
        }
        PreparingText.Visibility = Visibility.Collapsed;
        StatusText.Text = stage == "runtime"
            ? "تعذر تهيئة معاينة PDF. تحقّق من تثبيت WebView2 Runtime من مواد تثبيت التطبيق، ثم أعد فتح المعاينة. الطباعة المعتادة متاحة."
            : "تعذر تجهيز المعاينة. يمكنك إغلاقها والمحاولة مجددًا.";
        RetryButton.Visibility = _pdf is not null ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void Retry_Click(object sender, RoutedEventArgs e)
    {
        if (IsClosing || _pdf is null || !_saving.IsCompleted)
        {
            return;
        }
        RetryButton.IsEnabled = false;
        _preparation = RetryViewerAsync();
        await _preparation.ConfigureAwait(true);
    }

    internal async Task RetryViewerAsync()
    {
        ShowSealCheckBox.IsEnabled = false;
        try
        {
            await RestartViewerAsync().ConfigureAwait(true);
            await LoadViewerAsync().ConfigureAwait(true);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception error) { ShowFailure("viewer", error); }
        finally
        {
            RetryButton.IsEnabled = !IsClosing;
            ShowSealCheckBox.IsEnabled = !IsClosing;
        }
    }

    private async Task RestartViewerAsync()
    {
        await WaitForViewerReleaseAsync(_lifetime.Token).ConfigureAwait(true);
        _lifetime.Token.ThrowIfCancellationRequested();
        if (_viewer is not null)
        {
            _viewer.Failed -= ViewerFailed;
        }
        _viewer = new PdfViewerHost();
        BrowserHost.Content = _viewer.View;
        _viewer.Failed += ViewerFailed;
        await _viewer.InitializeAsync().ConfigureAwait(true);
    }

    private async Task WaitForViewerReleaseAsync(CancellationToken cancellation)
    {
        while (_viewer is not null && !await _viewer.ReleaseAsync().ConfigureAwait(true))
        {
            StatusText.Text = "جار انتظار انتهاء المعاينة السابقة. لا يمكن فتح معاينة أخرى حتى يكتمل الإغلاق.";
            // The exit event can precede process termination; retain ownership until both agree.
            await Task.Delay(500, cancellation).ConfigureAwait(true);
        }
    }

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        if (!_ready || IsClosing || !_saving.IsCompleted)
        {
            return;
        }
        _saving = SaveAsync();
        await _saving.ConfigureAwait(true);
    }

    private async Task SaveAsync()
    {
        SaveButton.IsEnabled = false;
        RetryButton.IsEnabled = false;
        ShowSealCheckBox.IsEnabled = false;
        try
        {
            string name = Path.GetFileName(_metadata.SuggestedFileName);
            var picker = new SaveFileDialog
            {
                Filter = "PDF (*.pdf)|*.pdf", DefaultExt = ".pdf", AddExtension = true,
                FileName = name, OverwritePrompt = false,
            };
            if (picker.ShowDialog(_ownerWindow) != true)
            {
                StatusText.Text = "لم يُحفظ ملف جديد. المعاينة متاحة للمراجعة والحفظ.";
                return;
            }
            if (!Path.GetExtension(picker.FileName).Equals(".pdf", StringComparison.OrdinalIgnoreCase))
            {
                StatusText.Text = "اختر اسمًا بامتداد PDF ثم أعد الحفظ.";
                return;
            }
            DestinationPolicy policy = DestinationPolicy.NewTarget;
            if (File.Exists(picker.FileName))
            {
                if (MessageBox.Show(_ownerWindow, "يوجد ملف في الوجهة المحددة. هل تريد استبداله؟", "حفظ PDF",
                    MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                {
                    StatusText.Text = "لم يُستبدل الملف. يمكنك اختيار وجهة أخرى.";
                    return;
                }
                policy = DestinationPolicy.ConfirmedReplacement;
            }
            RetainedPdf pdf = _pdf!;
            var destination = new SaveDestination(picker.FileName, policy);
            StatusText.Text = "جار الحفظ…";
            SaveResult outcome = await Task.Run(() => PdfSaveWriter.Save(pdf, destination, _lifetime.Token)).ConfigureAwait(true);
            if (outcome.Cleanup is not null)
            {
                _rememberCleanup(outcome.Cleanup);
            }
            StatusText.Text = outcome.Status switch
            {
                SaveStatus.Committed => "حُفظ ملف PDF. يمكنك حفظ نسخة أخرى من الوثيقة نفسها.",
                SaveStatus.Cancelled => "أُلغي الحفظ.",
                SaveStatus.Conflict => "ظهر ملف في الوجهة المحددة. أعد اختيار الوجهة لتأكيد الاستبدال.",
                _ => "تعذر الحفظ. تحقق من الوجهة أو إغلاق الملف المفتوح ثم حاول مجددًا.",
            };
            if (outcome.StageCleanupFailed)
            {
                StatusText.Text += " تعذر تنظيف الملف المرحلي؛ ستحاول الخدمة تنظيفه مجددًا.";
            }
        }
        catch (Exception error)
        {
            Log.Warning("PDF save failed: {FailureType} ({FailureCode})", error.GetType().Name, error.HResult);
            StatusText.Text = "تعذر الحفظ. يمكنك إعادة المحاولة من المعاينة نفسها.";
        }
        finally
        {
            SaveButton.IsEnabled = _ready && !IsClosing;
            RetryButton.IsEnabled = !IsClosing;
            ShowSealCheckBox.IsEnabled = _ready && !IsClosing;
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => BeginClose();

    internal Task RequestCloseAsync()
    {
        BeginClose();
        return _closing!;
    }

    internal void BeginClose()
    {
        if (_closeStarted)
        {
            return;
        }
        _closeStarted = true;
        _lifetime.Cancel();
        SaveButton.IsEnabled = false;
        RetryButton.IsEnabled = false;
        ShowSealCheckBox.IsEnabled = false;
        CloseRequested?.Invoke();
        _closing = CloseCoreAsync();
    }

    private async Task CloseCoreAsync()
    {
        try
        {
            await _preparation.ConfigureAwait(true);
            await _saving.ConfigureAwait(true);
            await WaitForViewerReleaseAsync(CancellationToken.None).ConfigureAwait(true);
            _pdf = null;
            _sealDocument = null;
            _preparation = Task.CompletedTask;
            _saving = Task.CompletedTask;
            if (_viewer is not null)
            {
                _viewer.Failed -= ViewerFailed;
                _viewer = null;
            }
            BrowserHost.Content = null;
            _lifetime.Dispose();
            Released?.Invoke();
        }
        catch (Exception error)
        {
            Log.Warning("PDF close failed: {FailureType} ({FailureCode})", error.GetType().Name, error.HResult);
            StatusText.Text = "تعذر إكمال إغلاق المعاينة. لا يمكن فتح معاينة أخرى في هذه الجلسة.";
        }
    }

    public void Dispose()
    {
        BeginClose();
        GC.SuppressFinalize(this);
    }
}
