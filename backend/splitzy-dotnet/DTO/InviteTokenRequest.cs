using System.ComponentModel.DataAnnotations;

namespace splitzy_dotnet.DTO
{
    /// <summary>The token of a group invite link. In the body, so it stays out of request logs.</summary>
    public class InviteTokenRequest
    {
        [Required, StringLength(64)]
        public string Token { get; set; } = null!;
    }
}
