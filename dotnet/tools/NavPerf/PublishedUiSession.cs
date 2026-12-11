using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;

namespace NavPerf;

internal sealed class VisitResult
{
    public bool Ok { get; set; }

    public string? Error { get; set; }

    public DateTime ProcessStartUtc { get; set; }

    public DateTime? LoginWindowUtc { get; set; }

    public DateTime? LoginSubmitUtc { get; set; }

    public DateTime? ShellWindowUtc { get; set; }

    public DateTime? ShellReadyUtc { get; set; }

    public DateTime? ColdClickUtc { get; set; }

    public DateTime? ColdUsefulUtc { get; set; }

    public DateTime? ColdQuietUtc { get; set; }

    public int? ColdGridRows { get; set; }

    public bool? ColdOpenEnabled { get; set; }

    public int? ColdTextLength { get; set; }

    public double ColdMaxStallMs { get; set; }

    public int ColdStallsOver100 { get; set; }

    public double StartupMaxStallMs { get; set; }

    public int StartupStallsOver100 { get; set; }

    public double? SidebarPrepMs { get; set; }

    public DateTime? WarmClickUtc { get; set; }

    public DateTime? WarmUsefulUtc { get; set; }

    public DateTime? WarmQuietUtc { get; set; }

    public int? WarmGridRows { get; set; }

    public bool? WarmOpenEnabled { get; set; }

    public int? WarmTextLength { get; set; }

    public double WarmMaxStallMs { get; set; }

    public int WarmStallsOver100 { get; set; }

    public double? TabProbeMs { get; set; }

    public bool? TabProbeOk { get; set; }

    public bool ExitedCleanly { get; set; }

    public string? LogTail { get; set; }
}

internal static class PublishedUiSession
{
    private static readonly TimeSpan LoginTimeout = TimeSpan.FromSeconds(120);
    private static readonly TimeSpan ShellTimeout = TimeSpan.FromSeconds(120);
    private static readonly TimeSpan UsefulTimeout = TimeSpan.FromSeconds(120);
    private static readonly TimeSpan QuietTimeout = TimeSpan.FromSeconds(45);

