namespace splitzy_dotnet.Models
{
    public class RefreshToken
    {
        public Guid Id { get; set; }
        public int UserId { get; set; }

        public string TokenHash { get; set; } = null!;

        /// <summary>
        /// Active token: when it expires. Rotated token (<see cref="IsRevoked"/>): the moment Refresh rotated it, which
        /// reuse detection measures its grace from (rows revoked by an older release still hold a future expiry).
        /// </summary>
        public DateTime ExpiresAt { get; set; }

        /// <summary>
        /// True only for a token exchanged for a new one, by Refresh or a password change; presenting it again is treated as theft. Every other way a session
        /// ends (logout, password reset, the reuse sweep, any future "log out everywhere") must delete the row instead,
        /// or reuse detection would sweep the user's other devices.
        /// </summary>
        public bool IsRevoked { get; set; }
        public DateTime CreatedAt { get; set; }

        public User User { get; set; } = null!;
    }
}
