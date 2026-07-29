using System.Security.Claims;

namespace AS9100.Api.Auth;

/// <summary>
/// The acting principal, as commands see it. Deliberately a tiny abstraction rather than
/// <c>ClaimsPrincipal</c> so <c>Decide</c> functions stay pure and unit-testable without HTTP,
/// and so the background processor can act as a system identity (spec §2.4).
/// </summary>
public interface ICurrentUser
{
    string UserId { get; }
    bool IsInRole(string role);
}

public sealed record CurrentUser(string UserId, IReadOnlySet<string> RoleSet) : ICurrentUser
{
    public static CurrentUser From(string userId, params string[] roles) =>
        new(userId, roles.ToHashSet(StringComparer.OrdinalIgnoreCase));

    public bool IsInRole(string role) => RoleSet.Contains(role);

    /// <summary>True if the caller holds any of <paramref name="roles"/>.</summary>
    public bool IsInAnyRole(params string[] roles) => roles.Any(IsInRole);
}

public static class CurrentUserExtensions
{
    public static bool IsInAnyRole(this ICurrentUser user, params string[] roles) => roles.Any(user.IsInRole);

    /// <summary>
    /// The identity the background processor acts as. It has no HTTP context but must still pass
    /// the <c>ObsoleteRevision</c> role check, so it carries <see cref="Roles.Admin"/>. Its user id
    /// lands in the event stream, keeping automated obsoletions distinguishable in the audit trail.
    /// </summary>
    public static readonly ICurrentUser SystemPrincipal = CurrentUser.From("system:auto-obsolete", Roles.Admin);
}

/// <summary>Resolves the acting principal from the current HTTP request.</summary>
public sealed class HttpContextCurrentUser(IHttpContextAccessor accessor) : ICurrentUser
{
    private ClaimsPrincipal Principal =>
        accessor.HttpContext?.User ?? throw new InvalidOperationException("No HTTP context; not an authenticated request.");

    public string UserId =>
        Principal.FindFirstValue(ClaimTypes.NameIdentifier)
        ?? Principal.FindFirstValue("sub")
        ?? throw new InvalidOperationException("Authenticated principal has no subject claim.");

    public bool IsInRole(string role) => Principal.IsInRole(role);
}
