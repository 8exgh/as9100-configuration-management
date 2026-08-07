using System.Security.Claims;
using AS9100.Api.Tenancy;

namespace AS9100.Api.Auth;

public sealed record RegisterOrganizationRequest(string OrganizationName, string AdminName, string Email, string Password);
public sealed record LoginRequest(string Email, string Password);

/// <summary>
/// Sign-up and sign-in. Registration is the only unauthenticated write in the system: it creates
/// an organization (tenant) and its first administrator in one step, then signs them straight in.
/// Everything else an organization needs — more accounts, role assignments — is done by that
/// administrator from inside (<see cref="AdminEndpoints"/>).
/// </summary>
public static class AuthEndpoints
{
    /// <summary>Both auth commands sit behind this fixed-window limiter to blunt bulk guessing.</summary>
    public const string RateLimitPolicy = "auth";

    public static void MapAuthEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/auth/register-organization", async (
            RegisterOrganizationRequest request,
            MasterDb master,
            IConfiguration configuration,
            IHostEnvironment environment,
            CancellationToken ct) =>
        {
            if (Validate(request) is { } error)
                return Results.BadRequest(new { error });

            try
            {
                var admin = await master.CreateTenantWithAdminAsync(
                    request.OrganizationName.Trim(),
                    request.Email.Trim(),
                    request.AdminName.Trim(),
                    PasswordHasher.Hash(request.Password),
                    ct);

                return Results.Json(
                    SessionPayload(admin, request.OrganizationName.Trim(), configuration, environment),
                    statusCode: StatusCodes.Status201Created);
            }
            catch (DuplicateEmailException exception)
            {
                return Results.Conflict(new { error = exception.Message });
            }
        })
        .AllowAnonymous()
        .RequireRateLimiting(RateLimitPolicy)
        .WithName("RegisterOrganization")
        .WithSummary("Self-register an organization with its first administrator account.");

        app.MapPost("/auth/login", async (
            LoginRequest request,
            MasterDb master,
            IConfiguration configuration,
            IHostEnvironment environment,
            CancellationToken ct) =>
        {
            var user = await master.FindUserByEmailAsync(request.Email?.Trim() ?? "", ct);

            // One indistinguishable 401 for wrong email, wrong password and disabled account:
            // login must not confirm which emails exist.
            if (user is null || user.Disabled || !PasswordHasher.Verify(request.Password ?? "", user.PasswordHash))
                return Results.Unauthorized();

            var tenant = await master.GetTenantAsync(user.TenantId, ct);
            return Results.Ok(SessionPayload(user, tenant?.Name ?? "", configuration, environment));
        })
        .AllowAnonymous()
        .RequireRateLimiting(RateLimitPolicy)
        .WithName("Login")
        .WithSummary("Sign in with email and password; returns a bearer token.");

        // What the SPA needs to restore a session from a stored token: proof the token still
        // verifies, plus the display fields. Roles come from the token, so this needs no lookup
        // beyond the organization name.
        app.MapGet("/auth/me", async (ClaimsPrincipal principal, MasterDb master, CancellationToken ct) =>
        {
            var tenant = await master.GetTenantAsync(JwtTokens.RequiredTenantId(principal), ct);

            return Results.Ok(new
            {
                userId = principal.FindFirstValue(ClaimTypes.NameIdentifier),
                displayName = principal.FindFirstValue(JwtTokens.DisplayNameClaim),
                email = principal.FindFirstValue(ClaimTypes.Email) ?? principal.FindFirstValue("email"),
                roles = principal.FindAll(ClaimTypes.Role).Select(claim => claim.Value).ToArray(),
                organizationName = tenant?.Name ?? "",
            });
        })
        .RequireAuthorization()
        .WithName("Me")
        .WithSummary("The signed-in user's identity, as the SPA header shows it.");
    }

    public static string? Validate(RegisterOrganizationRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.OrganizationName))
            return "Organization name is required.";
        if (string.IsNullOrWhiteSpace(request.AdminName))
            return "Your name is required.";
        if (ValidateEmail(request.Email) is { } emailError)
            return emailError;
        return ValidatePassword(request.Password);
    }

    public static string? ValidateEmail(string? email)
    {
        email = email?.Trim() ?? "";
        var at = email.IndexOf('@');
        if (email.Length < 3 || at < 1 || at == email.Length - 1 || email.Contains(' '))
            return "A valid email address is required.";
        return null;
    }

    public static string? ValidatePassword(string? password) =>
        password is { Length: >= 10 } ? null : "Password must be at least 10 characters.";

    private static object SessionPayload(
        UserAccount user, string organizationName, IConfiguration configuration, IHostEnvironment environment) => new
    {
        accessToken = JwtTokens.Issue(user, configuration, environment),
        userId = user.UserId,
        displayName = user.DisplayName,
        email = user.Email,
        roles = user.Roles,
        organizationName,
        expiresUtc = DateTime.UtcNow.Add(JwtTokens.Lifetime),
    };
}
