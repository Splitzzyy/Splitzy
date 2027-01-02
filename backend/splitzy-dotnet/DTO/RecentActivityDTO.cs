namespace splitzy_dotnet.DTO
{
    public class RecentActivityDTO
    {
        public string Actor { get; set; } = string.Empty;
        public string Action { get; set; } = "added"; // or "updated"
        public string ExpenseName { get; set; } = string.Empty;
        public string GroupName { get; set; } = string.Empty;
        /// <summary>Of every amount in the row.</summary>
        public string Currency { get; set; } = string.Empty;
        public DateTime? CreatedAt { get; set; }
        public ActivityImpact Impact { get; set; }
        /// <summary>Group of the row, for opening it from the feed.</summary>
        public int? GroupId { get; set; }
        /// <summary>Expense of the row; null for settle-ups and deleted expenses.</summary>
        public int? ExpenseId { get; set; }
        /// <summary>Category of the row's expense; null for rows without one.</summary>
        public int? Category { get; set; }
        /// <summary>The caller's split of the row's expense, 0 when they aren't part of it; null for rows without one.</summary>
        public decimal? YourShare { get; set; }
        /// <summary>For payments.</summary>
        public int? SettlementId { get; set; }
        /// <summary>For payments: "You" or the receiver's name.</summary>
        public string? PaidToName { get; set; }
        /// <summary>For payments: "You" or the name of who recorded it. Null when it isn't known.</summary>
        public string? RecordedByName { get; set; }
        /// <summary>Unique among the rows from the activity log; null for expenses and payments, which have their own id.</summary>
        public int? LogId { get; set; }
        /// <summary>Tells apart what <see cref="Action"/> calls the same, e.g. "RemoveMember" and "UndoSettleUp"; null like LogId.</summary>
        public string? LogType { get; set; }
        /// <summary>
        /// For the "deleted" row of an expense that is still deleted and can be opened with GET /api/Expense/{id}/deleted
        /// (#282). ExpenseId stays null for it: installed apps would try to open it.
        /// </summary>
        public int? DeletedExpenseId { get; set; }
        /// <summary>The group of a "DeleteGroup" row while it is deleted. GroupId is null then: installed apps would try to open it.</summary>
        public int? DeletedGroupId { get; set; }
        /// <summary>Of such a row: until when the caller can restore the group, null for those who may not.</summary>
        public DateTime? RestoreUntil { get; set; }
        /// <summary>
        /// For an "added" row whose expense was edited: what it was like then (#281). The other fields are as it is now, which
        /// installed apps rely on.
        /// </summary>
        public OriginalExpense? Original { get; set; }
        /// <summary>For "updated" rows: what the edit changed. Null when that wasn't stored.</summary>
        public ExpenseChangesSummary? Changes { get; set; }
        /// <summary>Only on the last row, and only when there are older ones: `before` of the request for them (#288).</summary>
        public string? Next { get; set; }
    }

    /// <summary>All but the name and the amount are null when they weren't stored.</summary>
    public class OriginalExpense
    {
        public string Name { get; set; } = string.Empty;
        public decimal? Amount { get; set; }
        public int? Category { get; set; }
        /// <summary>"You" or the primary payer's name.</summary>
        public string? PaidBy { get; set; }
        public decimal? YourShare { get; set; }
        public ActivityImpact? Impact { get; set; }
    }

    /// <summary>Small, however many people the expense has: GET /api/Expense/{id}/history has every value.</summary>
    public class ExpenseChangesSummary
    {
        public const int Names = 3;

        public Change<string>? Name { get; set; }
        public Change<decimal>? Amount { get; set; }
        public Change<int>? Category { get; set; }
        public bool Payers { get; set; }
        public bool Shares { get; set; }
        /// <summary>The first three people added to the split; the caller comes first, as "You".</summary>
        public List<string> Added { get; set; } = [];
        public int AddedCount { get; set; }
        public List<string> Removed { get; set; } = [];
        public int RemovedCount { get; set; }
        public Change<DateOnly?>? ExpenseDate { get; set; }
        /// <summary>"added", "changed" or "removed"; never the text.</summary>
        public string? Note { get; set; }
    }

    public record Change<T>(T From, T To);

    public class ActivityImpact
    {
        public string Type { get; set; } = "get_back"; // or "owe"
        public decimal Amount { get; set; }
    }
}
