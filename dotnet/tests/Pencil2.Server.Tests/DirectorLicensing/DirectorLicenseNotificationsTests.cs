using System.Reflection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Pencil2.Server.DirectorLicensing;
using Pencil2.Server.Tests.MultiSchool;
using Xunit;

namespace Pencil2.Server.Tests.DirectorLicensing;

/// <summary>
/// V23 (slices of stages 09/15): the director-notification scheduler and
/// durable outbox delivery. Pure planner cases pin the threshold series
/// (licence 7d/3d/last-day, archive 30d/7d/last-day), missed-threshold
/// catch-up (only the nearest useful alert survives) and renewal versioning.
/// Delivery cases run against an in-memory store double that mirrors the
/// SQL fencing semantics (lease, token, retry, dead-letter) with a mutable
/// clock, a recording sender, and eligibility doubles -- the test sender
/// exists only here, never in the server assembly. Two PostgreSQL 19 cases
/// (skipped without the loopback fixture) apply Notifications.sql twice and
/// exercise the real SKIP LOCKED claiming/fencing SQL. No school, student,
/// staff or contact content appears in any message or dedup key.
/// </summary>
public sealed class DirectorLicenseNotificationsTests(DisposableCluster cluster) : IClassFixture<DisposableCluster>
{
    private static readonly DateTimeOffset Deadline = new(2027, 1, 15, 10, 0, 0, TimeSpan.Zero);

    // ------------------------------------------------------------ planner (pure)

    [Fact]
    public void V23PlannerFutureThresholdsPlansFullLicenceSeriesWithStableKeys()
    {
        Guid directorId = Guid.NewGuid();
        DateTimeOffset now = Deadline.AddDays(-8);

        IReadOnlyList<DirectorNotificationPlan> plans =
            DirectorNotificationPlanner.PlanLicenseReminders(now, directorId, licenseRevision: 3, Deadline);

        Assert.Equal(3, plans.Count);
        Assert.Equal(
            [DirectorNotificationKinds.License7Days, DirectorNotificationKinds.License3Days, DirectorNotificationKinds.LicenseLastDay],
            plans.Select(plan => plan.Kind).ToArray());
        Assert.Equal(
            [Deadline.AddDays(-7), Deadline.AddDays(-3), Deadline.AddDays(-1)],
            plans.Select(plan => plan.DueAtUtc).ToArray());
        Assert.All(plans, plan =>
        {
            Assert.Equal(directorId, plan.RecipientId);
            Assert.Equal(directorId, plan.SourceId);
            Assert.Equal(3, plan.SourceVersion);
            Assert.Equal(Deadline, plan.DeadlineUtc);
            Assert.Equal(
                $"license-reminder:{directorId:D}:{plan.SourceVersion}:{plan.ThresholdDays}",
                plan.DedupKey);
        });
    }

    [Fact]
    public void V23PlannerMissedThresholdsOnlyNearestUsefulAlertSurvives()
    {
        Guid directorId = Guid.NewGuid();

        // Worker stopped until 2 days before the deadline: the 7d and 3d
        // thresholds were both missed. Only the nearest useful alert (3d,
        // already due) is kept immediate; the older 7d is skipped and the
        // future last-day alert is still planned.
        IReadOnlyList<DirectorNotificationPlan> plans = DirectorNotificationPlanner.PlanLicenseReminders(
            Deadline.AddDays(-2), directorId, licenseRevision: 1, Deadline);

        Assert.Equal(
            [DirectorNotificationKinds.License3Days, DirectorNotificationKinds.LicenseLastDay],
            plans.Select(plan => plan.Kind).ToArray());
        Assert.Equal(Deadline.AddDays(-3), plans[0].DueAtUtc);
        Assert.Equal(Deadline.AddDays(-1), plans[1].DueAtUtc);
        Assert.DoesNotContain(plans, plan => plan.Kind == DirectorNotificationKinds.License7Days);
    }

