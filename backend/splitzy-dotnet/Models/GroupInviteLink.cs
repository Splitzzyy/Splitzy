namespace splitzy_dotnet.Models;

/// <summary>
/// The group's invite link: anyone who has it can join. One row per group; a reset overwrites it, so old tokens match
/// nothing. The token itself is never stored: only its hash, which finds the link.
/// </summary>
public class GroupInviteLink
{
    public int GroupId { get; set; }

    /// <summary>128 random bits. With the server's key it gives the token, so members can be shown the link again.</summary>
    public Guid LinkId { get; set; }

    public string TokenHash { get; set; } = null!;

    public int? CreatedByUserId { get; set; }

    public DateTime CreatedAt { get; set; }

    /// <summary>Null: never expires. Nothing sets it yet (#236).</summary>
    public DateTime? ExpiresAt { get; set; }

    /// <summary>Null: no limit. Nothing sets it yet (#236).</summary>
    public int? MaxUses { get; set; }

    public int UseCount { get; set; }

    /// <summary>Set while the link is turned off; a reset clears it.</summary>
    public DateTime? DisabledAt { get; set; }

    public virtual Group Group { get; set; } = null!;
}
