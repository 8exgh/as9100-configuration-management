using AS9100.Api.Tenancy;
using Microsoft.Data.Sqlite;

namespace AS9100.Tests.Integration;

/// <summary>
/// The master database predates the organization logo in production, so <see cref="MasterDb"/>
/// must upgrade an existing schema in place — and stay idempotent for databases that already have
/// the columns.
/// </summary>
public class MasterDbMigrationTests
{
    [Fact]
    public async Task Initialize_adds_logo_columns_to_a_pre_logo_database_and_stays_idempotent()
    {
        var path = Path.Combine(Path.GetTempPath(), $"as9100-migration-{Guid.NewGuid():N}.db");
        try
        {
            var tenantId = Guid.NewGuid();
            await using (var connection = new SqliteConnection($"Data Source={path}"))
            {
                await connection.OpenAsync();
                await using var command = connection.CreateCommand();
                command.CommandText =
                    """
                    create table tenants (
                      tenant_id   text not null primary key,
                      name        text not null,
                      created_utc text not null
                    );
                    insert into tenants values ($id, 'Legacy Org', '2026-01-01T00:00:00.0000000+00:00');
                    """;
                command.Parameters.AddWithValue("$id", tenantId.ToString());
                await command.ExecuteNonQueryAsync();
            }

            var master = new MasterDb(path);
            await master.InitializeAsync();
            await master.InitializeAsync(); // idempotent: the alter must not run twice

            Assert.Null(await master.GetTenantLogoAsync(tenantId));

            var bytes = new byte[] { 1, 2, 3 };
            await master.SetTenantLogoAsync(tenantId, "image/png", bytes);
            var logo = await master.GetTenantLogoAsync(tenantId);
            Assert.Equal(("image/png", bytes), logo);

            await master.SetTenantLogoAsync(tenantId, null, null);
            Assert.Null(await master.GetTenantLogoAsync(tenantId));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            File.Delete(path);
        }
    }
}
