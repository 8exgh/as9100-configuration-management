using System.Security.Claims;
using AS9100.Api.Tenancy;

namespace AS9100.Api.Auth;

public sealed record CreateUserRequest(string Name, string Email, string Password, string[] Roles);
public sealed record ReplaceRolesRequest(string[] Roles);
public sealed record SetDisabledRequest(bool Disabled);

/// <summary>
/// Tenant administration: the accounts of one organization, managed by its administrators.
/// Every handler scopes by the caller's tenant claim — a user id from another tenant is a plain
/// 404, indistinguishable from one that never existed.
///
/// The one invariant enforced here is that a tenant can never lock itself out: the last enabled
/// administrator can neither lose the Admin role nor be disabled.
/// </summary>
public static class AdminEndpoints
{
    public static void MapAdminEndpoints(this IEndpointRouteBuilder app)
    {
        var admin = app.MapGroup("/api/admin").RequireAuthorization(policy => policy.RequireRole(Roles.Admin));

        admin.MapGet("/users", async (ClaimsPrincipal principal, MasterDb master, CancellationToken ct) =>
        {
            var users = await master.ListUsersAsync(JwtTokens.RequiredTenantId(principal), ct);
            return Results.Ok(users.Select(Shape));
        })
        .WithName("ListUsers")
        .WithSummary("All accounts in the caller's organization.");

        admin.MapPost("/users", async (
            CreateUserRequest request, ClaimsPrincipal principal, MasterDb master, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(request.Name))
                return Results.BadRequest(new { error = "Name is required." });
            if (AuthEndpoints.ValidateEmail(request.Email) is { } emailError)
                return Results.BadRequest(new { error = emailError });
            if (AuthEndpoints.ValidatePassword(request.Password) is { } passwordError)
                return Results.BadRequest(new { error = passwordError });
            if (ValidateRoles(request.Roles) is { } rolesError)
                return Results.BadRequest(new { error = rolesError });

            try
            {
                var user = await master.CreateUserAsync(
                    JwtTokens.RequiredTenantId(principal),
                    request.Email.Trim(),
                    request.Name.Trim(),
                    PasswordHasher.Hash(request.Password),
                    request.Roles,
                    ct);

                return Results.Json(Shape(user), statusCode: StatusCodes.Status201Created);
            }
            catch (DuplicateEmailException exception)
            {
                return Results.Conflict(new { error = exception.Message });
            }
        })
        .WithName("CreateUser")
        .WithSummary("Create an account in the caller's organization with one or more roles.");

        admin.MapPut("/users/{userId:guid}/roles", async (
            Guid userId, ReplaceRolesRequest request, ClaimsPrincipal principal, MasterDb master, CancellationToken ct) =>
        {
            if (ValidateRoles(request.Roles) is { } rolesError)
                return Results.BadRequest(new { error = rolesError });

            var tenantId = JwtTokens.RequiredTenantId(principal);
            var target = await master.GetUserAsync(userId, ct);
            if (target is null || target.TenantId != tenantId)
                return Results.NotFound();

            var losesAdmin = target.Roles.Contains(Roles.Admin) && !request.Roles.Contains(Roles.Admin);
            if (losesAdmin && !target.Disabled && await master.CountEnabledAdminsAsync(tenantId, ct) <= 1)
                return Results.BadRequest(new { error = "The organization's last administrator cannot lose the Admin role." });

            await master.ReplaceRolesAsync(userId, request.Roles, ct);
            return Results.Ok(Shape(target with { Roles = request.Roles }));
        })
        .WithName("ReplaceUserRoles")
        .WithSummary("Replace an account's role set.");

        admin.MapPut("/users/{userId:guid}/disabled", async (
            Guid userId, SetDisabledRequest request, ClaimsPrincipal principal, MasterDb master, CancellationToken ct) =>
        {
            var tenantId = JwtTokens.RequiredTenantId(principal);
            var target = await master.GetUserAsync(userId, ct);
            if (target is null || target.TenantId != tenantId)
                return Results.NotFound();

            if (request.Disabled && !target.Disabled && target.Roles.Contains(Roles.Admin)
                && await master.CountEnabledAdminsAsync(tenantId, ct) <= 1)
                return Results.BadRequest(new { error = "The organization's last administrator cannot be disabled." });

            await master.SetDisabledAsync(userId, request.Disabled, ct);
            return Results.Ok(Shape(target with { Disabled = request.Disabled }));
        })
        .WithName("SetUserDisabled")
        .WithSummary("Disable an account (its sign-ins are refused) or re-enable it.");

        // Not under /api/admin: any signed-in member may resolve colleague ids to names, because
        // the register and detail views show who authored and approved each revision.
        app.MapGet("/api/users", async (ClaimsPrincipal principal, MasterDb master, CancellationToken ct) =>
        {
            var users = await master.ListUsersAsync(JwtTokens.RequiredTenantId(principal), ct);
            return Results.Ok(users.Select(user => new { userId = user.UserId, displayName = user.DisplayName }));
        })
        .RequireAuthorization()
        .WithName("UserDirectory")
        .WithSummary("Id-to-name directory of the caller's organization, for display.");
    }

    private static string? ValidateRoles(string[]? roles)
    {
        if (roles is not { Length: > 0 })
            return "At least one role is required.";

        var unknown = roles.Where(role => !Roles.All.Contains(role)).ToArray();
        return unknown.Length > 0
            ? $"Unknown roles: {string.Join(", ", unknown)}. Valid roles: {string.Join(", ", Roles.All)}."
            : null;
    }

    private static object Shape(UserAccount user) => new
    {
        userId = user.UserId,
        name = user.DisplayName,
        email = user.Email,
        roles = user.Roles,
        disabled = user.Disabled,
    };
}
