using System.Collections.Immutable;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Pencil2.App.Common.Documents;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Navigation;
using Pencil2.App.Services;
using Pencil2.App.Shell;
using Pencil2.App.Students;
using Pencil2.App.Teachers;
using Pencil2.App.Timetable.Output;
using Pencil2.Application.Auth;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Timetable;
using Pencil2.UI.Theming;
using QuestPDF.Fluent;
using QuestPDF.Infrastructure;
using Serilog;

internal static class Program
{
    private static readonly string OutputRoot = Path.Combine(AppContext.BaseDirectory, "output");
    private static bool _viewerOnly;
    private static bool _crashChild;
    private static bool _longViewer;
    private static bool _interactive;

    [STAThread]
    private static int Main(string[] args)
    {
        _crashChild = args.Contains("--crash-child");
        _longViewer = args.Contains("--long-viewer");
        _interactive = args.Length == 0 || args.Contains("--interactive");
        _viewerOnly = _crashChild || _interactive || args.Contains("--viewer-only");
        var app = new System.Windows.Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Startup += async (_, _) =>
        {
            int code = 0;
            try { await RunAsync(app); }
            catch (Exception error)
            {
                Console.Error.WriteLine($"[FAIL] {error.GetType().Name} 0x{error.HResult:X8}");
                code = 1;
            }
            finally { app.Shutdown(code); }
        };
        return app.Run();
    }