    public static VisitResult Measure(
        Process process,
        PublishedRoute route,
        bool measureReturn,
        string dataDir,
        DateTime processStartUtc,
        Action<string> log)
    {
        VisitResult result = new() { ProcessStartUtc = processStartUtc };
        using UiStallMonitor stalls = new();
        stalls.BeginWindow();
        try
        {
            AutomationElement login = WaitForTopLevel(
                process,
                element => NameIs(element, "تسجيل الدخول") || NameIs(element, "فتح قاعدة البيانات"),
                LoginTimeout,
                log,
                "login or unlock window");
            stalls.Attach(Hwnd(login));
            if (NameIs(login, "فتح قاعدة البيانات"))
            {
                log("DPAPI unlock dialog appeared; submitting the synthetic fixture password");
                result.LoginWindowUtc = DateTime.UtcNow;
                SubmitSecret(process, login, "السر", "فتح", log);
                login = WaitForTopLevel(
                    process,
                    element => NameIs(element, "تسجيل الدخول"),
                    LoginTimeout,
                    log,
                    "login window");
                stalls.Attach(Hwnd(login));
            }

            result.LoginWindowUtc ??= DateTime.UtcNow;
            log("login window ready");
            RejectSetupOrError(process);
            SubmitSecret(process, login, "كلمة المرور", "دخول", log, SyntheticLogin.UserName);
            result.LoginSubmitUtc = DateTime.UtcNow;
            log("login submitted");

            AutomationElement shell = WaitForShell(process, ShellTimeout, log);
            result.ShellWindowUtc = DateTime.UtcNow;
            stalls.Attach(Hwnd(shell));
            log("shell window shown");
            if (!stalls.WaitResponsive(TimeSpan.FromSeconds(90), 3, process))
            {
                throw new TimeoutException("the shell UI thread did not become responsive");
            }

            result.ShellReadyUtc = DateTime.UtcNow;
            (result.StartupMaxStallMs, result.StartupStallsOver100) = stalls.EndWindow();
            log($"shell ready in {(result.ShellReadyUtc.Value - result.ProcessStartUtc).TotalMilliseconds:F0} ms");

            Stopwatch prep = Stopwatch.StartNew();
            ExpandGroup(process, route, log);
            prep.Stop();
            result.SidebarPrepMs = prep.Elapsed.TotalMilliseconds;

            MeasureVisit(process, route, stalls, log, cold: true, result);
            if (measureReturn)
            {
                log("return visit: home, then the same route");
                InvokeNamed(process, ControlType.Button, "الرئيسية", log);
                if (!stalls.WaitResponsive(TimeSpan.FromSeconds(30), 3, process))
                {
                    log("home did not go fully quiet before the return click; clicking anyway");
                }

                ExpandGroup(process, route, log);
                MeasureVisit(process, route, stalls, log, cold: false, result);
            }

            if (route.TabProbeName is not null && route.TabProbeGridName is not null)
            {
                Stopwatch probe = Stopwatch.StartNew();
                SelectNamed(process, route.TabProbeName, log);
                bool ready = WaitUntil(process, UsefulTimeout, _ =>
                {
                    AutomationElement? grid = FindInShell(process, ControlType.DataGrid, route.TabProbeGridName);
                    return GridRows(grid) is >= 1;
                });
                probe.Stop();
                result.TabProbeMs = probe.Elapsed.TotalMilliseconds;
                result.TabProbeOk = ready;
                log(ready
                    ? $"tab probe responded in {result.TabProbeMs:F0} ms"
                    : "tab probe did not show the target grid");
            }

            result.Ok = result.ColdUsefulUtc is not null && result.ColdOpenEnabled != false
                && result.TabProbeOk != false;
            if (result.TabProbeOk == false)
            {
                result.Error = "The secondary tab did not become usable.";
            }
            if (!result.Ok && result.Error is null)
            {
                result.Error = "first useful signal was not observed";
            }
        }
        catch (Exception ex) when (ex is TimeoutException or InvalidOperationException or ElementNotAvailableException)
        {
            result.Ok = false;
            result.Error = ex.Message;
            log("VISIT FAILED: " + ex.Message);
            if (result.ShellReadyUtc is null)
            {
                (result.StartupMaxStallMs, result.StartupStallsOver100) = stalls.EndWindow();
            }
        }
        finally
        {
            result.ExitedCleanly = CloseProcess(process, log);
        }

        result.LogTail = ReadLogTail(dataDir);
        return result;
    }

    private static void MeasureVisit(
        Process process,
        PublishedRoute route,
        UiStallMonitor stalls,
        Action<string> log,
        bool cold,
        VisitResult result)
    {
        stalls.BeginWindow();
        DateTime click = DateTime.UtcNow;
        InvokeNamed(process, ControlType.Button, route.PageName, log);
        log((cold ? "cold" : "warm") + " click " + route.PageId);
        int? rows = null;
        int? textLength = null;
        bool? openEnabled = route.OpenRecordPrefix is null ? null : false;
        bool useful = WaitUntil(process, UsefulTimeout, _ =>
        {
            RejectSetupOrError(process);
            (rows, textLength, openEnabled) = ReadSignal(process, route);
            return SignalReady(route, rows, textLength, openEnabled);
        });
        DateTime? usefulUtc = useful ? DateTime.UtcNow : null;
        stalls.ResetResponsivenessStreak();
        bool quiet = useful && stalls.WaitResponsive(QuietTimeout, 5, process);
        DateTime? quietUtc = quiet ? DateTime.UtcNow : usefulUtc;
        (double maxStall, int over100) = stalls.EndWindow();
        if (cold)
        {
            result.ColdClickUtc = click;
            result.ColdUsefulUtc = usefulUtc;
            result.ColdQuietUtc = quietUtc;
            result.ColdGridRows = rows;
            result.ColdTextLength = textLength;
            result.ColdOpenEnabled = openEnabled;
            result.ColdMaxStallMs = maxStall;
            result.ColdStallsOver100 = over100;
        }
        else
        {
            result.WarmClickUtc = click;
            result.WarmUsefulUtc = usefulUtc;
            result.WarmQuietUtc = quietUtc;
            result.WarmGridRows = rows;
            result.WarmOpenEnabled = openEnabled;
            result.WarmTextLength = textLength;
            result.WarmMaxStallMs = maxStall;
            result.WarmStallsOver100 = over100;
        }

        if (!useful)
        {
            throw new TimeoutException("first useful signal was not observed for " + route.PageId);
        }

        log($"{(cold ? "cold" : "warm")} first useful in {(usefulUtc!.Value - click).TotalMilliseconds:F0} ms; ui quiet={(quietUtc!.Value - click).TotalMilliseconds:F0} ms; max stall={maxStall:F0} ms");
    }

