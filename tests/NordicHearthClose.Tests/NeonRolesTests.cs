using System.Net;
using System.Text;
using Microsoft.Extensions.Time.Testing;
using NordicHearthClose.Tests.Infrastructure;
using Npgsql;
using static NordicHearthClose.Tests.Infrastructure.WebhookRequests;

namespace NordicHearthClose.Tests;

/// <summary>The scripts in docs/neon, run in the documented order against an empty database.</summary>
public sealed class NeonRolesTests(NeonRolesTests.MigratedDatabase fixture, CashRegisterSchema schema)
    : IClassFixture<NeonRolesTests.MigratedDatabase>, IClassFixture<CashRegisterSchema>
{
    private static readonly string[] DocumentedPrivileges =
    [
        "__EFMigrationsHistory: SELECT",
        "business_day_closes: INSERT",
        "business_day_closes: SELECT",
        "demo_instance: SELECT",
        "reset_demo_instance: EXECUTE",
        "sales_transaction_lines: INSERT",
        "sales_transaction_lines: SELECT",
        "sales_transactions.z_report_number: UPDATE",
        "sales_transactions: INSERT",
        "sales_transactions: SELECT",
    ];

    private NeonLikeDatabase Database => fixture.Database;

    [Fact]
    public async Task Webhook_close_and_export_work_as_the_runtime_role()
    {
        await using var factory = new ApiFactory(Database.RuntimeConnectionString, ApiFactory.ValidSecret);
        using var client = factory.CreateClient();

        var recorded = await client.SendAsync(Signed(ValidPayload(succeededAt: "2026-12-10T12:00:00+01:00")));
        var closed = await client.PostAsync("/api/business-days/2026-12-10/close", content: null);
        var export = await client.GetAsync("/api/saf-t/cash-register?from=2026-12-10&to=2026-12-10");

        Assert.Equal(HttpStatusCode.Created, recorded.StatusCode);
        Assert.Equal(HttpStatusCode.Created, closed.StatusCode);
        Assert.Equal(HttpStatusCode.OK, export.StatusCode);
        Assert.Empty(schema.Validate(await export.Content.ReadAsByteArrayAsync()));
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/transactions?businessDate=2026-12-10")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/business-days/status")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health")).StatusCode);
    }

    /// <summary>Fails when a migration adds a table that runtime-grants.sql does not list.</summary>
    [Fact]
    public async Task Runtime_role_has_exactly_the_documented_privileges()
    {
        await Database.GrantRuntimeAsync(); // Running the script again changes nothing.

        var privileges = await QueryAsync("""
            SELECT c.relname || ': ' || a.privilege_type
            FROM pg_class c
            CROSS JOIN LATERAL aclexplode(c.relacl) a
            WHERE c.relnamespace = 'public'::regnamespace AND a.grantee = 'nhc_runtime'::regrole
            UNION ALL
            SELECT c.relname || '.' || t.attname || ': ' || a.privilege_type
            FROM pg_class c
            JOIN pg_attribute t ON t.attrelid = c.oid
            CROSS JOIN LATERAL aclexplode(t.attacl) a
            WHERE c.relnamespace = 'public'::regnamespace AND a.grantee = 'nhc_runtime'::regrole
            UNION ALL
            SELECT p.proname || ': ' || a.privilege_type
            FROM pg_proc p
            CROSS JOIN LATERAL aclexplode(p.proacl) a
            WHERE p.pronamespace = 'public'::regnamespace AND a.grantee = 'nhc_runtime'::regrole
            """);
        var unlistedTables = await QueryAsync("""
            SELECT relname::text FROM pg_class
            WHERE relnamespace = 'public'::regnamespace AND relkind IN ('r', 'p')
              AND NOT has_table_privilege('nhc_runtime', oid, 'SELECT')
            """);

        Assert.Equal(DocumentedPrivileges.Order(StringComparer.Ordinal), privileges.Order(StringComparer.Ordinal));
        Assert.Empty(unlistedTables);
    }

    [Fact]
    public async Task Only_the_runtime_role_and_the_owner_may_reset_the_demo()
    {
        var settings = await QueryAsync("""
            SELECT prosecdef || ' ' || array_to_string(proconfig, ';') || ' ' || proowner::regrole || ' '
                || has_function_privilege('public', oid, 'EXECUTE')
            FROM pg_proc WHERE proname = 'reset_demo_instance'
            """);

        Assert.Equal(["true search_path=pg_catalog, public, pg_temp nhc_migrator false"], settings);
    }

    [Fact]
    public async Task Demo_works_as_the_runtime_role_including_resets_it_could_not_do_itself()
    {
        await using var database = await NeonLikeDatabase.StartAsync();
        await database.CreateRolesAsync();
        await database.MigrateAsync();
        await database.GrantRuntimeAsync();
        var clock = new FakeTimeProvider(DemoHost.Start);
        await using var demo = await DemoHost.StartAsync(database.RuntimeConnectionString, clock);

        Assert.Equal(201, (await demo.Post("send-order")).GetProperty("webhook_status").GetInt32());
        Assert.Equal(201, (await demo.Post("close-today")).GetProperty("close_status").GetInt32());
        clock.Advance(TimeSpan.FromMinutes(15));
        var status = await demo.Get("status");
        var export = await demo.Get("export");
        var truncate = await Assert.ThrowsAsync<PostgresException>(() => NeonLikeDatabase.ExecuteAsync(
            database.RuntimeConnectionString, "TRUNCATE sales_transaction_lines, sales_transactions, business_day_closes"));

        Assert.Equal(0, status.GetProperty("transactions_since_reset").GetInt32());
        Assert.Equal(3, status.GetProperty("z_reports").GetArrayLength());
        Assert.Empty(schema.Validate(Encoding.UTF8.GetBytes(export.GetProperty("xml").GetString()!)));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, truncate.SqlState);
    }

    [Theory]
    [InlineData("CREATE TABLE extra (id int)")]
    [InlineData("CREATE TEMPORARY TABLE extra (id int)")]
    [InlineData("ALTER TABLE sales_transactions ADD COLUMN extra int")]
    [InlineData("DROP TABLE sales_transaction_lines")]
    [InlineData("ALTER TABLE business_day_closes DISABLE TRIGGER trg_business_day_closes_immutable")]
    [InlineData("TRUNCATE sales_transaction_lines, sales_transactions, business_day_closes")]
    [InlineData("DELETE FROM sales_transactions")]
    [InlineData("UPDATE demo_instance SET last_reset_at = now()")]
    [InlineData("INSERT INTO demo_instance VALUES (1, now())")]
    [InlineData("UPDATE sales_transactions SET total_amount = 1")]
    [InlineData("UPDATE business_day_closes SET gross_total = 1")]
    [InlineData("INSERT INTO \"__EFMigrationsHistory\" VALUES ('x', 'x')")]
    [InlineData("SET ROLE nhc_migrator")]
    public async Task Runtime_role_cannot(string sql)
    {
        var exception = await Assert.ThrowsAsync<PostgresException>(
            () => NeonLikeDatabase.ExecuteAsync(Database.RuntimeConnectionString, sql));

        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, exception.SqlState);
    }

    [Fact]
    public async Task Migrator_owns_the_schema_and_every_table_and_neither_role_is_an_administrator()
    {
        var schemaOwner = await QueryAsync("SELECT nspowner::regrole::text FROM pg_namespace WHERE nspname = 'public'");
        var tableOwners = await QueryAsync("""
            SELECT DISTINCT relowner::regrole::text FROM pg_class
            WHERE relnamespace = 'public'::regnamespace AND relkind IN ('r', 'p')
            """);
        var administrators = await QueryAsync("""
            SELECT rolname::text FROM pg_roles
            WHERE rolname LIKE 'nhc%' AND (rolsuper OR rolcreaterole OR rolcreatedb OR rolbypassrls OR rolreplication)
            """);

        Assert.Equal(["nhc_migrator"], schemaOwner);
        Assert.Equal(["nhc_migrator"], tableOwners);
        Assert.Empty(administrators);
    }

    [Fact]
    public async Task Roles_script_stops_in_the_wrong_database()
    {
        await NeonLikeDatabase.ExecuteAsync(Database.OwnerConnectionString, "CREATE DATABASE neondb");
        var wrongDatabase = new NpgsqlConnectionStringBuilder(Database.OwnerConnectionString) { Database = "neondb" };

        var exception = await Assert.ThrowsAsync<PostgresException>(
            () => NeonLikeDatabase.ExecuteAsync(wrongDatabase.ConnectionString, NeonLikeDatabase.RolesScript()));

        Assert.StartsWith("Wrong database: neondb.", exception.MessageText, StringComparison.Ordinal);
    }

    private async Task<List<string>> QueryAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(Database.OwnerConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync();
        var rows = new List<string>();
        while (await reader.ReadAsync())
        {
            rows.Add(reader.GetString(0));
        }

        return rows;
    }

    /// <summary>roles.sql as neondb_owner, migrations as nhc_migrator, runtime-grants.sql as neondb_owner.</summary>
    public sealed class MigratedDatabase : IAsyncLifetime
    {
        public NeonLikeDatabase Database { get; private set; } = null!;

        public async Task InitializeAsync()
        {
            Database = await NeonLikeDatabase.StartAsync();
            await Database.CreateRolesAsync();
            await Database.MigrateAsync();
            await Database.GrantRuntimeAsync();
        }

        public Task DisposeAsync() => Database.DisposeAsync().AsTask();
    }
}