    private static async Task RunAsync(System.Windows.Application app)
    {
        Directory.CreateDirectory(OutputRoot);
        Log.Logger = new LoggerConfiguration().WriteTo.File(Path.Combine(OutputRoot, "operations.log")).CreateLogger();
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/Pencil2.UI;component/Themes/Colors.Light.xaml") });
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/Pencil2.UI;component/Themes/Pencil.xaml") });
        PdfFontRegistry.EnsureRegistered();
        if (!_viewerOnly)
        {
        var metrics = new List<object>();
        foreach (int count in new[] { 25, 150, 2000 })
        {
            var metadata = Metadata("students", count);
            var rows = Enumerable.Range(1, count).Select(index => new StudentPdfRow($"D13{index:D7}",
                "تلميذ تجريبي عبد الرحمان الإدريسي العلوي المراكشي " + index, "3APIC-1", "ذكر", "2011-03-15")).ToImmutableArray();
            var document = new StudentListPdfDocument(metadata, rows);
            await GenerateAsync("students" + count, document, metrics);
        }
        foreach (int count in new[] { 120, 2000 })
        {
            var metadata = Metadata("teachers", count);
            var rows = Enumerable.Range(1, count).Select(index => new TeacherPdfRow("أستاذ تجريبي محمد العلمي بناني " + index,
                (1200000 + index).ToString(), "الرياضيات " + index % 6, "أستاذ التعليم الثانوي", "الدرجة الأولى", "0600000000", index % 5 == 0)).ToImmutableArray();
            await GenerateAsync("teachers" + count, new TeacherListPdfDocument(metadata, rows), metrics);
        }
        var limitMetadata = Metadata("students", 2000);
        var limitRows = Enumerable.Range(1, 2000).Select(index => new StudentPdfRow($"D13{index:D7}",
            string.Join(" ", Enumerable.Repeat("تلميذ تجريبي عبد الرحمان", 6)).PadRight(169, 'م'), "3APIC-1", "ذكر", "2011-03-15")).ToImmutableArray();
        var limitDocument = new StudentListPdfDocument(limitMetadata, limitRows);
        DocumentOutputService.CheckInputSize(limitDocument.InputSize);
        Console.WriteLine($"[LIMIT] supported input characters={limitDocument.InputSize.TextCharacters}");
        await GenerateAsync("students-near-input-limit", limitDocument, metrics);
        foreach (TimetableOutputKind kind in Enum.GetValues<TimetableOutputKind>())
        {
            await GenerateAsync(kind.ToString(), Timetable(kind), metrics);
        }
        var denseActivities = new[] { TimetableDays.Monday, TimetableDays.Tuesday, TimetableDays.Wednesday, TimetableDays.Thursday, TimetableDays.Friday, TimetableDays.Saturday }
            .SelectMany(day => new[] { DayPeriod.Morning, DayPeriod.Afternoon }.SelectMany(period => Enumerable.Range(1, 4)
                .SelectMany(slot => Enumerable.Range(1, 2).Select(track => new TimetablePdfActivity(
                    $"{day}-{period}-{slot}-{track}", "أستاذ تجريبي عبد الرحمان " + slot, "مادة طويلة تجريبية " + slot,
                    "3APIC-1:G" + track, "Salle-0123", day, period, slot, 1, true, ["3APIC-1"], ["3APIC-1:G" + track])))))
            .ToImmutableArray();
        await GenerateAsync("timetable-dense", new TimetablePdfDocument(new("2024/2025", "الثانوي الإعدادي",
            TimetableOutputKind.Class, "3APIC-1", true, DateTimeOffset.Now, denseActivities, [], new(96, 20000))), metrics);
        var empty = Timetable(TimetableOutputKind.Class, empty: true);
        await GenerateAsync("empty-grid", empty, metrics);
        await GenerateAsync("empty-redistribution", Timetable(TimetableOutputKind.Redistribution, empty: true), metrics);
        File.WriteAllText(Path.Combine(OutputRoot, "metrics.json"), JsonSerializer.Serialize(metrics, new JsonSerializerOptions { WriteIndented = true }));
        }

        var session = new SessionContext();
        using var service = new DocumentOutputService(session);
        var localizer = new ResxLocalizer();
        var messages = new WpfMessageService(localizer);
        var navigation = new NavigationService(messages, localizer);
        var search = new TextBox { Text = "بحث اصطناعي محفوظ" };
        var sourceScroll = new ScrollViewer
        {
            Content = new TextBlock { Text = string.Join("\n", Enumerable.Range(1, 120).Select(i => "سطر اصطناعي " + i)), FontSize = 18 },
        };
        var source = new DockPanel();
        DockPanel.SetDock(search, Dock.Top);
        source.Children.Add(search);
        source.Children.Add(sourceScroll);
        navigation.RegisterFactory("students-list", () => source);
        using var shell = new ShellViewModel(new PageRegistry(), navigation, messages, new ThemeManager(), localizer,
            new CommandErrorSink(messages, localizer), new AllModulesAvailable(), role: "admin", documentPreview: service);
        var owner = new ShellWindow(documents: service)
        {
            Title = "Synthetic inline PDF integration proof", DataContext = shell, ShowInTaskbar = _interactive,
        };
        app.MainWindow = owner;
        owner.Show();
        await shell.NavigateCommand.ExecuteAsync("students-list");
        await Dispatcher.Yield(DispatcherPriority.ContextIdle);
        sourceScroll.ScrollToVerticalOffset(240);
        await Dispatcher.Yield(DispatcherPriority.ContextIdle);
        double savedScroll = sourceScroll.VerticalOffset;
        PdfPreviewRequest first;
        if (_longViewer)
        {
            var longDocument = new StudentListPdfDocument(Metadata("students", 2000), Enumerable.Range(1, 2000)
                .Select(index => new StudentPdfRow($"D13{index:D7}",
                    string.Join(" ", Enumerable.Repeat("تلميذ تجريبي عبد الرحمان", 6)).PadRight(169, 'م'), "3APIC-1", "ذكر", "2011-03-15")).ToImmutableArray());
            first = new(longDocument.Metadata, longDocument, longDocument.InputSize);
        }
        else
        {
            var timetable = Timetable(TimetableOutputKind.Teacher);
            first = new(timetable.Metadata, timetable, timetable.InputSize);
        }
        using var pageToken = new CancellationTokenSource();
        Check(await service.TryOpenPreviewAsync(first, pageToken.Token) == PreviewAdmission.Accepted, "accept ownership");
        var window = (PdfPreviewView)service.ActivePreview!;
        Check(app.Windows.Count == 1 && service.IsPreviewVisible, "preview uses the existing shell without a second window");
        var second = Timetable(TimetableOutputKind.Room);
        Check(await service.TryOpenPreviewAsync(new(second.Metadata, second, second.InputSize)) == PreviewAdmission.AlreadyOpen, "single session while preparing");
        pageToken.Cancel();
        await window.Preparation.WaitAsync(TimeSpan.FromSeconds(45));
        Check(window.SaveButton.IsEnabled && window.RetainedOutput is not null, "page cancellation after ownership does not stop preview");
        Check(window.DocumentTitle.Text == first.Metadata.Title, "second document did not replace first");
        Check(ReferenceEquals(owner.PageContent.Content, source) && !source.IsVisible, "source page stays attached and hidden during preview");
        var view = (WebView2)window.BrowserHost.Content;
        if (_crashChild)
        {
            Console.WriteLine("[LEASE]" + view.CoreWebView2.Environment.UserDataFolder);
            await Task.Delay(Timeout.InfiniteTimeSpan);
        }
        Check(view.CoreWebView2.Settings.HiddenPdfToolbarItems.HasFlag(CoreWebView2PdfToolbarItems.Print | CoreWebView2PdfToolbarItems.Save | CoreWebView2PdfToolbarItems.SaveAs), "hidden PDF toolbar routes configured");
        if (_interactive)
        {
            var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            owner.Closing += (_, _) => service.BeginClose();
            owner.Closed += (_, _) => exited.TrySetResult();
            Console.WriteLine("[INTERACTIVE] READY — synthetic data only; close this test window to finish.");
            await exited.Task;
            await service.CloseAsync();
            return;
        }
        RetainedPdf retained = window.RetainedOutput!;
        string copy = Path.Combine(OutputRoot, "reviewed-copy.pdf");
        var save = PdfSaveWriter.Save(retained, new(copy, File.Exists(copy) ? DestinationPolicy.ConfirmedReplacement : DestinationPolicy.NewTarget), default);
        using (Stream stream = retained.Open())
        {
            Check(save.Status == SaveStatus.Committed && SHA256.HashData(stream).SequenceEqual(SHA256.HashData(File.ReadAllBytes(copy))), "saved reviewed bytes are equal");
        }
        await VerifyRangeBridgeAsync(view.CoreWebView2, retained);
        await Task.Delay(5000);
        var chrome = new RenderTargetBitmap((int)owner.ActualWidth, (int)owner.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        chrome.Render(owner);
        var chromeEncoder = new PngBitmapEncoder();
        chromeEncoder.Frames.Add(BitmapFrame.Create(chrome));
        using (var chromeFile = File.Create(Path.Combine(OutputRoot, "inline-shell-chrome.png")))
        {
            chromeEncoder.Save(chromeFile);
        }
        MeasureViewer(view.CoreWebView2, retained.Length);
        using (var capture = File.Create(Path.Combine(OutputRoot, "actual-preview.png")))
        {
            await view.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, capture);
        }
        uint browserPid = view.CoreWebView2.BrowserProcessId;
        Check(view.CoreWebView2.Environment.GetProcessInfos().Any(process => process.ProcessId == browserPid), "crash target belongs to this dedicated environment");
        var failed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        view.CoreWebView2.ProcessFailed += (_, _) => failed.TrySetResult();
        using (var browser = Process.GetProcessById(checked((int)browserPid)))
        {
            Check(browser.ProcessName == "msedgewebview2", "verified synthetic browser process");
            browser.Kill();
        }
        await failed.Task.WaitAsync(TimeSpan.FromSeconds(15));
        Check(!window.SaveButton.IsEnabled && ReferenceEquals(retained, window.RetainedOutput), "viewer crash disables save and preserves reviewed bytes");
        await window.RetryViewerAsync();
        Check(window.SaveButton.IsEnabled && ReferenceEquals(retained, window.RetainedOutput), "viewer retry reuses retained bytes after releasing failed group");
        window.ReturnButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(window.IsClosing && !service.IsPreviewVisible, "return begins closure instead of retaining a hidden ready session");
        await Dispatcher.Yield(DispatcherPriority.ContextIdle);
        Check(ReferenceEquals(owner.PageContent.Content, source) && source.IsVisible
            && search.Text == "بحث اصطناعي محفوظ" && savedScroll > 0 && Math.Abs(sourceScroll.VerticalOffset - savedScroll) < 1,
            "return preserves the source view, search and scroll position");
        await service.CloseAsync();
        Check(service.ActivePreview is null && app.Windows.Count == 1, "actual viewer released and inline view removed");
        Check(File.Exists(copy), "profile cleanup preserves exported PDF");

        Check(await service.TryOpenPreviewAsync(new(second.Metadata, second, second.InputSize)) == PreviewAdmission.Accepted,
            "a fresh document is accepted after returning");
        var ownerPreview = (PdfPreviewView)service.ActivePreview!;
        await ownerPreview.Preparation.WaitAsync(TimeSpan.FromSeconds(45));
        session.SignIn(new SessionUser(1, "synthetic", null, "admin"));
        Check(ownerPreview.IsClosing && !service.IsPreviewVisible, "owner change hides and closes the old preview");
        await service.CloseAsync();

        await VerifySealLifecycleAsync(service);

        using var started = new ManualResetEventSlim();
        using var continueGeneration = new ManualResetEventSlim();
        var blocking = new BlockingDocument(first.Document, started, continueGeneration);
        Check(await service.TryOpenPreviewAsync(first with { Document = blocking }) == PreviewAdmission.Accepted, "admission after release");
        await Task.Run(() => { if (!started.Wait(TimeSpan.FromSeconds(30))) throw new TimeoutException(); });
        Task closing = service.CloseAsync();
        Check(await service.TryOpenPreviewAsync(new(second.Metadata, second, second.InputSize)) == PreviewAdmission.Closing, "admission stays closed during generation cancellation");
        continueGeneration.Set();
        await closing;
        Check(blocking.Calls == 1 && service.ActivePreview is null, "late generator result suppressed and single generation released");
        Check(await service.TryOpenPreviewAsync(first) == PreviewAdmission.Accepted, "early-close session admitted");
        service.BeginClose();
        await service.CloseAsync();
        Check(service.ActivePreview is null && !service.IsPreviewVisible, "close before the inline view loads releases admission");
        await VerifyAppCrashCleanupAsync();
        owner.Close();
        Console.WriteLine("[PASS] Actual production layouts, retained save, admission, viewer and late-generation closure.");
    }

