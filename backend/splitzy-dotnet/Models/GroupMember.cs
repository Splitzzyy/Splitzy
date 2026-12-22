namespace splitzy_dotnet.Models;

public partial class GroupMember
{
    public int Id { get; set; }

    public int GroupId { get; set; }

    public int UserId { get; set; }

    public DateTime? JoinedAt { get; set; }

    /// <summary>The member gets no push notifications about this group.</summary>
    public bool NotificationsMuted { get; set; }

    public virtual Group Group { get; set; } = null!;

    public virtual User User { get; set; } = null!;
}
