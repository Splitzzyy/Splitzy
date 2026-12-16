namespace splitzy_dotnet.Models;

public partial class User
{
    public int UserId { get; set; }

    public string Name { get; set; } = null!;

    public string Email { get; set; } = null!;

    public string? PasswordHash { get; set; }

    public DateTime? CreatedAt { get; set; }

    public bool IsEmailVerified { get; set; }

    // false = placeholder created by a group invite; no password, cannot log in until claimed
    public bool IsRegistered { get; set; } = true;

    /// <summary>
    /// When every session of the user was last ended (password reset, refresh token reuse). Access tokens issued
    /// before it stay valid until they expire, but can no longer register a phone for push notifications.
    /// </summary>
    public DateTime? SessionsRevokedAt { get; set; }

    public virtual ICollection<ActivityLog> ActivityLogs { get; set; } = new List<ActivityLog>();

    public virtual ICollection<ExpenseSplit> ExpenseSplits { get; set; } = new List<ExpenseSplit>();

    public virtual ICollection<ExpensePayer> ExpensePayments { get; set; } = new List<ExpensePayer>();

    public virtual ICollection<Expense> Expenses { get; set; } = new List<Expense>();

    public virtual ICollection<GroupMember> GroupMembers { get; set; } = new List<GroupMember>();

    public virtual ICollection<Settlement> SettlementPaidByNavigations { get; set; } = new List<Settlement>();

    public virtual ICollection<Settlement> SettlementPaidToNavigations { get; set; } = new List<Settlement>();
    public ICollection<RefreshToken> RefreshTokens { get; set; } = new List<RefreshToken>();
}
