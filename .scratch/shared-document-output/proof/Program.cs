using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using QuestPDF.Drawing;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace PdfPreviewProof;

public static class Program
{
    private static bool _interactive;
    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Contains("--storage-only", StringComparer.Ordinal)) { StorageProofChecks.Run(new RetainedPdf(Enumerable.Range(0, 256).Select(i => (byte)i).ToArray())); return 0; }
        QuestPDF.Settings.License = LicenseType.Community;
        _interactive = args.Contains("--interactive", StringComparer.Ordinal);

        if (args.Contains("--init-only", StringComparer.Ordinal))
        {
            try
            {
                foreach (var candidate in new[]
                {
                    Path.Combine(Path.GetTempPath(), "QuestPDF", "temp"),
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "QuestPDF", "temp"),
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "QuestPDF", "temp")
                })
                {
                    try
                    {
                        Directory.CreateDirectory(candidate);
                        var probe = Path.Combine(candidate, Path.GetRandomFileName());
                        using (var file = File.Create(probe)) file.WriteByte(123);
                        File.Delete(probe);
                        Console.WriteLine("[INIT] Temporary-storage candidate writable.");
                    }
                    catch (Exception probeError)
                    {
                        Console.WriteLine($"[INIT] Temporary-storage candidate: {probeError.GetType().Name} 0x{probeError.HResult:X8}");
                    }
                }
                System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(typeof(GenerateExtensions).TypeHandle);
                Console.WriteLine("[INIT] QuestPDF generation initializer succeeded.");
                return 0;
            }
            catch (Exception ex)
            {
                for (Exception? error = ex; error is not null; error = error.InnerException)
                {
                    Console.Error.WriteLine($"[INIT] {error.GetType().FullName} HResult=0x{error.HResult:X8}");
                    foreach (var frame in new StackTrace(error).GetFrames())
                    {
                        var method = frame.GetMethod();
                        Console.Error.WriteLine($"[INIT] {method?.DeclaringType?.FullName}.{method?.Name}");
                    }
                }
                return 1;
            }
        }

        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        int exitCode = 0;

        app.Startup += async (_, _) =>
        {
            try
            {
                await RunProofAsync();
            }
            catch (Exception ex)
            {
                for (Exception? error = ex; error is not null; error = error.InnerException) Console.Error.WriteLine($"[FAIL] {error.GetType().FullName} HResult=0x{error.HResult:X8} Initializer={(error as TypeInitializationException)?.TypeName}");
                exitCode = 1;
            }
            finally
            {
                app.Shutdown(exitCode);
            }
        };

        return app.Run();
    }

    private static async Task RunProofAsync()
    {
        Console.WriteLine("=== 1. Environment & Evergreen WebView2 Preflight (D1) ===");
        Console.WriteLine($"OS: {RuntimeInformation.OSDescription} ({RuntimeInformation.ProcessArchitecture})");
        Console.WriteLine($"DOTNET: {RuntimeInformation.FrameworkDescription}");
        Console.WriteLine($"QuestPDF: {typeof(Document).Assembly.GetName().Version}");
        Console.WriteLine($"WebView2 SDK: {typeof(CoreWebView2Environment).Assembly.GetName().Version}");

        string? evergreenVersion = null;
        try
        {
            evergreenVersion = CoreWebView2Environment.GetAvailableBrowserVersionString();
            Console.WriteLine($"[OK] Evergreen Runtime detected: {evergreenVersion}");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[FAIL] Evergreen Runtime missing: {ex.GetType().Name}: {ex.GetType().Name}");
            throw;
        }

        // Probe missing runtime exception type
        try
        {
            string fakeDir = Path.Combine(Path.GetTempPath(), "missing-wv2-" + Guid.NewGuid().ToString("N"));
            _ = CoreWebView2Environment.GetAvailableBrowserVersionString(fakeDir);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[OK] Missing runtime exception type: {ex.GetType().Name} (HResult=0x{ex.HResult:X8})");
        }

        Console.WriteLine("\n=== 2. WPF Resource Font Registration from Pencil2.UI ===");
        Assembly uiAsm = typeof(Pencil2.UI.Icons).Assembly;
        Console.WriteLine($"Loaded UI assembly: {uiAsm.FullName}");
        string[] fontFiles =
        [
            "Fonts/IBMPlexSansArabic-Regular.ttf",
            "Fonts/IBMPlexSansArabic-SemiBold.ttf",
            "Fonts/IBMPlexSansArabic-Bold.ttf",
            "Fonts/NotoKufiArabic-SemiBold.ttf",
            "Fonts/NotoKufiArabic-Bold.ttf",
        ];

        foreach (string rel in fontFiles)
        {
            Uri uri = new($"pack://application:,,,/Pencil2.UI;component/{rel}", UriKind.Absolute);
            var streamInfo = Application.GetResourceStream(uri)
                ?? throw new InvalidOperationException($"Missing WPF resource: {uri}");
            using Stream s = streamInfo.Stream;
            FontManager.RegisterFontFromStream(s);
            Console.WriteLine($"[OK] Registered font from WPF resource: {rel} ({s.Length:N0} bytes)");
        }

        Console.WriteLine("\n=== 4. QuestPDF Generation Benchmarks (Students Portrait, Teachers Landscape, Timetable Landscape) ===");
        byte[] smallStudentPdf = Benchmark("Students-25 (Portrait)", () => BuildStudentsPortraitPdf(25));
        byte[] medStudentPdf = Benchmark("Students-150 (Portrait)", () => BuildStudentsPortraitPdf(150));
        byte[] largeStudentPdf = Benchmark("Students-2000 (Portrait)", () => BuildStudentsPortraitPdf(2000));
        byte[] teachersPdf = Benchmark("Teachers-120 (Landscape)", () => BuildTeachersLandscapePdf(120));
        byte[] timetablePdf = Benchmark("Timetable-ConflictIndicator (Landscape)", BuildTimetableLandscapePdf);
        byte[] redistPdf = Benchmark("Redistribution-60 (Landscape)", () => BuildRedistributionLandscapePdf(60));
        byte[] emptyRedistPdf = Benchmark("Redistribution-0 (HeaderOnly)", () => BuildRedistributionLandscapePdf(0));

        VerifyRanges();
        StorageProofChecks.Run(new RetainedPdf(largeStudentPdf));

        Console.WriteLine("\n=== 5. F1/V2 WebView2 In-Memory Resource Serving & P1 Cleanup Cycles ===");
        string proofRoot = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Pencil2", "PreviewProof", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(proofRoot);

        try
        {
            if (_interactive)
            {
                await TestWebView2CycleAsync("Interactive-Students150", medStudentPdf, proofRoot);
                return;
            }
            await TestWebView2CycleAsync("Cycle1-Students150", medStudentPdf, proofRoot);
            await TestWebView2CycleAsync("Cycle2-Timetable", timetablePdf, proofRoot);
            await TestWebView2CycleAsync("Cycle3-Students2000", largeStudentPdf, proofRoot);
        }
        finally
        {
            try
            {
                if (Directory.Exists(proofRoot) && !Directory.EnumerateFileSystemEntries(proofRoot).Any())
                {
                    Directory.Delete(proofRoot);
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[NOTE] Proof root cleanup deferred: {ex.GetType().Name}");
            }
        }
    }

    private static async Task TestWebView2CycleAsync(string label, byte[] pdfBytes, string proofRoot)
    {
        Console.WriteLine($"\n--- {label} ({pdfBytes.Length:N0} bytes) ---");
        string sessionId = Guid.NewGuid().ToString("N");
        string udf = Path.Combine(proofRoot, sessionId);
        Directory.CreateDirectory(udf);
        string targetUrl = $"https://preview.pencil2.invalid/{sessionId}/document.pdf";
        var retainedPdf = new RetainedPdf(pdfBytes);

        var swInit = Stopwatch.StartNew();
        var window = new Window
        {
            Title = $"Proof - {label}",
            Width = 1024,
            Height = 768,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            ShowInTaskbar = false,
            Visibility = Visibility.Hidden
        };
        var webView = new WebView2();
        window.Content = webView;
        var windowClosed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        window.Closed += (_, _) => windowClosed.TrySetResult();
        CoreWebView2Environment? env = null;
        var activeStreams = new List<Stream>();
        var browserExitedTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            window.Show();

            env = await CoreWebView2Environment.CreateAsync(browserExecutableFolder: null, userDataFolder: udf);
            env.BrowserProcessExited += (_, e) =>
            {
                Console.WriteLine($"[EVENT] BrowserProcessExited: PID={e.BrowserProcessId}, Kind={e.BrowserProcessExitKind}");
                browserExitedTcs.TrySetResult(true);
            };
            await webView.EnsureCoreWebView2Async(env);
            swInit.Stop();

            var core = webView.CoreWebView2;
            uint browserPid = core.BrowserProcessId;
            Console.WriteLine($"[OK] Env+CoreWebView2 initialized in {swInit.ElapsedMilliseconds} ms (BrowserPID={browserPid})");

            // Configure locked-down settings
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.AreBrowserAcceleratorKeysEnabled = false;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.HiddenPdfToolbarItems =
                CoreWebView2PdfToolbarItems.Print |
                CoreWebView2PdfToolbarItems.Save |
                CoreWebView2PdfToolbarItems.SaveAs;

            Console.WriteLine($"[OK] HiddenPdfToolbarItems={core.Settings.HiddenPdfToolbarItems}, ContextMenus={core.Settings.AreDefaultContextMenusEnabled}, AccelKeys={core.Settings.AreBrowserAcceleratorKeysEnabled}");

            int requestCount = 0;
            int rangeRequestCount = 0;
            core.ProcessFailed += (_, e) => Console.WriteLine($"[EVENT] ProcessFailed: {e.ProcessFailedKind}, Reason={e.Reason}");

            core.AddWebResourceRequestedFilter($"https://preview.pencil2.invalid/{sessionId}/*", CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += (_, e) =>
            {
                requestCount++;
                string method = e.Request.Method;
                string uri = e.Request.Uri;
                string? rangeHeader = null;
                if (e.Request.Headers.Contains("Range"))
                    rangeHeader = e.Request.Headers.GetHeader("Range");

                Console.WriteLine($"[REQ #{requestCount}] Method={method}, RangePresent={rangeHeader is not null}, ResourceContext={e.ResourceContext}");

                if (!string.Equals(uri, targetUrl, StringComparison.Ordinal))
                {
                    e.Response = env.CreateWebResourceResponse(null, 404, "Not Found", "");
                    return;
                }
                if (!string.Equals(method, "GET", StringComparison.Ordinal))
                {
                    e.Response = env.CreateWebResourceResponse(null, 405, "Method Not Allowed", "Allow: GET");
                    return;
                }

                if (rangeHeader is not null && TryParseByteRange(rangeHeader, pdfBytes.Length, out long start, out long end))
                {
                    rangeRequestCount++;
                    int length = (int)(end - start + 1);
                    var sliceStream = retainedPdf.Open((int)start, length);
                    activeStreams.Add(sliceStream);
                    string headers =
                        "Content-Type: application/pdf\r\n" +
                        $"Content-Length: {length}\r\n" +
                        $"Content-Range: bytes {start}-{end}/{pdfBytes.Length}\r\n" +
                        "Accept-Ranges: bytes\r\n" +
                        "Content-Disposition: inline\r\n" +
                        "Cache-Control: no-store, no-cache, max-age=0";
                    e.Response = env.CreateWebResourceResponse(sliceStream, 206, "Partial Content", headers);
                }
                else if (rangeHeader is not null)
                {
                    e.Response = env.CreateWebResourceResponse(null, 416, "Range Not Satisfiable", $"Content-Range: bytes */{pdfBytes.Length}");
                }
                else
                {
                    var fullStream = retainedPdf.Open();
                    activeStreams.Add(fullStream);
                    string headers =
                        "Content-Type: application/pdf\r\n" +
                        $"Content-Length: {pdfBytes.Length}\r\n" +
                        "Accept-Ranges: bytes\r\n" +
                        "Content-Disposition: inline\r\n" +
                        "Cache-Control: no-store, no-cache, max-age=0";
                    e.Response = env.CreateWebResourceResponse(fullStream, 200, "OK", headers);
                }
            };

            core.NavigationStarting += (_, e) =>
            {
                if (!string.Equals(e.Uri, targetUrl, StringComparison.Ordinal))
                {
                    Console.WriteLine("[BLOCKED] NavigationStarting");
                    e.Cancel = true;
                }
            };
            core.NewWindowRequested += (_, e) =>
            {
                Console.WriteLine("[BLOCKED] NewWindowRequested");
                e.Handled = true;
            };
            core.DownloadStarting += (_, e) =>
            {
                Console.WriteLine("[BLOCKED] DownloadStarting");
                e.Cancel = true;
            };

            var navTcs = new TaskCompletionSource<(bool IsSuccess, CoreWebView2WebErrorStatus Status, int HttpStatus)>();
            core.NavigationCompleted += (_, e) =>
            {
                navTcs.TrySetResult((e.IsSuccess, e.WebErrorStatus, e.HttpStatusCode));
            };

            var swNav = Stopwatch.StartNew();
            core.Navigate(targetUrl);
            var navResult = await navTcs.Task.WaitAsync(TimeSpan.FromSeconds(15));
            swNav.Stop();
            if (!navResult.IsSuccess || navResult.HttpStatus != 200 || requestCount == 0)
                throw new InvalidOperationException("Synthetic PDF navigation or delivery failed.");
            Console.WriteLine($"[OK] NavigationCompleted in {swNav.ElapsedMilliseconds} ms: IsSuccess={navResult.IsSuccess}, WebError={navResult.Status}, HttpStatus={navResult.HttpStatus}, Requests={requestCount}, RangeRequests={rangeRequestCount}");

            // Let PDF viewer settle briefly so we measure PDFium/renderer memory and check if any async range requests follow
            // This delay only schedules an evidence capture; it is not a Ready signal.
            await Task.Delay(5000);
            var captureRoot = Path.Combine(AppContext.BaseDirectory, "captures");
            Directory.CreateDirectory(captureRoot);
            using (var capture = File.Create(Path.Combine(captureRoot, label + ".png")))
                await core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, capture);
            long browserWorkingSet = 0;
            long browserPrivate = 0;
            var ownedProcesses = env.GetProcessInfos();
            foreach (var ownedProcess in ownedProcesses)
            {
                try
                {
                    using var browserProcess = Process.GetProcessById(ownedProcess.ProcessId);
                    browserWorkingSet += browserProcess.WorkingSet64;
                    browserPrivate += browserProcess.PrivateMemorySize64;
                }
                catch (ArgumentException) { /* Process exited between inventory and sampling. */ }
            }
            using var appProc = Process.GetCurrentProcess();
            Console.WriteLine($"[INFO] Post-settle: Requests={requestCount}, RangeRequests={rangeRequestCount}");
            Console.WriteLine($"[MEM] App WorkingSet={appProc.WorkingSet64 / (1024.0 * 1024.0):F1} MB, Private={appProc.PrivateMemorySize64 / (1024.0 * 1024.0):F1} MB | Owned browser group ({ownedProcesses.Count}) WS={browserWorkingSet / (1024.0 * 1024.0):F1} MB Private={browserPrivate / (1024.0 * 1024.0):F1} MB");
            if (_interactive)
            {
                Console.WriteLine("[UI] Interactive evidence session; close its window to finish cleanup.");
                await windowClosed.Task;
            }

        }
        finally
        {
            var swClose = Stopwatch.StartNew();
            webView.Dispose();
            if (!windowClosed.Task.IsCompleted) window.Close();

            bool exited = env is null;
            try
            {
                if (env is not null)
                    await browserExitedTcs.Task.WaitAsync(TimeSpan.FromSeconds(10));
                exited = true;
            }
            catch (TimeoutException)
            {
                Console.WriteLine("[WARN] BrowserProcessExited timed out after 10s");
            }

            var swExitMs = swClose.ElapsedMilliseconds;

            // Try deleting UDF with short bounded retry
            if (!exited)
            {
                // Stop the entire experiment: no following cycle may accumulate a
                // browser group while this environment still owns response streams.
                throw new InvalidOperationException("Browser release unconfirmed; further admission blocked.");
            }
            foreach (var responseStream in activeStreams) responseStream.Dispose();
            activeStreams.Clear();
            ValidateOwnedProfile(proofRoot, udf);
            bool deleted = false;
            Exception? lastDeleteEx = null;
            for (int attempt = 1; attempt <= 10; attempt++)
            {
                try
                {
                    if (exited && Directory.Exists(udf))
                    {
                        Directory.Delete(udf, recursive: true);
                    }
                    deleted = !Directory.Exists(udf);
                    if (deleted)
                    {
                        Console.WriteLine($"[OK] P1 UDF deleted on attempt {attempt} ({swClose.ElapsedMilliseconds} ms total close+cleanup; exit={exited} at {swExitMs} ms)");
                        break;
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    lastDeleteEx = ex;
                    await Task.Delay(100);
                }
            }

            if (!deleted)
            {
                Console.WriteLine($"[WARN] P1 UDF delete incomplete after 10 attempts ({swClose.ElapsedMilliseconds} ms): {lastDeleteEx?.GetType().Name}");
            }
        }
    }

    private static void ValidateOwnedProfile(string proofRoot, string profile)
    {
        string ownedRoot = Path.GetFullPath(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Pencil2", "PreviewProof"));
        string resolvedRoot = Path.GetFullPath(proofRoot);
        string resolvedProfile = Path.GetFullPath(profile);
        if (!string.Equals(Path.GetDirectoryName(resolvedRoot), ownedRoot, StringComparison.OrdinalIgnoreCase)
            || !Guid.TryParseExact(Path.GetFileName(resolvedRoot), "N", out _)
            || !string.Equals(Path.GetDirectoryName(resolvedProfile), resolvedRoot, StringComparison.OrdinalIgnoreCase)
            || !Guid.TryParseExact(Path.GetFileName(resolvedProfile), "N", out _))
            throw new InvalidOperationException("Profile ownership could not be verified.");

        for (var ancestor = new DirectoryInfo(resolvedProfile); ancestor is not null; ancestor = ancestor.Parent)
            if ((ancestor.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException("Reparse path is excluded from cleanup.");

        var pending = new Stack<string>();
        pending.Push(resolvedProfile);
        while (pending.TryPop(out string? directory))
        {
            foreach (string entry in Directory.EnumerateFileSystemEntries(directory))
            {
                var attributes = File.GetAttributes(entry);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidOperationException("Reparse entry is excluded from cleanup.");
                if ((attributes & FileAttributes.Directory) != 0) pending.Push(entry);
            }
        }
    }

    private static void VerifyRanges()
    {
        (string Header, bool Valid, long Start, long End)[] cases =
        [
            ("bytes=0-9", true, 0, 9), ("bytes=5-", true, 5, 9),
            ("bytes=-3", true, 7, 9), ("bytes=-30", true, 0, 9),
            ("bytes=8-99", true, 8, 9), ("bytes=10-", false, 0, 0),
            ("bytes=-0", false, 0, 0), ("bytes=4-3", false, 0, 0),
            ("bytes=0-1,4-5", false, 0, 0), ("items=0-1", false, 0, 0)
        ];
        foreach (var test in cases)
        {
            bool valid = TryParseByteRange(test.Header, 10, out long start, out long end);
            if (valid != test.Valid || (valid && (start != test.Start || end != test.End)))
                throw new InvalidOperationException("Synthetic range verification failed.");
        }
        Console.WriteLine($"[OK] {cases.Length} synthetic range cases passed; these are not viewer traces.");
    }

    private static bool TryParseByteRange(string header, long totalLength, out long start, out long end)
    {
        start = 0;
        end = totalLength - 1;
        if (!header.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        string spec = header[6..].Trim();
        int comma = spec.IndexOf(',');
        if (comma >= 0)
        {
            return false; // multi-range not expected; log if seen!
        }
        int dash = spec.IndexOf('-');
        if (dash < 0)
        {
            return false;
        }
        string left = spec[..dash].Trim();
        string right = spec[(dash + 1)..].Trim();
        if (left.Length == 0 && right.Length > 0)
        {
            if (!long.TryParse(right, NumberStyles.Integer, CultureInfo.InvariantCulture, out long suffix) || suffix <= 0)
                return false;
            start = Math.Max(0, totalLength - suffix);
            end = totalLength - 1;
            return start <= end;
        }
        if (!long.TryParse(left, NumberStyles.Integer, CultureInfo.InvariantCulture, out start) || start < 0 || start >= totalLength)
            return false;
        if (right.Length == 0)
        {
            end = totalLength - 1;
            return true;
        }
        if (!long.TryParse(right, NumberStyles.Integer, CultureInfo.InvariantCulture, out end) || end < start)
            return false;
        end = Math.Min(end, totalLength - 1);
        return true;
    }

    private static byte[] Benchmark(string name, Func<byte[]> action)
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        long memBefore = GC.GetTotalMemory(true);
        var sw = Stopwatch.StartNew();
        byte[] bytes = action();
        sw.Stop();
        long memAfter = GC.GetTotalMemory(false);
        using var proc = Process.GetCurrentProcess();
        Console.WriteLine($"[BENCH] {name,-34} | {sw.ElapsedMilliseconds,5} ms | {bytes.Length,10:N0} B | GC delta {(memAfter - memBefore) / 1024.0:F0} KB | WS {proc.WorkingSet64 / (1024.0 * 1024.0):F1} MB");
        return bytes;
    }

    private static byte[] BuildStudentsPortraitPdf(int count)
    {
        var doc = Document.Create(container =>
        {
            container.Page(page =>
            {
                page.Size(PageSizes.A4);
                page.Margin(12, Unit.Millimetre);
                page.PageColor(Colors.White);
                page.DefaultTextStyle(s => s.FontFamily("IBM Plex Sans Arabic").FontSize(9).FontColor(Colors.Black).DirectionFromRightToLeft());
                page.ContentFromRightToLeft();

                page.Header().Column(col =>
                {
                    col.Item().AlignCenter().Text("لائحة التلاميذ").FontSize(16).Bold();
                    col.Item().AlignCenter().Text($"السنة الدراسية: 2026/2027 — العدد: {count}").FontSize(10);
                    col.Item().PaddingBottom(6);
                });

                page.Content().Table(table =>
                {
                    table.ColumnsDefinition(cols =>
                    {
                        cols.ConstantColumn(28);
                        cols.ConstantColumn(82);
                        cols.RelativeColumn(2.4f);
                        cols.ConstantColumn(75);
                        cols.ConstantColumn(50);
                        cols.ConstantColumn(75);
                    });

                    table.Header(h =>
                    {
                        foreach (string title in new[] { "#", "رمز مسار", "الاسم الكامل", "القسم", "الجنس", "تاريخ الازدياد" })
                        {
                            h.Cell().Border(0.6f).BorderColor(Colors.Grey.Medium).Background(Colors.Grey.Lighten3)
                                .Padding(4).AlignCenter().Text(title).Bold().FontSize(9);
                        }
                    });

                    for (int i = 1; i <= count; i++)
                    {
                        string bg = i % 2 == 0 ? Colors.Grey.Lighten5 : Colors.White;
                        table.Cell().Border(0.5f).BorderColor(Colors.Grey.Lighten2).Background(bg).Padding(3).AlignCenter().Text(i.ToString(CultureInfo.InvariantCulture));
                        table.Cell().Border(0.5f).BorderColor(Colors.Grey.Lighten2).Background(bg).Padding(3).AlignCenter().Text($"\u2066D13{i:D7}\u2069");
                        table.Cell().Border(0.5f).BorderColor(Colors.Grey.Lighten2).Background(bg).Padding(3).AlignRight().Text($"عبد الرحمان الإدريسي العلوي المراكشي رقم {i}");
                        table.Cell().Border(0.5f).BorderColor(Colors.Grey.Lighten2).Background(bg).Padding(3).AlignCenter().Text($"\u20663APIC-{(i % 8) + 1}\u2069");
                        table.Cell().Border(0.5f).BorderColor(Colors.Grey.Lighten2).Background(bg).Padding(3).AlignCenter().Text(i % 2 == 0 ? "أنثى" : "ذكر");
                        table.Cell().Border(0.5f).BorderColor(Colors.Grey.Lighten2).Background(bg).Padding(3).AlignCenter().Text("\u20662011-03-15\u2069");
                    }
                });

                page.Footer().AlignCenter().Text(t =>
                {
                    t.Span("صفحة ");
                    t.CurrentPageNumber();
                    t.Span(" من ");
                    t.TotalPages();
                });
            });
        });

        return doc.GeneratePdf();
    }

    private static byte[] BuildTeachersLandscapePdf(int count)
    {
        var doc = Document.Create(container =>
        {
            container.Page(page =>
            {
                page.Size(PageSizes.A4.Landscape());
                page.Margin(10, Unit.Millimetre);
                page.PageColor(Colors.White);
                page.DefaultTextStyle(s => s.FontFamily("IBM Plex Sans Arabic").FontSize(9).FontColor(Colors.Black).DirectionFromRightToLeft());
                page.ContentFromRightToLeft();

                page.Header().Column(col =>
                {
                    col.Item().AlignCenter().Text("قائمة الأساتذة").FontSize(16).Bold();
                    col.Item().AlignCenter().Text($"السنة الدراسية: 2026/2027 — العدد: {count}").FontSize(10);
                });

                page.Content().Column(col =>
                {
                    int groups = 6;
                    for (int g = 0; g < groups; g++)
                    {
                        col.Item().PaddingTop(6).Text($"المادة: الرياضيات {g + 1}").Bold().FontSize(11);
                        col.Item().Table(table =>
                        {
                            table.ColumnsDefinition(cols =>
                            {
                                cols.ConstantColumn(28);
                                cols.ConstantColumn(65);
                                cols.RelativeColumn(2f);
                                cols.ConstantColumn(85);
                                cols.ConstantColumn(75);
                                cols.ConstantColumn(90);
                                cols.ConstantColumn(50);
                                cols.ConstantColumn(90);
                            });

                            table.Header(h =>
                            {
                                foreach (string title in new[] { "#", "ر.ت", "الاسم الكامل", "الإطار", "الدرجة", "الهاتف", "فائض", "التوقيع" })
                                {
                                    h.Cell().Border(0.6f).BorderColor(Colors.Grey.Medium).Background(Colors.Grey.Lighten3)
                                        .Padding(3).AlignCenter().Text(title).Bold();
                                }
                            });

                            for (int i = 1; i <= count / groups; i++)
                            {
                                table.Cell().Border(0.5f).BorderColor(Colors.Grey.Lighten2).Padding(3).AlignCenter().Text(i.ToString(CultureInfo.InvariantCulture));
                                table.Cell().Border(0.5f).BorderColor(Colors.Grey.Lighten2).Padding(3).AlignCenter().Text($"\u2066{1200000 + g * 100 + i}\u2069");
                                table.Cell().Border(0.5f).BorderColor(Colors.Grey.Lighten2).Padding(3).AlignRight().Text($"الأستاذ محمد العلمي بناني {i}");
                                table.Cell().Border(0.5f).BorderColor(Colors.Grey.Lighten2).Padding(3).AlignCenter().Text("أستاذ التعليم الثانوي");
                                table.Cell().Border(0.5f).BorderColor(Colors.Grey.Lighten2).Padding(3).AlignCenter().Text("الدرجة الأولى");
                                table.Cell().Border(0.5f).BorderColor(Colors.Grey.Lighten2).Padding(3).AlignCenter().Text("\u20660661234567\u2069");
                                table.Cell().Border(0.5f).BorderColor(Colors.Grey.Lighten2).Padding(3).AlignCenter().Text(i % 5 == 0 ? "فائض" : "");
                                table.Cell().Border(0.5f).BorderColor(Colors.Grey.Lighten2).Padding(3).Text("");
                            }
                        });
                    }
                });
            });
        });

        return doc.GeneratePdf();
    }

    private static byte[] BuildTimetableLandscapePdf()
    {
        var doc = Document.Create(container =>
        {
            container.Page(page =>
            {
                page.Size(PageSizes.A4.Landscape());
                page.Margin(10, Unit.Millimetre);
                page.PageColor(Colors.White);
                page.DefaultTextStyle(s => s.FontFamily("IBM Plex Sans Arabic").FontSize(8.5f).FontColor(Colors.Black).DirectionFromRightToLeft());
                page.ContentFromRightToLeft();

                page.Content().Column(col =>
                {
                    col.Item().AlignCenter().Text("الأستاذ(ة): فاطمة الزهراء بنجلون — استعمال الزمن الأسبوعي").FontSize(14).Bold();
                    col.Item().AlignCenter().Text("السنة الدراسية: 2026/2027 — السلك: الثـانوي الإعدادي — مسودة غير محفوظة — إجمالي الحصص: 21 ساعة").FontSize(9.5f);
                    col.Item().PaddingTop(6).Table(table =>
                    {
                        table.ColumnsDefinition(cols =>
                        {
                            cols.ConstantColumn(60);
                            for (int i = 0; i < 4; i++) cols.RelativeColumn(1);
                            cols.ConstantColumn(26);
                            for (int i = 0; i < 4; i++) cols.RelativeColumn(1);
                        });

                        table.Header(h =>
                        {
                            h.Cell().Border(0.6f).Background(Colors.Grey.Lighten3).Padding(3).AlignCenter().Text("اليوم / الفترة").Bold();
                            foreach (var slot in new[] { "08:30-09:30", "09:30-10:30", "10:30-11:30", "11:30-12:30", "الزوال", "14:30-15:30", "15:30-16:30", "16:30-17:30", "17:30-18:30" })
                            {
                                h.Cell().Border(0.6f).Background(Colors.Grey.Lighten3).Padding(3).AlignCenter().Text(slot).Bold();
                            }
                        });

                        string[] days = ["الإثنين", "الثلاثاء", "الأربعاء", "الخميس", "الجمعة", "السبت"];
                        foreach (string day in days)
                        {
                            table.Cell().Border(0.5f).Background(Colors.Grey.Lighten4).Padding(4).AlignCenter().Text(day).Bold();
                            for (int s = 0; s < 4; s++)
                            {
                                string txt = s == 1 ? "الرياضيات | 3APIC-1 | ق12" : "الرياضيات | 3APIC-2 | ق14";
                                table.Cell().Border(0.5f).Background(s == 1 ? "#F8D7DA" : "#FAFCFF").Padding(3).AlignCenter().Column(content =>
                                {
                                    content.Item().Text(txt);
                                    if (s == 1)
                                    {
                                        content.Item().Row(warning =>
                                        {
                                            // Vector paths preserve the warning symbol without relying
                                            // on U+26A0 coverage in the bundled Arabic typeface.
                                            warning.ConstantItem(10).Height(10).Svg("<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 20 20'><path d='M10 2 L19 18 H1 Z' fill='white' stroke='black' stroke-width='1.5'/><path d='M10 7 V12 M10 14 V15' stroke='black' stroke-width='2'/></svg>");
                                            warning.RelativeItem().Text("تعارض");
                                        });
                                    }
                                });
                            }
                            table.Cell().Border(0.5f).Background(Colors.Grey.Lighten4).Padding(2).AlignCenter().Text("—");
                            for (int s = 0; s < 4; s++)
                            {
                                table.Cell().Border(0.5f).Padding(3).AlignCenter().Text(s % 2 == 0 ? "الرياضيات | 2APIC-3 | ق05" : "");
                            }
                        }
                    });
                });
            });
        });

        return doc.GeneratePdf();
    }

    private static byte[] BuildRedistributionLandscapePdf(int rows)
    {
        var doc = Document.Create(container =>
        {
            container.Page(page =>
            {
                page.Size(PageSizes.A4.Landscape());
                page.Margin(10, Unit.Millimetre);
                page.PageColor(Colors.White);
                page.DefaultTextStyle(s => s.FontFamily("IBM Plex Sans Arabic").FontSize(9).FontColor(Colors.Black).DirectionFromRightToLeft());
                page.ContentFromRightToLeft();

                page.Content().Column(col =>
                {
                    col.Item().AlignCenter().Text("إعادة توزيع أقسام المادة — استعمال الزمن الأسبوعي").FontSize(14).Bold();
                    col.Item().PaddingTop(6).Table(table =>
                    {
                        table.ColumnsDefinition(cols =>
                        {
                            cols.RelativeColumn(1.2f);
                            cols.RelativeColumn(1.2f);
                            cols.RelativeColumn(1.5f);
                            cols.RelativeColumn(1.5f);
                            cols.RelativeColumn(2f);
                        });
                        table.Header(h =>
                        {
                            foreach (string c in new[] { "القسم والمجموعة", "المادة", "الأستاذ الحالي", "الأستاذ المقترح", "الحصص والتوقيت" })
                                h.Cell().Border(0.6f).Background(Colors.Grey.Lighten3).Padding(3).AlignCenter().Text(c).Bold();
                        });
                        for (int i = 1; i <= rows; i++)
                        {
                            table.Cell().Border(0.5f).Padding(3).Text($"3APIC-{i}");
                            table.Cell().Border(0.5f).Padding(3).Text("الفيزياء والكيمياء");
                            table.Cell().Border(0.5f).Padding(3).Text("الأستاذ الأول");
                            table.Cell().Border(0.5f).Padding(3).Text("الأستاذ المقترح");
                            table.Cell().Border(0.5f).Padding(3).Text("4 — الإثنين ص1، الأربعاء ص2");
                        }
                    });
                });
            });
        });

        return doc.GeneratePdf();
    }
}





