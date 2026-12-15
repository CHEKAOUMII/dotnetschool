using System.Runtime.InteropServices;
using System.Windows.Input;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Serilog;

namespace Pencil2.App.Common.Documents;

internal sealed class PdfViewerHost
{
    private readonly BrowserProfileLease _profile;

    /// <param name="tempScopeHash">
    /// Director-licensing temp scope (SHA-256 hash) isolating this viewer's
    /// browser data per school/user/access-generation. Null preserves the
    /// legacy unscoped profile directory.
    /// </param>
    internal PdfViewerHost(string? tempScopeHash = null)
    {
        _profile = tempScopeHash is null
            ? BrowserProfileLease.Create()
            : BrowserProfileLease.CreateScoped(tempScopeHash);
    }
    private readonly List<Stream> _responses = [];
    private readonly TaskCompletionSource _browserExited = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private CoreWebView2Environment? _environment;
    private CoreWebView2? _core;
    private RetainedPdf? _servedPdf;
    private TaskCompletionSource<bool>? _navigation;
    private string? _url;
    private bool _delivered;
    private bool _disposed;
    private bool _released;
    private bool _controllerAttempted;
    private bool _failed;
    internal WebView2 View { get; } = new();
    internal event Action? Failed;

    internal async Task InitializeAsync()
    {
        _environment = await CoreWebView2Environment.CreateAsync(null, _profile.BrowserDataPath).ConfigureAwait(true);
        _environment.BrowserProcessExited += OnBrowserExited;
        _controllerAttempted = true;
        await View.EnsureCoreWebView2Async(_environment).ConfigureAwait(true);
        _profile.RecordBrowser(View.CoreWebView2.BrowserProcessId);
        _core = View.CoreWebView2;
        ConfigureViewer(_core);
    }

    internal async Task NavigateAsync(RetainedPdf pdf, CancellationToken cancellation)
    {
        if (_failed || _disposed)
        {
            throw new InvalidOperationException("PDF viewer is unavailable.");
        }
        _servedPdf = pdf;
        _url = $"https://preview.pencil2.invalid/{Guid.NewGuid():N}/document.pdf";
        _navigation = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _core!.AddWebResourceRequestedFilter("https://preview.pencil2.invalid/*", CoreWebView2WebResourceContext.All);
        _core.Navigate(_url);
        bool success = await _navigation.Task.WaitAsync(TimeSpan.FromSeconds(30), cancellation).ConfigureAwait(true);
        if (!success || !_delivered || _failed)
        {
            throw new InvalidOperationException("PDF viewer navigation or resource delivery failed.");
        }
    }

    private void ConfigureViewer(CoreWebView2 core)
    {
        core.Settings.HiddenPdfToolbarItems = CoreWebView2PdfToolbarItems.Print
            | CoreWebView2PdfToolbarItems.Save | CoreWebView2PdfToolbarItems.SaveAs;
        core.Settings.AreDefaultContextMenusEnabled = false;
        core.Settings.AreBrowserAcceleratorKeysEnabled = false;
        core.Settings.AreDevToolsEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        core.ContextMenuRequested += OnContextMenu;
        core.DownloadStarting += OnDownload;
        core.NewWindowRequested += OnNewWindow;
        core.ProcessFailed += OnProcessFailed;
        core.WebResourceRequested += OnResourceRequested;
        core.NavigationStarting += OnNavigationStarting;
        core.NavigationCompleted += OnNavigationCompleted;
        View.PreviewKeyDown += OnPreviewKeyDown;
    }

    private void OnResourceRequested(object? sender, CoreWebView2WebResourceRequestedEventArgs args)
    {
        try
        {
            if (_disposed || _environment is null || !string.Equals(args.Request.Uri, _url, StringComparison.Ordinal))
            {
                if (_environment is not null)
                {
                    args.Response = _environment.CreateWebResourceResponse(null, 404, "Not Found", "");
                }

                return;
            }
            if (args.Request.Method != "GET")
            {
                args.Response = _environment.CreateWebResourceResponse(null, 405, "Method Not Allowed", "Allow: GET");
                return;
            }
            if (_responses.Count >= 128)
            {
                args.Response = _environment.CreateWebResourceResponse(null, 503, "Response Limit", "");
                ReportFailed();
                return;
            }
            string? range = args.Request.Headers.Contains("Range") ? args.Request.Headers.GetHeader("Range") : null;
            PdfRangeResponse response = PdfRangeResponse.Describe(range, _servedPdf!.Length);
            string headers = "Content-Type: application/pdf\r\nContent-Disposition: inline\r\nCache-Control: no-store, no-cache, max-age=0\r\nAccept-Ranges: bytes\r\n";
            Stream? stream = null;
            if (response.StatusCode != 416)
            {
                stream = _servedPdf.Open(checked((int)response.Offset), checked((int)response.Count));
                _responses.Add(stream);
                headers += $"Content-Length: {response.Count}\r\n";
                _delivered = true;
            }
            if (response.ContentRange is not null)
            {
                headers += $"Content-Range: {response.ContentRange}\r\n";
            }
            args.Response = _environment.CreateWebResourceResponse(stream, response.StatusCode,
                response.StatusCode == 200 ? "OK" : response.StatusCode == 206 ? "Partial Content" : "Range Not Satisfiable", headers);
        }
        catch (Exception ex) when (ex is COMException or ObjectDisposedException or InvalidOperationException or ArgumentException)
        {
            Log.Warning(ex, "PDF viewer resource request failed during teardown or invalid range");
            if (!_disposed)
            {
                ReportFailed();
            }
        }
    }

