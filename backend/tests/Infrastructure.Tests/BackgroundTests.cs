using System.Net;
using System.Text.Json;
using Application.Common;
using Domain.Entities;
using Domain.Enums;
using Infrastructure.Background;
using Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Infrastructure.Tests;

public sealed class BackgroundTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Expiration_restores_quota_and_records_snapshots_once(bool conflict)
    {
        var now = new DateTimeOffset(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);
        var clock = new TestClock(now);
        var interceptor = new FailNextSave();
        var contexts = new TestContextFactory(interceptor);
        using var services = new ServiceCollection()
            .AddQuorumLockUseCases(new ConfigurationBuilder().AddInMemoryCollection(
                new Dictionary<string, string?> { ["Webhooks:TargetUrl"] = "https://example.test/hooks" }).Build())
            .AddSingleton<IDbContextFactory<AppDbContext>>(contexts)
            .AddSingleton<IClock>(clock)
            .BuildServiceProvider();

        await using var db = contexts.CreateDbContext();
        var pool = new EventPool("Event", 10, now.AddDays(1));
        var actor = Guid.NewGuid();
        var expired = Reservation.Create(pool, 3, "due", actor, now.AddMinutes(-5));
        var future = Reservation.Create(pool, 2, "future", actor, now.AddMinutes(-4));
        var confirmed = Reservation.Create(pool, 1, "confirmed", actor, now.AddMinutes(-6));
        confirmed.Confirm(confirmed.CreatedAt);
        db.AddRange(pool, expired, future, confirmed);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        using var worker = new ExpirationWorker(contexts, services.GetRequiredService<IServiceScopeFactory>(),
            clock, NullLogger<ExpirationWorker>.Instance);
        interceptor.Armed = conflict;
        await worker.ExpireDueAsync();
        if (conflict)
        {
            Assert.Equal(ReservationStatus.Pending,
                (await db.Reservations.AsNoTracking().SingleAsync(item => item.Id == expired.Id)).Status);
            Assert.Equal(4, (await db.EventPools.AsNoTracking().SingleAsync()).RemainingQuota);
            Assert.Empty(await db.AuditLogs.ToListAsync());
            Assert.Empty(await db.WebhookDeliveries.ToListAsync());
        }

        await worker.ExpireDueAsync();
        await worker.ExpireDueAsync();

        var reservations = await db.Reservations.ToDictionaryAsync(item => item.Id);
        Assert.Equal(ReservationStatus.Expired, reservations[expired.Id].Status);
        Assert.Equal(ReservationStatus.Pending, reservations[future.Id].Status);
        Assert.Equal(ReservationStatus.Confirmed, reservations[confirmed.Id].Status);
        Assert.Equal(7, (await db.EventPools.SingleAsync()).RemainingQuota);

        var audits = await db.AuditLogs.ToListAsync();
        Assert.Equal(2, audits.Count);
        var reservationAudit = Assert.Single(audits, log => log.Action == "reservation.expired");
        Assert.Null(reservationAudit.ActorUserId);
        Assert.Null(reservationAudit.ActorRole);
        Assert.Equal("Pending", ReadField(reservationAudit.BeforeState!, "status").GetString());
        Assert.Equal("Expired", ReadField(reservationAudit.AfterState!, "status").GetString());
        var quotaAudit = Assert.Single(audits, log => log.Action == "eventPool.quotaChanged");
        Assert.Equal(4, ReadField(quotaAudit.BeforeState!, "remainingQuota").GetInt32());
        Assert.Equal(7, ReadField(quotaAudit.AfterState!, "remainingQuota").GetInt32());
        var webhook = await db.WebhookDeliveries.SingleAsync();
        Assert.Equal("reservation.expired", webhook.EventType);
        Assert.Equal(reservationAudit.AfterState, webhook.Payload);
        Assert.Equal(WebhookDeliveryStatus.Pending, webhook.Status);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Dispatcher_persists_backoff_and_terminal_delivery_state(bool succeeds)
    {
        var now = new DateTimeOffset(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);
        var clock = new TestClock(now);
        var contexts = new TestContextFactory();
        await using var db = contexts.CreateDbContext();
        var webhook = new WebhookDelivery("reservation.expired", "https://example.test/hooks", "{}", now);
        db.Add(webhook);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        using var handler = new TestHandler(async (request, attempt) =>
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal(webhook.TargetUrl, request.RequestUri!.AbsoluteUri);
            Assert.Equal(webhook.EventType, Assert.Single(request.Headers.GetValues("X-Webhook-Event")));
            Assert.Equal(webhook.Id.ToString(), Assert.Single(request.Headers.GetValues("X-Webhook-Delivery-Id")));
            Assert.Equal("application/json", request.Content!.Headers.ContentType!.MediaType);
            Assert.Equal(webhook.Payload, await request.Content.ReadAsStringAsync());

            if (attempt == 2)
                throw new HttpRequestException("Connection lost.");

            return attempt == 3 && succeeds ? HttpStatusCode.NoContent : HttpStatusCode.ServiceUnavailable;
        });
        using var dispatcher = new WebhookDispatcher(contexts, handler, clock, NullLogger<WebhookDispatcher>.Instance);

        await dispatcher.DispatchDueAsync();
        var first = await db.WebhookDeliveries.AsNoTracking().SingleAsync();
        Assert.Equal(WebhookDeliveryStatus.Retrying, first.Status);
        Assert.Equal(1, first.AttemptCount);
        Assert.Equal(503, first.LastStatusCode);
        Assert.NotNull(first.LastError);
        Assert.Equal(now, first.LastAttemptAt);

        clock.UtcNow = now.AddSeconds(29);
        await dispatcher.DispatchDueAsync();
        Assert.Equal(1, handler.Attempts);
        clock.UtcNow = now.AddSeconds(30);
        await dispatcher.DispatchDueAsync();
        var second = await db.WebhookDeliveries.AsNoTracking().SingleAsync();
        Assert.Equal(WebhookDeliveryStatus.Retrying, second.Status);
        Assert.Equal(2, second.AttemptCount);
        Assert.Null(second.LastStatusCode);
        Assert.Equal("Connection lost.", second.LastError);

        clock.UtcNow = now.AddSeconds(89);
        await dispatcher.DispatchDueAsync();
        Assert.Equal(2, handler.Attempts);
        clock.UtcNow = now.AddSeconds(90);
        await dispatcher.DispatchDueAsync();
        clock.UtcNow = now.AddDays(1);
        await dispatcher.DispatchDueAsync();

        var last = await db.WebhookDeliveries.SingleAsync();
        Assert.Equal(3, handler.Attempts);
        Assert.Equal(3, last.AttemptCount);
        Assert.Equal(now.AddSeconds(90), last.LastAttemptAt);
        Assert.Equal(succeeds ? WebhookDeliveryStatus.Delivered : WebhookDeliveryStatus.Failed, last.Status);
        Assert.Equal(succeeds ? 204 : 503, last.LastStatusCode);
        Assert.Equal(succeeds ? null : "Webhook endpoint returned HTTP 503.", last.LastError);
    }

    [Fact]
    public async Task A_second_dispatcher_skips_an_active_claim()
    {
        var clock = new TestClock(new DateTimeOffset(2026, 12, 7, 12, 0, 0, TimeSpan.Zero));
        var contexts = new TestContextFactory();
        await using var db = contexts.CreateDbContext();
        db.Add(new WebhookDelivery("reservation.expired", "https://example.test/hooks", "{}", clock.UtcNow));
        await db.SaveChangesAsync();

        using var competingHandler = new TestHandler((_, _) => Task.FromResult(HttpStatusCode.NoContent));
        using var competingDispatcher = new WebhookDispatcher(
            contexts, competingHandler, clock, NullLogger<WebhookDispatcher>.Instance);
        using var handler = new TestHandler(async (_, _) =>
        {
            await competingDispatcher.DispatchDueAsync();
            Assert.Equal(0, competingHandler.Attempts);
            return HttpStatusCode.NoContent;
        });
        using var dispatcher = new WebhookDispatcher(contexts, handler, clock, NullLogger<WebhookDispatcher>.Instance);

        await dispatcher.DispatchDueAsync();

        var delivery = await db.WebhookDeliveries.AsNoTracking().SingleAsync();
        Assert.Equal(WebhookDeliveryStatus.Delivered, delivery.Status);
        Assert.Equal(1, delivery.AttemptCount);
    }

    private static JsonElement ReadField(string json, string property)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.GetProperty(property).Clone();
    }

    private sealed class TestClock(DateTimeOffset now) : IClock
    {
        public DateTimeOffset UtcNow { get; set; } = now;
    }

    private sealed class TestContextFactory(params IInterceptor[] interceptors) : IDbContextFactory<AppDbContext>
    {
        private readonly DbContextOptions<AppDbContext> options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .AddInterceptors(interceptors)
            .Options;

        public AppDbContext CreateDbContext() => new(options);
    }

    private sealed class FailNextSave : SaveChangesInterceptor
    {
        public bool Armed { get; set; }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (Armed)
            {
                Armed = false;
                throw new DbUpdateConcurrencyException("Simulated optimistic concurrency conflict.");
            }

            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }

    private sealed class TestHandler(Func<HttpRequestMessage, int, Task<HttpStatusCode>> respond)
        : HttpMessageHandler, IHttpClientFactory
    {
        public int Attempts { get; private set; }

        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken) =>
            new(await respond(request, ++Attempts));
    }
}
