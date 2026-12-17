using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using NordicHearthClose.Tests.Infrastructure;

namespace NordicHearthClose.Tests;

/// <summary>Rows and closes written before AddZReportNumber must get their report number backfilled.</summary>
[Collection(PostgresCollection.Name)]
public sealed class ZReportNumberMigrationTests(PostgresFixture database)
{
    private const string VatMigration = "20261217125751_AddVatAndBusinessDayCloses";

    [Fact]
    public async Task Backfill_assigns_report_numbers_to_on_time_transactions_of_closed_days_only()
    {
        var connectionString = await database.CreateEmptyDatabaseAsync($"migration_{Guid.NewGuid():N}");
        await using var db = PostgresFixture.CreateDbContext(connectionString);
        var migrator = db.GetService<IMigrator>();

        await migrator.MigrateAsync(VatMigration);
        // 12-09 closed as report 1 (one on-time, one late); 12-10 closed as report 2 (one on-time);
        // 12-11 not closed (one transaction).
        await db.Database.ExecuteSqlRawAsync("""
            INSERT INTO business_day_closes (id, business_date, report_number, closed_at, transaction_count, gross_total, report)
            VALUES
                (gen_random_uuid(), '2026-12-09', 1, now(), 1, 100, '{{"report_number": 1}}'),
                (gen_random_uuid(), '2026-12-10', 2, now(), 1, 300, '{{"report_number": 2}}');

            INSERT INTO sales_transactions (id, event_id, payment_id, payload_sha256, public_order_number, order_type,
                currency, total_amount, payment_provider, occurred_at, succeeded_at, business_date, received_at,
                received_after_close)
            VALUES
                ('00000000-0000-0000-0000-000000000001', gen_random_uuid(), gen_random_uuid(), repeat('a', 64),
                 'ROA-AAAAAAAAAAAA', 'dine_in', 'NOK', 100, 'demo', now(), now(), '2026-12-09', now(), false),
                ('00000000-0000-0000-0000-000000000002', gen_random_uuid(), gen_random_uuid(), repeat('b', 64),
                 'ROA-BBBBBBBBBBBB', 'dine_in', 'NOK', 200, 'demo', now(), now(), '2026-12-09', now(), true),
                ('00000000-0000-0000-0000-000000000003', gen_random_uuid(), gen_random_uuid(), repeat('c', 64),
                 'ROA-CCCCCCCCCCCC', 'takeaway', 'NOK', 300, 'demo', now(), now(), '2026-12-10', now(), false),
                ('00000000-0000-0000-0000-000000000004', gen_random_uuid(), gen_random_uuid(), repeat('d', 64),
                 'ROA-DDDDDDDDDDDD', 'takeaway', 'NOK', 400, 'demo', now(), now(), '2026-12-11', now(), false);
            """);

        await migrator.MigrateAsync();

        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        var numbers = await db.SalesTransactions
            .OrderBy(t => t.Id)
            .Select(t => t.ZReportNumber)
            .ToListAsync();
        Assert.Equal([1, null, 2, null], numbers);

        var reportType = await db.Database.SqlQueryRaw<string>("""
            SELECT data_type AS "Value" FROM information_schema.columns
            WHERE table_name = 'business_day_closes' AND column_name = 'report'
            """).SingleAsync();
        Assert.Equal("json", reportType);

        var foreignKey = await db.Database.SqlQueryRaw<string>("""
            SELECT conname AS "Value" FROM pg_constraint
            WHERE conname = 'fk_sales_transactions_business_day_closes_z_report_number'
            """).ToListAsync();
        Assert.Single(foreignKey);
    }
}
