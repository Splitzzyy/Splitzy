namespace splitzy_dotnet.Models;

public partial class Group
{
    public int GroupId { get; set; }

    public string Name { get; set; } = null!;

    /// <summary>Of every amount in the group; one of <see cref="Extensions.Currency.All"/>.</summary>
    public string Currency { get; set; } = Extensions.Currency.Default;

    public DateTime? CreatedAt { get; set; }

    /// <summary>
    /// The only one who may delete the group. A creator who deletes their account passes it to the longest-standing
    /// registered member. Null for groups older than this column, and when there was no such member: then any member may,
    /// so a group can't become undeletable.
    /// </summary>
    public int? CreatedByUserId { get; set; }

    /// <summary>
    /// When it was deleted, null for a group that is there. Until <see cref="DeletedRetention"/> is over it can be restored;
    /// then the cleanup erases it. The context leaves such groups, their memberships and their invite links out of every
    /// query, so to everything else they don't exist.
    /// </summary>
    public DateTime? DeletedAt { get; set; }

    public static readonly TimeSpan DeletedRetention = TimeSpan.FromDays(30);

    /// <summary>Groups deleted before this are gone for good.</summary>
    public static DateTime RestorableSince() => DateTime.SpecifyKind(DateTime.UtcNow - DeletedRetention, DateTimeKind.Unspecified);

    /// <summary>And restored, while it is deleted.</summary>
    public bool CanBeDeletedBy(int userId) => CanBeDeletedBy(CreatedByUserId, userId);

    public static bool CanBeDeletedBy(int? createdByUserId, int userId) => createdByUserId is null || createdByUserId == userId;

    /// <summary>Resetting and disabling the invite link: the same people as deleting.</summary>
    public bool InviteLinkCanBeManagedBy(int userId) => CanBeDeletedBy(userId);

    /// <summary>The same people as deleting.</summary>
    public bool CanBeRenamedBy(int userId) => CanBeDeletedBy(userId);

    /// <summary>Only the creator, so nobody can in a group without a recorded one (its members can still leave).</summary>
    public bool MembersCanBeRemovedBy(int userId) => CreatedByUserId == userId;

    public const int MaxMembers = 100;

    /// <summary>What is wrong with a name for a group, or null.</summary>
    public static string? WhyNotNamed(string name) =>
        string.IsNullOrWhiteSpace(name) ? "Group name is required"
        : name.Length > 100 ? "Group name cannot be longer than 100 characters"
        : null;

    public virtual ICollection<ActivityLog> ActivityLogs { get; set; } = new List<ActivityLog>();

    public virtual ICollection<Expense> Expenses { get; set; } = new List<Expense>();

    public virtual ICollection<GroupMember> GroupMembers { get; set; } = new List<GroupMember>();

    public virtual ICollection<Settlement> Settlements { get; set; } = new List<Settlement>();
    public virtual ICollection<GroupInvite> GroupInvites { get; set; } = new List<GroupInvite>();
}
