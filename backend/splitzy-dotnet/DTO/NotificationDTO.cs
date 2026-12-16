namespace splitzy_dotnet.DTO
{
    public class RegisterPushDeviceRequest
    {
        /// <summary>The FCM registration token of this installation.</summary>
        public string Token { get; set; } = string.Empty;
    }

    public class NotificationSettingsDto
    {
        public bool Expenses { get; set; } = true;
        public bool Settlements { get; set; } = true;
        public bool Groups { get; set; } = true;
        public bool Reminders { get; set; } = true;

        /// <summary>Groups the user muted. Read only: change it with <c>PUT api/Notifications/groups/{groupId}/mute</c>.</summary>
        public List<int> MutedGroupIds { get; set; } = [];
    }

    public class MuteGroupRequest
    {
        public bool Muted { get; set; }
    }
}
