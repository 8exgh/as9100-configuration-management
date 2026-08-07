using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using AS9100.Api.Processors;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace AS9100.Tests.Integration;

/// <summary>
/// Hosts the real application against a throwaway data directory, so the integration specs
/// exercise the actual SQLite event store, the tenancy layer, projections and background
/// processor rather than fakes. One organization is registered up front through the real
/// self-registration endpoint; every persona the specs sign in as becomes a real account in it,
/// created through the real admin API.
/// </summary>
public sealed class ApiFixture : WebApplicationFactory<Program>, IAsyncLifetime
{
    private const string Password = "integration-test-password";

    private readonly string _dataDirectory =
        Path.Combine(Path.GetTempPath(), $"as9100-tests-{Guid.NewGuid():N}");

    private HttpClient? _adminClient;

    public AutoObsoleteProcessor Processor => Services.GetRequiredService<AutoObsoleteProcessor>();

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_dataDirectory);

        var anonymous = CreateClient();
        var response = await anonymous.PostAsJsonAsync("/auth/register-organization", new
        {
            organizationName = "Integration Test Org",
            adminName = "Fixture Admin",
            email = "fixture-admin@test.local",
            password = Password,
        });
        response.EnsureSuccessStatusCode();

        var session = await response.Content.ReadFromJsonAsync<JsonElement>();
        _adminClient = CreateClient();
        _adminClient.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", session.GetProperty("accessToken").GetString());
    }

    public new async Task DisposeAsync()
    {
        await base.DisposeAsync();
        try
        {
            Directory.Delete(_dataDirectory, recursive: true);
        }
        catch (IOException)
        {
            // Best-effort cleanup of the temp directory; leftovers in /tmp are harmless.
        }
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.UseSetting("Storage:DataDirectory", _dataDirectory);
        // Dozens of personas sign in per run, all from the test server's single address.
        builder.UseSetting("Auth:RateLimitPerMinute", "100000");
    }

    /// <summary>
    /// An authenticated client for a persona with the given roles: a real account created through
    /// the admin API, then signed in through the real login endpoint. The returned client's
    /// <see cref="ApiClient.UserId"/> is the server-assigned user id — the value commands stamp
    /// into the event stream.
    /// </summary>
    public async Task<ApiClient> SignInAsync(string userId, params string[] roles)
    {
        var email = $"{userId}@test.local";

        var created = await _adminClient!.PostAsJsonAsync("/api/admin/users", new
        {
            name = userId,
            email,
            password = Password,
            roles,
        });
        created.EnsureSuccessStatusCode();

        var login = await CreateClient().PostAsJsonAsync("/auth/login", new { email, password = Password });
        login.EnsureSuccessStatusCode();
        var session = await login.Content.ReadFromJsonAsync<JsonElement>();

        var client = CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", session.GetProperty("accessToken").GetString());
        return new ApiClient(client, session.GetProperty("userId").GetString()!);
    }

    public HttpClient CreateAnonymousClient() => CreateClient();
}
