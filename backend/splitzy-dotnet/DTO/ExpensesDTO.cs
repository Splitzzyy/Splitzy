using splitzy_dotnet.Models;

namespace splitzy_dotnet.DTO
{
    public class ExpensesDTO
    {
        public int FromUser { get; set; }
        public int ToUser { get; set; }
        public decimal Amount { get; set; }
    }

    public class CreateExpenseDto
    {
        public int GroupId { get; set; }
        public int PaidByUserId { get; set; }
        public decimal Amount { get; set; }
        public string Name { get; set; } = string.Empty;
        public ExpenseCategory Category { get; set; }
        public List<SplitDetailDto> SplitDetails { get; set; } = new(); // UserId → Amount
        /// <summary>Who paid how much (adds up to Amount; PaidByUserId is one of them). Null: PaidByUserId paid it all.</summary>
        public List<SplitDetailDto>? Payments { get; set; }
        /// <summary>The day it was paid for. Null: the day it is entered, in India.</summary>
        public DateOnly? ExpenseDate { get; set; }
        /// <summary>Everyone in the group can read it. Not for logs or notifications.</summary>
        public string? Note { get; set; }
        /// <summary>
        /// The currency the amount was entered in: refused with 409 when the group's was changed meanwhile. Null: not checked.
        /// </summary>
        public string? Currency { get; set; }
    }
    public class SplitDetailDto
    {
        public int UserId { get; set; }
        public decimal Amount { get; set; }
    }
    public class UpdateExpenseDto
    {
        public int ExpenseId { get; set; }
        public int GroupId { get; set; }
        public int PaidByUserId { get; set; }
        public decimal Amount { get; set; }
        public string Name { get; set; } = string.Empty;
        public ExpenseCategory Category { get; set; }
        public List<SplitDetailDto> SplitDetails { get; set; } = new();
        /// <summary>
        /// Who paid how much. Null: PaidByUserId paid it all, which is refused with 409 when the stored expense has
        /// several payers (a client without multiple payers must not collapse them). One entry goes back to one payer.
        /// </summary>
        public List<SplitDetailDto>? Payments { get; set; }
        /// <summary>The day it was paid for. Null: as it is stored.</summary>
        public DateOnly? ExpenseDate { get; set; }
        /// <summary>Null: as it is stored. Empty: removes it.</summary>
        public string? Note { get; set; }
    }

    public class ExpenseDetailsResponseDto
    {
        public int ExpenseId { get; set; }
        public string Name { get; set; }
        public decimal Amount { get; set; }
        public ExpenseCategory Category { get; set; }
        /// <summary>The primary payer (one of <see cref="Payments"/>), for clients without multiple payers.</summary>
        public PaidByDto PaidBy { get; set; }
        public List<ExpenseSplitDto> Splits { get; set; }
        /// <summary>Every payer and what they paid; one entry for a single payer.</summary>
        public List<ExpenseSplitDto> Payments { get; set; }
        public int GroupId { get; set; }
        public string GroupName { get; set; }
        public string Currency { get; set; }
        /// <summary>UTC, sent without a Z.</summary>
        public DateTime? CreatedAt { get; set; }
        /// <summary>The day it was paid for: the day it was entered, in India, unless somebody chose another.</summary>
        public DateOnly? ExpenseDate { get; set; }
        public string? Note { get; set; }
        /// <summary>Who entered the expense, not always a payer. Null when unknown (no log row).</summary>
        public PaidByDto? AddedBy { get; set; }
    }

    /// <summary>A deleted expense as it was at the end (#282).</summary>
    public class DeletedExpenseResponseDto : ExpenseDetailsResponseDto
    {
        /// <summary>UTC, sent without a Z.</summary>
        public DateTime? DeletedAt { get; set; }
        public PaidByDto DeletedBy { get; set; } = null!;
    }

    public class PaidByDto
    {
        public int UserId { get; set; }
        public string UserName { get; set; }
    }

    public class ExpenseSplitDto
    {
        public int UserId { get; set; }
        public string UserName { get; set; }
        public decimal Amount { get; set; }
    }

}
