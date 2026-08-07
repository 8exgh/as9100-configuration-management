using System.Security.Claims;
using AS9100.Api.Tenancy;

namespace AS9100.Api.Auth;

/// <summary>
/// The organization's own profile — today just its logo. The logo is presentation, not a
/// controlled record, so it lives beside the tenant row in the master database rather than in the
/// event stream, and replacing it keeps no history.
///
/// Uploads are admin-only; every signed-in member can read, because the header shows the logo to
/// everyone. The bytes are served with the stored content type from an allowlist of image types —
/// never sniffed — and only ever to authenticated callers of the same tenant.
/// </summary>
public static class OrganizationEndpoints
{
    /// <summary>Logos render at header size; far smaller than the 10 MB document cap.</summary>
    public const int MaxLogoBytes = 2 * 1024 * 1024;

    private static readonly string[] AllowedContentTypes =
        ["image/png", "image/jpeg", "image/svg+xml", "image/webp", "image/gif"];

    public static void MapOrganizationEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/organization/logo", async (ClaimsPrincipal principal, MasterDb master, CancellationToken ct) =>
        {
            var logo = await master.GetTenantLogoAsync(JwtTokens.RequiredTenantId(principal), ct);
            return logo is not { } found
                ? Results.NotFound()
                : Results.File(found.Bytes, found.ContentType);
        })
        .RequireAuthorization()
        .WithName("GetOrganizationLogo")
        .WithSummary("The organization's logo, or 404 if none has been uploaded.");

        var admin = app.MapGroup("/api/admin/organization").RequireAuthorization(policy => policy.RequireRole(Roles.Admin));

        admin.MapPut("/logo", async (IFormFile file, ClaimsPrincipal principal, MasterDb master, CancellationToken ct) =>
        {
            var contentType = (file.ContentType ?? "").Split(';')[0].Trim().ToLowerInvariant();
            if (!AllowedContentTypes.Contains(contentType))
                return Results.BadRequest(new { error = $"The logo must be an image ({string.Join(", ", AllowedContentTypes)})." });

            if (file.Length == 0)
                return Results.BadRequest(new { error = "The uploaded file is empty." });

            if (file.Length > MaxLogoBytes)
            {
                return Results.Json(
                    new { error = $"Logos are limited to {MaxLogoBytes / (1024 * 1024)} MB." },
                    statusCode: StatusCodes.Status413PayloadTooLarge);
            }

            using var buffer = new MemoryStream();
            await file.CopyToAsync(buffer, ct);

            await master.SetTenantLogoAsync(JwtTokens.RequiredTenantId(principal), contentType, buffer.ToArray(), ct);
            return Results.Ok(new { });
        })
        .DisableAntiforgery()
        .WithName("SetOrganizationLogo")
        .WithSummary("Upload or replace the organization's logo (admin only).");

        admin.MapDelete("/logo", async (ClaimsPrincipal principal, MasterDb master, CancellationToken ct) =>
        {
            await master.SetTenantLogoAsync(JwtTokens.RequiredTenantId(principal), null, null, ct);
            return Results.Ok(new { });
        })
        .WithName("RemoveOrganizationLogo")
        .WithSummary("Remove the organization's logo (admin only).");
    }
}