    private static (int? Rows, int? TextLength, bool? OpenEnabled) ReadSignal(Process process, PublishedRoute route)
    {
        AutomationElement? shell = TryShell(process);
        if (shell is null)
        {
            return (null, null, null);
        }

        int? rows = null;
        int? textLength = null;
        if (route.Signal == FirstUsefulSignal.GridRows)
        {
            rows = GridRows(FindDescendant(shell, ControlType.DataGrid, route.SignalName));
        }
        else
        {
            AutomationElement? edit = FindDescendant(shell, ControlType.Edit, route.SignalName);
            if (edit is not null
                && edit.Current.IsEnabled
                && !edit.Current.IsOffscreen
                && edit.TryGetCurrentPattern(ValuePattern.Pattern, out object pattern))
            {
                string value = ((ValuePattern)pattern).Current.Value ?? string.Empty;
                textLength = string.IsNullOrWhiteSpace(value) ? 0 : value.Length;
            }
        }

        bool? openEnabled = null;
        if (route.OpenRecordPrefix is not null)
        {
            openEnabled = HasEnabledPrefix(shell, route.OpenRecordPrefix);
        }

        return (rows, textLength, openEnabled);
    }

    private static bool SignalReady(PublishedRoute route, int? rows, int? textLength, bool? openEnabled)
    {
        bool primary = route.Signal switch
        {
            FirstUsefulSignal.GridRows => rows is >= 1,
            FirstUsefulSignal.TextValue => textLength is > 0,
            _ => false,
        };
        return primary && openEnabled != false;
    }

    private static void SubmitSecret(
        Process process,
        AutomationElement window,
        string secretName,
        string submitName,
        Action<string> log,
        string? userName = null)
    {
        if (userName is not null)
        {
            AutomationElement user = FindDescendant(window, ControlType.Edit, "اسم المستخدم")
                ?? throw new InvalidOperationException("login user field was not found");
            if (!user.TryGetCurrentPattern(ValuePattern.Pattern, out object valuePattern))
            {
                throw new InvalidOperationException("login user field does not accept text");
            }

            ((ValuePattern)valuePattern).SetValue(userName);
        }

        AutomationElement secret = FindDescendant(window, ControlType.Edit, secretName)
            ?? throw new InvalidOperationException("password field was not found");
        IntPtr loginHandle = Hwnd(window);
        bool focused = WaitUntil(process, TimeSpan.FromSeconds(3), _ =>
        {
            ForceForeground(loginHandle);
            secret.SetFocus();
            Thread.Sleep(80);
            return IsPasswordFocus(AutomationElement.FocusedElement, process.Id, secretName);
        });
        if (!focused)
        {
            throw new InvalidOperationException("refusing to type because the password field does not have focus");
        }

        IntPtr foreground = GetForegroundWindow();
        _ = GetWindowThreadProcessId(foreground, out uint foregroundPid);
        if (foregroundPid != (uint)process.Id)
        {
            throw new InvalidOperationException("refusing to type because the published window is not in the foreground");
        }

        System.Windows.Forms.SendKeys.SendWait(EscapeSendKeys(SyntheticLogin.Password));
        log("password entered into the focused field");
        AutomationElement submit = FindDescendant(window, ControlType.Button, submitName)
            ?? throw new InvalidOperationException("submit button was not found");
        Invoke(submit);
    }

    private static void ExpandGroup(Process process, PublishedRoute route, Action<string> log)
    {
        if (route.GroupName is null)
        {
            return;
        }

        if (FindInShell(process, ControlType.Button, route.PageName) is not null)
        {
            return;
        }

        InvokeNamed(process, ControlType.Button, route.GroupName, log);
        bool shown = WaitUntil(process, TimeSpan.FromSeconds(10), _ =>
            FindInShell(process, ControlType.Button, route.PageName) is not null);
        if (!shown)
        {
            throw new TimeoutException("sidebar item did not appear: " + route.PageName);
        }
    }

