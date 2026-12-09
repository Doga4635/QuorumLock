using Domain.Enums;
using Domain.Exceptions;

namespace Domain.Entities;

public sealed class WebhookDelivery(string eventType, string targetUrl, string payload, DateTimeOffset createdAt)
{
    public Guid Id { get; private set; } = Guid.NewGuid();
    public string EventType { get; private set; } = eventType;
    public string TargetUrl { get; private set; } = targetUrl;
    public string Payload { get; private set; } = payload;
    public WebhookDeliveryStatus Status { get; private set; } = WebhookDeliveryStatus.Pending;
    public int AttemptCount { get; private set; }
    public int? LastStatusCode { get; private set; }
    public string? LastError { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; } = createdAt;
    public DateTimeOffset? LastAttemptAt { get; private set; }

    public void QueueRetry()
    {
        if (Status != WebhookDeliveryStatus.Failed)
            throw new DomainRuleException("Only failed webhook deliveries can be retried.");

        Status = WebhookDeliveryStatus.Pending;
        AttemptCount = 0;
        LastAttemptAt = null;
        LastStatusCode = null;
        LastError = null;
    }


    public void StartAttempt(DateTimeOffset now)
    {
        AttemptCount++;
        LastAttemptAt = now;
        Status = WebhookDeliveryStatus.Retrying;
    }

    public void RecordResult(int? statusCode, string? error, int maxAttempts)
    {
        LastStatusCode = statusCode;
        LastError = error;
        Status = error is null
            ? WebhookDeliveryStatus.Delivered
            : AttemptCount >= maxAttempts ? WebhookDeliveryStatus.Failed : WebhookDeliveryStatus.Retrying;
    }
}
