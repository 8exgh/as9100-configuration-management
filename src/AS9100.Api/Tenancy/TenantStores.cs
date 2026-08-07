using System.Collections.Concurrent;
using AS9100.Api.EventStore;
using AS9100.Api.ReadModel;

namespace AS9100.Api.Tenancy;

/// <summary>One tenant's full stack: its event database, projection, and command pipeline.</summary>
public sealed record TenantStack(SqliteEventStore Store, ReadModelStore ReadModel, CommandExecutor Executor);

/// <summary>
/// Owns the per-tenant SQLite files under <c>Storage:DataDirectory</c> and the long-lived objects
/// bound to each one. A tenant's event store and read model must be process-wide singletons (the
/// read model carries the projection cursor; the store carries the append lock), so they are
/// created once per tenant here and handed out to request scopes by the DI factories in
/// <c>Program</c>.
/// </summary>
public sealed class TenantStores(string dataDirectory)
{
    private readonly ConcurrentDictionary<Guid, Lazy<Task<TenantStack>>> _stacks = new();

    public string DataDirectory { get; } = dataDirectory;

    public string MasterDbPath => Path.Combine(DataDirectory, "master.db");

    /// <summary>
    /// The tenant's stack, creating and initialising its database file on first use. The
    /// Lazy-of-Task dance makes concurrent first requests for one tenant share a single
    /// initialisation instead of racing schema creation.
    /// </summary>
    public Task<TenantStack> StackForAsync(Guid tenantId, CancellationToken ct = default)
    {
        var lazy = _stacks.GetOrAdd(tenantId, id => new Lazy<Task<TenantStack>>(() => CreateStackAsync(id)));
        return lazy.Value.WaitAsync(ct);
    }

    /// <summary>
    /// Synchronous form for DI factories, which cannot await. Blocks only on a tenant's very
    /// first use, while its database file is created; after that the underlying task is already
    /// completed and this returns immediately.
    /// </summary>
    public TenantStack StackFor(Guid tenantId) =>
        _stacks.GetOrAdd(tenantId, id => new Lazy<Task<TenantStack>>(() => CreateStackAsync(id)))
            .Value.GetAwaiter().GetResult();

    private async Task<TenantStack> CreateStackAsync(Guid tenantId)
    {
        var directory = Path.Combine(DataDirectory, "tenants");
        Directory.CreateDirectory(directory);

        var store = new SqliteEventStore(Path.Combine(directory, $"{tenantId}.db"));
        await store.InitializeAsync();

        var readModel = new ReadModelStore(store);
        return new TenantStack(store, readModel, new CommandExecutor(store));
    }
}
