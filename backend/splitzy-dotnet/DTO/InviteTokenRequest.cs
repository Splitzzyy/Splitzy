using System.ComponentModel.DataAnnotations;

namespace splitzy_dotnet.DTO
{
    /// <summary>The token of a group invite link. In the body, so it stays out of request logs.</summary>
    public class InviteTokenRequest
    {
        /// <summary>Always 128 bits in base64url, so anything else is refused before it reaches the database.</summary>
        [Required, RegularExpression("[A-Za-z0-9_-]{22}", ErrorMessage = "This invite link is not complete.")]
        public string Token { get; set; } = null!;
    }
}