    [Fact]
    public void V23PlannerInsideLastDayOnlyLastDayAlertImmediatelyDue()
    {
        Guid directorId = Guid.NewGuid();
        DateTimeOffset now = Deadline.AddHours(-12);

        IReadOnlyList<DirectorNotificationPlan> plans = DirectorNotificationPlanner.PlanLicenseReminders(
            now, directorId, licenseRevision: 1, Deadline);

        DirectorNotificationPlan only = Assert.Single(plans);
        Assert.Equal(DirectorNotificationKinds.LicenseLastDay, only.Kind);
        Assert.True(only.DueAtUtc <= now);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void V23PlannerAtOrAfterDeadlinePlansNothing(double hoursAfterDeadline)
    {
        Guid directorId = Guid.NewGuid();
        DateTimeOffset now = Deadline.AddHours(hoursAfterDeadline);

        IReadOnlyList<DirectorNotificationPlan> plans = DirectorNotificationPlanner.PlanLicenseReminders(
            now, directorId, licenseRevision: 1, Deadline);

        Assert.Empty(plans);
    }

    [Fact]
    public void V23PlannerArchiveThresholdsAndMissedCatchUp()
    {
        Guid archiveId = Guid.NewGuid();
        Guid successorId = Guid.NewGuid();

        IReadOnlyList<DirectorNotificationPlan> full = DirectorNotificationPlanner.PlanArchiveReminders(
            Deadline.AddDays(-31), archiveId, successorId, generation: 2, Deadline);
        Assert.Equal(
            [DirectorNotificationKinds.Archive30Days, DirectorNotificationKinds.Archive7Days, DirectorNotificationKinds.ArchiveLastDay],
            full.Select(plan => plan.Kind).ToArray());
        Assert.All(full, plan =>
        {
            Assert.Equal(successorId, plan.RecipientId);
            Assert.Equal(archiveId, plan.SourceId);
            Assert.Equal(2, plan.SourceVersion);
            Assert.Equal($"archive-reminder:{archiveId:D}:2:{plan.ThresholdDays}:{successorId:D}", plan.DedupKey);
        });

        // 5 days before purge: 30d and 7d missed. The nearest useful alert
        // (7d, already due) survives immediate; 30d is skipped.
        IReadOnlyList<DirectorNotificationPlan> caughtUp = DirectorNotificationPlanner.PlanArchiveReminders(
            Deadline.AddDays(-5), archiveId, successorId, generation: 2, Deadline);
        Assert.Equal(
            [DirectorNotificationKinds.Archive7Days, DirectorNotificationKinds.ArchiveLastDay],
            caughtUp.Select(plan => plan.Kind).ToArray());
    }

    [Fact]
    public void V23PlannerRenewalVersionChangesDedupKeysSameVersionIsStable()
    {
        Guid directorId = Guid.NewGuid();
        DateTimeOffset now = Deadline.AddDays(-8);

        IReadOnlyList<DirectorNotificationPlan> revision1 =
            DirectorNotificationPlanner.PlanLicenseReminders(now, directorId, 1, Deadline);
        IReadOnlyList<DirectorNotificationPlan> revision1Again =
            DirectorNotificationPlanner.PlanLicenseReminders(now, directorId, 1, Deadline);
        IReadOnlyList<DirectorNotificationPlan> revision2 =
            DirectorNotificationPlanner.PlanLicenseReminders(now, directorId, 2, Deadline.AddDays(30));

        Assert.Equal(
            revision1.Select(plan => plan.DedupKey).ToArray(),
            revision1Again.Select(plan => plan.DedupKey).ToArray());
        Assert.All(revision2, plan => Assert.DoesNotContain(revision1, old => old.DedupKey == plan.DedupKey));
    }

    [Fact]
    public void V23RetryDelayDoublesPerFailureAndCaps()
    {
        DirectorNotificationOptions options = EnabledOptions(maxAttempts: 10);

        Assert.Equal(TimeSpan.FromSeconds(60), DirectorNotificationPlanner.NextRetryDelay(1, options));
        Assert.Equal(TimeSpan.FromSeconds(120), DirectorNotificationPlanner.NextRetryDelay(2, options));
        Assert.Equal(TimeSpan.FromSeconds(240), DirectorNotificationPlanner.NextRetryDelay(3, options));
        Assert.Equal(TimeSpan.FromHours(1), DirectorNotificationPlanner.NextRetryDelay(20, options));
    }

    [Fact]
    public void V23NotificationMessageCarriesNoSchoolOrContactContent()
    {
        // The sender contract is pinned: no school/student/staff/contact
        // surface can creep into the message (or from there into logs).
        string[] propertyNames = typeof(DirectorNotificationMessage)
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Select(property => property.Name)
            .ToArray();
        Assert.All(propertyNames, name =>
        {
            Assert.DoesNotContain("School", name, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Student", name, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Contact", name, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Name", name, StringComparison.OrdinalIgnoreCase);
        });

        Guid directorId = Guid.NewGuid();
        DirectorNotificationPlan plan = DirectorNotificationPlanner.PlanLicenseReminders(
            Deadline.AddDays(-8), directorId, 1, Deadline)[0];
        Assert.DoesNotContain(" ", plan.DedupKey, StringComparison.Ordinal);
        Assert.DoesNotContain("@", plan.DedupKey, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------ delivery (fake store)

    [Fact]
    public async Task V23DeliveryClaimsOnceDeliversOnceAndNeverResends()
    {
        var clock = new MutableClock(Deadline.AddDays(-7));
        var store = new FakeNotificationStore();
        var sender = new RecordingSender();
        DirectorNotificationPlan plan = SinglePlan(clock.GetUtcNow(), Guid.NewGuid());
        Assert.True(await store.EnqueueAsync(plan, CancellationToken.None));
        Assert.False(await store.EnqueueAsync(plan, CancellationToken.None));

        DirectorNotificationDeliveryService delivery = Delivery(store, sender, clock);
        DirectorNotificationDeliverySummary summary = await delivery.RunOnceAsync(CancellationToken.None);

        Assert.True(summary.Enabled);
        Assert.Equal(1, summary.Claimed);
        Assert.Equal(1, summary.Delivered);
        DirectorNotificationMessage sent = Assert.Single(sender.Sent);
        Assert.Equal(plan.DedupKey, sent.DedupKey);
        Assert.Equal(plan.RecipientId, sent.RecipientId);
        Assert.Equal(1, sent.Attempt);
        Assert.Equal(store.SnapshotRow(plan.DedupKey).Id, sent.OutboxId);

        FakeRowState row = store.SnapshotRow(plan.DedupKey);
        Assert.Equal(DirectorNotificationStatuses.Delivered, row.Status);
        Assert.Equal(clock.GetUtcNow(), row.DeliveredAtUtc);
        Assert.Equal(1, row.Attempts);

        // A second tick (e.g. after a restart) sends nothing again.
        DirectorNotificationDeliverySummary second = await delivery.RunOnceAsync(CancellationToken.None);
        Assert.Equal(0, second.Claimed);
        Assert.Single(sender.Sent);
    }

    [Fact]
    public async Task V23DeliveryNotYetDueIsNotClaimed()
    {
        var clock = new MutableClock(Deadline.AddDays(-8));
        var store = new FakeNotificationStore();
        var sender = new RecordingSender();
        Assert.True(await store.EnqueueAsync(SinglePlan(Deadline.AddDays(-8), Guid.NewGuid()), CancellationToken.None));

        DirectorNotificationDeliverySummary summary =
            await Delivery(store, sender, clock).RunOnceAsync(CancellationToken.None);

        Assert.Equal(0, summary.Claimed);
        Assert.Empty(sender.Sent);
    }

    [Fact]
    public async Task V23DeliveryExpiredLeaseIsReclaimedAndStaleTokenCannotComplete()
    {
        var clock = new MutableClock(Deadline.AddDays(-7));
        var store = new FakeNotificationStore();
        var sender = new RecordingSender();
        DirectorNotificationPlan plan = SinglePlan(clock.GetUtcNow(), Guid.NewGuid());
        await store.EnqueueAsync(plan, CancellationToken.None);

        // Worker A leases the row, then stalls past its lease.
        IReadOnlyList<DirectorNotificationClaim> claimA =
            await store.ClaimDueAsync(clock.GetUtcNow(), TimeSpan.FromMinutes(1), batchSize: 10, CancellationToken.None);
        DirectorNotificationClaim stale = Assert.Single(claimA);

        // Worker B cannot claim while A's lease is live...
        Assert.Empty(await store.ClaimDueAsync(
            clock.GetUtcNow().AddSeconds(30), TimeSpan.FromMinutes(1), 10, CancellationToken.None));

        // ...but reclaims once the lease expires, and delivers exactly once.
        clock.Advance(TimeSpan.FromMinutes(2));
        DirectorNotificationDeliverySummary summary =
            await Delivery(store, sender, clock).RunOnceAsync(CancellationToken.None);
        Assert.Equal(1, summary.Delivered);
        Assert.Single(sender.Sent);

        // A's stale token can no longer complete, fail or cancel the row.
        Assert.False(await store.CompleteDeliveryAsync(stale.Id, stale.ClaimToken, clock.GetUtcNow(), CancellationToken.None));
        Assert.False(await store.CancelClaimedAsync(stale.Id, stale.ClaimToken, clock.GetUtcNow(), CancellationToken.None));
        Assert.Equal(DirectorNotificationStatuses.Delivered, store.SnapshotRow(plan.DedupKey).Status);
        Assert.Single(sender.Sent);
    }

    [Fact]
    public async Task V23DeliveryFailedSenderRetriesWithBackoffThenDeadLetters()
    {
        var start = Deadline.AddDays(-7);
        var clock = new MutableClock(start);
        var store = new FakeNotificationStore();
        var sender = new RecordingSender
        {
            OnSend = _ => throw new InvalidOperationException("synthetic provider failure"),
        };
        DirectorNotificationPlan plan = SinglePlan(start, Guid.NewGuid());
        await store.EnqueueAsync(plan, CancellationToken.None);
        DirectorNotificationDeliveryService delivery =
            Delivery(store, sender, clock, options: EnabledOptions(maxAttempts: 3));

        DirectorNotificationDeliverySummary first = await delivery.RunOnceAsync(CancellationToken.None);
        Assert.Equal(1, first.Claimed);
        Assert.Equal(1, first.Retried);
        Assert.Equal(0, first.DeadLettered);
        FakeRowState afterFirst = store.SnapshotRow(plan.DedupKey);
        Assert.Equal(1, afterFirst.Attempts);
        Assert.Equal(start.AddSeconds(60), afterFirst.NextAttemptAtUtc);
        Assert.Equal(DirectorNotificationStatuses.Pending, afterFirst.Status);

        // Not due again until the backoff instant (restart-safe: state is durable).
        Assert.Equal(0, (await delivery.RunOnceAsync(CancellationToken.None)).Claimed);

        clock.Advance(TimeSpan.FromSeconds(60));
        DirectorNotificationDeliverySummary second = await delivery.RunOnceAsync(CancellationToken.None);
        Assert.Equal(1, second.Retried);
        Assert.Equal(start.AddSeconds(60 + 120), store.SnapshotRow(plan.DedupKey).NextAttemptAtUtc);

        clock.Advance(TimeSpan.FromSeconds(120));
        DirectorNotificationDeliverySummary third = await delivery.RunOnceAsync(CancellationToken.None);
        Assert.Equal(1, third.DeadLettered);
        FakeRowState dead = store.SnapshotRow(plan.DedupKey);
        Assert.Equal(DirectorNotificationStatuses.Failed, dead.Status);
        Assert.Equal(3, dead.Attempts);
        Assert.Equal(3, sender.Sent.Count);
        Assert.Equal([1, 2, 3], sender.Sent.Select(message => message.Attempt).ToArray());
    }

    [Fact]
    public async Task V23DeliveryIneligibleRecipientIsCancelledWithoutSending()
    {
        var clock = new MutableClock(Deadline.AddDays(-7));
        var store = new FakeNotificationStore();
        var sender = new RecordingSender();
        DirectorNotificationPlan plan = SinglePlan(clock.GetUtcNow(), Guid.NewGuid());
        await store.EnqueueAsync(plan, CancellationToken.None);

        var delivery = new DirectorNotificationDeliveryService(
            store, sender, new StubEligibility(_ => false), clock, EnabledOptions());
        DirectorNotificationDeliverySummary summary = await delivery.RunOnceAsync(CancellationToken.None);

        Assert.Equal(1, summary.Cancelled);
        Assert.Empty(sender.Sent);
        Assert.Equal(DirectorNotificationStatuses.Cancelled, store.SnapshotRow(plan.DedupKey).Status);
        Assert.Equal(0, store.SnapshotRow(plan.DedupKey).Attempts);
    }

    [Fact]
    public async Task V23DeliveryStaleThresholdAfterDeadlineIsCancelledWithoutSending()
    {
        // Row planned for the last day, but the worker only wakes after the
        // deadline itself: the alert is expired and must be skipped.
        var clock = new MutableClock(Deadline.AddHours(1));
        var store = new FakeNotificationStore();
        var sender = new RecordingSender();
        var plan = new DirectorNotificationPlan(
            DirectorNotificationPlanner.DedupKey(DirectorNotificationSourceKinds.License, Guid.NewGuid(), 1, 1),
            DirectorNotificationKinds.LicenseLastDay,
            Guid.NewGuid(),
            Deadline.AddDays(-1),
            Deadline,
            DirectorNotificationSourceKinds.License,
            Guid.NewGuid(),
            1,
            ThresholdDays: 1);
        await store.EnqueueAsync(plan, CancellationToken.None);

        DirectorNotificationDeliverySummary summary =
            await Delivery(store, sender, clock).RunOnceAsync(CancellationToken.None);

        Assert.Equal(1, summary.Cancelled);
        Assert.Empty(sender.Sent);
        Assert.Equal(DirectorNotificationStatuses.Cancelled, store.SnapshotRow(plan.DedupKey).Status);
    }

    [Fact]
    public async Task V23DeliveryAndSchedulerDisabledTouchNothing()
    {
        var clock = new MutableClock(Deadline.AddDays(-7));
        var store = new FakeNotificationStore();
        var provider = new FakeSourceProvider();
        var sender = new RecordingSender();
        DirectorNotificationOptions disabled = new() { Enabled = false };

        var delivery = new DirectorNotificationDeliveryService(
            store, sender, new DirectorNotificationAllowAllEligibility(), clock, disabled);
        var scheduler = new DirectorNotificationScheduler(
            store, provider, clock, disabled);

        Assert.False((await delivery.RunOnceAsync(CancellationToken.None)).Enabled);
        Assert.False((await scheduler.RunOnceAsync(CancellationToken.None)).Enabled);
        Assert.Equal(0, store.ClaimCalls);
        Assert.Equal(0, store.EnqueueCalls);
        Assert.Equal(0, provider.LoadCalls);
        Assert.Empty(sender.Sent);
    }

    // ------------------------------------------------------------ scheduler + renewal

    [Fact]
    public async Task V23SchedulerRenewalCancelsPreviousVersionSeriesAndPlansNewOne()
    {
        var clock = new MutableClock(Deadline.AddDays(-8));
        var store = new FakeNotificationStore();
        var provider = new FakeSourceProvider();
        Guid directorId = Guid.NewGuid();
        provider.Sources.Add(new DirectorNotificationSource(
            DirectorNotificationSourceKinds.License, directorId, directorId, 1, Deadline));
        var scheduler = new DirectorNotificationScheduler(store, provider, clock, EnabledOptions());

        DirectorNotificationPlanningSummary firstTick = await scheduler.RunOnceAsync(CancellationToken.None);
        Assert.Equal(3, firstTick.Enqueued);
        string[] oldKeys = store.Rows.Select(row => row.DedupKey).ToArray();

        // Renewal: revision 2 with a later deadline supersedes version 1.
        provider.Sources.Clear();
        provider.Sources.Add(new DirectorNotificationSource(
            DirectorNotificationSourceKinds.License, directorId, directorId, 2, Deadline.AddDays(30)));
        DirectorNotificationPlanningSummary secondTick = await scheduler.RunOnceAsync(CancellationToken.None);

        Assert.Equal(3, secondTick.Cancelled);
        Assert.Equal(3, secondTick.Enqueued);
        Assert.All(store.Rows.Where(row => oldKeys.Contains(row.DedupKey, StringComparer.Ordinal)),
            row => Assert.Equal(DirectorNotificationStatuses.Cancelled, row.Status));
        Assert.Equal(3, store.Rows.Count(row => row.Status == DirectorNotificationStatuses.Pending));
        Assert.All(store.Rows.Where(row => row.Status == DirectorNotificationStatuses.Pending),
            row => Assert.Contains(":2:", row.DedupKey, StringComparison.Ordinal));
    }

    [Fact]
    public async Task V23SchedulerMissedThresholdsEnqueuesNearestUsefulAlertThenDeliversInOrder()
    {
        // Worker down until 2 days before expiry: the 7d alert is skipped,
        // the nearest useful missed alert (3d) is due immediately, and the
        // last-day alert follows the next day -- each exactly once.
        var clock = new MutableClock(Deadline.AddDays(-2));
        var store = new FakeNotificationStore();
        var provider = new FakeSourceProvider();
        var sender = new RecordingSender();
        Guid directorId = Guid.NewGuid();
        provider.Sources.Add(new DirectorNotificationSource(
            DirectorNotificationSourceKinds.License, directorId, directorId, 1, Deadline));
        var scheduler = new DirectorNotificationScheduler(store, provider, clock, EnabledOptions());
        var delivery = Delivery(store, sender, clock);

        DirectorNotificationPlanningSummary planning = await scheduler.RunOnceAsync(CancellationToken.None);
        Assert.Equal(2, planning.Planned);
        Assert.Contains(store.Rows, row => row.Kind == DirectorNotificationKinds.License3Days);
        Assert.Contains(store.Rows, row => row.Kind == DirectorNotificationKinds.LicenseLastDay);
        Assert.DoesNotContain(store.Rows, row => row.Kind == DirectorNotificationKinds.License7Days);

        Assert.Equal(1, (await delivery.RunOnceAsync(CancellationToken.None)).Delivered);
        Assert.Equal(DirectorNotificationKinds.License3Days, Assert.Single(sender.Sent).Kind);

        clock.Advance(TimeSpan.FromDays(1));
        Assert.Equal(1, (await delivery.RunOnceAsync(CancellationToken.None)).Delivered);
        Assert.Equal(
            [DirectorNotificationKinds.License3Days, DirectorNotificationKinds.LicenseLastDay],
            sender.Sent.Select(message => message.Kind).ToArray());
    }

    // ------------------------------------------------------------ module + hosted worker

    [Fact]
    public void V23ModuleDisabledByDefaultRegistersNoHostedWorkerAndFailsClosed()
    {
        var services = new ServiceCollection();
        new DirectorNotificationsModule().Register(services, ConfigWith());

        Assert.DoesNotContain(services, descriptor =>
            descriptor.ServiceType == typeof(Microsoft.Extensions.Hosting.IHostedService));
        using ServiceProvider provider = services.BuildServiceProvider();
        Assert.False(provider.GetRequiredService<DirectorNotificationOptions>().Enabled);
        Assert.IsType<DirectorNotificationFailClosedSender>(
            provider.GetRequiredService<IDirectorNotificationSender>());
    }

    [Fact]
    public void V23ModuleEnabledWithIntervalRegistersHostedWorker()
    {
        var services = new ServiceCollection();
        new DirectorNotificationsModule().Register(services, ConfigWith(
            ("DirectorLicensing:Notifications:Enabled", "true"),
            ("DirectorLicensing:Notifications:IntervalSeconds", "60")));

        Assert.Contains(services, descriptor =>
            descriptor.ServiceType == typeof(Microsoft.Extensions.Hosting.IHostedService)
            && descriptor.ImplementationType == typeof(DirectorNotificationHostedService));
        using ServiceProvider provider = services.BuildServiceProvider();
        Assert.Equal(TimeSpan.FromSeconds(60), provider.GetRequiredService<DirectorNotificationOptions>().Interval);
    }

    [Fact]
    public void V23ModuleEnabledWithoutIntervalIsRejectedAtRegistration()
    {
        var services = new ServiceCollection();
        Assert.Throws<ArgumentException>(() => new DirectorNotificationsModule().Register(
            services, ConfigWith(("DirectorLicensing:Notifications:Enabled", "true"))));
    }

    [Fact]
    public async Task V23HostedWorkerDisabledExitsImmediatelyWithoutTicks()
    {
        var clock = new MutableClock(Deadline.AddDays(-7));
        var store = new FakeNotificationStore();
        var provider = new FakeSourceProvider();
        var sender = new RecordingSender();
        var scheduler = new DirectorNotificationScheduler(store, provider, clock, new DirectorNotificationOptions());
        var delivery = Delivery(store, sender, clock, options: new DirectorNotificationOptions());
        var worker = new DirectorNotificationHostedService(scheduler, delivery, new DirectorNotificationOptions());

        await worker.StartAsync(CancellationToken.None);
        await worker.StopAsync(CancellationToken.None);

        Assert.Equal(0, provider.LoadCalls);
        Assert.Equal(0, store.ClaimCalls);
        Assert.Empty(sender.Sent);
    }

    [Fact]
    public async Task V23HostedWorkerRunCyclePlansThenDelivers()
    {
        var clock = new MutableClock(Deadline.AddDays(-8));
        var store = new FakeNotificationStore();
        var provider = new FakeSourceProvider();
        var sender = new RecordingSender();
        Guid directorId = Guid.NewGuid();
        provider.Sources.Add(new DirectorNotificationSource(
            DirectorNotificationSourceKinds.License, directorId, directorId, 1, Deadline));
        DirectorNotificationOptions options = EnabledOptions();
        var scheduler = new DirectorNotificationScheduler(store, provider, clock, options);
        var delivery = Delivery(store, sender, clock, options);
        var worker = new DirectorNotificationHostedService(scheduler, delivery, options);

        DirectorNotificationCycleSummary first = await worker.RunCycleAsync(CancellationToken.None);
        Assert.Equal(3, first.Planning.Enqueued);
        Assert.Equal(0, first.Delivery.Delivered);

        clock.Advance(TimeSpan.FromDays(1));
        DirectorNotificationCycleSummary second = await worker.RunCycleAsync(CancellationToken.None);
        Assert.Equal(0, second.Planning.Enqueued);
        Assert.Equal(1, second.Delivery.Delivered);
        Assert.Equal(DirectorNotificationKinds.License7Days, Assert.Single(sender.Sent).Kind);
    }

    // ------------------------------------------------------------ PostgreSQL 19 (gated)

    [MultiSchoolPostgreSqlFact]
    public async Task V23PostgreSql19SupplementIsIdempotentAndTransactionalWriterRollsBack()
    {
        MultiSchoolFixture db = await cluster.GetAsync();
        await using var connection = new NpgsqlConnection(db.RegistryAdmin);
        await connection.OpenAsync();
        Guid recipientId = Guid.NewGuid();
        try
        {
            await ExecuteAsync(connection, """
                CREATE SCHEMA IF NOT EXISTS director;
                CREATE TABLE IF NOT EXISTS director.outbox (
                    id uuid primary key, dedup_key text unique, recipient_id uuid,
                    kind text, due_at timestamptz, delivered_at timestamptz null,
                    attempts int default 0);
                """);
            string sql = await File.ReadAllTextAsync(FindNotificationsSql());
            await ExecuteAsync(connection, sql);
            await ExecuteAsync(connection, sql);

            Guid directorId = recipientId;
            DirectorNotificationPlan plan = DirectorNotificationPlanner.PlanLicenseReminders(
                Deadline.AddDays(-8), directorId, 1, Deadline)[0];

            // Rolled-back decision transaction leaves no outbox row behind.
            await using (NpgsqlTransaction tx = await connection.BeginTransactionAsync())
            {
                Assert.True(await DirectorNotificationOutboxWriter.EnqueueAsync(connection, tx, plan, CancellationToken.None));
                await tx.RollbackAsync();
            }

            Assert.Equal(0L, await ScalarLongAsync(connection, """
                SELECT count(*) FROM director.outbox WHERE dedup_key = @key
                """, c => c.Parameters.AddWithValue("key", plan.DedupKey)));

            await using (NpgsqlTransaction tx = await connection.BeginTransactionAsync())
            {
                Assert.True(await DirectorNotificationOutboxWriter.EnqueueAsync(connection, tx, plan, CancellationToken.None));
                await tx.CommitAsync();
            }

            // Store retry of the same dedup key is a no-op, not a duplicate.
            await using var dataSource = NpgsqlDataSource.Create(db.RegistryAdmin);
            var store = new DirectorNotificationNpgsqlStore(dataSource);
            Assert.False(await store.EnqueueAsync(plan, CancellationToken.None));
            Assert.Equal(1L, await ScalarLongAsync(connection, """
                SELECT count(*) FROM director.outbox WHERE dedup_key = @key
                """, c => c.Parameters.AddWithValue("key", plan.DedupKey)));
        }
        finally
        {
            await ExecuteAsync(connection, "DELETE FROM director.outbox WHERE recipient_id = @r",
                c => c.Parameters.AddWithValue("r", recipientId));
        }
    }

    [MultiSchoolPostgreSqlFact]
    public async Task V23PostgreSql19ClaimFencingAcrossTwoWorkersWithExpiredLease()
    {
        MultiSchoolFixture db = await cluster.GetAsync();
        await using var connection = new NpgsqlConnection(db.RegistryAdmin);
        await connection.OpenAsync();
        Guid recipientId = Guid.NewGuid();
        try
        {
            await ExecuteAsync(connection, """
                CREATE SCHEMA IF NOT EXISTS director;
                CREATE TABLE IF NOT EXISTS director.outbox (
                    id uuid primary key, dedup_key text unique, recipient_id uuid,
                    kind text, due_at timestamptz, delivered_at timestamptz null,
                    attempts int default 0);
                """);
            await ExecuteAsync(connection, await File.ReadAllTextAsync(FindNotificationsSql()));

            await using var dataSource = NpgsqlDataSource.Create(db.RegistryAdmin);
            var store = new DirectorNotificationNpgsqlStore(dataSource);
            var plan = new DirectorNotificationPlan(
                "license-reminder:" + Guid.NewGuid().ToString("D") + ":1:7",
                DirectorNotificationKinds.License7Days,
                recipientId,
                Deadline.AddDays(-7),
                Deadline,
                DirectorNotificationSourceKinds.License,
                Guid.NewGuid(),
                1,
                ThresholdDays: 7);
            Assert.True(await store.EnqueueAsync(plan, CancellationToken.None));

            var t0 = Deadline.AddDays(-7);
            DirectorNotificationClaim workerA = Assert.Single(
                await store.ClaimDueAsync(t0, TimeSpan.FromMinutes(1), 10, CancellationToken.None));
            Assert.Empty(await store.ClaimDueAsync(t0.AddSeconds(30), TimeSpan.FromMinutes(1), 10, CancellationToken.None));

            DirectorNotificationClaim workerB = Assert.Single(
                await store.ClaimDueAsync(t0.AddMinutes(2), TimeSpan.FromMinutes(1), 10, CancellationToken.None));
            Assert.Equal(workerA.Id, workerB.Id);
            Assert.NotEqual(workerA.ClaimToken, workerB.ClaimToken);

            Assert.False(await store.CompleteDeliveryAsync(
                workerA.Id, workerA.ClaimToken, t0.AddMinutes(2), CancellationToken.None));
            Assert.True(await store.CompleteDeliveryAsync(
                workerB.Id, workerB.ClaimToken, t0.AddMinutes(2), CancellationToken.None));

            Assert.Equal("Delivered", await ScalarStringAsync(connection, """
                SELECT status FROM director.outbox WHERE dedup_key = @key
                """, c => c.Parameters.AddWithValue("key", plan.DedupKey)));
            Assert.Equal(1L, await ScalarLongAsync(connection, """
                SELECT attempts FROM director.outbox WHERE dedup_key = @key
                """, c => c.Parameters.AddWithValue("key", plan.DedupKey)));
        }
        finally
        {
            await ExecuteAsync(connection, "DELETE FROM director.outbox WHERE recipient_id = @r",
                c => c.Parameters.AddWithValue("r", recipientId));
        }
    }

    [Fact]
    public async Task V23CatchUpAlreadyEnqueuedThresholdsDeliversOnlyNearestUsefulAlert()
    {
        Guid archiveId = Guid.NewGuid();
        Guid ownerId = Guid.NewGuid();
        var clock = new MutableClock(Deadline.AddDays(-35));
        var store = new FakeNotificationStore();
        var sender = new RecordingSender();

        var sourceProvider = new FakeSourceProvider
        {
            Sources = { new DirectorNotificationSource(DirectorNotificationSourceKinds.Archive, archiveId, ownerId, 1, Deadline) },
        };
        var scheduler = new DirectorNotificationScheduler(store, sourceProvider, clock, EnabledOptions());
        await scheduler.RunOnceAsync(CancellationToken.None);
        Assert.Equal(3, store.Rows.Count);

        clock.Advance(TimeSpan.FromDays(34) + TimeSpan.FromHours(12));
        await scheduler.RunOnceAsync(CancellationToken.None);

        Assert.Equal(DirectorNotificationStatuses.Cancelled,
            store.SnapshotRow(DirectorNotificationPlanner.DedupKey(DirectorNotificationSourceKinds.Archive, archiveId, 1, 30, ownerId)).Status);
        Assert.Equal(DirectorNotificationStatuses.Cancelled,
            store.SnapshotRow(DirectorNotificationPlanner.DedupKey(DirectorNotificationSourceKinds.Archive, archiveId, 1, 7, ownerId)).Status);
        Assert.Equal(DirectorNotificationStatuses.Pending,
            store.SnapshotRow(DirectorNotificationPlanner.DedupKey(DirectorNotificationSourceKinds.Archive, archiveId, 1, 1, ownerId)).Status);

        DirectorNotificationDeliveryService delivery = Delivery(store, sender, clock);
        await delivery.RunOnceAsync(CancellationToken.None);
        DirectorNotificationMessage delivered = Assert.Single(sender.Sent);
        Assert.Equal(DirectorNotificationKinds.ArchiveLastDay, delivered.Kind);

        Guid licenseId = Guid.NewGuid();
        var directClock = new MutableClock(Deadline.AddDays(-10));
        var directStore = new FakeNotificationStore();
        var directSender = new RecordingSender();
        foreach (DirectorNotificationPlan plan in DirectorNotificationPlanner.PlanLicenseReminders(
            Deadline.AddDays(-10), licenseId, 1, Deadline))
        {
            Assert.True(await directStore.EnqueueAsync(plan, CancellationToken.None));
        }

        directClock.Advance(TimeSpan.FromDays(8)); // Deadline - 2d: 7d and 3d both due; 7d is superseded!
        DirectorNotificationDeliveryService directDelivery = Delivery(directStore, directSender, directClock);
        await directDelivery.RunOnceAsync(CancellationToken.None);

        Assert.Equal(DirectorNotificationStatuses.Cancelled,
            directStore.SnapshotRow(DirectorNotificationPlanner.DedupKey(DirectorNotificationSourceKinds.License, licenseId, 1, 7)).Status);
        DirectorNotificationMessage sentLicense = Assert.Single(directSender.Sent);
        Assert.Equal(DirectorNotificationKinds.License3Days, sentLicense.Kind);
    }

    [Fact]
    public async Task V23HoldEscalationImmediateDailyAndCatchUpWithoutBursting()
    {
        Guid archiveId = Guid.NewGuid();
        Guid holdId = Guid.NewGuid();
        Guid ownerId = Guid.NewGuid();
        DateTimeOffset reviewDueAt = new(2027, 2, 1, 8, 0, 0, TimeSpan.Zero);

        var clock = new MutableClock(reviewDueAt.AddMinutes(-5));
        var store = new FakeNotificationStore();
        var sender = new RecordingSender();
        var sourceProvider = new FakeSourceProvider
        {
            OverdueHolds = { new DirectorNotificationOverdueHold(archiveId, holdId, ownerId, reviewDueAt) },
        };
        var scheduler = new DirectorNotificationScheduler(
            store, sourceProvider, clock, EnabledOptions());

        await scheduler.RunOnceAsync(CancellationToken.None);
        Assert.Empty(store.Rows);

        clock.Advance(TimeSpan.FromMinutes(5));
        await scheduler.RunOnceAsync(CancellationToken.None);
        string day0Key = DirectorNotificationPlanner.HoldEscalationDedupKey(archiveId, holdId, 0);
        Assert.Equal(DirectorNotificationKinds.ArchiveHoldOverdue, store.SnapshotRow(day0Key).Kind);
        Assert.Contains(store.Events, ev => ev.Kind == "ArchiveHoldOverdue" && ev.ResourceId == archiveId);

        clock.Advance(TimeSpan.FromHours(75));
        await scheduler.RunOnceAsync(CancellationToken.None);
        string day3Key = DirectorNotificationPlanner.HoldEscalationDedupKey(archiveId, holdId, 3);
        Assert.Equal(DirectorNotificationStatuses.Cancelled, store.SnapshotRow(day0Key).Status);
        Assert.Equal(DirectorNotificationKinds.ArchiveHoldEscalation, store.SnapshotRow(day3Key).Kind);
        Assert.DoesNotContain(store.Rows, r => r.DedupKey.EndsWith(":1", StringComparison.Ordinal) || r.DedupKey.EndsWith(":2", StringComparison.Ordinal));
        Assert.Contains(store.Events, ev => ev.Kind == "ArchiveHoldDailyEscalated" && ev.ResourceId == archiveId);

        DirectorNotificationDeliveryService delivery = Delivery(store, sender, clock);
        await delivery.RunOnceAsync(CancellationToken.None);
        Assert.Equal(DirectorNotificationKinds.ArchiveHoldEscalation, Assert.Single(sender.Sent).Kind);

        clock.Advance(TimeSpan.FromHours(24));
        await scheduler.RunOnceAsync(CancellationToken.None);
        string day4Key = DirectorNotificationPlanner.HoldEscalationDedupKey(archiveId, holdId, 4);
        Assert.Equal(DirectorNotificationStatuses.Pending, store.SnapshotRow(day4Key).Status);

        sourceProvider.OverdueHolds.Clear();
        sourceProvider.NonOverdueHoldArchiveIds.Add(archiveId);
        await scheduler.RunOnceAsync(CancellationToken.None);
        Assert.Equal(DirectorNotificationStatuses.Cancelled, store.SnapshotRow(day4Key).Status);
    }

    [Fact]
    public async Task V23ArchiveAlertsStopWhenReservedOrRestoringAndDecisionsAreNotCancelled()
    {
        Guid archiveId = Guid.NewGuid();
        Guid ownerId = Guid.NewGuid();
        Guid directorId = Guid.NewGuid();
        var clock = new MutableClock(Deadline.AddDays(-20));
        var store = new FakeNotificationStore();
        var sender = new RecordingSender();

        foreach (DirectorNotificationPlan plan in DirectorNotificationPlanner.PlanArchiveReminders(
            Deadline.AddDays(-20), archiveId, ownerId, 1, Deadline))
        {
            await store.EnqueueAsync(plan, CancellationToken.None);
        }

        var decisionPlan = new DirectorNotificationPlan(
            $"subreq-decision:{Guid.NewGuid():D}:Approved",
            DirectorNotificationKinds.SubscriptionRequestApproved,
            directorId,
            clock.GetUtcNow(),
            DeadlineUtc: clock.GetUtcNow(),
            SourceKind: string.Empty,
            SourceId: Guid.Empty,
            SourceVersion: 0,
            ThresholdDays: 0);
        var otpPlan = new DirectorNotificationPlan(
            $"otp:{Guid.NewGuid():D}",
            "ContactVerification",
            directorId,
            clock.GetUtcNow(),
            DeadlineUtc: clock.GetUtcNow(),
            SourceKind: string.Empty,
            SourceId: Guid.Empty,
            SourceVersion: 0,
            ThresholdDays: 0);
        await store.EnqueueAsync(decisionPlan, CancellationToken.None);
        await store.EnqueueAsync(otpPlan, CancellationToken.None);

        var sourceProvider = new FakeSourceProvider
        {
            InactiveArchiveIds = { archiveId },
        };
        var scheduler = new DirectorNotificationScheduler(
            store, sourceProvider, clock, EnabledOptions());
        await scheduler.RunOnceAsync(CancellationToken.None);

        Assert.All(
            store.Rows.Where(r => r.Kind.StartsWith("archive.reminder.", StringComparison.Ordinal)),
            r => Assert.Equal(DirectorNotificationStatuses.Cancelled, r.Status));

        DirectorNotificationDeliveryService delivery = Delivery(store, sender, clock);
        await delivery.RunOnceAsync(CancellationToken.None);

        DirectorNotificationMessage sent = Assert.Single(sender.Sent);
        Assert.Equal(DirectorNotificationKinds.SubscriptionRequestApproved, sent.Kind);
        Assert.Equal(DirectorNotificationStatuses.Pending, store.SnapshotRow(otpPlan.DedupKey).Status);
    }

    [MultiSchoolPostgreSqlFact]
    public async Task V23PostgresDecisionsAndSupersededThresholdsUseRealSqlWithoutCancellingDecisions()
    {
        MultiSchoolFixture db = await cluster.GetAsync();
        await using var dataSource = NpgsqlDataSource.Create(db.RegistryAdmin);
        await using var connection = await dataSource.OpenConnectionAsync();
        string notifications = FindNotificationsSql();
        string core = Path.Combine(Path.GetDirectoryName(notifications)!, "..", "Schema", "00-core.sql");
        await ExecuteAsync(connection, await File.ReadAllTextAsync(core));
        await ExecuteAsync(connection, await File.ReadAllTextAsync(notifications));

        Guid recipientId = Guid.NewGuid();
        Guid licenseId = recipientId;
        var store = new DirectorNotificationNpgsqlStore(dataSource);
        DateTimeOffset t0 = Deadline.AddDays(-8);

        try
        {
            DirectorNotificationPlan decisionPlan = new(
                $"pg-decision:{Guid.NewGuid():D}",
                DirectorNotificationKinds.TransferCompleted,
                recipientId,
                t0,
                DeadlineUtc: t0,
                string.Empty,
                Guid.Empty,
                0,
                0);
            DirectorNotificationPlan otpPlan = new(
                $"pg-otp:{Guid.NewGuid():D}",
                "AccountRecovery",
                recipientId,
                t0,
                DeadlineUtc: t0,
                string.Empty,
                Guid.Empty,
                0,
                0);
            Assert.True(await store.EnqueueAsync(decisionPlan, CancellationToken.None));
            Assert.True(await store.EnqueueAsync(otpPlan, CancellationToken.None));

            foreach (DirectorNotificationPlan plan in DirectorNotificationPlanner.PlanLicenseReminders(
                t0, licenseId, 1, Deadline))
            {
                await store.EnqueueAsync(plan, CancellationToken.None);
            }

            int cancelled = await store.CancelSupersededThresholdsAsync(
                DirectorNotificationSourceKinds.License, licenseId, 1, recipientId, minKeptThresholdDays: 3, Deadline.AddDays(-2), CancellationToken.None);
            Assert.Equal(1, cancelled);

            IReadOnlyList<DirectorNotificationClaim> claimed = await store.ClaimDueAsync(
                Deadline.AddDays(-2), TimeSpan.FromMinutes(2), 10, CancellationToken.None);
            Assert.DoesNotContain(claimed, c => c.Kind == "AccountRecovery");
            Assert.Contains(claimed, c => c.Kind == DirectorNotificationKinds.TransferCompleted);
            Assert.Contains(claimed, c => c.Kind == DirectorNotificationKinds.License3Days);
            Assert.DoesNotContain(claimed, c => c.Kind == DirectorNotificationKinds.License7Days);
        }
        finally
        {
            await ExecuteAsync(connection, "DELETE FROM director.outbox WHERE recipient_id = @r",
                c => c.Parameters.AddWithValue("r", recipientId));
        }
    }

    // ------------------------------------------------------------ doubles + helpers

    private static DirectorNotificationOptions EnabledOptions(int maxAttempts = 5) => new()
    {
        Enabled = true,
        Interval = TimeSpan.FromMinutes(1),
        BatchSize = 10,
        LeaseDuration = TimeSpan.FromMinutes(2),
        MaxAttempts = maxAttempts,
        RetryInitialDelay = TimeSpan.FromSeconds(60),
        RetryMaxDelay = TimeSpan.FromHours(1),
    };

    private static DirectorNotificationPlan SinglePlan(DateTimeOffset basis, Guid directorId) =>
        // Choose the 7d plan (due Deadline-7d) regardless of the basis clock.
        DirectorNotificationPlanner.PlanLicenseReminders(Deadline.AddDays(-8), directorId, 1, Deadline)[0]
        with { DueAtUtc = basis <= Deadline.AddDays(-7) ? Deadline.AddDays(-7) : basis };

    private static DirectorNotificationDeliveryService Delivery(
        IDirectorNotificationStore store,
        IDirectorNotificationSender sender,
        MutableClock clock,
        DirectorNotificationOptions? options = null) =>
        new(store, sender, new DirectorNotificationAllowAllEligibility(), clock, options ?? EnabledOptions());

    private static IConfiguration ConfigWith(params (string Key, string Value)[] entries) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(entries.ToDictionary(entry => entry.Key, entry => (string?)entry.Value))
            .Build();

    private static string FindNotificationsSql()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        for (int depth = 0; depth < 10 && directory is not null; depth++)
        {
            string candidate = Path.Combine(
                directory.FullName,
                "dotnet/src/Pencil2.Server/DirectorLicensing/Notifications/Notifications.sql");
            if (File.Exists(candidate))
            {
                return candidate;
            }

            directory = directory.Parent;
        }

        throw new FileNotFoundException("Notifications.sql was not found above the test output directory.");
    }

    private static async Task<int> ExecuteAsync(
        NpgsqlConnection connection, string sql, Action<NpgsqlCommand>? configure = null)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        configure?.Invoke(command);
        return await command.ExecuteNonQueryAsync();
    }

    private static async Task<long> ScalarLongAsync(
        NpgsqlConnection connection, string sql, Action<NpgsqlCommand>? configure = null)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        configure?.Invoke(command);
        object? scalar = await command.ExecuteScalarAsync();
        return Convert.ToInt64(scalar, System.Globalization.CultureInfo.InvariantCulture);
    }

    private static async Task<string> ScalarStringAsync(
        NpgsqlConnection connection, string sql, Action<NpgsqlCommand>? configure = null)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        configure?.Invoke(command);
        object? scalar = await command.ExecuteScalarAsync();
        return scalar as string ?? string.Empty;
    }

