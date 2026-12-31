namespace splitzy_dotnet.Models;

public partial class Settlement
{
    public int Id { get; set; }

    public int GroupId { get; set; }

    public int PaidBy { get; set; }

    public int PaidTo { get; set; }

    public decimal Amount { get; set; }

    public DateTime? CreatedAt { get; set; }

    /// <summary>Who entered it: any member can, also for two others. Null for payments from before this was stored.</summary>
    public int? RecordedBy { get; set; }

    public virtual Group Group { get; set; } = null!;

    public virtual User PaidByNavigation { get; set; } = null!;

    public virtual User PaidToNavigation { get; set; } = null!;

    public virtual User? RecordedByNavigation { get; set; }
}