    private static void InvokeNamed(Process process, ControlType type, string name, Action<string> log)
    {
        AutomationElement element = FindInShell(process, type, name)
            ?? throw new InvalidOperationException("control was not found: " + name);
        log("invoke " + name);
        Invoke(element);
    }

    private static void SelectNamed(Process process, string name, Action<string> log)
    {
        AutomationElement element = FindInShell(process, ControlType.TabItem, name)
            ?? throw new InvalidOperationException("tab was not found: " + name);
        log("select " + name);
        if (element.TryGetCurrentPattern(SelectionItemPattern.Pattern, out object pattern))
        {
            ((SelectionItemPattern)pattern).Select();
            return;
        }

        Invoke(element);
    }

    private static void Invoke(AutomationElement element)
    {
        if (!element.TryGetCurrentPattern(InvokePattern.Pattern, out object pattern))
        {
            throw new InvalidOperationException("control cannot be invoked");
        }

        ((InvokePattern)pattern).Invoke();
    }

    private static AutomationElement WaitForShell(Process process, TimeSpan timeout, Action<string> log) =>
        WaitForTopLevel(process, element => FindDescendant(element, ControlType.Button, "الرئيسية") is not null, timeout, log, "shell window");

    private static AutomationElement WaitForTopLevel(
        Process process,
        Func<AutomationElement, bool> match,
        TimeSpan timeout,
        Action<string> log,
        string description)
    {
        Stopwatch watch = Stopwatch.StartNew();
        while (watch.Elapsed < timeout)
        {
            if (process.HasExited)
            {
                throw new InvalidOperationException("published process exited before " + description + " (code " + process.ExitCode + ")");
            }

            RejectSetupOrError(process);
            foreach (AutomationElement window in TopLevel(process.Id))
            {
                try
                {
                    if (match(window))
                    {
                        return window;
                    }
                }
                catch (ElementNotAvailableException)
                {
                }
            }

            Thread.Sleep(200);
        }

        log("timed out waiting for " + description);
        throw new TimeoutException("timed out waiting for " + description);
    }

    private static bool WaitUntil(Process process, TimeSpan timeout, Func<Process, bool> probe)
    {
        Stopwatch watch = Stopwatch.StartNew();
        while (watch.Elapsed < timeout)
        {
            if (process.HasExited)
            {
                throw new InvalidOperationException("published process exited during the visit (code " + process.ExitCode + ")");
            }

            try
            {
                if (probe(process))
                {
                    return true;
                }
            }
            catch (ElementNotAvailableException)
            {
            }

            Thread.Sleep(200);
        }

        return false;
    }

    private static void RejectSetupOrError(Process process)
    {
        foreach (AutomationElement window in TopLevel(process.Id))
        {
            string name = SafeName(window);
            if (name == "الإعداد الأولي")
            {
                throw new InvalidOperationException("the published app opened first-run setup; the fixture was not provisioned");
            }

            if (name == "Pencil2")
            {
                throw new InvalidOperationException("the published app showed an error dialog: " + DialogText(window));
            }
        }
    }

