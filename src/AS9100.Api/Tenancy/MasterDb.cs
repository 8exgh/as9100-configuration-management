using Microsoft.Data.Sqlite;

namespace AS9100.Api.Tenancy;

public sealed record Tenant(Guid TenantId, string Name, DateTimeOffset CreatedUtc);

public sealed record UserAccount(
    Guid UserId,
    Guid TenantId,
    string Email,
    string DisplayName,
    string PasswordHash,
    bool Disabled,
    IReadOnlyList<string> Roles);

/// <summary>Raised when an email is already taken; callers map it to 409.</summary>
public sealed class DuplicateEmailException(string email) : Exception($"An account already exists for {email}.");

/// <summary>
/// The one global database: which tenants exist and who can sign in. Everything business-domain —
/// the controlled items, revisions, attachments, the audit trail itself — lives in the per-tenant
/// event databases (<see cref="TenantStores"/>); this holds only what must be answerable before a
/// tenant is known (login is by email alone) or across tenants (enumeration for the background
/// processor).
/// </summary>
public sealed class MasterDb
{
    private const string Schema =
        """
        create table if not exists tenants (
          tenant_id         text not null primary key,
          name              text not null,
          created_utc       text not null,
          logo_content_type text,
          logo              blob
        );

        create table if not exists users (
          user_id       text not null primary key,
          tenant_id     text not null references tenants (tenant_id),
          email         text not null unique collate nocase,
          display_name  text not null,
          password_hash text not null,
          disabled      integer not null default 0,
          created_utc   text not null
        );

        create index if not exists ix_users_tenant on users (tenant_id);

        create table if not exists user_roles (
          user_id text not null references users (user_id),
          role    text not null,
          primary key (user_id, role)
        );
        """;

    private readonly string _connectionString;

