using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NordicHearthClose.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddClosedBy : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "closed_by",
                table: "business_day_closes",
                type: "character varying(6)",
                maxLength: 6,
                nullable: false,
                defaultValue: "manual");

            // Every close before this migration was manual. ADD COLUMN with a constant default
            // fills existing rows without an UPDATE, so the immutability trigger is not involved.
            // The default is then dropped: every new close must state who closed it.
            migrationBuilder.Sql("ALTER TABLE business_day_closes ALTER COLUMN closed_by DROP DEFAULT;");

            migrationBuilder.AddCheckConstraint(
                name: "ck_business_day_closes_closed_by",
                table: "business_day_closes",
                sql: "closed_by IN ('manual', 'auto')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_business_day_closes_closed_by",
                table: "business_day_closes");

            migrationBuilder.DropColumn(
                name: "closed_by",
                table: "business_day_closes");
        }
    }
}
