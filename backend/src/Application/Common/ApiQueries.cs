using Application.EventPools;
using Application.Reservations;
using Application.Users;
using Domain.Enums;

namespace Application.Common;

public sealed record AuditLogResponse(Guid Id, Guid? ActorUserId, UserRole? ActorRole, string Action,
    string EntityType, Guid EntityId, string? BeforeState, string? AfterState, DateTimeOffset OccurredAt);

public sealed record WebhookDeliveryResponse(Guid Id, string EventType, string TargetUrl, string Payload,
    WebhookDeliveryStatus Status, int AttemptCount, int? LastStatusCode, string? LastError,
    DateTimeOffset CreatedAt, DateTimeOffset? LastAttemptAt);

public sealed record WebhookSettingsResponse(string? TargetUrl);
public sealed record UpdateWebhookSettingsRequest([property: System.Text.Json.Serialization.JsonRequired] string? TargetUrl);

public interface IApiQueries
{
    Task<IReadOnlyList<EventPoolResponse>> ListEventPoolsAsync(int offset, int limit, CancellationToken ct);
    Task<IReadOnlyList<ReservationResponse>> ListReservationsAsync(int offset, int limit, CancellationToken ct);
    Task<ReservationResponse> GetReservationAsync(Guid id, CancellationToken ct);
    Task<IReadOnlyList<AuditLogResponse>> ListAuditLogsAsync(int offset, int limit, CancellationToken ct);
    Task<IReadOnlyList<WebhookDeliveryResponse>> ListWebhooksAsync(int offset, int limit, CancellationToken ct);
    Task<WebhookDeliveryResponse> GetWebhookAsync(Guid id, CancellationToken ct);
}

public interface IUserCredentials
{
    Task<UserResponse?> AuthenticateAsync(string username, string password, CancellationToken ct);
}

public interface IWebhookAdministration
{
    Task<WebhookSettingsResponse> GetSettingsAsync(CancellationToken ct);
    Task<WebhookSettingsResponse> SaveSettingsAsync(string? targetUrl, CancellationToken ct);
    Task QueueRetryAsync(Guid id, CancellationToken ct);
}

public sealed class WebhookAdministrationService(IWebhookAdministration store)
{
    public Task<WebhookSettingsResponse> GetSettingsAsync(CancellationToken ct) => store.GetSettingsAsync(ct);

    public Task<WebhookSettingsResponse> UpdateSettingsAsync(UpdateWebhookSettingsRequest request, CancellationToken ct)
    {
        var target = request.TargetUrl?.Trim();
        if (target is not null &&
            (target.Length > 2048 || !Uri.TryCreate(target, UriKind.Absolute, out var uri) ||
             uri.Scheme is not ("https" or "http") || uri.UserInfo.Length != 0 || uri.Fragment.Length != 0))
        {
            throw new FluentValidation.ValidationException([
                new("TargetUrl", "Use an absolute HTTP(S) URL without credentials or a fragment, or null to disable.")
            ]);
        }

        return store.SaveSettingsAsync(target, ct);
    }

    public Task QueueRetryAsync(Guid id, CancellationToken ct) => store.QueueRetryAsync(id, ct);
}