    private sealed class MutableClock(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _now = start;

        public override DateTimeOffset GetUtcNow() => _now;

        internal void Advance(TimeSpan delta) => _now = _now.Add(delta);
    }

    private sealed class RecordingSender : IDirectorNotificationSender
    {
        internal List<DirectorNotificationMessage> Sent { get; } = [];

        internal Func<DirectorNotificationMessage, Task>? OnSend { get; init; }

        public Task SendAsync(DirectorNotificationMessage message, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Sent.Add(message);
            return OnSend?.Invoke(message) ?? Task.CompletedTask;
        }
    }

    private sealed class StubEligibility(Func<DirectorNotificationMessage, bool> predicate) : IDirectorNotificationEligibility
    {
        public Task<bool> IsEligibleAsync(DirectorNotificationMessage message, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(predicate(message));
        }
    }

    private sealed class FakeSourceProvider : IDirectorNotificationSourceProvider, IDirectorNotificationSupplementProvider
    {
        internal List<DirectorNotificationSource> Sources { get; } = [];

        internal List<Guid> InactiveArchiveIds { get; } = [];

        internal List<DirectorNotificationOverdueHold> OverdueHolds { get; } = [];

        internal List<Guid> NonOverdueHoldArchiveIds { get; } = [];

        internal int LoadCalls { get; private set; }

