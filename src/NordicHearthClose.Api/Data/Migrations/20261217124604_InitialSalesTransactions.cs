using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NordicHearthClose.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class InitialSalesTransactions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "sales_transactions",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    event_id = table.Column<Guid>(type: "uuid", nullable: false),
                    payment_id = table.Column<Guid>(type: "uuid", nullable: false),
                    payload_sha256 = table.Column<string>(type: "character(64)", fixedLength: true, maxLength: 64, nullable: false),
                    public_order_number = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    order_type = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    currency = table.Column<string>(type: "character(3)", fixedLength: true, maxLength: 3, nullable: false),
                    total_amount = table.Column<long>(type: "bigint", nullable: false),
                    payment_provider = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    occurred_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    succeeded_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    business_date = table.Column<DateOnly>(type: "date", nullable: false),
                    received_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_sales_transactions", x => x.id);
                    table.CheckConstraint("ck_sales_transactions_currency", "currency = 'NOK'");
                    table.CheckConstraint("ck_sales_transactions_order_type", "order_type IN ('dine_in', 'takeaway')");
                    table.CheckConstraint("ck_sales_transactions_payload_sha256_format", "payload_sha256 ~ '^[0-9a-f]{64}$'");
                    table.CheckConstraint("ck_sales_transactions_total_amount_positive", "total_amount > 0");
                });

            migrationBuilder.CreateTable(
                name: "sales_transaction_lines",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    sales_transaction_id = table.Column<Guid>(type: "uuid", nullable: false),
                    position = table.Column<int>(type: "integer", nullable: false),
                    category = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    name = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    quantity = table.Column<int>(type: "integer", nullable: false),
                    unit_price_amount = table.Column<long>(type: "bigint", nullable: false),
                    line_total_amount = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_sales_transaction_lines", x => x.id);
                    table.CheckConstraint("ck_sales_transaction_lines_line_total_matches", "line_total_amount = unit_price_amount * quantity");
                    table.CheckConstraint("ck_sales_transaction_lines_position_nonnegative", "position >= 0");
                    table.CheckConstraint("ck_sales_transaction_lines_quantity_range", "quantity BETWEEN 1 AND 99");
                    table.CheckConstraint("ck_sales_transaction_lines_unit_price_positive", "unit_price_amount > 0");
                    table.ForeignKey(
                        name: "fk_sales_transaction_lines_sales_transactions",
                        column: x => x.sales_transaction_id,
                        principalTable: "sales_transactions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ux_sales_transaction_lines_transaction_position",
                table: "sales_transaction_lines",
                columns: new[] { "sales_transaction_id", "position" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_sales_transactions_business_date_succeeded_at",
                table: "sales_transactions",
                columns: new[] { "business_date", "succeeded_at" });

            migrationBuilder.CreateIndex(
                name: "ix_sales_transactions_public_order_number",
                table: "sales_transactions",
                column: "public_order_number");

            migrationBuilder.CreateIndex(
                name: "ux_sales_transactions_event_id",
                table: "sales_transactions",
                column: "event_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_sales_transactions_payment_id",
                table: "sales_transactions",
                column: "payment_id",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "sales_transaction_lines");

            migrationBuilder.DropTable(
                name: "sales_transactions");
        }
    }
}