    private static string DialogText(AutomationElement window)
    {
        try
        {
            AutomationElementCollection texts = window.FindAll(
                TreeScope.Descendants,
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text));
            var builder = new StringBuilder();
            foreach (AutomationElement text in texts)
            {
                string name = SafeName(text);
                if (name.Length == 0)
                {
                    continue;
                }

                if (builder.Length > 0)
                {
                    builder.Append(' ');
                }

                builder.Append(name.Length > 180 ? name[..180] : name);
                if (builder.Length > 400)
                {
                    break;
                }
            }

            return builder.Length == 0 ? "(no text)" : builder.ToString();
        }
        catch (ElementNotAvailableException)
        {
            return "(dialog disappeared)";
        }
    }

    private static AutomationElement? TryShell(Process process)
    {
        foreach (AutomationElement window in TopLevel(process.Id))
        {
            try
            {
                if (FindDescendant(window, ControlType.Button, "الرئيسية") is not null)
                {
                    return window;
                }
            }
            catch (ElementNotAvailableException)
            {
            }
        }

        return null;
    }

    private static AutomationElement? FindInShell(Process process, ControlType type, string name)
    {
        AutomationElement? shell = TryShell(process);
        return shell is null ? null : FindDescendant(shell, type, name);
    }

    private static AutomationElement? FindDescendant(AutomationElement root, ControlType type, string name)
    {
        return root.FindFirst(
            TreeScope.Descendants,
            new AndCondition(
                new PropertyCondition(AutomationElement.ControlTypeProperty, type),
                new PropertyCondition(AutomationElement.NameProperty, name)));
    }

    private static bool HasEnabledPrefix(AutomationElement root, string prefix)
    {
        AutomationElementCollection buttons = root.FindAll(
            TreeScope.Descendants,
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button));
        foreach (AutomationElement button in buttons)
        {
            string name = SafeName(button);
            if (name.StartsWith(prefix, StringComparison.Ordinal)
                && button.Current.IsEnabled
                && !button.Current.IsOffscreen)
            {
                return true;
            }
        }

        return false;
    }

    private static int? GridRows(AutomationElement? grid)
    {
        if (grid is null || !grid.TryGetCurrentPattern(GridPattern.Pattern, out object pattern))
        {
            return null;
        }

        int rows = ((GridPattern)pattern).Current.RowCount;
        return rows < 0 ? null : rows;
    }

    private static IEnumerable<AutomationElement> TopLevel(int processId)
    {
        AutomationElementCollection windows = AutomationElement.RootElement.FindAll(TreeScope.Children, Condition.TrueCondition);
        foreach (AutomationElement window in windows)
        {
            int id;
            try
            {
                id = window.Current.ProcessId;
            }
            catch (ElementNotAvailableException)
            {
                continue;
            }

            if (id == processId)
            {
                yield return window;
            }
        }
    }

    private static bool NameIs(AutomationElement element, string name) =>
        string.Equals(SafeName(element), name, StringComparison.Ordinal);

    private static string SafeName(AutomationElement element)
    {
        try
        {
            return element.Current.Name ?? string.Empty;
        }
        catch (ElementNotAvailableException)
        {
            return string.Empty;
        }
    }

    private static IntPtr Hwnd(AutomationElement element) => new(element.Current.NativeWindowHandle);

    private static bool IsPasswordFocus(AutomationElement element, int processId, string secretName)
    {
        AutomationElement? current = element;
        for (int depth = 0; depth < 4 && current is not null; depth++)
        {
            int id;
            string name;
            try
            {
                id = current.Current.ProcessId;
                name = current.Current.Name ?? string.Empty;
            }
            catch (ElementNotAvailableException)
            {
                return false;
            }

            if (id != processId)
            {
                return false;
            }

            if (string.Equals(name, secretName, StringComparison.Ordinal))
            {
                return true;
            }

            current = TreeWalker.ControlViewWalker.GetParent(current);
        }

        return false;
    }

    private static string EscapeSendKeys(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (char character in text)
        {
            if (character is '+' or '^' or '%' or '~' or '(' or ')' or '{' or '}' or '[' or ']')
            {
                builder.Append('{').Append(character).Append('}');
            }
            else
            {
                builder.Append(character);
            }
        }

        return builder.ToString();
    }

    private static void ForceForeground(IntPtr hwnd)
    {
        IntPtr foreground = GetForegroundWindow();
        uint foregroundThread = GetWindowThreadProcessId(foreground, out _);
        uint thisThread = GetCurrentThreadId();
        AttachThreadInput(thisThread, foregroundThread, true);
        SetForegroundWindow(hwnd);
        AttachThreadInput(thisThread, foregroundThread, false);
    }

    private static bool CloseProcess(Process process, Action<string> log)
    {
        if (process.HasExited)
        {
            return process.ExitCode == 0;
        }

        try
        {
            process.Refresh();
            IntPtr hwnd = process.MainWindowHandle;
            if (hwnd == IntPtr.Zero)
            {
                AutomationElement? shell = TryShell(process);
                hwnd = shell is null ? IntPtr.Zero : Hwnd(shell);
            }

            if (hwnd != IntPtr.Zero)
            {
                PostMessage(hwnd, 0x0010, IntPtr.Zero, IntPtr.Zero);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or ElementNotAvailableException)
        {
            log("close request failed: " + ex.Message);
        }

        if (process.WaitForExit(20_000))
        {
            log("process exited " + process.ExitCode);
            return process.ExitCode == 0;
        }

        log("process did not exit after close; stopping it");
        try
        {
            process.Kill(entireProcessTree: true);
            process.WaitForExit(10_000);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            log("kill failed: " + ex.Message);
        }

        return false;
    }

    private static string? ReadLogTail(string dataDir)
    {
        try
        {
            string logs = Path.Combine(dataDir, "logs");
            if (!Directory.Exists(logs))
            {
                return null;
            }

            string? latest = Directory.EnumerateFiles(logs, "pencil2-*.log")
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .FirstOrDefault();
            if (latest is null)
            {
                return null;
            }

            string[] lines = File.ReadAllLines(latest);
            IEnumerable<string> tail = lines.TakeLast(25)
                .Select(line => line.Contains(SyntheticLogin.Password, StringComparison.Ordinal) ? "[redacted]" : line);
            return string.Join('\n', tail);
        }
        catch (IOException)
        {
            return null;
        }
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll")]
    private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool attach);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
}