        public Task<IReadOnlyList<DirectorNotificationSource>> LoadAsync(DateTimeOffset nowUtc, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            LoadCalls++;
            return Task.FromResult<IReadOnlyList<DirectorNotificationSource>>(Sources.ToList());
        }

        public Task<DirectorNotificationSupplements> LoadSupplementsAsync(DateTimeOffset nowUtc, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(new DirectorNotificationSupplements(
                InactiveArchiveIds.ToList(),
                OverdueHolds.ToList(),
                NonOverdueHoldArchiveIds.ToList()));
        }
    }

    private sealed record FakeRowState(
        Guid Id,
        string DedupKey,
        string Kind,
        string Status,
        int Attempts,
        DateTimeOffset? DeliveredAtUtc,
        DateTimeOffset? NextAttemptAtUtc);

    /// <summary>
    /// In-memory mirror of the SQL store semantics: dedup-on-conflict,
    /// lease fencing with expiry, failure backoff state and version
    /// cancellation. The PostgreSQL cases above verify the real SQL.
    /// </summary>
    private sealed class FakeNotificationStore : IDirectorNotificationStore
    {
        private sealed class Row
        {
            internal required Guid Id { get; init; }
            internal required DirectorNotificationPlan Plan { get; init; }
            internal string Status { get; set; } = DirectorNotificationStatuses.Pending;
            internal int Attempts { get; set; }
            internal DateTimeOffset? NextAttemptAtUtc { get; set; }
            internal DateTimeOffset? DeliveredAtUtc { get; set; }
            internal Guid? ClaimToken { get; set; }
            internal DateTimeOffset? ClaimExpiresAtUtc { get; set; }
        }

