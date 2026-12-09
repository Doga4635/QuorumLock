using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Api.Controllers;
using Application.Common;
using Application.EventPools;
using Application.Reservations;
using Application.Users;
using Domain.Entities;
using Domain.Enums;
using Infrastructure.Background;
using Infrastructure.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Api.Tests;

public sealed class ApiTests : IAsyncLifetime
{
    private const string Password = "integration-test-password";
    private const string DefaultWebhookTarget = "https://example.test/default-webhook";
    private readonly TestApi app = new();
    private HttpClient client = null!;
    private Guid poolId;

    public async Task InitializeAsync()
    {
        client = app.CreateClient();
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await db.Database.EnsureCreatedAsync();
        var pool = new EventPool("Test event", 2, DateTimeOffset.UtcNow.AddDays(1));
        poolId = pool.Id;
        db.EventPools.Add(pool);
        var hasher = new PasswordHasher<string>();
        foreach (var role in Enum.GetValues<UserRole>())
        {
            var name = role.ToString().ToLowerInvariant();
            db.Users.Add(new User(name, hasher.HashPassword(name, Password), role));
        }
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task Login_and_RBAC_return_expected_HTTP_results()
    {
        var anonymous = await client.GetAsync("/api/event-pools");
        await AssertProblem(anonymous, HttpStatusCode.Unauthorized);
        Assert.Equal("Bearer", Assert.Single(anonymous.Headers.WwwAuthenticate).Scheme);

        await AssertProblem(await client.PostAsJsonAsync("/api/auth/login", new LoginRequest("viewer", "wrong")),
            HttpStatusCode.Unauthorized);
        await LoginAsync(UserRole.Viewer);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/event-pools")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/reservations")).StatusCode);
        await AssertProblem(await CreateReservationAsync(1, "viewer"), HttpStatusCode.Forbidden);
        await AssertProblem(await client.GetAsync("/api/webhooks"), HttpStatusCode.Forbidden);

        await LoginAsync(UserRole.Admin);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/webhooks")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/openapi/v1.json")).StatusCode);
    }

    [Theory]
    [InlineData(UserRole.Operator)]
    [InlineData(UserRole.Viewer)]
    public async Task Audit_log_listing_returns_forbidden_problem_for_non_admin_roles(UserRole role)
    {
        await LoginAsync(role);

        using var response = await client.GetAsync("/api/audit-logs");

        await AssertProblem(response, HttpStatusCode.Forbidden);
    }

    [Theory]
    [InlineData(UserRole.Operator)]
    [InlineData(UserRole.Viewer)]
    public async Task Pool_creation_returns_forbidden_problem_for_non_admin_roles(UserRole role)
    {
        await LoginAsync(role);
        var request = new CreateEventPoolRequest("New event", 7, DateTimeOffset.UtcNow.AddDays(1));

        using var response = await client.PostAsJsonAsync("/api/event-pools", request);

        await AssertProblem(response, HttpStatusCode.Forbidden);
    }

    [Theory]
    [InlineData(UserRole.Operator)]
    [InlineData(UserRole.Viewer)]
    public async Task Pool_deletion_returns_forbidden_problem_for_non_admin_roles(UserRole role)
    {
        await LoginAsync(role);
        var url = $"/api/event-pools/{poolId}";

        await AssertProblem(await client.DeleteAsync(url), HttpStatusCode.Forbidden);

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(url)).StatusCode);
        await LoginAsync(UserRole.Admin);
        Assert.Empty((await client.GetFromJsonAsync<AuditLogResponse[]>("/api/audit-logs", JsonOptions))!);
    }

    [Fact]
    public async Task Deleting_unknown_pool_returns_not_found_problem_without_audit()
    {
        await LoginAsync(UserRole.Admin);
        var missingId = Guid.NewGuid();

        var problem = await AssertProblem(await client.DeleteAsync($"/api/event-pools/{missingId}"), HttpStatusCode.NotFound);

        Assert.Contains(missingId.ToString(), problem.GetProperty("detail").GetString());
        Assert.Empty((await client.GetFromJsonAsync<AuditLogResponse[]>("/api/audit-logs", JsonOptions))!);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("confirm")]
    [InlineData("cancel")]
    public async Task Pool_deletion_returns_conflict_problem_with_linked_reservations(string? transition)
    {
        await LoginAsync(UserRole.Admin);
        using var created = await CreateReservationAsync(1, "blocks-delete");
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        if (transition is not null)
            Assert.Equal(HttpStatusCode.OK, (await client.PostAsync($"{created.Headers.Location}/{transition}", null)).StatusCode);
        var url = $"/api/event-pools/{poolId}";

        var problem = await AssertProblem(await client.DeleteAsync(url), HttpStatusCode.Conflict);

        Assert.Contains("linked reservations", problem.GetProperty("detail").GetString());
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(url)).StatusCode);
        Assert.Single((await client.GetFromJsonAsync<ReservationResponse[]>("/api/reservations", JsonOptions))!);
        Assert.DoesNotContain((await client.GetFromJsonAsync<AuditLogResponse[]>("/api/audit-logs", JsonOptions))!,
            log => log.Action == "eventPool.deleted");
    }

    [Fact]
    public async Task Admin_deletes_pool_and_records_before_snapshot_once()
    {
        await LoginAsync(UserRole.Admin);
        var url = $"/api/event-pools/{poolId}";
        var before = await client.GetFromJsonAsync<EventPoolResponse>(url);
        var actor = await client.GetFromJsonAsync<UserResponse>("/api/auth/me", JsonOptions);

        using var deleted = await client.DeleteAsync(url);

        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Empty(await deleted.Content.ReadAsStringAsync());
        Assert.Empty((await client.GetFromJsonAsync<EventPoolResponse[]>("/api/event-pools"))!);
        await AssertProblem(await client.GetAsync(url), HttpStatusCode.NotFound);
        await AssertProblem(await client.DeleteAsync(url), HttpStatusCode.NotFound);

        var audit = Assert.Single((await client.GetFromJsonAsync<AuditLogResponse[]>("/api/audit-logs", JsonOptions))!);
        Assert.Equal("eventPool.deleted", audit.Action);
        Assert.Equal(nameof(EventPool), audit.EntityType);
        Assert.Equal(poolId, audit.EntityId);
        Assert.Equal(actor!.Id, audit.ActorUserId);
        Assert.Equal(UserRole.Admin, audit.ActorRole);
        Assert.Equal(before, JsonSerializer.Deserialize<EventPoolResponse>(audit.BeforeState!, JsonOptions));
        Assert.Null(audit.AfterState);
    }

    [Fact]
    public async Task Concurrent_pool_change_leaves_pool_and_writes_no_deletion_audit()
    {
        await LoginAsync(UserRole.Admin);
        var url = $"/api/event-pools/{poolId}";
        app.ConcurrencyFailure.Armed = true;

        await AssertProblem(await client.DeleteAsync(url), HttpStatusCode.Conflict);

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(url)).StatusCode);
        Assert.Empty((await client.GetFromJsonAsync<AuditLogResponse[]>("/api/audit-logs", JsonOptions))!);
    }

    [Fact]
    public async Task Development_frontend_can_preflight_pool_deletion()
    {
        const string origin = "http://localhost:5173";
        using var request = new HttpRequestMessage(HttpMethod.Options, $"/api/event-pools/{poolId}");
        request.Headers.Add("Origin", origin);
        request.Headers.Add("Access-Control-Request-Method", "DELETE");
        request.Headers.Add("Access-Control-Request-Headers", "authorization");

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(origin, Assert.Single(response.Headers.GetValues("Access-Control-Allow-Origin")));
        Assert.Contains("DELETE", string.Join(",", response.Headers.GetValues("Access-Control-Allow-Methods"))
            .Split(',', StringSplitOptions.TrimEntries));
    }

    [Fact]
    public async Task Admin_creates_pool_with_full_quota_and_audit_snapshot()
    {
        await LoginAsync(UserRole.Admin);
        var request = new CreateEventPoolRequest("New event", 7, DateTimeOffset.UtcNow.AddDays(1));

        using var response = await client.PostAsJsonAsync("/api/event-pools", request);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = (await response.Content.ReadFromJsonAsync<EventPoolResponse>())!;
        Assert.Equal(request.Name, created.Name);
        Assert.Equal(request.TotalCapacity, created.TotalCapacity);
        Assert.Equal(request.TotalCapacity, created.RemainingQuota);
        Assert.Equal(request.SalesEndsAt, created.SalesEndsAt);
        Assert.NotNull(response.Headers.Location);
        Assert.Equal(created, await client.GetFromJsonAsync<EventPoolResponse>(response.Headers.Location));
        Assert.Contains(created, (await client.GetFromJsonAsync<EventPoolResponse[]>("/api/event-pools"))!);

        var audit = Assert.Single((await client.GetFromJsonAsync<AuditLogResponse[]>("/api/audit-logs", JsonOptions))!);
        Assert.Equal("eventPool.created", audit.Action);
        Assert.Equal(UserRole.Admin, audit.ActorRole);
        Assert.Equal(created.Id, audit.EntityId);
        Assert.Null(audit.BeforeState);
        Assert.Equal(created, JsonSerializer.Deserialize<EventPoolResponse>(audit.AfterState!, JsonOptions));

        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync(response.Headers.Location,
            request with { TotalCapacity = 8 })).StatusCode);
    }

    [Fact]
    public async Task Invalid_pool_creation_returns_validation_problem_without_writing()
    {
        await LoginAsync(UserRole.Admin);
        var request = new CreateEventPoolRequest(" ", 0, DateTimeOffset.UtcNow.AddDays(-1));

        using var response = await client.PostAsJsonAsync("/api/event-pools", request);

        var problem = await AssertProblem(response, HttpStatusCode.BadRequest);
        var errors = problem.GetProperty("errors");
        Assert.True(errors.TryGetProperty(nameof(request.Name), out _));
        Assert.True(errors.TryGetProperty(nameof(request.TotalCapacity), out _));
        Assert.True(errors.TryGetProperty(nameof(request.SalesEndsAt), out _));
        Assert.Equal(poolId, Assert.Single((await client.GetFromJsonAsync<EventPoolResponse[]>("/api/event-pools"))!).Id);
        Assert.Empty((await client.GetFromJsonAsync<AuditLogResponse[]>("/api/audit-logs", JsonOptions))!);
    }

    [Fact]
    public async Task Registration_creates_an_operator_session_and_a_credential_free_audit_entry()
    {
        var response = await client.PostAsJsonAsync("/api/auth/register",
            new { Username = " New.Operator ", Email = "Member@example.test", Password, Role = "Admin" });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        var session = JsonSerializer.Deserialize<LoginResponse>(body, JsonOptions)!;
        Assert.Equal(UserRole.Operator, session.Role);
        Assert.Equal("new.operator", session.Username);
        Assert.DoesNotContain(Password, body);
        Assert.NotNull(response.Headers.Location);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken);
        var member = await client.GetFromJsonAsync<UserResponse>(response.Headers.Location, JsonOptions);
        Assert.Equal("member@example.test", member!.Email);
        Assert.Equal(UserRole.Operator, member.Role);
        await AssertProblem(await client.GetAsync("/api/webhooks"), HttpStatusCode.Forbidden);
        Assert.Equal(HttpStatusCode.Created, (await CreateReservationAsync(1, "registered-member")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/auth/login",
            new LoginRequest(session.Username, Password))).StatusCode);

        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var user = await db.Users.SingleAsync(user => user.Id == member.Id);
        Assert.NotEqual(Password, user.PasswordHash);
        var audit = await db.AuditLogs.SingleAsync(log => log.Action == "user.created");
        Assert.Equal(user.Id, audit.EntityId);
        Assert.Null(audit.BeforeState);
        Assert.Contains(session.Username, audit.AfterState!);
        Assert.DoesNotContain("password", audit.AfterState!, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(user.PasswordHash, audit.AfterState!);
    }

    [Fact]
    public async Task Registration_returns_problem_details_for_invalid_and_duplicate_accounts()
    {
        var request = new RegisterUserRequest { Username = "member", Email = "member@example.test", Password = Password };
        await AssertProblem(await client.PostAsJsonAsync("/api/auth/register",
            request with { Email = "invalid", Password = "short" }), HttpStatusCode.BadRequest);
        Assert.Equal(HttpStatusCode.Created, (await client.PostAsJsonAsync("/api/auth/register", request)).StatusCode);
        await AssertProblem(await client.PostAsJsonAsync("/api/auth/register",
            request with { Username = " MEMBER ", Email = "other@example.test" }), HttpStatusCode.Conflict);
        await AssertProblem(await client.PostAsJsonAsync("/api/auth/register",
            request with { Username = "another", Email = " MEMBER@example.test " }), HttpStatusCode.Conflict);
        await AssertProblem(await client.PostAsJsonAsync("/api/auth/register",
            request with { Username = "admin", Email = "other@example.test" }), HttpStatusCode.Conflict);

        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Equal(1, await db.AuditLogs.CountAsync(log => log.Action == "user.created"));
    }

    [Fact]
    public async Task Development_frontend_can_preflight_reservations_and_read_conflicts()
    {
        const string frontend = "http://localhost:5173";
        using var preflight = new HttpRequestMessage(HttpMethod.Options, "/api/reservations");
        preflight.Headers.Add("Origin", frontend);
        preflight.Headers.Add("Access-Control-Request-Method", "POST");
        preflight.Headers.Add("Access-Control-Request-Headers", "authorization,content-type,idempotency-key");

        using var allowed = await client.SendAsync(preflight);
        Assert.Equal(HttpStatusCode.NoContent, allowed.StatusCode);
        Assert.Equal(frontend, Assert.Single(allowed.Headers.GetValues("Access-Control-Allow-Origin")));
        Assert.Contains("Idempotency-Key", string.Join(",", allowed.Headers.GetValues("Access-Control-Allow-Headers")),
            StringComparison.OrdinalIgnoreCase);

        await LoginAsync(UserRole.Operator);
        client.DefaultRequestHeaders.Add("Origin", frontend);
        using var conflict = await CreateReservationAsync(3, "cors-conflict");
        await AssertProblem(conflict, HttpStatusCode.Conflict);
        Assert.Equal(frontend, Assert.Single(conflict.Headers.GetValues("Access-Control-Allow-Origin")));
    }

    [Fact]
    public async Task Concurrent_write_returns_conflict_and_does_not_consume_quota()
    {
        await LoginAsync(UserRole.Operator);
        app.ConcurrencyFailure.Armed = true;
        await AssertProblem(await CreateReservationAsync(2, "retry-after-conflict"), HttpStatusCode.Conflict);

        var pool = await client.GetFromJsonAsync<EventPoolResponse>($"/api/event-pools/{poolId}");
        Assert.Equal(2, pool!.RemainingQuota);
        Assert.Equal(HttpStatusCode.Created, (await CreateReservationAsync(2, "retry-after-conflict")).StatusCode);
    }

    [Fact]
    public async Task Reservation_replay_changes_quota_once_and_returns_problem_details_on_errors()
    {
        await LoginAsync(UserRole.Operator);
        await AssertProblem(await CreateReservationAsync(1, null), HttpStatusCode.BadRequest);
        await AssertProblem(await CreateReservationAsync(0, "invalid-quantity"), HttpStatusCode.BadRequest);
        await AssertProblem(await client.GetAsync($"/api/reservations/{Guid.NewGuid()}"), HttpStatusCode.NotFound);

        var first = await CreateReservationAsync(2, "same-key");
        var repeated = await CreateReservationAsync(2, "same-key");
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, repeated.StatusCode);
        var reservation = await first.Content.ReadFromJsonAsync<ReservationResponse>(JsonOptions);
        var replay = await repeated.Content.ReadFromJsonAsync<ReservationResponse>(JsonOptions);
        Assert.Equal(reservation!.Id, replay!.Id);

        var pool = await client.GetFromJsonAsync<EventPoolResponse>($"/api/event-pools/{poolId}");
        Assert.Equal(0, pool!.RemainingQuota);
        await AssertProblem(await CreateReservationAsync(1, "different-key"), HttpStatusCode.Conflict);

        Assert.Equal(HttpStatusCode.OK,
            (await client.PostAsync($"/api/reservations/{reservation.Id}/confirm", null)).StatusCode);
        Assert.Equal(HttpStatusCode.OK,
            (await client.PostAsync($"/api/reservations/{reservation.Id}/cancel", null)).StatusCode);
        pool = await client.GetFromJsonAsync<EventPoolResponse>($"/api/event-pools/{poolId}");
        Assert.Equal(2, pool!.RemainingQuota);
        await LoginAsync(UserRole.Admin);
        var logs = await client.GetFromJsonAsync<List<AuditLogResponse>>("/api/audit-logs", JsonOptions);
        Assert.Single(logs!, log => log.Action == "reservation.created");
    }

    [Theory]
    [InlineData("confirm", ReservationStatus.Confirmed)]
    [InlineData("cancel", ReservationStatus.Cancelled)]
    public async Task Reservation_actions_require_ownership_for_operators_and_allow_admins(
        string action, ReservationStatus expectedStatus)
    {
        await LoginAsync(UserRole.Operator);
        var owner = await client.GetFromJsonAsync<UserResponse>("/api/auth/me", JsonOptions);
        Assert.NotNull(owner);
        var ownerAuthorization = client.DefaultRequestHeaders.Authorization;

        using var ownerHold = await CreateReservationAsync(1, "owner-action");
        using var adminHold = await CreateReservationAsync(1, "admin-action");
        Assert.Equal(HttpStatusCode.Created, ownerHold.StatusCode);
        Assert.Equal(HttpStatusCode.Created, adminHold.StatusCode);
        var ownerReservation = (await ownerHold.Content.ReadFromJsonAsync<ReservationResponse>(JsonOptions))!;
        var adminReservation = (await adminHold.Content.ReadFromJsonAsync<ReservationResponse>(JsonOptions))!;
        Assert.Equal(owner.Id, ownerReservation.CreatedByUserId);
        Assert.Equal(owner.Id, adminReservation.CreatedByUserId);

        using var registration = await client.PostAsJsonAsync("/api/auth/register",
            new RegisterUserRequest { Username = "other.operator", Email = "other@example.test", Password = Password });
        Assert.Equal(HttpStatusCode.Created, registration.StatusCode);
        var otherOperator = (await registration.Content.ReadFromJsonAsync<LoginResponse>(JsonOptions))!;
        Assert.Equal(UserRole.Operator, otherOperator.Role);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", otherOperator.AccessToken);
        var ownerUrl = $"/api/reservations/{ownerReservation.Id}";
        await AssertProblem(await client.PostAsync($"{ownerUrl}/{action}", null), HttpStatusCode.Forbidden);
        Assert.Equal(ownerReservation, await client.GetFromJsonAsync<ReservationResponse>(ownerUrl, JsonOptions));
        var pool = await client.GetFromJsonAsync<EventPoolResponse>($"/api/event-pools/{poolId}");
        Assert.Equal(0, pool!.RemainingQuota);

        await LoginAsync(UserRole.Viewer);
        await AssertProblem(await client.PostAsync($"{ownerUrl}/{action}", null), HttpStatusCode.Forbidden);

        client.DefaultRequestHeaders.Authorization = ownerAuthorization;
        using var ownerResult = await client.PostAsync($"{ownerUrl}/{action}", null);
        Assert.Equal(HttpStatusCode.OK, ownerResult.StatusCode);
        Assert.Equal(expectedStatus,
            (await ownerResult.Content.ReadFromJsonAsync<ReservationResponse>(JsonOptions))!.Status);

        await LoginAsync(UserRole.Admin);
        using var adminResult = await client.PostAsync($"/api/reservations/{adminReservation.Id}/{action}", null);
        Assert.Equal(HttpStatusCode.OK, adminResult.StatusCode);
        var updated = (await adminResult.Content.ReadFromJsonAsync<ReservationResponse>(JsonOptions))!;
        Assert.Equal(expectedStatus, updated.Status);
        Assert.Equal(owner.Id, updated.CreatedByUserId);
    }

    [Fact]
    public async Task Webhook_settings_override_and_disable_the_configured_target()
    {
        await LoginAsync(UserRole.Admin);
        Assert.Equal(DefaultWebhookTarget,
            (await client.GetFromJsonAsync<WebhookSettingsResponse>("/api/webhooks/settings"))!.TargetUrl);
        await AssertProblem(await client.PutAsJsonAsync("/api/webhooks/settings",
            new UpdateWebhookSettingsRequest("file:///example")), HttpStatusCode.BadRequest);

        const string target = "https://example.test/webhooks";
        var settings = await client.PutAsJsonAsync("/api/webhooks/settings", new UpdateWebhookSettingsRequest(target));
        Assert.Equal(HttpStatusCode.OK, settings.StatusCode);
        Assert.Equal(target, (await client.GetFromJsonAsync<WebhookSettingsResponse>("/api/webhooks/settings"))!.TargetUrl);
        Assert.Equal(HttpStatusCode.Created, (await CreateReservationAsync(1, "webhook")).StatusCode);
        var deliveries = await client.GetFromJsonAsync<List<WebhookDeliveryResponse>>("/api/webhooks", JsonOptions);
        var delivery = Assert.Single(deliveries!);
        Assert.Equal(target, delivery.TargetUrl);

        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync("/api/webhooks/settings",
            new UpdateWebhookSettingsRequest(null))).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await CreateReservationAsync(1, "webhook-disabled")).StatusCode);
        Assert.Equal(delivery, Assert.Single(
            (await client.GetFromJsonAsync<List<WebhookDeliveryResponse>>("/api/webhooks", JsonOptions))!));
    }

    [Theory]
    [InlineData("confirm", "reservation.confirmed", ReservationStatus.Confirmed)]
    [InlineData("cancel", "reservation.cancelled", ReservationStatus.Cancelled)]
    public async Task Reservation_action_delivery_can_be_listed_dispatched_and_retried(
        string action, string eventType, ReservationStatus expectedStatus)
    {
        await LoginAsync(UserRole.Operator);
        using var hold = await CreateReservationAsync(1, "transition-webhook");
        Assert.Equal(HttpStatusCode.Created, hold.StatusCode);
        var reservation = (await hold.Content.ReadFromJsonAsync<ReservationResponse>(JsonOptions))!;
        var actionUrl = $"/api/reservations/{reservation.Id}/{action}";
        app.ConcurrencyFailure.Armed = true;
        await AssertProblem(await client.PostAsync(actionUrl, null), HttpStatusCode.Conflict);

        using var transition = await client.PostAsync(actionUrl, null);
        Assert.Equal(HttpStatusCode.OK, transition.StatusCode);
        var updated = (await transition.Content.ReadFromJsonAsync<ReservationResponse>(JsonOptions))!;
        Assert.Equal(expectedStatus, updated.Status);
        await AssertProblem(await client.PostAsync(actionUrl, null), HttpStatusCode.Conflict);

        await LoginAsync(UserRole.Admin);
        var deliveries = (await client.GetFromJsonAsync<WebhookDeliveryResponse[]>("/api/webhooks", JsonOptions))!;
        Assert.Equal(2, deliveries.Length);
        var delivery = Assert.Single(deliveries, item => item.EventType == eventType);
        Assert.Equal(DefaultWebhookTarget, delivery.TargetUrl);
        Assert.Equal(updated, JsonSerializer.Deserialize<ReservationResponse>(delivery.Payload, JsonOptions));
        Assert.Equal(WebhookDeliveryStatus.Pending, delivery.Status);
        var deliveryUrl = $"/api/webhooks/{delivery.Id}";
        var retryUrl = $"{deliveryUrl}/retry";
        await AssertProblem(await client.PostAsync(retryUrl, null), HttpStatusCode.Conflict);
        await AssertProblem(await client.PostAsync($"/api/webhooks/{Guid.NewGuid()}/retry", null), HttpStatusCode.NotFound);

        var attempts = 0;
        using var receiver = new TestWebhookReceiver(async request =>
        {
            if (Assert.Single(request.Headers.GetValues("X-Webhook-Event")) != eventType)
                return HttpStatusCode.NoContent;

            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal(DefaultWebhookTarget, request.RequestUri!.AbsoluteUri);
            Assert.Equal(delivery.Id.ToString(), Assert.Single(request.Headers.GetValues("X-Webhook-Delivery-Id")));
            Assert.Equal(delivery.Payload, await request.Content!.ReadAsStringAsync());
            return ++attempts <= 3 ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.NoContent;
        });
        var clock = new TestClock(delivery.CreatedAt);
        using var dispatcher = new WebhookDispatcher(app.Services.GetRequiredService<IDbContextFactory<AppDbContext>>(),
            receiver, clock, NullLogger<WebhookDispatcher>.Instance);

        // Run the real worker sweeps without waiting for its polling interval or calling a network service.
        await dispatcher.DispatchDueAsync();
        clock.UtcNow = clock.UtcNow.AddSeconds(30);
        await dispatcher.DispatchDueAsync();
        clock.UtcNow = clock.UtcNow.AddSeconds(60);
        await dispatcher.DispatchDueAsync();

        var failed = (await client.GetFromJsonAsync<WebhookDeliveryResponse>(deliveryUrl, JsonOptions))!;
        Assert.Equal(WebhookDeliveryStatus.Failed, failed.Status);
        Assert.Equal(3, failed.AttemptCount);
        Assert.Equal(503, failed.LastStatusCode);
        Assert.NotNull(failed.LastError);

        await LoginAsync(UserRole.Operator);
        await AssertProblem(await client.PostAsync(retryUrl, null), HttpStatusCode.Forbidden);
        await LoginAsync(UserRole.Admin);
        using var retry = await client.PostAsync(retryUrl, null);
        Assert.Equal(HttpStatusCode.Accepted, retry.StatusCode);
        Assert.Equal(deliveryUrl, retry.Headers.Location?.AbsolutePath);
        var queued = (await client.GetFromJsonAsync<WebhookDeliveryResponse>(retry.Headers.Location, JsonOptions))!;
        Assert.Equal(WebhookDeliveryStatus.Pending, queued.Status);
        Assert.Equal(0, queued.AttemptCount);
        Assert.Null(queued.LastAttemptAt);
        Assert.Null(queued.LastStatusCode);
        Assert.Null(queued.LastError);

        await dispatcher.DispatchDueAsync();

        var delivered = (await client.GetFromJsonAsync<WebhookDeliveryResponse>(deliveryUrl, JsonOptions))!;
        Assert.Equal(WebhookDeliveryStatus.Delivered, delivered.Status);
        Assert.Equal(1, delivered.AttemptCount);
        Assert.Equal(204, delivered.LastStatusCode);
        Assert.Equal(4, attempts);
        await AssertProblem(await client.PostAsync(retryUrl, null), HttpStatusCode.Conflict);
    }

    public async Task DisposeAsync()
    {
        client.Dispose();
        await app.DisposeAsync();
    }

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
    };

    private async Task LoginAsync(UserRole role)
    {
        var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(role.ToString().ToLowerInvariant(), Password));
        response.EnsureSuccessStatusCode();
        var login = await response.Content.ReadFromJsonAsync<LoginResponse>(JsonOptions);
        Assert.Equal(role, login!.Role);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", login.AccessToken);
    }

    private async Task<HttpResponseMessage> CreateReservationAsync(int quantity, string? key)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/reservations")
        {
            Content = JsonContent.Create(new ReservationBody(poolId, quantity))
        };
        if (key is not null)
            request.Headers.Add("Idempotency-Key", key);
        return await client.SendAsync(request);
    }

    private static async Task<JsonElement> AssertProblem(HttpResponseMessage response, HttpStatusCode status)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType!.MediaType);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal((int)status, body.GetProperty("status").GetInt32());
        Assert.False(string.IsNullOrWhiteSpace(body.GetProperty("title").GetString()));
        return body;
    }

    private sealed class TestApi : WebApplicationFactory<Program>
    {
        public FailNextSave ConcurrencyFailure { get; } = new();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseSetting("Jwt:SigningKey", Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)));
            builder.UseSetting("Webhooks:TargetUrl", DefaultWebhookTarget);
            var options = new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString())
                .AddInterceptors(ConcurrencyFailure).Options;
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<IDbContextFactory<AppDbContext>>();
                services.AddSingleton<IDbContextFactory<AppDbContext>>(new TestDbFactory(options));
            });
        }
    }

    private sealed class TestClock(DateTimeOffset now) : IClock
    {
        public DateTimeOffset UtcNow { get; set; } = now;
    }

    private sealed class TestWebhookReceiver(Func<HttpRequestMessage, Task<HttpStatusCode>> respond)
        : HttpMessageHandler, IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken) => new(await respond(request));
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

            return ValueTask.FromResult(result);
        }
    }

    private sealed class TestDbFactory(DbContextOptions<AppDbContext> options) : IDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext() => new(options);
    }
}
