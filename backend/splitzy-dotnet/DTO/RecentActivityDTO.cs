namespace splitzy_dotnet.DTO
{
    public class RecentActivityDTO
    {
        public string Actor { get; set; } = string.Empty;
        public string Action { get; set; } = "added"; // or "updated"
        public string ExpenseName { get; set; } = string.Empty;
        public string GroupName { get; set; } = string.Empty;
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
        /// <summary>Unique among the rows from the activity log; null for expenses and payments, which have their own id.</summary>
        public int? LogId { get; set; }
        /// <summary>Tells apart what <see cref="Action"/> calls the same, e.g. "RemoveMember" and "UndoSettleUp"; null like LogId.</summary>
        public string? LogType { get; set; }
    }
    public class ActivityImpact
    {
        public string Type { get; set; } = "get_back"; // or "owe"
        public decimal Amount { get; set; }
    }
}
