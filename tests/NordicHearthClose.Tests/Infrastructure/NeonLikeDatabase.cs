using DotNet.Testcontainers.Networks;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Testcontainers.PostgreSql;

namespace NordicHearthClose.Tests.Infrastructure;

/// <summary>
/// PostgreSQL set up like the Neon project: nordic_hearth_close is owned by neondb_owner, a role
/// that can create roles but is not a superuser. The scripts in docs/neon run as that role.
/// </summary>
public sealed class NeonLikeDatabase : IAsyncDisposable
{
    public const string DatabaseName = "nordic_hearth_close";
    public const string NetworkAlias = "postgres";

    private const string OwnerPassword = "owner-test-password";
    private const string MigratorPassword = "migrator-test-password";
    private const string RuntimePassword = "runtime-test-password";

    private readonly PostgreSqlContainer _container;

    private NeonLikeDatabase(PostgreSqlContainer container) => _container = container;

    public string OwnerConnectionString => ConnectionString("neondb_owner", OwnerPassword);

    public string MigratorConnectionString => ConnectionString("nhc_migrator", MigratorPassword);

    public string RuntimeConnectionString => ConnectionString("nhc_runtime", RuntimePassword);

    /// <summary>The runtime connection as seen by another container in the same network.</summary>
    public string RuntimeConnectionStringInNetwork =>
        new NpgsqlConnectionStringBuilder(RuntimeConnectionString) { Host = NetworkAlias, Port = 5432 }.ConnectionString;

    /// <summary>Starts the server with the empty database; no project roles or tables yet.</summary>
    public static async Task<NeonLikeDatabase> StartAsync(INetwork? network = null)
    {
        var builder = new PostgreSqlBuilder("postgres:17-alpine");
        if (network is not null)
        {
            builder = builder.WithNetwork(network).WithNetworkAliases(NetworkAlias);
        }

        var database = new NeonLikeDatabase(builder.Build());
        await database._container.StartAsync();
        var admin = database._container.GetConnectionString();
        await ExecuteAsync(admin, $"CREATE ROLE neondb_owner LOGIN CREATEDB CREATEROLE PASSWORD '{OwnerPassword}'");
        await ExecuteAsync(admin, $"CREATE DATABASE {DatabaseName} OWNER neondb_owner");
        return database;
    }

    public Task CreateRolesAsync() => ExecuteAsync(OwnerConnectionString, RolesScript());

    public async Task MigrateAsync()
    {
        await using var db = PostgresFixture.CreateDbContext(MigratorConnectionString);
        await db.Database.MigrateAsync();
    }

    public Task GrantRuntimeAsync() =>
        ExecuteAsync(OwnerConnectionString, RepositoryFiles.Read("docs/neon/runtime-grants.sql"));

    /// <summary>docs/neon/roles.sql with test passwords in place of the placeholders.</summary>
    public static string RolesScript()
    {
        var script = RepositoryFiles.Read("docs/neon/roles.sql")
            .Replace("<nhc_migrator password>", MigratorPassword, StringComparison.Ordinal)
            .Replace("<nhc_runtime password>", RuntimePassword, StringComparison.Ordinal);
        Assert.Contains(MigratorPassword, script, StringComparison.Ordinal);
        Assert.Contains(RuntimePassword, script, StringComparison.Ordinal);
        return script;
    }

    public static async Task ExecuteAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    public ValueTask DisposeAsync() => _container.DisposeAsync();

    private string ConnectionString(string username, string password) =>
        new NpgsqlConnectionStringBuilder(_container.GetConnectionString())
        {
            Database = DatabaseName,
            Username = username,
            Password = password,
        }.ConnectionString;
}
