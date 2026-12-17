using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NordicHearthClose.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddVatAndBusinessDayCloses : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "received_after_close",
                table: "sales_transactions",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            // 1. VAT columns start nullable so existing lines can be backfilled.
            migrationBuilder.AddColumn<int>(
                name: "vat_rate_bps",
                table: "sales_transaction_lines",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "vat_amount",
                table: "sales_transaction_lines",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "net_amount",
                table: "sales_transaction_lines",
                type: "bigint",
                nullable: true);

            // 2. Backfill with a frozen copy of the default demo rule (dine_in 2500 bps, takeaway
            //    1500 bps, no category exceptions). This is deliberate: a migration must be
            //    deterministic and give the same result in every environment, so it never reads
            //    the Vat configuration, and later changes to that configuration do not rewrite
            //    already stored lines. numeric round() rounds half away from zero, matching
            //    VatCalculator.
            migrationBuilder.Sql("""
                UPDATE sales_transaction_lines AS l
                SET vat_rate_bps = CASE t.order_type WHEN 'dine_in' THEN 2500 ELSE 1500 END
                FROM sales_transactions AS t
                WHERE t.id = l.sales_transaction_id;

                UPDATE sales_transaction_lines
                SET vat_amount = round(line_total_amount::numeric * vat_rate_bps / (10000 + vat_rate_bps))::bigint;

                UPDATE sales_transaction_lines
                SET net_amount = line_total_amount - vat_amount;
                """);

            // 3. Now enforce NOT NULL; the CHECK constraints are added further down.
            migrationBuilder.AlterColumn<int>(
                name: "vat_rate_bps",
                table: "sales_transaction_lines",
                type: "integer",
                nullable: false,
                oldClrType: typeof(int),
                oldType: "integer",
                oldNullable: true);

            migrationBuilder.AlterColumn<long>(
                name: "vat_amount",
                table: "sales_transaction_lines",
                type: "bigint",
                nullable: false,
                oldClrType: typeof(long),
                oldType: "bigint",
                oldNullable: true);

            migrationBuilder.AlterColumn<long>(
                name: "net_amount",
                table: "sales_transaction_lines",
                type: "bigint",
                nullable: false,
                oldClrType: typeof(long),
                oldType: "bigint",
                oldNullable: true);

            migrationBuilder.CreateTable(
                name: "business_day_closes",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    business_date = table.Column<DateOnly>(type: "date", nullable: false),
                    report_number = table.Column<int>(type: "integer", nullable: false),
                    closed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    transaction_count = table.Column<int>(type: "integer", nullable: false),
                    gross_total = table.Column<long>(type: "bigint", nullable: false),
                    report = table.Column<string>(type: "jsonb", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_business_day_closes", x => x.id);
                    table.CheckConstraint("ck_business_day_closes_gross_total_nonnegative", "gross_total >= 0");
                    table.CheckConstraint("ck_business_day_closes_report_number_positive", "report_number > 0");
                    table.CheckConstraint("ck_business_day_closes_transaction_count_nonnegative", "transaction_count >= 0");
                });

            migrationBuilder.AddCheckConstraint(
                name: "ck_sales_transaction_lines_vat_plus_net_equals_total",
                table: "sales_transaction_lines",
                sql: "vat_amount + net_amount = line_total_amount");

            migrationBuilder.AddCheckConstraint(
                name: "ck_sales_transaction_lines_vat_rate_bps_range",
                table: "sales_transaction_lines",
                sql: "vat_rate_bps BETWEEN 0 AND 10000");

            migrationBuilder.CreateIndex(
                name: "ux_business_day_closes_business_date",
                table: "business_day_closes",
                column: "business_date",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_business_day_closes_report_number",
                table: "business_day_closes",
                column: "report_number",
                unique: true);

            // A Z report is an immutable snapshot: reject every UPDATE and DELETE.
            migrationBuilder.Sql("""
                CREATE FUNCTION business_day_closes_reject_change() RETURNS trigger
                LANGUAGE plpgsql AS $$
                BEGIN
                    RAISE EXCEPTION 'business_day_closes rows are immutable'
                        USING ERRCODE = 'restrict_violation';
                END;
                $$;

                CREATE TRIGGER trg_business_day_closes_immutable
                BEFORE UPDATE OR DELETE ON business_day_closes
                FOR EACH ROW EXECUTE FUNCTION business_day_closes_reject_change();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP TRIGGER trg_business_day_closes_immutable ON business_day_closes;
                DROP FUNCTION business_day_closes_reject_change();
                """);

            migrationBuilder.DropTable(
                name: "business_day_closes");

            migrationBuilder.DropCheckConstraint(
                name: "ck_sales_transaction_lines_vat_plus_net_equals_total",
                table: "sales_transaction_lines");

            migrationBuilder.DropCheckConstraint(
                name: "ck_sales_transaction_lines_vat_rate_bps_range",
                table: "sales_transaction_lines");

            migrationBuilder.DropColumn(
                name: "received_after_close",
                table: "sales_transactions");

            migrationBuilder.DropColumn(
                name: "net_amount",
                table: "sales_transaction_lines");

            migrationBuilder.DropColumn(
                name: "vat_amount",
                table: "sales_transaction_lines");

            migrationBuilder.DropColumn(
                name: "vat_rate_bps",
                table: "sales_transaction_lines");
        }
    }
}