    private void OnProcessFailed(object? sender, CoreWebView2ProcessFailedEventArgs args) => ReportFailed();

    private void ReportFailed()
    {
        _failed = true;
        if (_navigation?.TrySetException(new InvalidOperationException("PDF viewer process failed.")) == true)
        {
            return;
        }

        Failed?.Invoke();
    }

    private void OnNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs args) =>
        args.Cancel = !string.Equals(args.Uri, _url, StringComparison.Ordinal);

    private void OnNavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs args) =>
        _navigation?.TrySetResult(args.IsSuccess && args.HttpStatusCode is 200 or 206);

    private void OnBrowserExited(object? sender, CoreWebView2BrowserProcessExitedEventArgs args) =>
        _browserExited.TrySetResult();

    private static void OnContextMenu(object? sender, CoreWebView2ContextMenuRequestedEventArgs args) => args.Handled = true;
    private static void OnDownload(object? sender, CoreWebView2DownloadStartingEventArgs args) => args.Cancel = true;
    private static void OnNewWindow(object? sender, CoreWebView2NewWindowRequestedEventArgs args) => args.Handled = true;

    private static void OnPreviewKeyDown(object sender, KeyEventArgs args)
    {
        if ((Keyboard.Modifiers & ModifierKeys.Control) != 0 && args.Key is Key.P or Key.S)
        {
            args.Handled = true;
        }
    }

    private void StopAdmission()
    {
        _disposed = true;
        if (_core is not null)
        {
            try
            {
            _core.ContextMenuRequested -= OnContextMenu;
            _core.DownloadStarting -= OnDownload;
            _core.NewWindowRequested -= OnNewWindow;
            _core.ProcessFailed -= OnProcessFailed;
            _core.WebResourceRequested -= OnResourceRequested;
            _core.NavigationStarting -= OnNavigationStarting;
            _core.NavigationCompleted -= OnNavigationCompleted;
            }
            catch (Exception error) when ((error is InvalidOperationException or COMException)
                && (_failed || _browserExited.Task.IsCompleted))
            {
                // A dead browser invalidates event-removal COM calls. Release is
                // still gated below on confirmed browser-process termination.
            }
            _core = null;
        }
        View.PreviewKeyDown -= OnPreviewKeyDown;
        try
        {
            View.Dispose();
        }
        catch (Exception error) when ((error is InvalidOperationException or COMException)
            && (_failed || _browserExited.Task.IsCompleted)) { }
    }

    internal async Task<bool> ReleaseAsync()
    {
        if (_released)
        {
            return true;
        }
        if (!_disposed)
        {
            StopAdmission();
        }
        if (_controllerAttempted && !_browserExited.Task.IsCompleted)
        {
            try
            {
                if (_environment!.GetProcessInfos().Count == 0)
                {
                    _browserExited.TrySetResult();
                }
            }
            catch (Exception error) when (error is COMException or InvalidOperationException) { }
            try
            {
                await _browserExited.Task.WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(true);
            }
            catch (TimeoutException)
            {
                return false;
            }
        }
        if (_environment is null && Directory.Exists(_profile.BrowserDataPath)
            && Directory.EnumerateFileSystemEntries(_profile.BrowserDataPath).Any())
        {
            return false;
        }
        if (!_profile.ReleaseAfterBrowserExit())
        {
            return false;
        }
        foreach (Stream response in _responses)
        {
            response.Dispose();
        }
        _responses.Clear();
        _servedPdf = null;
        _url = null;
        _navigation = null;
        if (_environment is not null)
        {
            _environment.BrowserProcessExited -= OnBrowserExited;
            _environment = null;
        }
        _released = true;
        _profile.CleanupReleased();
        return true;
    }
}