    public MasterDb(string databasePath)
    {
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Pooling = true,
            DefaultTimeout = 10,
        }.ToString();
    }

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        await using var connection = await OpenAsync(ct);
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = "pragma journal_mode=wal;" + Schema;
            await command.ExecuteNonQueryAsync(ct);
        }

        // Databases created before the logo existed lack its columns; `create table if not exists`
        // won't add them, so bring those up to the current schema here.
        await using (var columns = connection.CreateCommand())
        {
            columns.CommandText = "select count(*) from pragma_table_info('tenants') where name = 'logo'";
            if (Convert.ToInt32(await columns.ExecuteScalarAsync(ct)) == 0)
            {
                await using var alter = connection.CreateCommand();
                alter.CommandText =
                    "alter table tenants add column logo_content_type text; alter table tenants add column logo blob;";
                await alter.ExecuteNonQueryAsync(ct);
            }
        }
    }

    /// <summary>
    /// Self-registration (the only unauthenticated write in the system): a new organization and
    /// its first administrator, atomically. The unique index on <c>users.email</c> is what makes
    /// two concurrent registrations with the same email safe.
    /// </summary>
    public async Task<UserAccount> CreateTenantWithAdminAsync(
        string organizationName, string adminEmail, string adminDisplayName, string passwordHash, CancellationToken ct = default)
    {
        var tenantId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow.ToString("O");

        await using var connection = await OpenAsync(ct);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(ct);

        await using (var insertTenant = connection.CreateCommand())
        {
            insertTenant.Transaction = transaction;
            insertTenant.CommandText = "insert into tenants (tenant_id, name, created_utc) values (@id, @name, @now)";
            insertTenant.Parameters.AddWithValue("@id", tenantId.ToString());
            insertTenant.Parameters.AddWithValue("@name", organizationName);
            insertTenant.Parameters.AddWithValue("@now", now);
            await insertTenant.ExecuteNonQueryAsync(ct);
        }

        await InsertUserAsync(connection, transaction, userId, tenantId, adminEmail, adminDisplayName, passwordHash, now, [Auth.Roles.Admin], ct);

        await transaction.CommitAsync(ct);

        return new UserAccount(userId, tenantId, adminEmail, adminDisplayName, passwordHash, Disabled: false, [Auth.Roles.Admin]);
    }

    /// <summary>An administrator creating an account inside their own tenant.</summary>
    public async Task<UserAccount> CreateUserAsync(
        Guid tenantId, string email, string displayName, string passwordHash, IReadOnlyList<string> roles, CancellationToken ct = default)
    {
        var userId = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow.ToString("O");

        await using var connection = await OpenAsync(ct);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(ct);

        await InsertUserAsync(connection, transaction, userId, tenantId, email, displayName, passwordHash, now, roles, ct);

        await transaction.CommitAsync(ct);

        return new UserAccount(userId, tenantId, email, displayName, passwordHash, Disabled: false, roles);
    }

    public async Task<UserAccount?> FindUserByEmailAsync(string email, CancellationToken ct = default)
    {
        await using var connection = await OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText =
            "select user_id, tenant_id, email, display_name, password_hash, disabled from users where email = @email collate nocase";
        command.Parameters.AddWithValue("@email", email);

        return await ReadSingleUserAsync(connection, command, ct);
    }

    public async Task<UserAccount?> GetUserAsync(Guid userId, CancellationToken ct = default)
    {
        await using var connection = await OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText =
            "select user_id, tenant_id, email, display_name, password_hash, disabled from users where user_id = @id";
        command.Parameters.AddWithValue("@id", userId.ToString());

        return await ReadSingleUserAsync(connection, command, ct);
    }

    public async Task<IReadOnlyList<UserAccount>> ListUsersAsync(Guid tenantId, CancellationToken ct = default)
    {
        await using var connection = await OpenAsync(ct);

        var roles = new Dictionary<Guid, List<string>>();
        await using (var roleCommand = connection.CreateCommand())
        {
            roleCommand.CommandText =
                "select r.user_id, r.role from user_roles r join users u on u.user_id = r.user_id where u.tenant_id = @tenant";
            roleCommand.Parameters.AddWithValue("@tenant", tenantId.ToString());
            await using var reader = await roleCommand.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                var id = Guid.Parse(reader.GetString(0));
                (roles.TryGetValue(id, out var list) ? list : roles[id] = []).Add(reader.GetString(1));
            }
        }

        var users = new List<UserAccount>();
        await using (var command = connection.CreateCommand())
        {
            command.CommandText =
                "select user_id, tenant_id, email, display_name, password_hash, disabled from users where tenant_id = @tenant order by created_utc";
            command.Parameters.AddWithValue("@tenant", tenantId.ToString());
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                var id = Guid.Parse(reader.GetString(0));
                users.Add(new UserAccount(
                    id,
                    Guid.Parse(reader.GetString(1)),
                    reader.GetString(2),
                    reader.GetString(3),
                    reader.GetString(4),
                    reader.GetInt64(5) != 0,
                    roles.TryGetValue(id, out var list) ? list : []));
            }
        }

        return users;
    }

    public async Task ReplaceRolesAsync(Guid userId, IReadOnlyList<string> roles, CancellationToken ct = default)
    {
        await using var connection = await OpenAsync(ct);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(ct);

        await using (var delete = connection.CreateCommand())
        {
            delete.Transaction = transaction;
            delete.CommandText = "delete from user_roles where user_id = @id";
            delete.Parameters.AddWithValue("@id", userId.ToString());
            await delete.ExecuteNonQueryAsync(ct);
        }

        foreach (var role in roles)
        {
            await using var insert = connection.CreateCommand();
            insert.Transaction = transaction;
            insert.CommandText = "insert into user_roles (user_id, role) values (@id, @role)";
            insert.Parameters.AddWithValue("@id", userId.ToString());
            insert.Parameters.AddWithValue("@role", role);
            await insert.ExecuteNonQueryAsync(ct);
        }

        await transaction.CommitAsync(ct);
    }

    public async Task SetDisabledAsync(Guid userId, bool disabled, CancellationToken ct = default)
    {
        await using var connection = await OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = "update users set disabled = @disabled where user_id = @id";
        command.Parameters.AddWithValue("@disabled", disabled ? 1 : 0);
        command.Parameters.AddWithValue("@id", userId.ToString());
        await command.ExecuteNonQueryAsync(ct);
    }

    public async Task<Tenant?> GetTenantAsync(Guid tenantId, CancellationToken ct = default)
    {
        await using var connection = await OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = "select tenant_id, name, created_utc from tenants where tenant_id = @id";
        command.Parameters.AddWithValue("@id", tenantId.ToString());

        await using var reader = await command.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) return null;
        return new Tenant(
            Guid.Parse(reader.GetString(0)),
            reader.GetString(1),
            DateTimeOffset.Parse(reader.GetString(2), null, System.Globalization.DateTimeStyles.RoundtripKind));
    }

    /// <summary>Replace the organization's logo; pass nulls to remove it.</summary>
    public async Task SetTenantLogoAsync(Guid tenantId, string? contentType, byte[]? bytes, CancellationToken ct = default)
    {
        await using var connection = await OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = "update tenants set logo_content_type = @type, logo = @logo where tenant_id = @id";
        command.Parameters.AddWithValue("@type", (object?)contentType ?? DBNull.Value);
        command.Parameters.AddWithValue("@logo", (object?)bytes ?? DBNull.Value);
        command.Parameters.AddWithValue("@id", tenantId.ToString());
        await command.ExecuteNonQueryAsync(ct);
    }

    public async Task<(string ContentType, byte[] Bytes)?> GetTenantLogoAsync(Guid tenantId, CancellationToken ct = default)
    {
        await using var connection = await OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = "select logo_content_type, logo from tenants where tenant_id = @id";
        command.Parameters.AddWithValue("@id", tenantId.ToString());

        await using var reader = await command.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct) || reader.IsDBNull(0) || reader.IsDBNull(1)) return null;
        return (reader.GetString(0), (byte[])reader.GetValue(1));
    }

    /// <summary>Every tenant id, for the background processor's sweep across all event databases.</summary>
    public async Task<IReadOnlyList<Guid>> ListTenantIdsAsync(CancellationToken ct = default)
    {
        await using var connection = await OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = "select tenant_id from tenants";

        var ids = new List<Guid>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            ids.Add(Guid.Parse(reader.GetString(0)));
        return ids;
    }

    /// <summary>How many enabled admins the tenant has — the guard against locking a tenant out.</summary>
    public async Task<int> CountEnabledAdminsAsync(Guid tenantId, CancellationToken ct = default)
    {
        await using var connection = await OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText =
            """
            select count(*) from users u
            join user_roles r on r.user_id = u.user_id and r.role = @admin
            where u.tenant_id = @tenant and u.disabled = 0
            """;
        command.Parameters.AddWithValue("@admin", Auth.Roles.Admin);
        command.Parameters.AddWithValue("@tenant", tenantId.ToString());

        return Convert.ToInt32(await command.ExecuteScalarAsync(ct));
    }

    private static async Task InsertUserAsync(
        SqliteConnection connection, SqliteTransaction transaction,
        Guid userId, Guid tenantId, string email, string displayName, string passwordHash, string now,
        IReadOnlyList<string> roles, CancellationToken ct)
    {
        try
        {
            await using var insertUser = connection.CreateCommand();
            insertUser.Transaction = transaction;
            insertUser.CommandText =
                """
                insert into users (user_id, tenant_id, email, display_name, password_hash, disabled, created_utc)
                values (@id, @tenant, @email, @name, @hash, 0, @now)
                """;
            insertUser.Parameters.AddWithValue("@id", userId.ToString());
            insertUser.Parameters.AddWithValue("@tenant", tenantId.ToString());
            insertUser.Parameters.AddWithValue("@email", email);
            insertUser.Parameters.AddWithValue("@name", displayName);
            insertUser.Parameters.AddWithValue("@hash", passwordHash);
            insertUser.Parameters.AddWithValue("@now", now);
            await insertUser.ExecuteNonQueryAsync(ct);
        }
        catch (SqliteException exception) when (exception.SqliteExtendedErrorCode == 2067 /* SQLITE_CONSTRAINT_UNIQUE */)
        {
            throw new DuplicateEmailException(email);
        }

        foreach (var role in roles)
        {
            await using var insertRole = connection.CreateCommand();
            insertRole.Transaction = transaction;
            insertRole.CommandText = "insert into user_roles (user_id, role) values (@id, @role)";
            insertRole.Parameters.AddWithValue("@id", userId.ToString());
            insertRole.Parameters.AddWithValue("@role", role);
            await insertRole.ExecuteNonQueryAsync(ct);
        }
    }

    private async Task<UserAccount?> ReadSingleUserAsync(SqliteConnection connection, SqliteCommand command, CancellationToken ct)
    {
        Guid userId;
        Guid tenantId;
        string email, displayName, passwordHash;
        bool disabled;

        await using (var reader = await command.ExecuteReaderAsync(ct))
        {
            if (!await reader.ReadAsync(ct)) return null;
            userId = Guid.Parse(reader.GetString(0));
            tenantId = Guid.Parse(reader.GetString(1));
            email = reader.GetString(2);
            displayName = reader.GetString(3);
            passwordHash = reader.GetString(4);
            disabled = reader.GetInt64(5) != 0;
        }

        var roles = new List<string>();
        await using (var roleCommand = connection.CreateCommand())
        {
            roleCommand.CommandText = "select role from user_roles where user_id = @id";
            roleCommand.Parameters.AddWithValue("@id", userId.ToString());
            await using var reader = await roleCommand.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
                roles.Add(reader.GetString(0));
        }

        return new UserAccount(userId, tenantId, email, displayName, passwordHash, disabled, roles);
    }

    private async Task<SqliteConnection> OpenAsync(CancellationToken ct)
    {
        var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(ct);
        return connection;
    }
}
