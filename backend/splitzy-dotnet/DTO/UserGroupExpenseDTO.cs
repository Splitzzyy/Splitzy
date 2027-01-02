namespace splitzy_dotnet.DTO
{
    public class UserGroupExpenseDTO
    {
        public int UserId { get; set; }
        public string UserName { get; set; } = string.Empty;
        public List<UserGroupInfo> Groups { get; set; } = new();
        /// <summary>In INR groups only; <see cref="TotalsPaid"/> has every currency.</summary>
        public decimal TotalPaid { get; set; }
        public List<CurrencyAmount> TotalsPaid { get; set; } = new();
    }
    public class CurrencyAmount
    {
        public string Currency { get; set; } = string.Empty;
        public decimal Amount { get; set; }
    }
    public class UserGroupInfo
    {
        public int GroupId { get; set; }
        public string GroupName { get; set; } = string.Empty;
        public string Currency { get; set; } = string.Empty;
        public DateTime? JoinedAt { get; set; }
    }
}
