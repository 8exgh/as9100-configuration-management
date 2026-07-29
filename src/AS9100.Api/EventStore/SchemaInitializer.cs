using System.Reflection;
using Npgsql;

namespace AS9100.Api.EventStore;

/// <summary>Applies the (idempotent) write-model schema at startup.</summary>
public static class SchemaInitializer
{
    public static async Task InitializeAsync(NpgsqlDataSource dataSource, CancellationToken ct = default)
    {
        await using var command = dataSource.CreateCommand(ReadSchemaSql());
        await command.ExecuteNonQueryAsync(ct);
    }

    private static string ReadSchemaSql()
    {
        var assembly = Assembly.GetExecutingAssembly();
        var resourceName = assembly.GetManifestResourceNames().Single(name => name.EndsWith("Schema.sql", StringComparison.Ordinal));

        using var stream = assembly.GetManifestResourceStream(resourceName)!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
