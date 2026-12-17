using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using NordicHearthClose.Tests.Infrastructure;

namespace NordicHearthClose.Tests;

/// <summary>Closes written before AddClosedBy become 'manual'; the column is NOT NULL, checked and still immutable.</summary>
[Collection(PostgresCollection.Name)]
public sealed class ClosedByMigrationTests(PostgresFixture database)
{
    private const string ZReportNumberMigration = "20261217231556_AddZReportNumber";

    [Fact]
    public async Task Existing_closes_become_manual_and_the_column_is_required_checked_and_immutable()
    {
        var connectionString = await database.CreateEmptyDatabaseAsync($"migration_{Guid.NewGuid():N}");
        await using var db = PostgresFixture.CreateDbContext(connectionString);
        var migrator = db.GetService<IMigrator>();

        await migrator.MigrateAsync(ZReportNumberMigration);
        await db.Database.ExecuteSqlRawAsync("""
            INSERT INTO business_day_closes (id, business_date, report_number, closed_at, transaction_count, gross_total, report)
            VALUES (gen_random_uuid(), '2026-12-09', 1, now(), 0, 0, '{{"report_number": 1}}');
            """);

        await migrator.MigrateAsync();

        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        Assert.Equal(
            ["manual"],
            await db.Database.SqlQueryRaw<string>("""SELECT closed_by AS "Value" FROM business_day_closes""").ToListAsync());
        Assert.Equal(
            "NO",
            await db.Database.SqlQueryRaw<string>("""
                SELECT is_nullable AS "Value" FROM information_schema.columns
                WHERE table_name = 'business_day_closes' AND column_name = 'closed_by'
                """).SingleAsync());
        Assert.Empty(await db.Database.SqlQueryRaw<string>("""
            SELECT column_default AS "Value" FROM information_schema.columns
            WHERE table_name = 'business_day_closes' AND column_name = 'closed_by' AND column_default IS NOT NULL
            """).ToListAsync());

        var missing = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlRawAsync("""
            INSERT INTO business_day_closes (id, business_date, report_number, closed_at, transaction_count, gross_total, report)
            VALUES (gen_random_uuid(), '2026-12-10', 2, now(), 0, 0, '{{}}');
            """));
        Assert.Equal(PostgresErrorCodes.NotNullViolation, missing.SqlState);

        var invalid = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlRawAsync("""
            INSERT INTO business_day_closes (id, business_date, report_number, closed_at, transaction_count, gross_total, report, closed_by)
            VALUES (gen_random_uuid(), '2026-12-10', 2, now(), 0, 0, '{{}}', 'robot');
            """));
        Assert.Equal(PostgresErrorCodes.CheckViolation, invalid.SqlState);
        Assert.Equal("ck_business_day_closes_closed_by", invalid.ConstraintName);

        await Assert.ThrowsAsync<PostgresException>(() =>
            db.Database.ExecuteSqlRawAsync("UPDATE business_day_closes SET closed_by = 'auto'"));
        await Assert.ThrowsAsync<PostgresException>(() =>
            db.Database.ExecuteSqlRawAsync("DELETE FROM business_day_closes"));
    }
}