    private static async Task VerifySealLifecycleAsync(DocumentOutputService service)
    {
        var pixels = Enumerable.Repeat((byte)180, 16 * 16 * 4).ToArray();
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(BitmapSource.Create(16, 16, 96, 96, PixelFormats.Bgra32, null, pixels, 64)));
        using var image = new MemoryStream();
        png.Save(image);
        var metadata = Metadata("students", 1) with
        {
            Branding = new DocumentBrandingSnapshot
            {
                SchoolName = "مؤسسة اختبار اصطناعية", DocumentSchoolYear = "2024/2025",
                SealBytes = image.ToArray().ToImmutableArray(),
            },
        };
        var document = new StudentListPdfDocument(metadata, [new("SYN001", "تلميذ اصطناعي", "1AS-1", "ذكر", "2010-01-01")]);
        using var probe = new SealGenerationProbe();
        var measuredDocument = new MeasuredSealDocument(document, probe);
        Check(await service.TryOpenPreviewAsync(new(metadata, measuredDocument, document.InputSize)) == PreviewAdmission.Accepted,
            "seal document admitted");
        var preview = (PdfPreviewView)service.ActivePreview!;
        await preview.Preparation.WaitAsync(TimeSpan.FromSeconds(45));
        Check(preview.ShowSealCheckBox.IsVisible && preview.ShowSealCheckBox.IsEnabled && probe.Calls == 1,
            "seal choice available after the initial reviewed output");
        var initialView = (WebView2)preview.BrowserHost.Content;
        string initialProfile = Path.GetDirectoryName(initialView.CoreWebView2.Environment.UserDataFolder)!;
        probe.BlockNext();
        preview.ShowSealCheckBox.IsChecked = true;
        Check(!preview.SaveButton.IsEnabled && preview.RetainedOutput is null, "seal selection immediately withdraws the previous output");
        await Task.Run(() => Check(probe.Started.Wait(TimeSpan.FromSeconds(30)), "seal regeneration started"));
        Check(!Directory.Exists(initialProfile), "seal regeneration releases the previous browser group and profile");

