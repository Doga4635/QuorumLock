using System.Text;
using Application.Common;
using Domain.Enums;
using Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Infrastructure.Background;

public sealed class WebhookDispatcher(
    IDbContextFactory<AppDbContext> contexts,
    IHttpClientFactory clients,
    IClock clock,
    ILogger<WebhookDispatcher> logger) : BackgroundService
{
    private const int MaxAttempts = 3;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
        do
        {
            try
            {
                await DispatchDueAsync(stoppingToken);
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError(exception, "Webhook delivery sweep failed.");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    public async Task DispatchDueAsync(CancellationToken cancellationToken = default)
    {
        var now = clock.UtcNow;
        var firstRetryCutoff = now.AddSeconds(-30);
        var subsequentRetryCutoff = now.AddSeconds(-60);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken);
        var due = await db.WebhookDeliveries
            .Where(item => item.Status == WebhookDeliveryStatus.Pending ||
                (item.Status == WebhookDeliveryStatus.Retrying &&
                    ((item.AttemptCount == 1 && item.LastAttemptAt <= firstRetryCutoff) ||
                     (item.AttemptCount >= 2 && item.LastAttemptAt <= subsequentRetryCutoff))))
            .OrderBy(item => item.LastAttemptAt ?? item.CreatedAt).ThenBy(item => item.Id)
            .Take(20)
            .ToListAsync(cancellationToken);

        using var client = clients.CreateClient(nameof(WebhookDispatcher));
        foreach (var delivery in due)
        {
            try
            {
                if (delivery.AttemptCount >= MaxAttempts)
                {
                    // The final attempt was claimed but its result was not persisted (e.g. host shutdown).
                    delivery.RecordResult(null, "The final delivery attempt did not complete.", MaxAttempts);
                }
                else
                {
                    // Claim before sending. The retry windows exceed the HTTP timeout, so other
                    // replicas skip the active attempt and a crashed claim eventually becomes due.
                    delivery.StartAttempt(clock.UtcNow);
                    await db.SaveChangesAsync(cancellationToken);

                    int? code = null;
                    string? error = null;
                    if (!Uri.TryCreate(delivery.TargetUrl, UriKind.Absolute, out var target) ||
                        target.Scheme is not ("http" or "https"))
                    {
                        error = "The webhook target must be an absolute HTTP or HTTPS URL.";
                    }
                    else
                    {
                        using var request = new HttpRequestMessage(HttpMethod.Post, target);
                        request.Content = new StringContent(delivery.Payload, Encoding.UTF8, "application/json");
                        request.Headers.Add("X-Webhook-Event", delivery.EventType);
                        request.Headers.Add("X-Webhook-Delivery-Id", delivery.Id.ToString());
                        try
                        {
                            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead,
                                cancellationToken);
                            code = (int)response.StatusCode;
                            if (!response.IsSuccessStatusCode)
                                error = $"Webhook endpoint returned HTTP {code}.";
                        }
                        catch (HttpRequestException exception)
                        {
                            code = (int?)exception.StatusCode;
                            error = exception.Message;
                        }
                        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                        {
                            error = "The webhook request timed out.";
                        }
                    }

                    delivery.RecordResult(code, error, MaxAttempts);
                }

                await db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateConcurrencyException)
            {
                logger.LogDebug("Another dispatcher updated webhook {DeliveryId}.", delivery.Id);
            }
            finally
            {
                db.Entry(delivery).State = EntityState.Detached;
            }
        }
    }
}
