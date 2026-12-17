using Microsoft.EntityFrameworkCore;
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

    public CloseDbContext CreateDbContext() =>
        new(new DbContextOptionsBuilder<CloseDbContext>().UseNpgsql(ConnectionString).Options);

    public async Task ResetAsync()
    {
        await using var db = CreateDbContext();
        await db.Database.ExecuteSqlRawAsync("TRUNCATE sales_transaction_lines, sales_transactions");
    }
}

[CollectionDefinition(Name)]
public sealed class PostgresCollection : ICollectionFixture<PostgresFixture>
{
    public const string Name = "postgres";
}
