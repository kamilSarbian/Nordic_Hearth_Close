using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using NordicHearthClose.Api.Domain;
using NordicHearthClose.Tests.Infrastructure;

namespace NordicHearthClose.Tests;

/// <summary>Rows written under the initial schema must be backfilled by AddVatAndBusinessDayCloses.</summary>
[Collection(PostgresCollection.Name)]
public sealed class VatMigrationTests(PostgresFixture database)
{
    private const string InitialMigration = "20261217124604_InitialSalesTransactions";

    [Fact]
    public async Task Vat_migration_backfills_lines_created_on_the_initial_schema()
    {
        var connectionString = await database.CreateEmptyDatabaseAsync($"migration_{Guid.NewGuid():N}");
        await using var db = PostgresFixture.CreateDbContext(connectionString);
        var migrator = db.GetService<IMigrator>();

        await migrator.MigrateAsync(InitialMigration);
        await db.Database.ExecuteSqlRawAsync("""
            INSERT INTO sales_transactions (id, event_id, payment_id, payload_sha256, public_order_number, order_type,
                currency, total_amount, payment_provider, occurred_at, succeeded_at, business_date, received_at)
            VALUES
                ('00000000-0000-0000-0000-00000000000a', gen_random_uuid(), gen_random_uuid(), repeat('a', 64),
                 'ROA-AAAAAAAAAAAA', 'dine_in', 'NOK', 34700, 'demo', now(), now(), '2026-12-10', now()),
                ('00000000-0000-0000-0000-00000000000b', gen_random_uuid(), gen_random_uuid(), repeat('b', 64),
                 'ROA-BBBBBBBBBBBB', 'takeaway', 'NOK', 36723, 'demo', now(), now(), '2026-12-10', now());

            INSERT INTO sales_transaction_lines (id, sales_transaction_id, position, category, name, quantity,
                unit_price_amount, line_total_amount)
            VALUES
                (gen_random_uuid(), '00000000-0000-0000-0000-00000000000a', 1, 'Burgers', 'A', 2, 10900, 21800),
                (gen_random_uuid(), '00000000-0000-0000-0000-00000000000a', 2, 'Desserts', 'B', 1, 12900, 12900),
                (gen_random_uuid(), '00000000-0000-0000-0000-00000000000b', 1, 'Burgers', 'C', 1, 10900, 10900),
                (gen_random_uuid(), '00000000-0000-0000-0000-00000000000b', 2, 'Desserts', 'D', 2, 12900, 25800),
                (gen_random_uuid(), '00000000-0000-0000-0000-00000000000b', 3, 'Drinks', 'E', 1, 23, 23);
            """);

        await migrator.MigrateAsync();

        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        var lines = await db.SalesTransactionLines
            .OrderBy(l => l.SalesTransactionId)
            .ThenBy(l => l.Position)
            .Select(l => new { l.LineTotalAmount, l.VatRateBps, l.VatAmount, l.NetAmount })
            .ToListAsync();
        Assert.Equal(
            [
                (21800L, 2500, 4360L, 17440L),
                (12900L, 2500, 2580L, 10320L),
                (10900L, 1500, 1422L, 9478L),
                (25800L, 1500, 3365L, 22435L),
                (23L, 1500, 3L, 20L),
            ],
            lines.Select(l => (l.LineTotalAmount, l.VatRateBps, l.VatAmount, l.NetAmount)));

        // SQL backfill and application code agree.
        Assert.All(lines, l => Assert.Equal(VatCalculator.VatFromGross(l.LineTotalAmount, l.VatRateBps), l.VatAmount));
        Assert.False(await db.SalesTransactions.AnyAsync(t => t.ReceivedAfterClose));

        var notNull = await db.Database.SqlQueryRaw<string>("""
            SELECT column_name AS "Value" FROM information_schema.columns
            WHERE table_name = 'sales_transaction_lines'
              AND column_name IN ('vat_rate_bps', 'vat_amount', 'net_amount') AND is_nullable = 'NO'
            """).ToListAsync();
        Assert.Equal(3, notNull.Count);

        var checks = await db.Database.SqlQueryRaw<string>("""
            SELECT conname AS "Value" FROM pg_constraint
            WHERE conname IN ('ck_sales_transaction_lines_vat_rate_bps_range',
                              'ck_sales_transaction_lines_vat_plus_net_equals_total')
            """).ToListAsync();
        Assert.Equal(2, checks.Count);
    }
}
