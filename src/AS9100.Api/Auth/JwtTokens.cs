using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using AS9100.Api.Tenancy;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;

namespace AS9100.Api.Auth;

/// <summary>
/// Self-contained bearer tokens: the API is both the authority and the audience. Claims carry
/// everything a request needs — subject, display name, tenant, roles — so no request-path
/// database lookup is needed to authenticate. The trade-off is that role changes take effect at
/// next sign-in, not instantly; token lifetime is kept to 8 hours to bound that window.
/// </summary>
public static class JwtTokens
{
    public const string Issuer = "as9100";
    public const string Audience = "as9100-api";
    public const string TenantClaim = "tenant";
    public const string DisplayNameClaim = "display_name";

    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(8);

    public static SymmetricSecurityKey SigningKey(IConfiguration configuration, IHostEnvironment environment)
    {
        var secret = configuration["Auth:SigningKey"];

        if (string.IsNullOrWhiteSpace(secret))
        {
            if (environment.IsProduction())
                throw new InvalidOperationException(
                    "Auth:SigningKey must be configured in Production (set the Auth__SigningKey environment variable to a 32+ byte secret).");

            secret = "as9100-dev-signing-key-not-for-production-0123456789";
        }

        // 32+ bytes required for HS256.
        return new SymmetricSecurityKey(Encoding.UTF8.GetBytes(secret));
    }

    public static IServiceCollection AddAppJwtAuthentication(
        this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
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
                    IssuerSigningKey = SigningKey(configuration, environment),
                    ValidateLifetime = true,
                    ClockSkew = TimeSpan.FromSeconds(30),
                    NameClaimType = ClaimTypes.NameIdentifier,
                    RoleClaimType = ClaimTypes.Role,
                };
            });

        services.AddAuthorization();
        return services;
    }

    public static string Issue(UserAccount user, IConfiguration configuration, IHostEnvironment environment)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, user.UserId.ToString()),
            new(JwtRegisteredClaimNames.Sub, user.UserId.ToString()),
            new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString()),
            new(JwtRegisteredClaimNames.Email, user.Email),
            new(DisplayNameClaim, user.DisplayName),
            new(TenantClaim, user.TenantId.ToString()),
        };
        claims.AddRange(user.Roles.Select(role => new Claim(ClaimTypes.Role, role)));

        var token = new JwtSecurityToken(
            issuer: Issuer,
            audience: Audience,
            claims: claims,
            expires: DateTime.UtcNow.Add(Lifetime),
            signingCredentials: new SigningCredentials(SigningKey(configuration, environment), SecurityAlgorithms.HmacSha256));

        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    /// <summary>The authenticated caller's tenant. Every tenant-scoped service resolves through this.</summary>
    public static Guid RequiredTenantId(ClaimsPrincipal principal)
    {
        var value = principal.FindFirstValue(TenantClaim)
            ?? throw new InvalidOperationException("Authenticated principal has no tenant claim.");
        return Guid.Parse(value);
    }
}