        // Crash the new, owned viewer before navigation, reproducing a hidden failed regeneration.
        var regeneratingView = (WebView2)preview.BrowserHost.Content;
        var failed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        regeneratingView.CoreWebView2.ProcessFailed += (_, _) => failed.TrySetResult();
        uint browserPid = regeneratingView.CoreWebView2.BrowserProcessId;
        Check(regeneratingView.CoreWebView2.Environment.GetProcessInfos().Any(process => process.ProcessId == browserPid),
            "seal crash target belongs to the replacement environment");
        using (var browser = Process.GetProcessById(checked((int)browserPid)))
        {
            Check(browser.ProcessName == "msedgewebview2", "verified seal test browser process");
            browser.Kill();
        }
        await failed.Task.WaitAsync(TimeSpan.FromSeconds(15));
        probe.Continue.Set();
        await preview.Preparation.WaitAsync(TimeSpan.FromSeconds(45));
        RetainedPdf sealedOutput = preview.RetainedOutput!;
        Check(sealedOutput is not null && !preview.SaveButton.IsEnabled && preview.RetryButton.IsVisible,
            "failed seal navigation retains only the newly generated output for retry");
        await preview.RetryViewerAsync();
        Check(preview.SaveButton.IsEnabled && preview.BrowserHost.IsVisible && ReferenceEquals(sealedOutput, preview.RetainedOutput)
            && probe.Calls == 2, "seal retry restores a visible viewer with the same bytes and no regeneration");
        SaveAndCheck(sealedOutput!, "seal-on.pdf");
        Check(probe.Calls == 2, "saving the seal variant does not regenerate");

