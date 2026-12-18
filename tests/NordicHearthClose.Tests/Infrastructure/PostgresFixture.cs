using Microsoft.EntityFrameworkCore;
using Npgsql;
using NordicHearthClose.Api.Data;
using Testcontainers.PostgreSql;

namespace NordicHearthClose.Tests.Infrastructure;

/// <summary>One PostgreSQL container per test run, migrated with the real EF Core migrations.</summary>
public sealed class PostgresFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder("postgres:17-alpine").Build();

    public string ConnectionString => _container.GetConnectionString();

    public async Task InitializeAsync()
    {
        await _container.StartAsync();
        await using var db = CreateDbContext();
        await db.Database.MigrateAsync();
    }

    public Task DisposeAsync() => _container.DisposeAsync().AsTask();

    public CloseDbContext CreateDbContext() => CreateDbContext(ConnectionString);

    public static CloseDbContext CreateDbContext(string connectionString) =>
        new(new DbContextOptionsBuilder<CloseDbContext>().UseNpgsql(connectionString).Options);

    /// <summary>Creates an empty database in the same container (no migrations applied).</summary>
    public async Task<string> CreateEmptyDatabaseAsync(string name)
    {
        await using (var connection = new NpgsqlConnection(ConnectionString))
        {
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand($"CREATE DATABASE \"{name}\"", connection);
            await command.ExecuteNonQueryAsync();
        }

        return new NpgsqlConnectionStringBuilder(ConnectionString) { Database = name }.ConnectionString;
    }

    public async Task ResetAsync()
    {
        await using var db = CreateDbContext();
        await db.Database.ExecuteSqlRawAsync("TRUNCATE sales_transaction_lines, sales_transactions, business_day_closes, demo_instance");
    }
}

[CollectionDefinition(Name)]
public sealed class PostgresCollection : ICollectionFixture<PostgresFixture>
{
    public const string Name = "postgres";
}