        private readonly object _gate = new();
        private readonly Dictionary<string, Row> _rows = new(StringComparer.Ordinal);

        internal int ClaimCalls { get; private set; }
        internal int EnqueueCalls { get; private set; }
        internal List<(string Kind, Guid ResourceId)> Events { get; } = [];

        internal List<FakeRowState> Rows
        {
            get
            {
                lock (_gate)
                {
                    return _rows.Values.Select(Snapshot).ToList();
                }
            }
        }

        internal FakeRowState SnapshotRow(string dedupKey)
        {
            lock (_gate)
            {
                return Snapshot(_rows[dedupKey]);
            }
        }

        public Task<bool> EnqueueAsync(DirectorNotificationPlan plan, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            lock (_gate)
            {
                EnqueueCalls++;
                if (_rows.ContainsKey(plan.DedupKey))
                {
                    return Task.FromResult(false);
                }

                _rows[plan.DedupKey] = new Row { Id = Guid.NewGuid(), Plan = plan };
                return Task.FromResult(true);
            }
        }

        public Task<int> CancelPendingForSourceAsync(
            string sourceKind, Guid sourceId, long? beforeVersionExclusive, DateTimeOffset nowUtc, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            lock (_gate)
            {
                int cancelled = 0;
                foreach (Row row in _rows.Values)
                {
                    bool matches = row.Plan.SourceKind == sourceKind
                        && row.Plan.SourceId == sourceId
                        && row.DeliveredAtUtc is null
                        && (beforeVersionExclusive is null || row.Plan.SourceVersion < beforeVersionExclusive.Value)
                        && (row.Status == DirectorNotificationStatuses.Pending
                            || (row.Status == DirectorNotificationStatuses.Claimed
                                && row.ClaimExpiresAtUtc is { } expires && expires <= nowUtc));
                    if (matches)
                    {
                        row.Status = DirectorNotificationStatuses.Cancelled;
                        row.ClaimToken = null;
                        row.ClaimExpiresAtUtc = null;
                        row.NextAttemptAtUtc = null;
                        cancelled++;
                    }
                }

                return Task.FromResult(cancelled);
            }
        }

