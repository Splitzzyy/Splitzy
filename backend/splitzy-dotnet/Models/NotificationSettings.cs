namespace splitzy_dotnet.Models;

/// <summary>
/// Which kinds of push notifications a user wants. A user without a row gets all of them.
/// Muting a single group is <see cref="GroupMember.NotificationsMuted"/>.
/// </summary>
public partial class NotificationSettings
{
    public int UserId { get; set; }

    /// <summary>Expenses added or changed that involve the user.</summary>
    public bool Expenses { get; set; } = true;

    /// <summary>Settle-ups the user is part of.</summary>
    public bool Settlements { get; set; } = true;

    /// <summary>Being added to a group.</summary>
    public bool Groups { get; set; } = true;

    /// <summary>Payment reminders from people the user owes.</summary>
    public bool Reminders { get; set; } = true;

    public DateTime UpdatedAt { get; set; }

    public virtual User User { get; set; } = null!;
}
