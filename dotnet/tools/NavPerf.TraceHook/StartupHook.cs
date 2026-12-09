using System.Diagnostics;
using System.Diagnostics.Tracing;
using System.Globalization;
using System.Text;

namespace NavPerf.TraceHook;

internal sealed class TraceSession : IDisposable
{
    private readonly object _gate = new();
    private readonly StreamWriter _writer;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly DateTime _utcAnchor = DateTime.UtcNow;
    private readonly Dictionary<string, long> _connectionStarts = new(StringComparer.Ordinal);
    private readonly Timer _ticks;
    private readonly RuntimeObserver _runtime;
    private int _jit;
    private int _gcSuspend;
    private bool _disposed;

    private TraceSession(string path)
    {
        _writer = new StreamWriter(
            new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.ReadWrite),
            new UTF8Encoding(false))
        {
            AutoFlush = false,
        };
        Write("mark", "hook", null, null, null, null, null);
        DiagnosticListener.AllListeners.Subscribe(new ListenerObserver(this));
        _runtime = new RuntimeObserver(this);
        _ticks = new Timer(_ => WriteTick(), null, TimeSpan.FromMilliseconds(500), TimeSpan.FromMilliseconds(500));
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Dispose();
    }

    public static void Start(string path)
    {
        _ = new TraceSession(path);
    }

    public void OnListener(DiagnosticListener listener)
    {
        if (!string.Equals(listener.Name, "Microsoft.EntityFrameworkCore", StringComparison.Ordinal))
        {
            return;
        }

        listener.Subscribe(new EfObserver(this));
    }

    public void OnJit() => Interlocked.Increment(ref _jit);

    public void OnGcSuspend()
    {
        Interlocked.Increment(ref _gcSuspend);
        Write("stage", "GcSuspend", null, null, null, null, null);
    }

    public void OnEvent(string name, object? payload)
    {
        string? connectionId = ReadString(payload, "ConnectionId");
        string? commandId = ReadString(payload, "CommandId");
        double? durationMs = null;
        int? readCount = ReadInt(payload, "ReadCount");
        int? records = ReadInt(payload, "RecordsAffected");
        string? sql = name.Contains("Command", StringComparison.Ordinal) ? SqlKind(payload) : null;

        if (name.EndsWith("ConnectionOpening", StringComparison.Ordinal) && connectionId is not null)
        {
            lock (_gate)
            {
                _connectionStarts[connectionId] = _clock.ElapsedTicks;
            }
        }
        else if (name.EndsWith("ConnectionOpened", StringComparison.Ordinal) && connectionId is not null)
        {
            long started;
            bool found;
            lock (_gate)
            {
                found = _connectionStarts.Remove(connectionId, out started);
            }

            if (found)
            {
                durationMs = TicksToMs(_clock.ElapsedTicks - started);
            }
        }
        else if (name.EndsWith("CommandExecuted", StringComparison.Ordinal)
            || name.EndsWith("CommandError", StringComparison.Ordinal))
        {
            durationMs = ReadDurationMs(payload);
        }

        string shortName = name.Contains('.', StringComparison.Ordinal)
            ? name[(name.LastIndexOf('.') + 1)..]
            : name;
        Write("stage", shortName, durationMs, readCount, records, sql, connectionId ?? commandId);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            _ticks.Dispose();
            _runtime.Dispose();
            WriteTick();
            _disposed = true;
            lock (_gate)
            {
                _writer.Flush();
                _writer.Dispose();
            }
        }
        catch (ObjectDisposedException)
        {
        }
        catch (IOException)
        {
        }
    }

    private void WriteTick()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            string line = string.Create(CultureInfo.InvariantCulture, $"{{\"kind\":\"tick\",\"utc\":\"{Stamp():O}\",\"ms\":{ElapsedMs():F3},\"jit\":{Volatile.Read(ref _jit)},\"gcSuspend\":{Volatile.Read(ref _gcSuspend)}}}");
            _writer.WriteLine(line);
            _writer.Flush();
        }
    }

    private void Write(
        string kind,
        string name,
        double? durationMs,
        int? readCount,
        int? records,
        string? sql,
        string? id)
    {
        var builder = new StringBuilder(192);
        builder.Append("{\"kind\":\"").Append(kind).Append("\",\"utc\":\"").Append(Stamp().ToString("O", CultureInfo.InvariantCulture));
        builder.Append("\",\"ms\":").Append(ElapsedMs().ToString("F3", CultureInfo.InvariantCulture));
        builder.Append(",\"name\":\"").Append(name).Append('"');
        if (durationMs is not null)
        {
            builder.Append(",\"durationMs\":").Append(durationMs.Value.ToString("F3", CultureInfo.InvariantCulture));
        }

        if (readCount is not null)
        {
            builder.Append(",\"readCount\":").Append(readCount.Value.ToString(CultureInfo.InvariantCulture));
        }

        if (records is not null)
        {
            builder.Append(",\"recordsAffected\":").Append(records.Value.ToString(CultureInfo.InvariantCulture));
        }

        if (sql is not null)
        {
            builder.Append(",\"sql\":\"").Append(sql).Append('"');
        }

        if (id is not null)
        {
            builder.Append(",\"id\":\"").Append(id).Append('"');
        }

        builder.Append('}');
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _writer.WriteLine(builder);
        }
    }

    private DateTime Stamp() => _utcAnchor + _clock.Elapsed;

    private double ElapsedMs() => _clock.Elapsed.TotalMilliseconds;

    private static double TicksToMs(long ticks) => ticks * 1000d / Stopwatch.Frequency;

    private static double? ReadDurationMs(object? payload)
    {
        object? value = Read(payload, "Duration");
        if (value is TimeSpan span)
        {
            return span.TotalMilliseconds;
        }

        return null;
    }

    private static int? ReadInt(object? payload, string name)
    {
        object? value = Read(payload, name);
        return value switch
        {
            int number => number,
            long number => (int)number,
            _ => null,
        };
    }

    private static string? ReadString(object? payload, string name)
    {
        object? value = Read(payload, name);
        return value?.ToString();
    }

    private static object? Read(object? payload, string name)
    {
        if (payload is null)
        {
            return null;
        }

        return payload.GetType().GetProperty(name)?.GetValue(payload);
    }

    private static string? SqlKind(object? payload)
    {
        object? command = Read(payload, "Command");
        if (command is null)
        {
            return null;
        }

        if (command.GetType().GetProperty("CommandText")?.GetValue(command) is not string text)
        {
            return null;
        }

        int index = 0;
        while (index < text.Length && char.IsWhiteSpace(text[index]))
        {
            index++;
        }

        int start = index;
        while (index < text.Length && char.IsLetter(text[index]))
        {
            index++;
        }

        if (index == start)
        {
            return "OTHER";
        }

        string word = text.Substring(start, Math.Min(12, index - start)).ToUpperInvariant();
        return word is "SELECT" or "INSERT" or "UPDATE" or "DELETE" or "WITH" or "PRAGMA" or "CREATE" or "ALTER" or "BEGIN" or "COMMIT" or "ROLLBACK"
            ? word
            : "OTHER";
    }

    private sealed class ListenerObserver(TraceSession session) : IObserver<DiagnosticListener>
    {
        public void OnCompleted()
        {
        }

        public void OnError(Exception error)
        {
        }

        public void OnNext(DiagnosticListener value) => session.OnListener(value);
    }

    private sealed class EfObserver(TraceSession session) : IObserver<KeyValuePair<string, object?>>
    {
        public void OnCompleted()
        {
        }

        public void OnError(Exception error)
        {
        }

        public void OnNext(KeyValuePair<string, object?> value)
        {
            string name = value.Key;
            if (name.Contains("ConnectionOpening", StringComparison.Ordinal)
                || name.Contains("ConnectionOpened", StringComparison.Ordinal)
                || name.Contains("ConnectionClosing", StringComparison.Ordinal)
                || name.Contains("ConnectionClosed", StringComparison.Ordinal)
                || name.Contains("ConnectionError", StringComparison.Ordinal)
                || name.Contains("CommandExecuting", StringComparison.Ordinal)
                || name.Contains("CommandExecuted", StringComparison.Ordinal)
                || name.Contains("CommandError", StringComparison.Ordinal)
                || name.Contains("DataReaderDisposing", StringComparison.Ordinal)
                || name.Contains("QueryCompilationStarting", StringComparison.Ordinal)
                || name.Contains("ContextInitialized", StringComparison.Ordinal)
                || name.Contains("ServiceProviderCreated", StringComparison.Ordinal))
            {
                session.OnEvent(name, value.Value);
            }
        }
    }

    private sealed class RuntimeObserver : EventListener
    {
        private readonly TraceSession? _session;

        public RuntimeObserver(TraceSession session)
        {
            _session = session;
        }

        protected override void OnEventSourceCreated(EventSource eventSource)
        {
            if (eventSource.Name == "Microsoft-Windows-DotNETRuntime")
            {
                // GC suspensions at informational, JIT starts at verbose. Counting only; method names are not stored.
                EnableEvents(eventSource, EventLevel.Verbose, (EventKeywords)(0x1 | 0x10));
            }
        }

        protected override void OnEventWritten(EventWrittenEventArgs eventData)
        {
            if (eventData.EventName?.StartsWith("MethodJittingStarted", StringComparison.Ordinal) == true)
            {
                _session?.OnJit();
            }
            else if (eventData.EventName?.StartsWith("GCSuspendEEBegin", StringComparison.Ordinal) == true)
            {
                _session?.OnGcSuspend();
            }
        }
    }
}
