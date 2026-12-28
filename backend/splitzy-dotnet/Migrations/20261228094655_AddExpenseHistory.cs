using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace splitzy_dotnet.Migrations
{
    /// <inheritdoc />
    public partial class AddExpenseHistory : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "details",
                table: "activity_log",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "expense_ref",
                table: "activity_log",
                type: "integer",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "details",
                table: "activity_log");

            migrationBuilder.DropColumn(
                name: "expense_ref",
                table: "activity_log");
        }
    }
}
