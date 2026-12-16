namespace splitzy_dotnet.Models;

/// <summary>
/// One installation of the Android app that can receive push notifications, and the user signed in on it.
/// An installation and an FCM token each belong to at most one row.
/// </summary>
public partial class PushDevice
{
    public int Id { get; set; }

    /// <summary>Random id the app generates once per installation; it survives token refreshes and account switches.</summary>
    public Guid InstallationId { get; set; }

    public int UserId { get; set; }

    /// <summary>FCM registration token of the installation.</summary>
    public string Token { get; set; } = null!;

    public DateTime CreatedAt { get; set; }

    public DateTime UpdatedAt { get; set; }

    public virtual User User { get; set; } = null!;
}
