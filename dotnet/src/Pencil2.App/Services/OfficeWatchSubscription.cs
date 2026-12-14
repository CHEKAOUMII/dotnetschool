using System.Diagnostics;
using System.Security.Cryptography.X509Certificates;
using System.Threading.Channels;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;
using Pencil2.App.Services.Pilot;
using Pencil2.Contracts;

namespace Pencil2.App.Services;

/// <summary>One visible screen, one session, and one sequential reconciliation worker on the UI context.</summary>
internal sealed class OfficeWatchSubscription : IDisposable
{
    internal const string Pending = "تغيّرت البيانات على الخادم. احفظ عملك أو راجعه قبل عرض التحديث.";
    private const string ReconciliationRequired = "تحتاج الشاشة إلى مطابقة بيانات الخادم بعد انتهاء التحرير.";
    internal const string Disconnected = "التحديث اللحظي غير متاح حاليًا. يمكنك التحديث يدويًا.";

    private readonly CancellationTokenSource lifetime;
    private readonly CancellationToken token;
    private readonly OfficeScreen screen;
    private readonly OfficeMeasurements? measurements;
    private readonly Channel<bool> signals = Channel.CreateBounded<bool>(new BoundedChannelOptions(1)
    {
        SingleReader = true,
        SingleWriter = true,
        FullMode = BoundedChannelFullMode.DropOldest,
    });
    private readonly Func<bool> current;
    private readonly Action<string?> status;
    private bool connected;
    private bool pending;
    private bool confirmedChange;
    private bool selectedRowRemoved;
    private long signalSequence;
    private long? changeStartedAt;
    private long blockedSince;
    private long blockedTotal;

    private OfficeWatchSubscription(PilotSessionState pilot, OfficeWatch watch, Uri uri,
        PilotSessionState.RequestScope scope, Func<bool> current, Func<bool> blocked,
        Func<Func<bool>, CancellationToken, Task<bool>> refresh, Action<string?> status, CancellationToken pageToken)
    {
        lifetime = CancellationTokenSource.CreateLinkedTokenSource(pageToken);
        token = lifetime.Token;
        screen = watch.Screen;
        measurements = pilot.Measurements;
        this.current = current;
        this.status = status;
        RunAsync(pilot.Options, watch, uri, scope, blocked, refresh).LogFault(nameof(RunAsync));
    }

    internal static OfficeWatchSubscription? Start(PilotSessionState? pilot, OfficeWatch watch, string year,
        string? cycle, Func<bool> stillShowing, Func<bool> blocked, Func<Func<bool>, CancellationToken, Task<bool>> refresh,
        Action<string?> status, CancellationToken pageToken)
    {
        if (pilot is not { IsPilotMode: true, IsAuthenticated: true }
            || !pilot.Options.OfficeRealtimeEnabled || pilot.ServerBaseUri is not { Scheme: "https" } uri)
        {
            return null;
        }

        var scope = pilot.CaptureScope();
        long? user = pilot.SessionInfo?.UserId;
        if (scope.SchoolYear != year || scope.CycleCode is null || (cycle is not null && scope.CycleCode != cycle)
            || scope.Token is null || user is null)
        {
            return null;
        }

        return new(pilot, watch, uri, scope,
            () => stillShowing() && pilot.IsCurrentDraftScope(scope, user), blocked, refresh, status, pageToken);
    }

    private bool IsCurrent => !token.IsCancellationRequested && current();

    private async Task RunAsync(ServerPilotOptions options, OfficeWatch watch, Uri uri,
        PilotSessionState.RequestScope scope, Func<bool> blocked,
        Func<Func<bool>, CancellationToken, Task<bool>> refresh)
    {
        await Task.Yield();
        try
        {
            if (!IsCurrent) { return; }
            await Task.WhenAll(ListenAsync(options, watch, uri, scope), ReconcileAsync(blocked, refresh), MonitorScopeAsync());
        }
        catch (Exception) when (token.IsCancellationRequested) { }
    }

    private async Task MonitorScopeAsync()
    {
        while (IsCurrent) { await Task.Delay(500, token); }
        if (!token.IsCancellationRequested) { lifetime.Cancel(); }
    }