        public Task<IReadOnlyList<DirectorNotificationClaim>> ClaimDueAsync(
            DateTimeOffset nowUtc, TimeSpan leaseDuration, int batchSize, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            lock (_gate)
            {
                ClaimCalls++;
                List<Row> due = _rows.Values
                    .Where(row => row.Plan.Kind is not ("ContactVerification" or "AccountRecovery" or "DeviceStepUp")
                        && row.DeliveredAtUtc is null
                        && (row.NextAttemptAtUtc ?? row.Plan.DueAtUtc) <= nowUtc
                        && (row.Status == DirectorNotificationStatuses.Pending
                            || (row.Status == DirectorNotificationStatuses.Claimed
                                && (row.ClaimExpiresAtUtc is null || row.ClaimExpiresAtUtc.Value <= nowUtc))))
                    .OrderBy(row => row.NextAttemptAtUtc ?? row.Plan.DueAtUtc)
                    .ThenBy(row => row.Id)
                    .Take(batchSize)
                    .ToList();

                var claims = new List<DirectorNotificationClaim>(due.Count);
                foreach (Row row in due)
                {
                    Guid token = Guid.NewGuid();
                    DateTimeOffset expires = nowUtc.Add(leaseDuration);
                    row.Status = DirectorNotificationStatuses.Claimed;
                    row.ClaimToken = token;
                    row.ClaimExpiresAtUtc = expires;
                    claims.Add(new DirectorNotificationClaim(
                        row.Id,
                        row.Plan.DedupKey,
                        row.Plan.RecipientId,
                        row.Plan.Kind,
                        row.Plan.DueAtUtc,
                        row.Plan.DeadlineUtc,
                        row.Plan.SourceKind,
                        row.Plan.SourceId,
                        row.Plan.SourceVersion,
                        row.Plan.ThresholdDays,
                        row.Attempts,
                        token,
                        expires));
                }

                return Task.FromResult<IReadOnlyList<DirectorNotificationClaim>>(claims);
            }
        }

