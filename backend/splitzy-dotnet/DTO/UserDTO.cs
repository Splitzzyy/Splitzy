using System.ComponentModel.DataAnnotations;

namespace splitzy_dotnet.DTO
{
    public class UserDTO
    {
        public int UserId { get; set; }
        public string UserName { get; set; } = string.Empty;
        public decimal TotalBalance { get; set; }
        public decimal YouOwe { get; set; }
        public decimal YouAreOwed { get; set; }
        public List<PersonAmount> OweTo { get; set; } = new();
        public List<PersonAmount> OwedFrom { get; set; } = new();
        public List<GroupSummary> GroupWiseSummary { get; set; } = new();
    }
    public class PersonAmount
    {
        public int Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public decimal Amount { get; set; }
    }

    public class GroupSummary
    {
        public int GroupId { get; set; }
        public string GroupName { get; set; } = string.Empty;
        public decimal NetBalance { get; set; }
    }
    public class LoginUserDTO
    {
        public string Name { get; set; } = null!;
        public string Email { get; set; } = null!;
        public DateTime? CreatedAt { get; set; }
    }
    public class LoginRequestDTO
    {
        [Required, EmailAddress, MaxLength(150)]
        public string Email { get; set; } = null!;
        // Looser than for new passwords: existing ones, set under older rules, must keep working
        [Required, MaxLength(1024)]
        public string Password { get; set; } = null!;
    }
    public class SignupRequestDTO
    {
        [Required, MaxLength(100)]
        public required string Name { get; set; }
        [Required, EmailAddress, MaxLength(150)]
        public required string Email { get; set; }
        [Required, MinLength(8), MaxLength(128)]
        public required string Password { get; set; }
    }
    public class GoogleLoginRequestDTO
    {
        public string IdToken { get; set; }
    }
    public class ForgetPasswordRequestUser
    {
        [MaxLength(150)]
        public string Email { get; set; } = null!;
    }
    public class VerifyEmailRequest
    {
        [Required, MaxLength(200)]
        public string Token { get; set; } = null!;
    }
    public class ResendVerificationRequest
    {
        // Not required: older apps send it in the query string, whatever the body holds
        [MaxLength(150)]
        public string? Email { get; set; }
    }
    public class ResetPasswordRequest
    {
        [Required]
        public string Token { get; set; } = null!;
        [Required, MinLength(8), MaxLength(128)]
        public string NewPassword { get; set; } = null!;
    }

    public class ReminderRequestForPayment
    {
        /// <summary>
        /// Must be positive, otherwise ignored: the reminder states the debt the server computes. Kept because
        /// clients still send it.
        /// </summary>
        public decimal Amount { get; set; }
        public int OwedUserId { get; set; }   // who owes money
        public int OwedToUserId { get; set; } // who will receive
    }

    public class AddUsersToGroupRequest
    {
        // Stops oversized lists (also of duplicates) before any work; the limit of 50 different emails has its own message
        [MaxLength(500)]
        public List<string> UserEmails { get; set; } = new();
    }

    public class MobileRefreshRequest
    {
        public string? RefreshToken { get; set; }
    }

}
