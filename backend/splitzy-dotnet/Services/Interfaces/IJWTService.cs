namespace splitzy_dotnet.Services.Interfaces
{
    public interface IJWTService
    {
        string GenerateAccessToken(int id);
        bool ValidateToken(string token);
        string GetUserIdFromToken(string token);
        /// <summary>Reset token bound to the user's current password hash, so it stops working once the password changes.</summary>
        string GeneratePasswordResetToken(int userId, string? currentPasswordHash);
        /// <summary>Validates signature, lifetime and purpose; throws SecurityTokenException when invalid.</summary>
        PasswordResetClaims ValidatePasswordResetToken(string token);
        /// <summary>True when the token's stamp matches the user's current password hash (token not used yet).</summary>
        bool IsPasswordStampCurrent(PasswordResetClaims claims, string? currentPasswordHash);
        string GenerateRefreshToken();
    }

    public record PasswordResetClaims(int UserId, string? PasswordStamp);
}
