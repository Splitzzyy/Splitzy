namespace splitzy_dotnet.Models;

/// <summary>
/// A link that lets anyone who has it join the group. At most one per group is active (not revoked). The token itself is
/// never stored: only its hash, which finds the link.
/// </summary>
public class GroupInviteLink
{
    /// <summary>128 random bits. With the server's key it gives the token, so members can be shown the link again.</summary>
    public Guid Id { get; set; }

    public int GroupId { get; set; }

    public string TokenHash { get; set; } = null!;

    public int? CreatedByUserId { get; set; }

    public DateTime CreatedAt { get; set; }

    /// <summary>Null: never expires. Nothing sets it yet (#236).</summary>
    public DateTime? ExpiresAt { get; set; }

    /// <summary>Null: no limit. Nothing sets it yet (#236).</summary>
    public int? MaxUses { get; set; }

    public int UseCount { get; set; }

    /// <summary>When the link was reset or disabled; null while it works.</summary>
    public DateTime? RevokedAt { get; set; }

    public virtual Group Group { get; set; } = null!;
}
