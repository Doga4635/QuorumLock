using System.ComponentModel.DataAnnotations;
using Api.Auth;
using Application.Common;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Api.Controllers;

[ApiController]
[Route("api/webhooks")]
[Authorize(Policy = ApiAuthentication.Admin)]
public sealed class WebhooksController(IApiQueries queries, WebhookAdministrationService administration) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<WebhookDeliveryResponse>>> List(CancellationToken ct,
        [Range(0, int.MaxValue)] int offset = 0, [Range(1, 200)] int limit = 50) =>
        Ok(await queries.ListWebhooksAsync(offset, limit, ct));

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<WebhookDeliveryResponse>> Get(Guid id, CancellationToken ct) =>
        await queries.GetWebhookAsync(id, ct);

    [HttpGet("settings")]
    public async Task<ActionResult<WebhookSettingsResponse>> GetSettings(CancellationToken ct) =>
        await administration.GetSettingsAsync(ct);

    [HttpPut("settings")]
    public async Task<ActionResult<WebhookSettingsResponse>> UpdateSettings(UpdateWebhookSettingsRequest request,
        CancellationToken ct) => await administration.UpdateSettingsAsync(request, ct);

    [HttpPost("{id:guid}/retry")]
    [ProducesResponseType(StatusCodes.Status202Accepted)]
    public async Task<IActionResult> Retry(Guid id, CancellationToken ct)
    {
        await administration.QueueRetryAsync(id, ct);
        return AcceptedAtAction(nameof(Get), new { id }, null);
    }
}
