namespace AS9100.Api.Auth;

/// <summary>Role claim values (spec §5). Sourced from OAuth claims; no user/role admin UI in MVP.</summary>
public static class Roles
{
    public const string Author = "Author";
    public const string Reviewer = "Reviewer";
    public const string Approver = "Approver";
    public const string Admin = "Admin";

    public static readonly string[] All = [Author, Reviewer, Approver, Admin];
}
