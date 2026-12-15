namespace splitzy_dotnet.Models;

/// <summary>One payer of an expense and how much they paid. The amounts of an expense add up to its total.</summary>
public partial class ExpensePayer
{
    public int ExpenseId { get; set; }

    public int UserId { get; set; }

    public decimal PaidAmount { get; set; }

    public virtual Expense Expense { get; set; } = null!;

    public virtual User User { get; set; } = null!;
}
