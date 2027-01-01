using System.ComponentModel.DataAnnotations;

namespace splitzy_dotnet.DTO
{
    public class SettleUpDTO
    {
        public int GroupId { get; set; }
        public int PaidByUserId { get; set; }   // who pays
        public int PaidToUserId { get; set; }   // who receives
        public decimal Amount { get; set; }
    }

    /// <summary>Everything between two people, in all groups they share.</summary>
    public class SettlePersonDTO
    {
        public int PaidByUserId { get; set; }
        public int PaidToUserId { get; set; }
        /// <summary>The net that the dashboard shows for this person, in the currency.</summary>
        public decimal Amount { get; set; }
        /// <summary>Only groups in this currency are settled. Null: INR.</summary>
        public string? Currency { get; set; }
    }

    public class UndoSettlePersonDTO
    {
        [Required, MinLength(1), MaxLength(500)]
        public List<int> SettlementIds { get; set; } = [];
    }
}
