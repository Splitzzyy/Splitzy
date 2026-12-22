using Microsoft.AspNetCore.Identity;
using System.Security.Cryptography;
using System.Text;

namespace splitzy_dotnet.Services
{
    /// <summary>
    /// Password hashing with ASP.NET Core's PasswordHasher (salted PBKDF2). Hashes stored before it
    /// (unsalted SHA-256) still verify, and are reported as needing a rehash so login can upgrade them.
    /// </summary>
    public class HashingService
    {
        private static readonly PasswordHasher<object> Hasher = new();
        private static readonly object NoUser = new();

        /// <summary>Hash of a random password, checked when there is no account so that login takes the same time.</summary>
        public static readonly string DummyHash = Hasher.HashPassword(NoUser, Guid.NewGuid().ToString());

        /// <summary>
        /// Stored instead of a hash for an account without a password (made with Google): a random value that is not a hash,
        /// so no password matches it. Accounts made with Google between #188 and the profile page have a hash of a random
        /// secret instead, which looks like any other password.
        /// </summary>
        public static string NewNoPassword() => Guid.NewGuid().ToString();

        /// <summary>Whether the account has a password: hashes are base64, a <see cref="NewNoPassword"/> never is ('-').</summary>
        public static bool IsPasswordHash(string? stored) => !string.IsNullOrEmpty(stored) && Convert.TryFromBase64String(stored, new byte[stored.Length], out _);

        public static string HashPassword(string password) => Hasher.HashPassword(NoUser, password);

        public static bool VerifyPassword(string password, string hashedPassword) =>
            VerifyPassword(password, hashedPassword, out _);

        /// <param name="needsRehash">True when the password matched a legacy or outdated hash: store
        /// <see cref="HashPassword"/> of it to upgrade.</param>
        public static bool VerifyPassword(string password, string hashedPassword, out bool needsRehash)
        {
            needsRehash = false;

            byte[] decoded;
            try
            {
                decoded = Convert.FromBase64String(hashedPassword);
            }
            catch (FormatException)
            {
                return false; // not a hash: see NewNoPassword
            }

            // Legacy unsalted SHA-256: exactly 32 bytes (PasswordHasher output is never that short)
            if (decoded.Length == SHA256.HashSizeInBytes)
            {
                var matches = CryptographicOperations.FixedTimeEquals(
                    SHA256.HashData(Encoding.UTF8.GetBytes(password)), decoded);
                needsRehash = matches;
                return matches;
            }

            var result = Hasher.VerifyHashedPassword(NoUser, hashedPassword, password);
            needsRehash = result == PasswordVerificationResult.SuccessRehashNeeded;
            return result != PasswordVerificationResult.Failed;
        }
    }
}
