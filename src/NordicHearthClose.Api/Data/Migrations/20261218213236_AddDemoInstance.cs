using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NordicHearthClose.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddDemoInstance : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "demo_instance",
                columns: table => new
                {
                    id = table.Column<short>(type: "smallint", nullable: false),
                    last_reset_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_demo_instance", x => x.id);
                    table.CheckConstraint("ck_demo_instance_single_row", "id = 1");
                });

            // Runs with the rights of its owner, the migration role, because TRUNCATE is the only
            // way past the trigger that keeps Z reports immutable and the API role must not have
            // it. The caller gets this one operation: empty all three tables and record when.
            // The lock is the closing lock (AdvisoryLocks.ClosingClass); search_path is fixed so
            // that a caller cannot redirect the table names, with pg_temp last.
            migrationBuilder.Sql("""
                CREATE FUNCTION reset_demo_instance(reset_at timestamp with time zone) RETURNS void
                LANGUAGE plpgsql
                SECURITY DEFINER
                SET search_path = pg_catalog, public, pg_temp
                AS $$
                BEGIN
                    PERFORM pg_advisory_xact_lock(7001, 0);
                    TRUNCATE sales_transaction_lines, sales_transactions, business_day_closes;
                    INSERT INTO demo_instance (id, last_reset_at) VALUES (1, reset_at)
                    ON CONFLICT (id) DO UPDATE SET last_reset_at = EXCLUDED.last_reset_at;
                END;
                $$;

                REVOKE ALL ON FUNCTION reset_demo_instance(timestamp with time zone) FROM PUBLIC;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP FUNCTION reset_demo_instance(timestamp with time zone);");

            migrationBuilder.DropTable(
                name: "demo_instance");
        }
    }
}
