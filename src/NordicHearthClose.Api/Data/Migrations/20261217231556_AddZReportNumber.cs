using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NordicHearthClose.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddZReportNumber : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ux_business_day_closes_report_number",
                table: "business_day_closes");

            migrationBuilder.AddColumn<int>(
                name: "z_report_number",
                table: "sales_transactions",
                type: "integer",
                nullable: true);

            // json keeps the exact text (jsonb reorders keys), so the snapshot is byte-identical on
            // every read from now on. ALTER TYPE rewrites the table without firing the row-level
            // immutability trigger.
            migrationBuilder.Sql("ALTER TABLE business_day_closes ALTER COLUMN report TYPE json USING report::json;");

            migrationBuilder.AddUniqueConstraint(
                name: "ak_business_day_closes_report_number",
                table: "business_day_closes",
                column: "report_number");

            migrationBuilder.CreateIndex(
                name: "ix_sales_transactions_z_report_number",
                table: "sales_transactions",
                column: "z_report_number");

            migrationBuilder.AddForeignKey(
                name: "fk_sales_transactions_business_day_closes_z_report_number",
                table: "sales_transactions",
                column: "z_report_number",
                principalTable: "business_day_closes",
                principalColumn: "report_number",
                onDelete: ReferentialAction.Restrict);

            // Backfill: before this migration a report covered exactly its own day's transactions
            // that were not late. Late ones stay NULL and are picked up by the next close.
            migrationBuilder.Sql("""
                UPDATE sales_transactions AS t
                SET z_report_number = c.report_number
                FROM business_day_closes AS c
                WHERE c.business_date = t.business_date
                  AND NOT t.received_after_close;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_sales_transactions_business_day_closes_z_report_number",
                table: "sales_transactions");

            migrationBuilder.DropIndex(
                name: "ix_sales_transactions_z_report_number",
                table: "sales_transactions");

            migrationBuilder.DropUniqueConstraint(
                name: "ak_business_day_closes_report_number",
                table: "business_day_closes");

            migrationBuilder.DropColumn(
                name: "z_report_number",
                table: "sales_transactions");

            migrationBuilder.Sql("ALTER TABLE business_day_closes ALTER COLUMN report TYPE jsonb USING report::jsonb;");

            migrationBuilder.CreateIndex(
                name: "ux_business_day_closes_report_number",
                table: "business_day_closes",
                column: "report_number",
                unique: true);
        }
    }
}
