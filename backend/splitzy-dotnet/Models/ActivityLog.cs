using System.Globalization;

namespace splitzy_dotnet.Models;

public partial class ActivityLog
{
    public int Id { get; set; }

    public int GroupId { get; set; }

    public int UserId { get; set; }

    public int? ExpenseId { get; set; }

    /// <summary>
    /// The expense of the log for good, also once it is deleted and <see cref="ExpenseId"/> is null (#281). Null for other
    /// logs, and for those that an API without this column wrote: until the expense is deleted they have its ExpenseId.
    /// </summary>
    public int? ExpenseRef { get; set; }

    /// <summary>JSON of an <see cref="ExpenseSnapshot"/>, null for other and older logs.</summary>
    public string? Details { get; set; }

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