internal sealed class UiStallMonitor : IDisposable
{
    private readonly object _gate = new();
    private readonly Thread _thread;
    private IntPtr _hwnd;
    private bool _stop;
    private double _windowMax;
    private int _windowOver100;
    private int _responsiveStreak;

    public UiStallMonitor()
    {
        _thread = new Thread(Loop) { IsBackground = true, Name = "NavPerf-PublishedStall" };
        _thread.Start();
    }

    public void Attach(IntPtr hwnd)
    {
        lock (_gate)
        {
            _hwnd = hwnd;
        }
    }

    public void BeginWindow()
    {
        lock (_gate)
        {
            _windowMax = 0;
            _windowOver100 = 0;
            _responsiveStreak = 0;
        }
    }

    public void ResetResponsivenessStreak()
    {
        lock (_gate)
        {
            _responsiveStreak = 0;
        }
    }

    public (double MaxMs, int Over100) EndWindow()
    {
        lock (_gate)
        {
            return (_windowMax, _windowOver100);
        }
    }

    public bool WaitResponsive(TimeSpan timeout, int streak, Process process)
    {
        Stopwatch watch = Stopwatch.StartNew();
        while (watch.Elapsed < timeout)
        {
            if (process.HasExited)
            {
                return false;
            }

            int current;
            lock (_gate)
            {
                current = _responsiveStreak;
            }

            if (current >= streak)
            {
                return true;
            }

            Thread.Sleep(40);
        }

        return false;
    }

    public void Dispose()
    {
        _stop = true;
        _thread.Join(TimeSpan.FromSeconds(2));
    }

    private void Loop()
    {
        while (!_stop)
        {
            IntPtr hwnd;
            lock (_gate)
            {
                hwnd = _hwnd;
            }

            if (hwnd == IntPtr.Zero)
            {
                Thread.Sleep(20);
                continue;
            }

            long start = Stopwatch.GetTimestamp();
            IntPtr result = SendMessageTimeout(hwnd, 0, IntPtr.Zero, IntPtr.Zero, 0, 30_000, out _);
            double elapsed = (Stopwatch.GetTimestamp() - start) * 1000d / Stopwatch.Frequency;
            if (result == IntPtr.Zero && elapsed < 1)
            {
                Thread.Sleep(20);
                continue;
            }

            lock (_gate)
            {
                if (elapsed > _windowMax)
                {
                    _windowMax = elapsed;
                }

                if (elapsed >= 100)
                {
                    _windowOver100++;
                    _responsiveStreak = 0;
                }
                else if (elapsed < 50)
                {
                    _responsiveStreak++;
                }
                else
                {
                    _responsiveStreak = 0;
                }
            }

            int pause = (int)Math.Max(0, 20 - elapsed);
            if (pause > 0)
            {
                Thread.Sleep(pause);
            }
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SendMessageTimeout(
        IntPtr hwnd,
        uint msg,
        IntPtr wParam,
        IntPtr lParam,
        uint flags,
        uint timeout,
        out IntPtr result);
}
