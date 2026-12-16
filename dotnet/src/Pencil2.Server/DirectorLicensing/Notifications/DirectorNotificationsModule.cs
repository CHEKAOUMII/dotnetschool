// Opt-in composition for the director notification worker (V23).
//
// This unit maps no HTTP routes: licence/archive decisions are still made
// by their owning units, which write outbox rows in their own transactions
// (DirectorNotificationOutboxWriter). The worker only plans threshold
// series from live deadlines and delivers due rows. It is registered ONLY
// when DirectorLicensing:Notifications:Enabled is explicitly true with a
// positive interval; an absent/false section registers no hosted service
// and both RunOnce entry points refuse without touching the store. The
// sender defaults to the fail-closed implementation -- the parent host
// pre-registers the approved provider (TryAdd semantics keep it) before
// this module runs. Two workers may run concurrently: claiming is fenced
// in SQL, so a second instance only picks up expired leases.
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Pencil2.Server.DirectorLicensing;

/// <summary>Worker-only module: no endpoints, one opt-in hosted service.</summary>
internal sealed class DirectorNotificationsModule : IDirectorModule
{
    public DirectorNotificationsModule()
    {
    }

    public void Register(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        DirectorNotificationOptions options = new()
        {
            Enabled = ReadBool(configuration, "Enabled"),
            Interval = ReadSeconds(configuration, "IntervalSeconds"),
            BatchSize = ReadInt(configuration, "BatchSize", 50),
            LeaseDuration = TimeSpan.FromSeconds(ReadInt(configuration, "LeaseSeconds", 120)),
            MaxAttempts = ReadInt(configuration, "MaxAttempts", 5),
            RetryInitialDelay = TimeSpan.FromSeconds(ReadInt(configuration, "RetryInitialSeconds", 60)),
            RetryMaxDelay = TimeSpan.FromSeconds(ReadInt(configuration, "RetryMaxSeconds", 3600)),
        };
        options.ValidateForRegistration();

        services.TryAddSingleton<TimeProvider>(_ => TimeProvider.System);
        services.TryAddSingleton(options);

        // Parent host may pre-register the approved sender/eligibility; the
        // safe defaults below never pretend a message was sent.
        services.TryAddSingleton<IDirectorNotificationSender, DirectorNotificationFailClosedSender>();
        services.TryAddSingleton<IDirectorNotificationEligibility, DirectorNotificationAllowAllEligibility>();

        services.TryAddSingleton<IDirectorNotificationStore>(sp => new DirectorNotificationNpgsqlStore(
            sp.GetRequiredService<DirectorDatabase>().Identity));
        services.TryAddSingleton<IDirectorNotificationSourceProvider>(sp =>
        {
            DirectorDatabase database = sp.GetRequiredService<DirectorDatabase>();
            var resolver = new DirectorDeliveryArchiveRecipientResolver(
                database.Identity, database.Owner, sp.GetService<TimeProvider>());
            return new DirectorNotificationRegistrySourceProvider(
                database.Identity, resolver.ResolveAllAsync, database.Owner);
        });
        services.TryAddSingleton(sp => new DirectorNotificationScheduler(
            sp.GetRequiredService<IDirectorNotificationStore>(),
            sp.GetRequiredService<IDirectorNotificationSourceProvider>(),
            sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<DirectorNotificationOptions>()));
        services.TryAddSingleton(sp => new DirectorNotificationDeliveryService(
            sp.GetRequiredService<IDirectorNotificationStore>(),
            sp.GetRequiredService<IDirectorNotificationSender>(),
            sp.GetRequiredService<IDirectorNotificationEligibility>(),
            sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<DirectorNotificationOptions>()));

        if (options.IsEffectivelyEnabled)
        {
            services.AddHostedService<DirectorNotificationHostedService>();
        }
    }

    public void Map(IEndpointRouteBuilder routes)
    {
        ArgumentNullException.ThrowIfNull(routes);
        // No HTTP surface: planning and delivery run outside requests on the
        // injected lifecycle data source, never inside a decision request.
    }

    private static bool ReadBool(IConfiguration configuration, string name) =>
        bool.TryParse(configuration["DirectorLicensing:Notifications:" + name], out bool value) && value;

    private static int ReadInt(IConfiguration configuration, string name, int fallback)
    {
        string? raw = configuration["DirectorLicensing:Notifications:" + name];
        return int.TryParse(raw, System.Globalization.NumberStyles.Integer,
            System.Globalization.CultureInfo.InvariantCulture, out int value) && value > 0
            ? value
            : fallback;
    }

    private static TimeSpan? ReadSeconds(IConfiguration configuration, string name)
    {
        string? raw = configuration["DirectorLicensing:Notifications:" + name];
        return int.TryParse(raw, System.Globalization.NumberStyles.Integer,
            System.Globalization.CultureInfo.InvariantCulture, out int seconds) && seconds > 0
            ? TimeSpan.FromSeconds(seconds)
            : null;
    }
}

/// <summary>
/// Background runner: plan then deliver, once per configured interval.
/// Disabled options (or a missing interval on a directly-constructed
/// instance) exit immediately and touch nothing. Tick failures are logged
/// by exception type name only (store errors may embed connection details)
/// and retried next cycle; a failed tick never rolls back a decision --
/// delivery state lives only in the outbox.
/// </summary>
internal sealed class DirectorNotificationHostedService : BackgroundService
{
    private static readonly Action<ILogger, string, Exception?> LogTickFailure =
        LoggerMessage.Define<string>(LogLevel.Warning, new EventId(1, "DirectorNotificationTickFailed"),
            "Director notification tick failed ({ErrorType}). Retrying next cycle.");

    private readonly DirectorNotificationScheduler _scheduler;
    private readonly DirectorNotificationDeliveryService _delivery;
    private readonly DirectorNotificationOptions _options;
    private readonly ILogger<DirectorNotificationHostedService>? _logger;

    internal DirectorNotificationHostedService(
        DirectorNotificationScheduler scheduler,
        DirectorNotificationDeliveryService delivery,
        DirectorNotificationOptions options,
        ILogger<DirectorNotificationHostedService>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(scheduler);
        ArgumentNullException.ThrowIfNull(delivery);
        ArgumentNullException.ThrowIfNull(options);
        _scheduler = scheduler;
        _delivery = delivery;
        _options = options;
        _logger = logger;
    }

    /// <summary>One cycle: plan threshold series, then deliver due rows.</summary>
    internal async Task<DirectorNotificationCycleSummary> RunCycleAsync(CancellationToken ct)
    {
        DirectorNotificationPlanningSummary planning =
            await _scheduler.RunOnceAsync(ct).ConfigureAwait(false);
        DirectorNotificationDeliverySummary delivery =
            await _delivery.RunOnceAsync(ct).ConfigureAwait(false);
        return new DirectorNotificationCycleSummary(planning, delivery);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.IsEffectivelyEnabled)
        {
            return;
        }

        // ValidateForRegistration guarantees a positive interval here when
        // registered through the module; a directly-constructed worker with
        // no interval still refuses to guess a cadence.
        if (_options.Interval is null || _options.Interval.Value <= TimeSpan.Zero)
        {
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await RunCycleAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                if (_logger is not null)
                {
                    LogTickFailure(_logger, ex.GetType().Name, null);
                }
            }

            try
            {
                await Task.Delay(_options.Interval.Value, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }
}