        public Task<bool> CompleteDeliveryAsync(Guid id, Guid claimToken, DateTimeOffset nowUtc, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            lock (_gate)
            {
                Row? row = LiveLease(id, claimToken, nowUtc);
                if (row is null)
                {
                    return Task.FromResult(false);
                }

                row.Status = DirectorNotificationStatuses.Delivered;
                row.DeliveredAtUtc = nowUtc;
                row.Attempts++;
                ClearLease(row);
                return Task.FromResult(true);
            }
        }

        public Task<DirectorNotificationFailureOutcome> RecordFailureAsync(
            Guid id, Guid claimToken, DateTimeOffset nowUtc, DateTimeOffset nextAttemptUtc,
            bool deadLetter, string errorCode, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            lock (_gate)
            {
                Row? row = LiveLease(id, claimToken, nowUtc);
                if (row is null)
                {
                    return Task.FromResult(DirectorNotificationFailureOutcome.LeaseLost);
                }

                row.Attempts++;
                ClearLease(row);
                if (deadLetter)
                {
                    row.Status = DirectorNotificationStatuses.Failed;
                    row.NextAttemptAtUtc = null;
                    return Task.FromResult(DirectorNotificationFailureOutcome.DeadLettered);
                }

                row.Status = DirectorNotificationStatuses.Pending;
                row.NextAttemptAtUtc = nextAttemptUtc;
                return Task.FromResult(DirectorNotificationFailureOutcome.RetryScheduled);
            }
        }