        var sealedView = (WebView2)preview.BrowserHost.Content;
        string sealedProfile = Path.GetDirectoryName(sealedView.CoreWebView2.Environment.UserDataFolder)!;
        preview.ShowSealCheckBox.IsChecked = false;
        await preview.Preparation.WaitAsync(TimeSpan.FromSeconds(45));
        Check(preview.SaveButton.IsEnabled && preview.BrowserHost.IsVisible && probe.Calls == 3
            && !ReferenceEquals(sealedOutput, preview.RetainedOutput) && !Directory.Exists(sealedProfile),
            "removing the seal replaces the reviewed output after releasing its browser group");
        SaveAndCheck(preview.RetainedOutput!, "seal-off.pdf");

        probe.BlockNext();
        preview.ShowSealCheckBox.IsChecked = true;
        await Task.Run(() => Check(probe.Started.Wait(TimeSpan.FromSeconds(30)), "closing test reached seal generation"));
        Task closing = service.CloseAsync();
        Check(!service.IsPreviewVisible && await service.TryOpenPreviewAsync(new(metadata, measuredDocument, document.InputSize)) == PreviewAdmission.Closing,
            "return during seal generation hides preview and keeps admission closed");
        probe.Continue.Set();
        await closing;
        Check(service.ActivePreview is null && probe.Calls == 4, "late seal result is discarded and the session released");
    }

    private static void SaveAndCheck(RetainedPdf pdf, string fileName)
    {
        string destination = Path.Combine(OutputRoot, fileName);
        var saved = PdfSaveWriter.Save(pdf, new(destination,
            File.Exists(destination) ? DestinationPolicy.ConfirmedReplacement : DestinationPolicy.NewTarget), default);
        using Stream stream = pdf.Open();
        Check(saved.Status == SaveStatus.Committed && SHA256.HashData(stream).SequenceEqual(SHA256.HashData(File.ReadAllBytes(destination))),
            "seal variant saved with exactly the reviewed bytes");
    }

    private static async Task GenerateAsync(string id, IDocument document, List<object> metrics)
    {
        int ticks = 0;
        long last = 0, gap = 0;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(25) };
        var clock = Stopwatch.StartNew();
        timer.Tick += (_, _) => { long now = clock.ElapsedMilliseconds; gap = Math.Max(gap, now - last); last = now; ticks++; };
        timer.Start();
        byte[] bytes = await Task.Run(document.GeneratePdf);
        timer.Stop();
        using var process = Process.GetCurrentProcess();
        var retained = new RetainedPdf(bytes);
        string destination = Path.Combine(OutputRoot, id + ".pdf");
        var saved = PdfSaveWriter.Save(retained, new(destination, File.Exists(destination) ? DestinationPolicy.ConfirmedReplacement : DestinationPolicy.NewTarget), default);
        Check(saved.Status == SaveStatus.Committed, id + " generation and save");
        metrics.Add(new { Case = id, Milliseconds = clock.ElapsedMilliseconds, Bytes = bytes.Length, DispatcherTicks = ticks, MaxDispatcherGapMs = gap, WorkingSet = process.WorkingSet64, PeakWorkingSet = process.PeakWorkingSet64, PrivateBytes = process.PrivateMemorySize64 });
        Console.WriteLine($"[BENCH] {id} bytes={bytes.Length} ms={clock.ElapsedMilliseconds} dispatcherTicks={ticks} gapMs={gap}");
    }

    private static async Task VerifyRangeBridgeAsync(CoreWebView2 core, RetainedPdf pdf)
    {
        string uri = core.Source;
        foreach (string header in new[] { "bytes=17-63", "bytes=-32", "bytes=0-" })
        {
            var received = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
            void Response(object? sender, CoreWebView2WebMessageReceivedEventArgs args)
            {
                if (args.Source == uri) { received.TrySetResult(JsonSerializer.Deserialize<JsonElement>(args.WebMessageAsJson)); }
            }
            core.WebMessageReceived += Response;
            try
            {
                string script = "(async () => { try { const r = await fetch(" + JsonSerializer.Serialize(uri)
                    + ", {headers:{Range:" + JsonSerializer.Serialize(header) + "}}); const bytes = await r.arrayBuffer();"
                    + " const hash = Array.from(new Uint8Array(await crypto.subtle.digest('SHA-256', bytes))).map(b => b.toString(16).padStart(2,'0')).join('');"
                    + " window.chrome.webview.postMessage({status:r.status,length:bytes.byteLength,hash}); } catch(e) {window.chrome.webview.postMessage({failed:true});} })()";
                await core.ExecuteScriptAsync(script);
                JsonElement actual = await received.Task.WaitAsync(TimeSpan.FromSeconds(15));
                PdfRangeResponse described = PdfRangeResponse.Describe(header, pdf.Length);
                using Stream slice = pdf.Open((int)described.Offset, (int)described.Count);
                string expectedHash = Convert.ToHexString(SHA256.HashData(slice));
                Check(actual.GetProperty("status").GetInt32() == 206, "actual range response status");
                Check(actual.GetProperty("length").GetInt64() == described.Count
                    && string.Equals(actual.GetProperty("hash").GetString(), expectedHash, StringComparison.OrdinalIgnoreCase),
                    "actual WebView2 range consumes the retained slice");
            }
            finally { core.WebMessageReceived -= Response; }
        }
        var loaded = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Completed(object? sender, CoreWebView2NavigationCompletedEventArgs args) => loaded.TrySetResult(args.IsSuccess);
        core.NavigationCompleted += Completed;
        try
        {
            core.Navigate(uri);
            Check(await loaded.Task.WaitAsync(TimeSpan.FromSeconds(15)), "repeat full request after range requests");
        }
        finally { core.NavigationCompleted -= Completed; }
    }

    private static async Task VerifyAppCrashCleanupAsync()
    {
        var start = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
        };
        start.ArgumentList.Add(typeof(Program).Assembly.Location);
        start.ArgumentList.Add("--crash-child");
        using var child = Process.Start(start)!;
        try
        {
            string? browserData = null;
            for (int line = 0; line < 20; line++)
            {
                string? text = await child.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(30));
                if (text is null) { throw new InvalidOperationException("Crash child ended before viewer initialization."); }
                if (text.StartsWith("[LEASE]", StringComparison.Ordinal)) { browserData = text[7..]; break; }
            }
            string profile = Path.GetDirectoryName(browserData!)!;
            Check(Path.GetDirectoryName(profile) == BrowserProfileLease.LocalRoot
                && Guid.TryParseExact(Path.GetFileName(profile), "N", out _), "crash profile is under the owned root");
            BrowserProfileLease.CleanupInactive();
            Check(Directory.Exists(profile), "another live app instance retains its profile lease");
            // Only the child process created by this proof is terminated.
            child.Kill();
            await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
            for (int retry = 0; retry < 30 && Directory.Exists(profile); retry++)
            {
                BrowserProfileLease.CleanupInactive();
                await Task.Delay(500);
            }
            Check(!Directory.Exists(profile), "app crash releases browser group and verified stale profile is cleaned");
        }
        finally
        {
            if (!child.HasExited) { child.Kill(); await child.WaitForExitAsync(); }
        }
    }

    private static void MeasureViewer(CoreWebView2 core, int retainedBytes)
    {
        var samples = new List<object>();
        foreach (var owned in core.Environment.GetProcessInfos())
        {
            using var process = Process.GetProcessById(owned.ProcessId);
            samples.Add(new { Kind = owned.Kind.ToString(), WorkingSet = process.WorkingSet64,
                PrivateBytes = process.PrivateMemorySize64, PeakWorkingSet = process.PeakWorkingSet64 });
        }
        using var app = Process.GetCurrentProcess();
        var metrics = new { LongDocument = _longViewer, RetainedBytes = retainedBytes,
            OS = Environment.OSVersion.VersionString, Framework = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription,
            Runtime = core.Environment.BrowserVersionString,
            BrowserSamples = samples, AppWorkingSet = app.WorkingSet64, AppPrivateBytes = app.PrivateMemorySize64,
            AppPeakWorkingSet = app.PeakWorkingSet64 };
        File.WriteAllText(Path.Combine(OutputRoot, _longViewer ? "long-viewer-metrics.json" : "viewer-metrics.json"),
            JsonSerializer.Serialize(metrics, new JsonSerializerOptions { WriteIndented = true }));
    }

    private static PdfDocumentMetadata Metadata(string kind, int count) => new()
    {
        Kind = kind, Title = kind == "students" ? "لائحة التلاميذ" : "قائمة الأساتذة", SchoolYear = "2024/2025",
        Context = "بيانات اصطناعية — جميع الصفوف المصفاة", CapturedAt = DateTimeOffset.Now,
        RowCount = count, SuggestedFileName = kind + ".pdf",
    };

    private static TimetablePdfDocument Timetable(TimetableOutputKind kind, bool empty = false)
    {
        ImmutableArray<TimetablePdfActivity> activities = empty || kind == TimetableOutputKind.Redistribution ? [] :
        [
            new("a", "أستاذ تجريبي", "الرياضيات", "3APIC-1:G1", "R1", TimetableDays.Monday, DayPeriod.Morning, 1, 2, true, ["3APIC-1"], ["3APIC-1:G1"]),
            new("b", "أستاذ تجريبي", "الفيزياء", "3APIC-1:G2", "R2", TimetableDays.Monday, DayPeriod.Morning, 1, 1, true, ["3APIC-1"], ["3APIC-1:G2"]),
            new("c", "أستاذ تجريبي", "العلوم", "3APIC-1", "R1", TimetableDays.Tuesday, DayPeriod.Afternoon, 3, 2, false, ["3APIC-1"], ["3APIC-1"]),
        ];
        var rows = empty || kind != TimetableOutputKind.Redistribution ? ImmutableArray<TimetablePdfRedistributionRow>.Empty : Enumerable.Range(1, 60)
            .Select(i => new TimetablePdfRedistributionRow("3APIC-" + i, "رياضيات", "أستاذ حالي تجريبي", "أستاذ مقترح تجريبي", 4, ["الإثنين ص1", "الخميس م3"])).ToImmutableArray();
        return new(new("2024/2025", "الثانوي الإعدادي", kind, "مورد تجريبي", true, DateTimeOffset.Now,
            activities, rows, new(activities.Length + rows.Length, 15000)), "نطاق اختبار اصطناعي");
    }

    private static void Check(bool condition, string scenario)
    {
        if (!condition) { Console.Error.WriteLine("[CHECK FAILED] " + scenario); throw new InvalidOperationException("Integration check failed."); }
        Console.WriteLine("[OK] " + scenario);
    }

    private sealed class BlockingDocument(IDocument inner, ManualResetEventSlim started, ManualResetEventSlim proceed) : IDocument
    {
        internal int Calls;
        public void Compose(IDocumentContainer container)
        {
            Interlocked.Increment(ref Calls);
            started.Set();
            if (!proceed.Wait(TimeSpan.FromSeconds(30))) { throw new TimeoutException(); }
            inner.Compose(container);
        }
    }

    private sealed class SealGenerationProbe : IDisposable
    {
        internal int Calls;
        private int _blockNext;
        internal ManualResetEventSlim Started { get; } = new();
        internal ManualResetEventSlim Continue { get; } = new();
        internal void BlockNext() { Started.Reset(); Continue.Reset(); Interlocked.Exchange(ref _blockNext, 1); }
        internal void BeforeGeneration()
        {
            Interlocked.Increment(ref Calls);
            if (Interlocked.Exchange(ref _blockNext, 0) == 0) { return; }
            Started.Set();
            if (!Continue.Wait(TimeSpan.FromSeconds(30))) { throw new TimeoutException(); }
        }
        public void Dispose() { Started.Dispose(); Continue.Dispose(); }
    }

    private sealed class MeasuredSealDocument(ISealToggleablePdfDocument inner, SealGenerationProbe probe) : ISealToggleablePdfDocument
    {
        public PdfDocumentMetadata Metadata => inner.Metadata;
        public bool CanToggleSeal => inner.CanToggleSeal;
        public ISealToggleablePdfDocument WithSeal(bool showSeal) => new MeasuredSealDocument(inner.WithSeal(showSeal), probe);
        public void Compose(IDocumentContainer container) { probe.BeforeGeneration(); inner.Compose(container); }
    }

    private sealed class AllModulesAvailable : IModuleAvailability
    {
        public bool IsAvailable(Type port) => true;
    }
}
