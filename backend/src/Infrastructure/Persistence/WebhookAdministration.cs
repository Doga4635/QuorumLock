using Application.Common;
using Domain.Entities;
using Domain.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace Infrastructure.Persistence;

internal sealed class WebhookAdministration(AppDbContext db, string? defaultTargetUrl) : IWebhookAdministration
{
    private readonly string? configuredTarget = string.IsNullOrWhiteSpace(defaultTargetUrl) ? null : defaultTargetUrl.Trim();

    public async Task<WebhookSettingsResponse> GetSettingsAsync(CancellationToken ct)
    {
        var settings = await db.WebhookSettings.AsNoTracking().SingleOrDefaultAsync(ct);
        return new(settings is { HasOverride: true } ? settings.TargetUrl : configuredTarget);
    }

    public async Task<WebhookSettingsResponse> SaveSettingsAsync(string? targetUrl, CancellationToken ct)
    {
        var settings = await db.WebhookSettings.SingleAsync(ct);
        settings.HasOverride = true;
        settings.TargetUrl = targetUrl;
        await ((IUseCaseSession)db).CommitAsync(ct);
        return new(targetUrl);
    }

    public async Task QueueRetryAsync(Guid id, CancellationToken ct)
    {
        var delivery = await db.WebhookDeliveries.SingleOrDefaultAsync(x => x.Id == id, ct)
            ?? throw new ResourceNotFoundException(nameof(WebhookDelivery), id);
        try
        {
            delivery.QueueRetry();
        }
        catch (DomainRuleException exception)
        {
            throw new UseCaseConflictException(exception.Message, exception);
        }
        await ((IUseCaseSession)db).CommitAsync(ct);
    }
}