        public Task<bool> CancelClaimedAsync(Guid id, Guid claimToken, DateTimeOffset nowUtc, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            lock (_gate)
            {
                Row? row = _rows.Values.FirstOrDefault(candidate => candidate.Id == id
                    && candidate.Status == DirectorNotificationStatuses.Claimed
                    && candidate.ClaimToken == claimToken);
                if (row is null)
                {
                    return Task.FromResult(false);
                }

                row.Status = DirectorNotificationStatuses.Cancelled;
                ClearLease(row);
                row.NextAttemptAtUtc = null;
                return Task.FromResult(true);
            }
        }

        public Task<int> CancelSupersededThresholdsAsync(
            string sourceKind, Guid sourceId, long sourceVersion, Guid recipientId,
            int minKeptThresholdDays, DateTimeOffset nowUtc, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            lock (_gate)
            {
                int cancelled = 0;
                foreach (Row row in _rows.Values)
                {
                    if (row.Plan.SourceKind == sourceKind
                        && row.Plan.SourceId == sourceId
                        && row.Plan.SourceVersion == sourceVersion
                        && row.Plan.RecipientId == recipientId
                        && row.Plan.ThresholdDays > minKeptThresholdDays
                        && row.DeliveredAtUtc is null
                        && (row.Status == DirectorNotificationStatuses.Pending
                            || (row.Status == DirectorNotificationStatuses.Claimed
                                && row.ClaimExpiresAtUtc is { } expires && expires <= nowUtc)))
                    {
                        row.Status = DirectorNotificationStatuses.Cancelled;
                        ClearLease(row);
                        row.NextAttemptAtUtc = null;
                        cancelled++;
                    }
                }

                return Task.FromResult(cancelled);
            }
        }

        public Task<int> CancelPendingHoldEscalationsAsync(
            Guid archiveId, string? keepDedupKey, DateTimeOffset nowUtc, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            lock (_gate)
            {
                string prefix = DirectorNotificationPlanner.HoldEscalationPrefix(archiveId);
                int cancelled = 0;
                foreach (Row row in _rows.Values)
                {
                    if (row.Plan.DedupKey.StartsWith(prefix, StringComparison.Ordinal)
                        && (keepDedupKey is null || !string.Equals(row.Plan.DedupKey, keepDedupKey, StringComparison.Ordinal))
                        && row.DeliveredAtUtc is null
                        && (row.Status == DirectorNotificationStatuses.Pending
                            || (row.Status == DirectorNotificationStatuses.Claimed
                                && row.ClaimExpiresAtUtc is { } expires && expires <= nowUtc)))
                    {
                        row.Status = DirectorNotificationStatuses.Cancelled;
                        ClearLease(row);
                        row.NextAttemptAtUtc = null;
                        cancelled++;
                    }
                }

                return Task.FromResult(cancelled);
            }
        }

        public Task RecordEventAsync(
            Guid actorId, Guid resourceId, string kind, DateTimeOffset occurredAtUtc, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            lock (_gate)
            {
                Events.Add((kind, resourceId));
            }

            return Task.CompletedTask;
        }

        private Row? LiveLease(Guid id, Guid claimToken, DateTimeOffset nowUtc) =>
            _rows.Values.FirstOrDefault(candidate => candidate.Id == id
                && candidate.Status == DirectorNotificationStatuses.Claimed
                && candidate.ClaimToken == claimToken
                && candidate.ClaimExpiresAtUtc is { } expires && expires > nowUtc);

        private static void ClearLease(Row row)
        {
            row.ClaimToken = null;
            row.ClaimExpiresAtUtc = null;
        }

        private static FakeRowState Snapshot(Row row) => new(
            row.Id,
            row.Plan.DedupKey,
            row.Plan.Kind,
            row.Status,
            row.Attempts,
            row.DeliveredAtUtc,
            row.NextAttemptAtUtc);
    }
}
