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
    /// When every session of the user was last ended (password change or reset, refresh token reuse, account deletion).
    /// Access tokens issued before it are refused, within a minute on every replica: see SessionRevocation.
    /// </summary>
    public DateTime? SessionsRevokedAt { get; set; }

    // A deleted account keeps its row, for the expenses and settlements it is part of, but nothing personal: no password,
    // not registered, and this name and email.
    public const string DeletedName = "Deleted user";
    private const string DeletedEmailDomain = "@deleted.invalid";

    public static string DeletedEmail(int userId) => $"deleted-{userId}{DeletedEmailDomain}";

    /// <summary>Such an email must not be signed up with or invited: that would claim a deleted account's row.</summary>
    public static bool IsDeletedEmail(string email) => email.EndsWith(DeletedEmailDomain, StringComparison.OrdinalIgnoreCase);

    public virtual ICollection<ActivityLog> ActivityLogs { get; set; } = new List<ActivityLog>();

    public virtual ICollection<ExpenseSplit> ExpenseSplits { get; set; } = new List<ExpenseSplit>();

    public virtual ICollection<ExpensePayer> ExpensePayments { get; set; } = new List<ExpensePayer>();

    public virtual ICollection<Expense> Expenses { get; set; } = new List<Expense>();

    public virtual ICollection<GroupMember> GroupMembers { get; set; } = new List<GroupMember>();

    public virtual ICollection<Settlement> SettlementPaidByNavigations { get; set; } = new List<Settlement>();

    public virtual ICollection<Settlement> SettlementPaidToNavigations { get; set; } = new List<Settlement>();
    public ICollection<RefreshToken> RefreshTokens { get; set; } = new List<RefreshToken>();
}
