using System.ComponentModel.DataAnnotations;
using Api.Auth;
using Application.Common;
using Application.EventPools;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Api.Controllers;

[ApiController]
[Route("api/event-pools")]
[Authorize(Policy = ApiAuthentication.Read)]
public sealed class EventPoolsController(EventPoolService events, IApiQueries queries) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<EventPoolResponse>>> List(CancellationToken ct,
        [Range(0, int.MaxValue)] int offset = 0, [Range(1, 200)] int limit = 50) =>
        Ok(await queries.ListEventPoolsAsync(offset, limit, ct));

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<EventPoolResponse>> Get(Guid id, CancellationToken ct) =>
        await events.GetAsync(new(id), ct);

    [HttpPost]
    [Authorize(Policy = ApiAuthentication.Admin)]
    [ProducesResponseType<EventPoolResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<EventPoolResponse>> Create(CreateEventPoolRequest request, CancellationToken ct)
    {
        var pool = await events.CreateAsync(request, User.ToActor(), ct);
        return CreatedAtAction(nameof(Get), new { pool.Id }, pool);
    }

    [HttpPut("{id:guid}")]
    [Authorize(Policy = ApiAuthentication.Admin)]
    public async Task<ActionResult<EventPoolResponse>> Update(Guid id, CreateEventPoolRequest request, CancellationToken ct) =>
        await events.UpdateAsync(new(id, request.Name, request.TotalCapacity, request.SalesEndsAt), User.ToActor(), ct);

    [HttpDelete("{id:guid}")]
    [Authorize(Policy = ApiAuthentication.Admin)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        await events.DeleteAsync(id, User.ToActor(), ct);
        return NoContent();
    }
}
