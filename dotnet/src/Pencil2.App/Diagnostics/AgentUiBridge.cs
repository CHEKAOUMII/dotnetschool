#if DEBUG
using System.Buffers.Binary;
using System.IO.Pipes;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Services;
using Pencil2.App.Shell;
using Pencil2.UI.Controls;
using Serilog;

namespace Pencil2.App.Diagnostics;

/// <summary>
/// Debug-only, opt-in semantic snapshot bridge. This implementation is
/// deliberately read-only: it exposes no mutation or write-gate protocol.
/// </summary>
internal sealed class AgentUiBridge : IDisposable
{
    private const int MaxRequestBytes = 16 * 1024;
    private const int MaxResponseBytes = 64 * 1024;
    private const int DispatchTimeoutMilliseconds = 750;
    private const int ConnectionTimeoutMilliseconds = 1500;

    private readonly object _sync = new();
    private readonly AgentUiRefRegistry _refs = new();
    private readonly JsonSerializerOptions _jsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private CancellationTokenSource? _stop;
    private Task? _serverTask;
    private NamedPipeServerStream? _server;
    private ShellWindow? _window;
    private ShellViewModel? _shell;
    private AppSession? _session;
    private ILocalizer? _localizer;
    private string? _pipeName;
    private int _started;

    public void Start(
        ShellWindow window,
        ShellViewModel shell,
        AppSession session,
        ILocalizer localizer)
    {
        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(shell);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(localizer);

        if (!string.Equals(
                Environment.GetEnvironmentVariable("PENCIL2_AGENT_BRIDGE"),
                "1",
                StringComparison.Ordinal))
        {
            return;
        }

        if (Interlocked.Exchange(ref _started, 1) != 0)
        {
            return;
        }

        _window = window;
        _shell = shell;
        _session = session;
        _localizer = localizer;
        _pipeName = $"pencil2-ui-agent-{Environment.ProcessId}";

        try
        {
            _stop = new CancellationTokenSource();
            _serverTask = Task.Run(() => ServeAsync(_stop.Token));
            Log.Information(
                "Semantic UI agent bridge started for process {ProcessId}",
                Environment.ProcessId);
        }
        catch (Exception ex)
        {
            Interlocked.Exchange(ref _started, 0);
            Log.Error(ex, "Semantic UI agent bridge failed to start");
        }
    }

    public void Stop()
    {
        _stop?.Cancel();
        lock (_sync)
        {
            _server?.Dispose();
            _server = null;
        }

        try
        {
            _serverTask?.Wait(TimeSpan.FromMilliseconds(ConnectionTimeoutMilliseconds));
        }
        catch (AggregateException ex) when (
            ex.Flatten().InnerExceptions.All(inner => inner is OperationCanceledException))
        {
        }

        _stop?.Dispose();
        _stop = null;
        _serverTask = null;
        Interlocked.Exchange(ref _started, 0);
    }

    public void Dispose()
    {
        Stop();
        GC.SuppressFinalize(this);
    }

    internal bool TryResolveControlRef(string refId, out object? target)
    {
        return _refs.TryResolve(refId, out target);
    }

    private async Task ServeAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            NamedPipeServerStream? server = null;
            try
            {
                server = new NamedPipeServerStream(
                    _pipeName!,
                    PipeDirection.InOut,
                    1,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly,
                    4096,
                    4096);
                lock (_sync)
                {
                    _server = server;
                }

                await server.WaitForConnectionAsync(ct).ConfigureAwait(false);
                await HandleConnectionAsync(server, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (IOException ex)
            {
                Log.Warning(ex, "Semantic UI agent bridge pipe connection ended");
            }
            catch (UnauthorizedAccessException ex)
            {
                Log.Warning(ex, "Semantic UI agent bridge rejected a local pipe connection");
            }
            catch (ObjectDisposedException)
            {
                if (!ct.IsCancellationRequested)
                {
                    Log.Warning("Semantic UI agent bridge pipe was disposed unexpectedly");
                }
            }
            catch (InvalidOperationException ex)
            {
                Log.Warning(ex, "Semantic UI agent bridge pipe entered an invalid state");
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Unexpected semantic UI agent bridge pipe failure");
            }
            finally
            {
                lock (_sync)
                {
                    if (ReferenceEquals(_server, server))
                    {
                        _server = null;
                    }
                }

                server?.Dispose();
            }
        }
    }

