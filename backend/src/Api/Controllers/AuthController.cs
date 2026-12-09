using System.ComponentModel.DataAnnotations;
using Api.Auth;
using Application.Common;
using Application.Users;
using Domain.Enums;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Api.Controllers;

/// <summary>Credentials for an existing account.</summary>
public sealed record LoginRequest([Required, MaxLength(100)] string Username,
    [Required, MaxLength(1024)] string Password);

/// <summary>A bearer credential and the authenticated user's identity.</summary>
public sealed record LoginResponse(string AccessToken, DateTimeOffset ExpiresAt, UserRole Role, string Username);

[ApiController]
[Route("api/auth")]
public sealed class AuthController(
    IUserCredentials credentials, IUserRegistrationService registrations, TokenIssuer tokens) : ControllerBase
{
    [AllowAnonymous]
    [HttpPost("login")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<LoginResponse>> Login(LoginRequest request, CancellationToken ct)
    {
        var user = await credentials.AuthenticateAsync(request.Username, request.Password, ct);
        if (user is null)
            return Problem(statusCode: StatusCodes.Status401Unauthorized, detail: "Invalid username or password.");

        return CreateSession(user);
    }

    /// <summary>Creates an operator account and starts a session.</summary>
    [AllowAnonymous]
    [HttpPost("register")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [ProducesResponseType<LoginResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<LoginResponse>> Register(RegisterUserRequest request, CancellationToken ct)
    {
        var user = await registrations.RegisterAsync(request, ct);
        return CreatedAtAction(nameof(Me), CreateSession(user));
    }

    /// <summary>Returns the current authenticated user's account details.</summary>
    [Authorize(Policy = ApiAuthentication.Read)]
    [HttpGet("me")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public Task<UserResponse> Me(CancellationToken ct) => registrations.GetAsync(User.ToActor().UserId, ct);

    private LoginResponse CreateSession(UserResponse user)
    {
        var (token, expiresAt) = tokens.Issue(new Actor(user.Id, user.Role));
        return new LoginResponse(token, expiresAt, user.Role, user.Username);
    }
}
