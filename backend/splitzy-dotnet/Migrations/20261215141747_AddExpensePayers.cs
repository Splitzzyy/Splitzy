using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace splitzy_dotnet.Migrations
{
    /// <inheritdoc />
    public partial class AddExpensePayers : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "expense_payers",
                columns: table => new
                {
                    expense_id = table.Column<int>(type: "integer", nullable: false),
                    user_id = table.Column<int>(type: "integer", nullable: false),
                    paid_amount = table.Column<decimal>(type: "numeric(10,2)", precision: 10, scale: 2, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("expense_payers_pkey", x => new { x.expense_id, x.user_id });
                    table.CheckConstraint("expense_payers_paid_amount_positive", "paid_amount > 0");
                    table.ForeignKey(
                        name: "expense_payers_expense_id_fkey",
                        column: x => x.expense_id,
                        principalTable: "expenses",
                        principalColumn: "expense_id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "expense_payers_user_id_fkey",
                        column: x => x.user_id,
                        principalTable: "users",
                        principalColumn: "user_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_expense_payers_user_id",
                table: "expense_payers",
                column: "user_id");

            // Every existing expense had one payer who paid it all. Older APIs accepted amounts of 0 or less: those
            // rows would break the paid_amount > 0 check and fail the whole migration, so they keep no payer row
            // (ExpenseController.PayersOf falls back to the primary payer for them).
            migrationBuilder.Sql(
                "INSERT INTO expense_payers (expense_id, user_id, paid_amount) " +
                "SELECT expense_id, paid_by_user_id, amount FROM expenses WHERE amount > 0;");
        }

        /// <inheritdoc />
        // Forward-only: dropping the table would silently lose who paid what on every multi-payer expense
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            throw new NotSupportedException(
                "AddExpensePayers is forward-only: reverting it would lose every multi-payer split. " +
                "Roll back the application instead; an older API keeps working on this schema.");
        }
    }
}
