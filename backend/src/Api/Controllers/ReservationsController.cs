using System.ComponentModel.DataAnnotations;
using Api.Auth;
using Application.Common;
using Application.Reservations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Api.Controllers;

/// <summary>A quota hold; the idempotency key is supplied in the request header.</summary>
public sealed record ReservationBody(Guid EventPoolId, int Quantity);

[ApiController]
[Route("api/reservations")]
[Authorize(Policy = ApiAuthentication.Read)]
public sealed class ReservationsController(ReservationService reservations, IApiQueries queries) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<ReservationResponse>>> List(CancellationToken ct,
        [Range(0, int.MaxValue)] int offset = 0, [Range(1, 200)] int limit = 50) =>
        Ok(await queries.ListReservationsAsync(offset, limit, ct));

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<ReservationResponse>> Get(Guid id, CancellationToken ct) =>
        await queries.GetReservationAsync(id, ct);

    [HttpPost]
    [Authorize(Policy = ApiAuthentication.WriteReservations)]
    [ProducesResponseType<ReservationResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ReservationResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<ReservationResponse>> Create(ReservationBody request,
        [FromHeader(Name = "Idempotency-Key"), Required, MaxLength(256)] string key, CancellationToken ct)
    {
        if (Request.Headers["Idempotency-Key"].Count != 1)
            return Problem(statusCode: StatusCodes.Status400BadRequest, detail: "Supply exactly one Idempotency-Key header.");

        var (reservation, isReplay) = await reservations.CreateWithOutcomeAsync(
            new(request.EventPoolId, request.Quantity, key), User.ToActor(), ct);
        if (isReplay)
            return Ok(reservation);

        return CreatedAtAction(nameof(Get), new { reservation.Id }, reservation);
    }

    [HttpPost("{id:guid}/confirm")]
    [Authorize(Policy = ApiAuthentication.WriteReservations)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<ReservationResponse>> Confirm(Guid id, CancellationToken ct) =>
        await reservations.ConfirmAsync(new(id), User.ToActor(), ct);

    [HttpPost("{id:guid}/cancel")]
    [Authorize(Policy = ApiAuthentication.WriteReservations)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<ReservationResponse>> Cancel(Guid id, CancellationToken ct) =>
        await reservations.CancelAsync(new(id), User.ToActor(), ct);
}
