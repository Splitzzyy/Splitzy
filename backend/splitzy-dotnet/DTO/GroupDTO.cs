using System.ComponentModel.DataAnnotations;

namespace splitzy_dotnet.DTO
{
    public class GroupDTO
    {
        public class CreateGroupRequest
        {
            public required string GroupName { get; set; }
            // Stops oversized lists (also of duplicates) before any work; the limit of 50 different emails has its own message
            [MaxLength(500)]
            public List<string> UserEmails { get; set; } = new();
            /// <summary>Null: INR.</summary>
            public string? Currency { get; set; }
        }
        public class ChangeCurrencyRequest
        {
            public required string Currency { get; set; }
        }
        public class RenameGroupRequest
        {
            public required string GroupName { get; set; }
        }
        public class GroupSummaryDTO
        {
            public int GroupId { get; set; }
            public string GroupName { get; set; } = string.Empty;
            public string Currency { get; set; } = string.Empty;
            public int TotalMembers { get; set; }
            public List<string> Usernames { get; set; } = new();
            public List<GroupExpenseDTO> Expenses { get; set; } = new();
            public List<GroupSettlementDTO> Settlements { get; set; } = new();
        }
        public class GroupExpenseDTO
        {
            /// <summary>The primary payer; see <see cref="PayerCount"/>.</summary>
            public string PaidBy { get; set; } = string.Empty;
            /// <summary>How many people paid (#187); more than 1 means PaidBy paid only part of Amount.</summary>
            public int PayerCount { get; set; }
            public string Name { get; set; } = string.Empty;
            public decimal Amount { get; set; }
        }
        public class GroupSettlementDTO
        {
            public string PaidBy { get; set; } = string.Empty;
            public string PaidTo { get; set; } = string.Empty;
            public decimal Amount { get; set; }
            public DateTime? CreatedAt { get; set; }
        }
    }
}
