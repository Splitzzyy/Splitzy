using System.Globalization;

namespace splitzy_dotnet.Models;

public partial class ActivityLog
{
    public int Id { get; set; }

    public int GroupId { get; set; }

    public int UserId { get; set; }

    public int? ExpenseId { get; set; }

    public string ActionType { get; set; } = null!;

    public string? Description { get; set; }

    /// <summary>
    /// Description of a RemoveMember row: who was removed, by id, so the feed shows their current name and none stays here
    /// when they delete their account. Rows written before the profile page hold the name.
    /// </summary>
    public static string RemovedUser(int userId) => $"{RemovedUserPrefix}{userId}";

    public static int? RemovedUserId(string? description) =>
        description?.StartsWith(RemovedUserPrefix) == true && int.TryParse(description[RemovedUserPrefix.Length..], NumberStyles.None, CultureInfo.InvariantCulture, out var id)
            && id > 0 ? id : null;

    private const string RemovedUserPrefix = "user:";

    public DateTime? CreatedAt { get; set; }

    public decimal? Amount { get; set; }

    public virtual Expense? Expense { get; set; }

    public virtual Group Group { get; set; } = null!;

    public virtual User User { get; set; } = null!;
}
