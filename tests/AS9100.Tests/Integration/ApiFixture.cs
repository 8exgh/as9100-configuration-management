using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using AS9100.Api.Processors;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Testcontainers.PostgreSql;

namespace AS9100.Tests.Integration;

/// <summary>
/// Hosts the real application against a throwaway Postgres container, so the integration specs
/// exercise the actual event store, projections and background processor rather than fakes.
/// </summary>
public sealed class ApiFixture : WebApplicationFactory<Program>, IAsyncLifetime
{
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder()
        .WithImage("postgres:17")
        .WithDatabase("as9100")
        .Build();

    public AutoObsoleteProcessor Processor => Services.GetRequiredService<AutoObsoleteProcessor>();

    public async Task InitializeAsync()
    {
        await _postgres.StartAsync();
        _ = Server; // force host construction now that the connection string is available
    }

    public new async Task DisposeAsync()
    {
        await base.DisposeAsync();
        await _postgres.DisposeAsync();
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development"); // enables the dev-token endpoint
        builder.UseSetting("ConnectionStrings:EventStore", _postgres.GetConnectionString());
    }

    /// <summary>An authenticated client for a persona with the given roles.</summary>
    public async Task<ApiClient> SignInAsync(string userId, params string[] roles)
    {
        var anonymous = CreateClient();
        var response = await anonymous.PostAsJsonAsync("/auth/dev-token", new { userId, roles });
        response.EnsureSuccessStatusCode();

        var token = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString()!;

        var client = CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return new ApiClient(client, userId);
    }

    public HttpClient CreateAnonymousClient() => CreateClient();
}
