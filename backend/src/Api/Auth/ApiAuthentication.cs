using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Application.Common;
using Domain.Enums;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;

namespace Api.Auth;

internal static class ApiAuthentication
{
    public const string Read = "Read";
    public const string WriteReservations = "WriteReservations";
    public const string Admin = "Admin";

    public static void AddApiAuthentication(this IServiceCollection services, IConfiguration configuration)
    {
        var secret = configuration["Jwt:SigningKey"];
        if (string.IsNullOrWhiteSpace(secret) || Encoding.UTF8.GetByteCount(secret) < 32)
            throw new InvalidOperationException("Configure Jwt:SigningKey with an unpredictable secret of at least 32 bytes.");

        var issuer = configuration["Jwt:Issuer"] ?? "QuorumLock";
        var audience = configuration["Jwt:Audience"] ?? "QuorumLock.Api";
        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(secret));
        services.AddSingleton(new TokenIssuer(issuer, audience, key));
        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(options =>
        {
            options.MapInboundClaims = false;
            options.IncludeErrorDetails = false;
            options.TokenValidationParameters = new TokenValidationParameters
            {
                ValidIssuer = issuer,
                ValidAudience = audience,
                IssuerSigningKey = key,
                ValidateIssuerSigningKey = true,
                ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
                RoleClaimType = "role",
                ClockSkew = TimeSpan.Zero
            };
        });
        services.AddAuthorizationBuilder()
            .AddPolicy(Read, policy => policy.RequireRole(nameof(UserRole.Viewer), nameof(UserRole.Operator), nameof(UserRole.Admin)))
            .AddPolicy(WriteReservations, policy => policy.RequireRole(nameof(UserRole.Operator), nameof(UserRole.Admin)))
            .AddPolicy(Admin, policy => policy.RequireRole(nameof(UserRole.Admin)));
    }

    public static Actor ToActor(this ClaimsPrincipal principal)
    {
        if (!Guid.TryParse(principal.FindFirstValue(JwtRegisteredClaimNames.Sub), out var id) ||
            !Enum.TryParse<UserRole>(principal.FindFirstValue("role"), out var role))
            throw new UnauthorizedAccessException();

        return new Actor(id, role);
    }
}

public sealed class TokenIssuer(string issuer, string audience, SymmetricSecurityKey key)
{
    public (string Token, DateTimeOffset ExpiresAt) Issue(Actor actor)
    {
        var now = DateTimeOffset.UtcNow;
        var expiresAt = now.AddMinutes(30);
        var jwt = new JwtSecurityToken(issuer, audience,
            [new(JwtRegisteredClaimNames.Sub, actor.UserId.ToString()), new("role", actor.Role.ToString())],
            now.UtcDateTime, expiresAt.UtcDateTime, new SigningCredentials(key, SecurityAlgorithms.HmacSha256));

        return (new JwtSecurityTokenHandler().WriteToken(jwt), expiresAt);
    }
}