    private async Task ListenAsync(ServerPilotOptions options, OfficeWatch watch, Uri uri,
        PilotSessionState.RequestScope scope)
    {
        int retrySeconds = 1;
        bool lostConnection = false;
        long lostAt = 0;
        try
        {
            while (IsCurrent)
            {
                bool established = false;
                try
                {
                    await using HubConnection connection = new HubConnectionBuilder()
                        .WithUrl(new Uri(uri, OfficeWatch.HubPath), HttpTransportType.WebSockets, transport =>
                        {
                            transport.SkipNegotiation = true;
                            transport.Headers[Pencil2HttpHeaders.SessionToken] = scope.Token!;
                            transport.Headers[Pencil2HttpHeaders.CycleCode] = scope.CycleCode!;
                            transport.Headers[Pencil2HttpHeaders.SchoolYear] = scope.SchoolYear!;
                            transport.Headers[Pencil2HttpHeaders.AppVersion] = scope.Client.AppVersion;
                            transport.WebSocketConfiguration = websocket =>
                            {
                                websocket.RemoteCertificateValidationCallback = (_, cert, _, errors) =>
                                    PilotTransport.ValidateServerCertificate(options, cert as X509Certificate2, errors);
                            };
                        })
                        .Build();
                    using var connect = CancellationTokenSource.CreateLinkedTokenSource(token);
                    connect.CancelAfter(TimeSpan.FromSeconds(8));
                    await connection.StartAsync(connect.Token);
                    await foreach (bool changed in connection.StreamAsync<bool>("Watch", watch, token))
                    {
                        if (!IsCurrent) { return; }
                        // A successful transport handshake can still be followed by a rejected subscription.
                        established = true;
                        if (lostConnection)
                        {
                            RecordMetric(OfficeMetric.Reconnected, ElapsedMs(lostAt, Stopwatch.GetTimestamp()));
                            lostConnection = false;
                        }
                        connected = true;
                        if (changed) { changeStartedAt ??= Stopwatch.GetTimestamp(); }
                        confirmedChange |= changed;
                        signalSequence++;
                        retrySeconds = 1;
                        signals.Writer.TryWrite(changed);
                    }
                }
                catch (Exception) when (!token.IsCancellationRequested) { }

                if (!IsCurrent) { return; }
                if (established)
                {
                    lostConnection = true;
                    lostAt = Stopwatch.GetTimestamp();
                }
                connected = false;
                ReportStatus();
                await Task.Delay(TimeSpan.FromSeconds(retrySeconds), token);
                retrySeconds = Math.Min(30, retrySeconds * 2);
            }
        }
        finally { signals.Writer.TryComplete(); }
    }

    private async Task ReconcileAsync(Func<bool> blocked, Func<Func<bool>, CancellationToken, Task<bool>> refresh)
    {
        while (IsCurrent && await signals.Reader.WaitToReadAsync(token))
        {
            await Task.Delay(150, token);
            while (IsCurrent && signals.Reader.TryRead(out _))
            {
                pending = true;
                int retryMs = 500;
                while (IsCurrent && connected)
                {
                    long revision = signalSequence;
                    long now = Stopwatch.GetTimestamp();
                    if (changeStartedAt.HasValue && blocked())
                    {
                        if (blockedSince == 0) { blockedSince = now; }
                    }
                    else if (blockedSince != 0)
                    {
                        blockedTotal += now - blockedSince;
                        blockedSince = 0;
                    }
                    bool MayApply() => IsCurrent && connected && !blocked() && revision == signalSequence;
                    if (MayApply())
                    {
                        try
                        {
                            if (await PilotTransport.ReadPassivelyAsync(() => refresh(MayApply, token)))
                            {
                                if (revision == signalSequence)
                                {
                                    while (signals.Reader.TryRead(out _)) { }
                                    pending = false;
                                    confirmedChange = false;
                                    if (changeStartedAt is { } startedAt)
                                    {
                                        long appliedAt = Stopwatch.GetTimestamp();
                                        int blockedMs = ElapsedMs(0, blockedTotal);
                                        if (blockedMs > 0)
                                        {
                                            RecordMetric(OfficeMetric.EditingDelay, blockedMs);
                                        }
                                        RecordMetric(OfficeMetric.ChangeApplied,
                                            ElapsedMs(startedAt, Math.Max(startedAt, appliedAt - blockedTotal)));
                                    }
                                    changeStartedAt = null;
                                    blockedSince = 0;
                                    blockedTotal = 0;
                                }
                                ReportStatus();
                                break;
                            }
                        }
                        catch (Exception) when (!token.IsCancellationRequested)
                        {
                            if (MayApply())
                            {
                                status(Disconnected);
                                retryMs = Math.Min(retryMs * 2, 8000);
                            }
                        }
                    }
                    else if (IsCurrent && connected) { ReportStatus(); }

                    await Task.Delay(retryMs, token);
                }
            }
        }
    }

    private void RecordMetric(OfficeMetric metric, int durationMs) =>
        measurements?.Record(screen, metric, durationMs);

    private static int ElapsedMs(long startedAt, long endedAt) =>
        (int)Math.Clamp((long)Stopwatch.GetElapsedTime(startedAt, endedAt).TotalMilliseconds,
            0, OfficeTelemetry.MaxDurationMs);

    internal void SelectedRowRemoved()
    {
        selectedRowRemoved = true;
        ReportStatus();
    }

    private void ReportStatus()
    {
        if (IsCurrent)
        {
            string? detail = pending ? (confirmedChange ? Pending : ReconciliationRequired)
                : selectedRowRemoved ? "السجل المحدد لم يعد موجودًا في النتائج الحالية." : null;
            status(connected ? detail : detail is null ? Disconnected : $"{Disconnected} {detail}");
        }
    }

    public void Dispose()
    {
        lifetime.Cancel();
        lifetime.Dispose();
    }
}