    private async Task HandleConnectionAsync(
        NamedPipeServerStream server,
        CancellationToken ct)
    {
        try
        {
            byte[] lengthBytes = new byte[4];
            await ReadExactlyWithTimeoutAsync(server, lengthBytes, ct).ConfigureAwait(false);
            int requestLength = BinaryPrimitives.ReadInt32LittleEndian(lengthBytes);
            if (requestLength is <= 0 or > MaxRequestBytes)
            {
                await WriteErrorAsync(
                    server,
                    "PAYLOAD_TOO_LARGE",
                    ct).ConfigureAwait(false);
                return;
            }

            byte[] requestBytes = new byte[requestLength];
            await ReadExactlyWithTimeoutAsync(server, requestBytes, ct).ConfigureAwait(false);
            if (!AgentUiProtocol.TryParseSnapshotRequest(requestBytes, out string errorCode))
            {
                await WriteErrorAsync(server, errorCode, ct).ConfigureAwait(false);
                return;
            }

            byte[] responseBytes;
            try
            {
                AgentUiSnapshot snapshot = await SnapshotWithDispatcherTimeoutAsync(ct)
                    .ConfigureAwait(false);
                AgentUiSnapshotResponse response = new(true, snapshot);
                responseBytes = JsonSerializer.SerializeToUtf8Bytes(response, _jsonOptions);
            }
            catch (TimeoutException)
            {
                await WriteErrorAsync(server, "DISPATCH_TIMEOUT", ct).ConfigureAwait(false);
                return;
            }
            catch (InvalidOperationException ex)
            {
                Log.Warning(ex, "Semantic UI agent bridge could not dispatch a snapshot");
                await WriteErrorAsync(server, "DISPATCH_UNAVAILABLE", ct).ConfigureAwait(false);
                return;
            }

            if (responseBytes.Length > MaxResponseBytes)
            {
                await WriteErrorAsync(server, "SNAPSHOT_TOO_LARGE", ct).ConfigureAwait(false);
                return;
            }

            await WriteBytesAsync(server, responseBytes, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (TimeoutException)
        {
            Log.Warning("Semantic UI agent bridge pipe operation timed out");
        }
        catch (EndOfStreamException)
        {
            Log.Debug("Semantic UI agent bridge client disconnected before sending a complete request");
        }
        catch (IOException ex)
        {
            Log.Warning(ex, "Semantic UI agent bridge pipe I/O ended");
        }
        catch (JsonException ex)
        {
            Log.Warning(ex, "Semantic UI agent bridge rejected malformed JSON");
            try
            {
                await WriteErrorAsync(server, "INVALID_REQUEST", ct).ConfigureAwait(false);
            }
            catch (IOException)
            {
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Semantic UI agent bridge could not process a request");
        }
    }

    private async Task<AgentUiSnapshot> SnapshotWithDispatcherTimeoutAsync(CancellationToken ct)
    {
        ShellWindow window = _window ?? throw new InvalidOperationException("Bridge has no shell window.");
        Dispatcher dispatcher = window.Dispatcher;
        DispatcherOperation<AgentUiSnapshot> operation =
            dispatcher.InvokeAsync(BuildSnapshot);

        return await operation.Task
            .WaitAsync(
                TimeSpan.FromMilliseconds(DispatchTimeoutMilliseconds),
                ct)
            .ConfigureAwait(false);
    }

    private AgentUiSnapshot BuildSnapshot()
    {
        ShellViewModel shell = _shell
            ?? throw new InvalidOperationException("Bridge has no shell view model.");
        AppSession session = _session
            ?? throw new InvalidOperationException("Bridge has no app session.");
        ILocalizer localizer = _localizer
            ?? throw new InvalidOperationException("Bridge has no localizer.");

        long generation = _refs.BeginSnapshot();
        string route = CompactText(shell.CurrentPageId, 80) ?? "unknown";
        string title = ResolveTitle(shell, route, localizer);
        string sessionSchoolYear = ResolveSchoolYear(session.ActiveSchoolYear);
        string dataSchoolYear = ResolveDataSchoolYear(shell.CurrentContent, session.ActiveSchoolYear);
        string state = ResolveState(shell);
        bool redactValues = IsSensitiveRoute(route);
        List<AgentUiControlSnapshot> controls = CollectControls(redactValues);

        return new AgentUiSnapshot(
            1,
            generation,
            route,
            title,
            sessionSchoolYear,
            dataSchoolYear,
            state,
            controls);
    }

    private static string ResolveTitle(
        ShellViewModel shell,
        string route,
        ILocalizer localizer)
    {
        foreach (SidebarGroup group in shell.Groups)
        {
            foreach (SidebarItem item in group.Items)
            {
                if (string.Equals(item.PageId, route, StringComparison.OrdinalIgnoreCase))
                {
                    return CompactText(item.Title, 80) ?? route;
                }
            }
        }

        if (localizer.TryGetString($"Nav.{route}", out string localized)
            && !string.IsNullOrWhiteSpace(localized))
        {
            return CompactText(localized, 80) ?? route;
        }

        return route;
    }

    private static string ResolveSchoolYear(string? year)
    {
        if (!IsSchoolYear(year))
        {
            return "unknown";
        }

        return year!;
    }

    private static string ResolveDataSchoolYear(object? currentContent, string? sessionYear)
    {
        if (currentContent is not null)
        {
            foreach (string propertyName in
                     new[] { "DataSchoolYear", "DocumentSchoolYear", "SchoolYear", "SelectedSchoolYear" })
            {
                PropertyInfo? property = currentContent.GetType().GetProperty(
                    propertyName,
                    BindingFlags.Instance | BindingFlags.Public);
                if (property is not null
                    && property.PropertyType == typeof(string)
                    && property.GetValue(currentContent) is string year
                    && IsSchoolYear(year))
                {
                    return year;
                }
            }
        }

        return ResolveSchoolYear(sessionYear);
    }

    private static bool IsSchoolYear(string? value) =>
        value is not null
        && Regex.IsMatch(value, @"^\d{4}/\d{4}$", RegexOptions.CultureInvariant);

    private static string ResolveState(ShellViewModel shell)
    {
        if (shell.IsBusy)
        {
            return "Busy";
        }

        if (shell.CurrentContent is PageViewModel page
            && page.IsBusy)
        {
            return "Busy";
        }

        if (shell.CurrentContent is PageViewModel currentPage
            && currentPage.IsDirty)
        {
            return "Dirty";
        }

        if (shell.CurrentContent is not null
            && ReadPublicBool(shell.CurrentContent, "IsReadOnly") == true)
        {
            return "ReadOnly";
        }

        if (shell.CurrentContent is not null
            && (ReadPublicBool(shell.CurrentContent, "IsClosedYear") == true
                || ReadPublicBool(shell.CurrentContent, "IsClosed") == true))
        {
            return "ReadOnly";
        }

        if (shell.CurrentContent is not null
            && ReadPublicBool(shell.CurrentContent, "CanEdit") == false)
        {
            return "ReadOnly";
        }

        return shell.CurrentContent is null ? "Loading" : "Content";
    }

    private static bool? ReadPublicBool(object target, string propertyName)
    {
        PropertyInfo? property = target.GetType().GetProperty(
            propertyName,
            BindingFlags.Instance | BindingFlags.Public);
        if (property is null || property.PropertyType != typeof(bool))
        {
            return null;
        }

        return property.GetValue(target) is bool value ? value : null;
    }

    private List<AgentUiControlSnapshot> CollectControls(bool redactValues)
    {
        if (_window is null)
        {
            return [];
        }

        List<AgentUiControlSnapshot> controls = [];
        CollectControlsRecursive(_window, redactValues, controls);
        return controls;
    }

    private void CollectControlsRecursive(
        DependencyObject parent,
        bool redactValues,
        List<AgentUiControlSnapshot> controls)
    {
        if (controls.Count >= 24)
        {
            return;
        }

        int count = VisualTreeHelper.GetChildrenCount(parent);
        for (int i = 0; i < count && controls.Count < 24; i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(parent, i);
            if (child is FrameworkElement element
                && TryCreateControlSnapshot(element, redactValues, out AgentUiControlSnapshot? control))
            {
                if (control is not null)
                {
                    controls.Add(control);
                }
            }

            if (child is not LookupPicker)
            {
                CollectControlsRecursive(child, redactValues, controls);
            }
        }
    }

    private bool TryCreateControlSnapshot(
        FrameworkElement element,
        bool redactValues,
        out AgentUiControlSnapshot? snapshot)
    {
        snapshot = null;
        if (!element.IsVisible)
        {
            return false;
        }

        string? kind = element switch
        {
            LookupPicker => "LookupPicker",
            PasswordBox => "PasswordBox",
            TextBox => "TextBox",
            ComboBox => "ComboBox",
            CheckBox => "CheckBox",
            RadioButton => "RadioButton",
            ToggleButton => "ToggleButton",
            DatePicker => "DatePicker",
            DataGrid => "DataGrid",
            ListBox => "ListBox",
            Slider => "Slider",
            Button => "Button",
            _ => null,
        };
        if (kind is null)
        {
            return false;
        }

        string rawLabel = ResolveControlLabel(element);
        bool sensitive = redactValues
            || AgentUiSnapshotPolicy.IsSensitiveLabel(rawLabel)
            || kind is "PasswordBox";
        string? label = sensitive
            ? "[REDACTED]"
            : CompactText(rawLabel, 80);
        string? value = sensitive
            ? null
            : ResolveSafeValue(element, kind);
        string? error = Validation.GetHasError(element) ? "validation" : null;
        string refId = _refs.Add(element);

        snapshot = new AgentUiControlSnapshot(
            refId,
            kind,
            label,
            value,
            error,
            element.IsEnabled);
        return true;
    }

    private static string ResolveControlLabel(FrameworkElement element)
    {
        string? automationName = System.Windows.Automation.AutomationProperties.GetName(element);
        if (!string.IsNullOrWhiteSpace(automationName))
        {
            return automationName.Trim();
        }

        string? automationId = System.Windows.Automation.AutomationProperties.GetAutomationId(element);
        if (!string.IsNullOrWhiteSpace(automationId))
        {
            return automationId.Trim();
        }

        if (!string.IsNullOrWhiteSpace(element.Name))
        {
            return element.Name;
        }

        if (element is ContentControl content
            && content.Content is string contentText)
        {
            return contentText;
        }

        if (element is HeaderedContentControl header
            && header.Header is string headerText)
        {
            return headerText;
        }

        return element.GetType().Name;
    }

    private static string? ResolveSafeValue(FrameworkElement element, string kind)
    {
        switch (kind)
        {
            case "TextBox":
            case "PasswordBox":
            case "DataGrid":
            case "ListBox":
                return null;
            case "CheckBox":
                return ((CheckBox)element).IsChecked?.ToString().ToLowerInvariant();
            case "RadioButton":
                return ((RadioButton)element).IsChecked?.ToString().ToLowerInvariant();
            case "ToggleButton":
                return ((ToggleButton)element).IsChecked?.ToString().ToLowerInvariant();
            case "DatePicker":
                return ((DatePicker)element).SelectedDate?.ToString(
                    "dd/MM/yyyy",
                    System.Globalization.CultureInfo.InvariantCulture);
            case "Slider":
                return ((Slider)element).Value.ToString(
                    "0.###",
                    System.Globalization.CultureInfo.InvariantCulture);
            case "ComboBox":
                return ResolveSafeComboValue((ComboBox)element);
            case "LookupPicker":
                return ResolveSafeLookupValue((LookupPicker)element);
            default:
                return null;
        }
    }

    private static string? ResolveSafeLookupValue(LookupPicker picker)
    {
        if (!string.IsNullOrWhiteSpace(picker.SelectedCode))
        {
            return CompactText(picker.SelectedCode, 80);
        }

        return CompactText(picker.SelectedText, 80);
    }

    private static string? ResolveSafeComboValue(ComboBox combo)
    {
        if (combo.SelectedItem is null)
        {
            return null;
        }

        object selected = combo.SelectedItem;
        string? value = selected switch
        {
            string text => text,
            int number => number.ToString(System.Globalization.CultureInfo.InvariantCulture),
            long number => number.ToString(System.Globalization.CultureInfo.InvariantCulture),
            decimal number => number.ToString(System.Globalization.CultureInfo.InvariantCulture),
            bool boolean => boolean.ToString().ToLowerInvariant(),
            _ => null,
        };
        return CompactText(value, 80);
    }

    private static bool IsSensitiveRoute(string route)
    {
        string lower = route.ToLowerInvariant();
        return lower.Contains("student", StringComparison.Ordinal)
            || lower.Contains("profile", StringComparison.Ordinal)
            || lower.Contains("health", StringComparison.Ordinal)
            || lower.Contains("teacher", StringComparison.Ordinal)
            || lower.Contains("staff", StringComparison.Ordinal)
            || lower.Contains("correspondence", StringComparison.Ordinal);
    }

    private static string? CompactText(string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        string compact = new string(value.Where(ch =>
            !char.IsControl(ch) || ch is '\t').ToArray()).Trim();
        if (compact.Length <= maxLength)
        {
            return compact;
        }

        return compact[..maxLength];
    }

    private static async Task ReadExactlyWithTimeoutAsync(
        Stream stream,
        byte[] buffer,
        CancellationToken ct)
    {
        int offset = 0;
        while (offset < buffer.Length)
        {
            int read = await stream.ReadAsync(
                    buffer.AsMemory(offset, buffer.Length - offset),
                    ct)
                .AsTask()
                .WaitAsync(
                    TimeSpan.FromMilliseconds(ConnectionTimeoutMilliseconds),
                    ct)
                .ConfigureAwait(false);
            if (read == 0)
            {
                throw new EndOfStreamException();
            }

            offset += read;
        }
    }

    private static async Task WriteBytesAsync(
        Stream stream,
        byte[] payload,
        CancellationToken ct)
    {
        byte[] length = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(length, payload.Length);
        await stream.WriteAsync(length.AsMemory(), ct)
            .AsTask()
            .WaitAsync(TimeSpan.FromMilliseconds(ConnectionTimeoutMilliseconds), ct)
            .ConfigureAwait(false);
        await stream.WriteAsync(payload.AsMemory(), ct)
            .AsTask()
            .WaitAsync(TimeSpan.FromMilliseconds(ConnectionTimeoutMilliseconds), ct)
            .ConfigureAwait(false);
        await stream.FlushAsync(ct)
            .WaitAsync(TimeSpan.FromMilliseconds(ConnectionTimeoutMilliseconds), ct)
            .ConfigureAwait(false);
    }

    private static async Task WriteErrorAsync(
        Stream stream,
        string code,
        CancellationToken ct)
    {
        AgentUiErrorResponse response = new(
            false,
            new AgentUiError(code));
        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(
            response,
            AgentUiJsonContext.Default.AgentUiErrorResponse);
        await WriteBytesAsync(stream, payload, ct).ConfigureAwait(false);
    }

}

internal static class AgentUiProtocol
{
    internal static bool TryParseSnapshotRequest(
        byte[] payload,
        out string errorCode)
    {
        errorCode = "INVALID_REQUEST";
        try
        {
            using JsonDocument document = JsonDocument.Parse(payload);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            if (!document.RootElement.TryGetProperty("command", out JsonElement command)
                || command.ValueKind != JsonValueKind.String)
            {
                return false;
            }

            if (!string.Equals(command.GetString(), "snapshot", StringComparison.Ordinal))
            {
                errorCode = "UNSUPPORTED_COMMAND";
                return false;
            }

            foreach (JsonProperty property in document.RootElement.EnumerateObject())
            {
                if (!string.Equals(property.Name, "command", StringComparison.Ordinal))
                {
                    errorCode = "INVALID_REQUEST";
                    return false;
                }
            }

            errorCode = string.Empty;
            return true;
        }
        catch (JsonException)
        {
            errorCode = "INVALID_REQUEST";
            return false;
        }
    }
}

internal sealed class AgentUiRefRegistry
{
    private readonly object _sync = new();
    private readonly Dictionary<string, object> _refs = new(StringComparer.Ordinal);
    private long _generation;
    private int _nextIndex;

    public long BeginSnapshot()
    {
        lock (_sync)
        {
            long next = Interlocked.Increment(ref _generation);
            _refs.Clear();
            _nextIndex = 0;
            return next;
        }
    }

    public string Add(object target)
    {
        ArgumentNullException.ThrowIfNull(target);
        lock (_sync)
        {
            int index = ++_nextIndex;
            string refId = $"g{_generation}-c{index}";
            _refs[refId] = target;
            return refId;
        }
    }

    public bool TryResolve(string refId, out object? target)
    {
        lock (_sync)
        {
            return _refs.TryGetValue(refId, out target);
        }
    }
}

internal static class AgentUiSnapshotPolicy
{
    private static readonly string[] SensitiveTerms =
    [
        "password",
        "passwd",
        "credential",
        "secret",
        "recovery",
        "recover",
        "student",
        "teacher",
        "name",
        "username",
        "token",
        "api key",
        "private key",
        "cin",
        "ppr",
        "massar",
        "phone",
        "telephone",
        "mobile",
        "email",
        "address",
        "health",
        "medical",
        "disease",
        "allergy",
        "medication",
        "diagnosis",
        "contact",
        "nationalid",
        "national id",
        "كلمة سر",
        "كلمه السر",
        "رمز الاسترداد",
        "استرداد",
        "استعادة",
        "مفتاح",
        "الهوية",
        "بطاقة التعريف",
        "الطالب",
        "التلميذ",
        "الأستاذ",
        "المعلم",
        "الاسم",
        "اسم",
        "المستخدم",
        "رمز الدخول",
        "مفتاح خاص",
        "م.س",
        "الهاتف",
        "الجوال",
        "البريد",
        "العنوان",
        "الصحة",
        "طبي",
        "مرض",
        "حساسية",
        "دواء",
        "تشخيص",
        "جهة الاتصال",
    ];

    internal static bool IsSensitiveLabel(string? label)
    {
        if (string.IsNullOrWhiteSpace(label))
        {
            return false;
        }

        string lower = label.Trim().ToLowerInvariant();
        return SensitiveTerms.Any(term =>
            lower.Contains(term, StringComparison.Ordinal));
    }
}

internal sealed record AgentUiSnapshot(
    [property: JsonPropertyName("protocol")] int Protocol,
    [property: JsonPropertyName("generation")] long Generation,
    [property: JsonPropertyName("route")] string Route,
    [property: JsonPropertyName("title")] string Title,
    [property: JsonPropertyName("sessionSchoolYear")] string SessionSchoolYear,
    [property: JsonPropertyName("dataSchoolYear")] string DataSchoolYear,
    [property: JsonPropertyName("state")] string State,
    [property: JsonPropertyName("controls")] IReadOnlyList<AgentUiControlSnapshot> Controls);

internal sealed record AgentUiControlSnapshot(
    [property: JsonPropertyName("ref")] string Ref,
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("label")] string? Label,
    [property: JsonPropertyName("value")] string? Value,
    [property: JsonPropertyName("error")] string? Error,
    [property: JsonPropertyName("enabled")] bool Enabled);

internal sealed record AgentUiSnapshotResponse(
    [property: JsonPropertyName("ok")] bool Ok,
    [property: JsonPropertyName("snapshot")] AgentUiSnapshot Snapshot);

internal sealed record AgentUiErrorResponse(
    [property: JsonPropertyName("ok")] bool Ok,
    [property: JsonPropertyName("error")] AgentUiError Error);

internal sealed record AgentUiError(
    [property: JsonPropertyName("code")] string Code);

[JsonSerializable(typeof(AgentUiErrorResponse))]
internal partial class AgentUiJsonContext : JsonSerializerContext
{
}
#endif
