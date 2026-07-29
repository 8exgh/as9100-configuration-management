using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;

namespace AS9100.Api.Auth;

public sealed record DevTokenRequest(string UserId, string[] Roles);

/// <summary>
/// Development-only bearer-token issuer. Stands in for a real OAuth authority so the MVP has no
/// external dependency; swapping in Keycloak/Entra later means changing only
/// <see cref="AddDevJwtAuthentication"/>. Being able to mint a token per persona is what makes the
/// segregation-of-duties rule (spec §5) demonstrable and testable.
/// </summary>
public static class DevTokenEndpoint
{
    public const string Issuer = "as9100-dev";
    public const string Audience = "as9100-api";

    public static SymmetricSecurityKey SigningKey(IConfiguration configuration)
    {
        // 32+ bytes required for HS256.
        var secret = configuration["Auth:DevSigningKey"] ?? "as9100-dev-signing-key-change-me-please-0123456789";
        return new SymmetricSecurityKey(Encoding.UTF8.GetBytes(secret));
    }

    public static IServiceCollection AddDevJwtAuthentication(this IServiceCollection services, IConfiguration configuration)
    {
        services
            .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
            .AddJwtBearer(options =>
            {
                options.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuer = true,
                    ValidIssuer = Issuer,
                    ValidateAudience = true,
                    ValidAudience = Audience,
                    ValidateIssuerSigningKey = true,
                    IssuerSigningKey = SigningKey(configuration),
                    ValidateLifetime = true,
                    ClockSkew = TimeSpan.FromSeconds(30),
                    NameClaimType = ClaimTypes.NameIdentifier,
                    RoleClaimType = ClaimTypes.Role,
                };
            });

        services.AddAuthorization();
        return services;
    }

    /// <summary>Maps <c>POST /auth/dev-token</c>. Only called when the app is in Development.</summary>
    public static void MapDevTokenEndpoint(this IEndpointRouteBuilder app, IConfiguration configuration)
    {
        app.MapPost("/auth/dev-token", (DevTokenRequest request) =>
        {
            if (string.IsNullOrWhiteSpace(request.UserId))
                return Results.BadRequest(new { error = "userId is required." });

            var unknownRoles = request.Roles.Where(role => !Roles.All.Contains(role, StringComparer.OrdinalIgnoreCase)).ToArray();
            if (unknownRoles.Length > 0)
                return Results.BadRequest(new { error = $"Unknown roles: {string.Join(", ", unknownRoles)}." });

            var claims = new List<Claim>
            {
                new(ClaimTypes.NameIdentifier, request.UserId),
                new(JwtRegisteredClaimNames.Sub, request.UserId),
                new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString()),
            };
            claims.AddRange(request.Roles.Select(role => new Claim(ClaimTypes.Role, role)));

            var expires = DateTime.UtcNow.AddHours(8);
            var token = new JwtSecurityToken(
                issuer: Issuer,
                audience: Audience,
                claims: claims,
                expires: expires,
                signingCredentials: new SigningCredentials(SigningKey(configuration), SecurityAlgorithms.HmacSha256));

            return Results.Ok(new
            {
                accessToken = new JwtSecurityTokenHandler().WriteToken(token),
                userId = request.UserId,
                roles = request.Roles,
                expiresUtc = expires,
            });
        })
        .AllowAnonymous()
        .WithName("IssueDevToken")
        .WithSummary("Development-only: mint a bearer token for a user id and set of roles.");
    }
}
