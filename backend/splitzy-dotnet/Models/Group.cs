namespace splitzy_dotnet.Models;

public partial class Group
{
    public int GroupId { get; set; }

    public string Name { get; set; } = null!;

    public DateTime? CreatedAt { get; set; }

    /// <summary>
    /// The only one who may delete the group. A creator who deletes their account passes it to the longest-standing
    /// registered member. Null for groups older than this column, and when there was no such member: then any member may,
    /// so a group can't become undeletable.
    /// </summary>
    public int? CreatedByUserId { get; set; }

    public bool CanBeDeletedBy(int userId) => CreatedByUserId is null || CreatedByUserId == userId;

    /// <summary>Resetting and disabling the invite link: the same people as deleting.</summary>
    public bool InviteLinkCanBeManagedBy(int userId) => CanBeDeletedBy(userId);

    /// <summary>Only the creator, so nobody can in a group without a recorded one (its members can still leave).</summary>
    public bool MembersCanBeRemovedBy(int userId) => CreatedByUserId == userId;

    public const int MaxMembers = 100;

    public virtual ICollection<ActivityLog> ActivityLogs { get; set; } = new List<ActivityLog>();

    public virtual ICollection<Expense> Expenses { get; set; } = new List<Expense>();

    public virtual ICollection<GroupMember> GroupMembers { get; set; } = new List<GroupMember>();

    public virtual ICollection<Settlement> Settlements { get; set; } = new List<Settlement>();
    public virtual ICollection<GroupInvite> GroupInvites { get; set; } = new List<GroupInvite>();
}
