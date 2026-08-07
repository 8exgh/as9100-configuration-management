using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using AS9100.Api.Auth;

namespace AS9100.Tests.Integration;

/// <summary>
/// The organization logo: admins upload and remove it, every member reads it, and it is scoped to
/// the tenant. The logo is org-wide state in the shared fixture organization, so each test puts
/// the logo into the state it needs rather than assuming an order.
/// </summary>
[Collection(nameof(ApiCollection))]
public class OrganizationLogoTests(ApiFixture fixture)
{
    /// <summary>A valid 1×1 PNG, so the stored bytes are a real image rather than filler.</summary>
    private static readonly byte[] OnePixelPng = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    private static string Unique(string name) => $"{name}-{Guid.NewGuid():N}"[..20];

    private Task<ApiClient> AdminAsync() => fixture.SignInAsync(Unique("logoadmin"), Roles.Admin);
    private Task<ApiClient> MemberAsync() => fixture.SignInAsync(Unique("logomember"), Roles.Author);

    [Fact]
    public async Task Admin_uploads_the_logo_and_every_member_can_fetch_it()
    {
        var admin = await AdminAsync();
        var member = await MemberAsync();

        var put = await admin.PutUploadAsync("/api/admin/organization/logo", "logo.png", "image/png", OnePixelPng);
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);

        var fetched = await member.GetRawAsync("/api/organization/logo");
        Assert.Equal(HttpStatusCode.OK, fetched.StatusCode);
        Assert.Equal("image/png", fetched.Content.Headers.ContentType!.MediaType);
        Assert.Equal(OnePixelPng, await fetched.Content.ReadAsByteArrayAsync());
    }

    [Fact]
    public async Task Replacing_the_logo_serves_the_latest_bytes_and_removing_it_returns_404()
    {
        var admin = await AdminAsync();

        await admin.PutUploadAsync("/api/admin/organization/logo", "logo.png", "image/png", OnePixelPng);
        var replacement = OnePixelPng.Concat(new byte[] { 0x00 }).ToArray();
        var replace = await admin.PutUploadAsync("/api/admin/organization/logo", "logo2.png", "image/png", replacement);
        Assert.Equal(HttpStatusCode.OK, replace.StatusCode);

        var fetched = await admin.GetRawAsync("/api/organization/logo");
        Assert.Equal(replacement, await fetched.Content.ReadAsByteArrayAsync());

        var remove = await admin.DeleteAsync("/api/admin/organization/logo");
        Assert.Equal(HttpStatusCode.OK, remove.StatusCode);

        var gone = await admin.GetRawAsync("/api/organization/logo");
        Assert.Equal(HttpStatusCode.NotFound, gone.StatusCode);
    }

    [Fact]
    public async Task Non_admins_can_neither_upload_nor_remove_the_logo()
    {
        var member = await MemberAsync();

        var put = await member.PutUploadAsync("/api/admin/organization/logo", "logo.png", "image/png", OnePixelPng);
        Assert.Equal(HttpStatusCode.Forbidden, put.StatusCode);

        var delete = await member.DeleteAsync("/api/admin/organization/logo");
        Assert.Equal(HttpStatusCode.Forbidden, delete.StatusCode);
    }

    [Fact]
    public async Task Non_image_and_empty_uploads_are_refused_with_400()
    {
        var admin = await AdminAsync();

        var text = await admin.PutUploadAsync("/api/admin/organization/logo", "logo.txt", "text/plain", [1, 2, 3]);
        Assert.Equal(HttpStatusCode.BadRequest, text.StatusCode);

        var empty = await admin.PutUploadAsync("/api/admin/organization/logo", "logo.png", "image/png", []);
        Assert.Equal(HttpStatusCode.BadRequest, empty.StatusCode);
    }

    [Fact]
    public async Task Oversized_logo_is_refused_with_413()
    {
        var admin = await AdminAsync();

        var oversized = new byte[OrganizationEndpoints.MaxLogoBytes + 1];
        var put = await admin.PutUploadAsync("/api/admin/organization/logo", "logo.png", "image/png", oversized);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, put.StatusCode);
    }

    [Fact]
    public async Task Logo_requires_authentication()
    {
        var response = await fixture.CreateAnonymousClient().GetAsync("/api/organization/logo");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Logo_is_scoped_to_the_tenant()
    {
        var admin = await AdminAsync();
        await admin.PutUploadAsync("/api/admin/organization/logo", "logo.png", "image/png", OnePixelPng);

        // A freshly registered organization must not see the fixture organization's logo.
        var register = await fixture.CreateAnonymousClient().PostAsJsonAsync("/auth/register-organization", new
        {
            organizationName = "Logo Isolation Org",
            adminName = "Other Admin",
            email = $"{Unique("otheradmin")}@test.local",
            password = "logo-isolation-password",
        });
        register.EnsureSuccessStatusCode();
        var session = await register.Content.ReadFromJsonAsync<JsonElement>();

        var other = fixture.CreateAnonymousClient();
        other.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", session.GetProperty("accessToken").GetString());

        var fetched = await other.GetAsync("/api/organization/logo");
        Assert.Equal(HttpStatusCode.NotFound, fetched.StatusCode);
    }
}
