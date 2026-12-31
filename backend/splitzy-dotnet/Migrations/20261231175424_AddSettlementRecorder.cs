using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace splitzy_dotnet.Migrations
{
    /// <inheritdoc />
    public partial class AddSettlementRecorder : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "recorded_by",
                table: "settlements",
                type: "integer",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_settlements_recorded_by",
                table: "settlements",
                column: "recorded_by");

            migrationBuilder.AddForeignKey(
                name: "settlements_recorded_by_fkey",
                table: "settlements",
                column: "recorded_by",
                principalTable: "users",
                principalColumn: "user_id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "settlements_recorded_by_fkey",
                table: "settlements");

            migrationBuilder.DropIndex(
                name: "IX_settlements_recorded_by",
                table: "settlements");

            migrationBuilder.DropColumn(
                name: "recorded_by",
                table: "settlements");
        }
    }
}
