using System.ComponentModel.DataAnnotations.Schema;

namespace splitzy_dotnet.Models;

public partial class Expense
{
    public int ExpenseId { get; set; }

    public string Name { get; set; } = null!;

    public decimal Amount { get; set; }

    public int GroupId { get; set; }

    public int PaidByUserId { get; set; }

    [Column("updated_by_userid")]
    public int UpdatedByUserId { get; set; }

    public string SplitPer { get; set; } = null!;

    public DateTime? CreatedAt { get; set; }

    /// <summary>The day it was paid for (#286). Null: the day of <see cref="CreatedAt"/> in India, see <see cref="DayOf"/>.</summary>
    public DateOnly? ExpenseDate { get; set; }

    public const int MaxNoteLength = 500;

    /// <summary>Free text for the members of the group: keep it out of logs and push notifications.</summary>
    public string? Note { get; set; }

    public virtual ICollection<ActivityLog> ActivityLogs { get; set; } = new List<ActivityLog>();

    public virtual ICollection<ExpenseSplit> ExpenseSplits { get; set; } = new List<ExpenseSplit>();

    /// <summary>Who paid and how much: one row for a single payer. <see cref="PaidByUserId"/> is one of them.</summary>
    public virtual ICollection<ExpensePayer> Payers { get; set; } = new List<ExpensePayer>();

    public virtual Group Group { get; set; } = null!;

    public virtual User PaidByUser { get; set; } = null!;

    [Column("expense_category")]
    public ExpenseCategory Category { get; set; } = ExpenseCategory.Uncategorized;

    /// <summary>India is 5:30 ahead of UTC all year. GetGroupOverview has the same in SQL.</summary>
    public static DateOnly? DayOf(DateOnly? expenseDate, DateTime? createdAt) =>
        expenseDate ?? (createdAt == null ? null : DateOnly.FromDateTime(createdAt.Value.AddHours(5.5)));
}
public enum ExpenseCategory
{
    Uncategorized = 0,
    Food = 1,
    Travel = 2,
    Utilities = 3,
    Entertainment = 4,
    Housing = 5,
    Healthcare = 6,
    Shopping = 7,
    Transportation = 8,
    Education = 9,
    Personal = 10,
    Other = 11,
}

