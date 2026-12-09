using System.ComponentModel.DataAnnotations;
using Api.Auth;
using Application.Common;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Api.Controllers;

[ApiController]
[Route("api/audit-logs")]
[Authorize(Policy = ApiAuthentication.Admin)]
public sealed class AuditLogsController(IApiQueries queries) : ControllerBase
{
    [HttpGet]
    [ProducesResponseType<IReadOnlyList<AuditLogResponse>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<IReadOnlyList<AuditLogResponse>>> List(CancellationToken ct,
        [Range(0, int.MaxValue)] int offset = 0, [Range(1, 200)] int limit = 50) =>
        Ok(await queries.ListAuditLogsAsync(offset, limit, ct));
}
