using splitzy_dotnet.Extensions;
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
        /// <summary>
        /// The balances in every currency the caller has a group in, INR first. The fields above count INR groups only, for
        /// clients that know no other currency; GroupWiseSummary has all groups.
        /// </summary>
        public List<CurrencyBalances> Currencies { get; set; } = new();
        /// <summary>What a new group can have. Nothing to choose with only one.</summary>
        public List<string> NewGroupCurrencies { get; set; } = new();
        /// <summary>The one to start with: that of the group the caller joined or created last.</summary>
        public string NewGroupCurrency { get; set; } = Currency.Default;
    }

    public class CurrencyBalances
    {
        public string Currency { get; set; } = string.Empty;
        public decimal TotalBalance { get; set; }
        public decimal YouOwe { get; set; }
        public decimal YouAreOwed { get; set; }
        public List<PersonAmount> OweTo { get; set; } = new();
        public List<PersonAmount> OwedFrom { get; set; } = new();
    }

    public class PersonAmount
    {
        public int Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public decimal Amount { get; set; }
        /// <summary>Where the net amount comes from. Positive: this person owes the caller; negative: the caller owes them.</summary>
        public List<GroupAmount> Groups { get; set; } = new();
    }

    public class GroupAmount
    {
        public int GroupId { get; set; }
        public string GroupName { get; set; } = string.Empty;
        public decimal Amount { get; set; }
    }

    public class GroupSummary
    {
        public int GroupId { get; set; }
        public string GroupName { get; set; } = string.Empty;
        public string Currency { get; set; } = string.Empty;
        public decimal NetBalance { get; set; }
        /// <summary>Everyone in the group, including invited people who haven't signed up.</summary>
        public int MembersCount { get; set; }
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

    public class ProfileDTO
    {
        public int UserId { get; set; }
        public string Name { get; set; } = null!;
        public string Email { get; set; } = null!;
        public DateTime? CreatedAt { get; set; }
        /// <summary>False for accounts made with Google that never set a password.</summary>
        public bool HasPassword { get; set; }
    }
    public class UpdateProfileRequest
    {
        [Required(ErrorMessage = "Name is required."), MaxLength(100, ErrorMessage = "Name can have at most 100 characters.")]
        public string Name { get; set; } = null!;
    }
    public class ChangePasswordRequest
    {
        // Not required: accounts without a password get their own message
        [MaxLength(1024, ErrorMessage = "Current password is too long.")]
        public string? CurrentPassword { get; set; }
        [Required(ErrorMessage = "New password is required.")]
        [MinLength(8, ErrorMessage = "New password must have at least 8 characters.")]
        [MaxLength(128, ErrorMessage = "New password can have at most 128 characters.")]
        public string NewPassword { get; set; } = null!;
    }
    public class DeleteAccountRequest
    {
        /// <summary>Needed when the account has a password.</summary>
        [MaxLength(1024, ErrorMessage = "Password is too long.")]
        public string? Password { get; set; }
        /// <summary>The account's email; needed when it has no password.</summary>
        [MaxLength(150, ErrorMessage = "Email is too long.")]
        public string? ConfirmEmail { get; set; }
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
        /// <summary>Only the debt in this currency. Null: INR.</summary>
        public string? Currency { get; set; }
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
