using Microsoft.IdentityModel.Tokens;
using splitzy_dotnet.Extensions;
using splitzy_dotnet.Services.Interfaces;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;

namespace splitzy_dotnet.Services
{
    public class JWTService : IJWTService
    {
        private readonly ILogger<JWTService> _logger;
        private readonly ISplitzyConfig _config;

        public JWTService(ILogger<JWTService> logger, ISplitzyConfig splitzyConfig)
        {
            _logger = logger;
            _config = splitzyConfig;
        }

        public string GenerateAccessToken(int userId)
        {
            var claims = new[]
            {
                new Claim(ClaimTypes.NameIdentifier, userId.ToString()),
                new Claim(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString()),
                // When it was issued: requests that must not outlive a revocation (User.SessionsRevokedAt) compare it
                new Claim(JwtRegisteredClaimNames.Iat, DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(), ClaimValueTypes.Integer64)
            };

            var key = new SymmetricSecurityKey(
                Encoding.UTF8.GetBytes(_config.Jwt.Key)
            );

            var creds = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);

            var token = new JwtSecurityToken(
                issuer: _config.Jwt.Issuer,
                audience: _config.Jwt.Audience,
                claims: claims,
                expires: DateTime.UtcNow.AddMinutes(_config.Jwt.ExpiryMinutes),
                signingCredentials: creds
            );

            return new JwtSecurityTokenHandler().WriteToken(token);
        }

        public bool ValidateToken(string token)
        {
            var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(_config.Jwt.Key));
            var createToken = new TokenValidationParameters
            {
                ValidateIssuer = true,
                ValidateAudience = true,
                ValidateLifetime = true,
                ValidateIssuerSigningKey = true,
                ValidIssuer = _config.Jwt.Issuer,
                ValidAudience = _config.Jwt.Audience,
                IssuerSigningKey = key
            };

            var output = new JwtSecurityTokenHandler().ValidateToken(token, createToken, out var validatedToken);

            if (output.Identity?.IsAuthenticated == true)
            {
                return true;
            }

            return false;
        }
        public string GetUserIdFromToken(string token)
        {
            var tokenHandler = new JwtSecurityTokenHandler();
            var securityToken = tokenHandler.ReadJwtToken(token);
            var userId = securityToken.Claims.First(claim => claim.Type == "id").Value;
            return userId;
        }

        public string GeneratePasswordResetToken(int userId, string? currentPasswordHash)
        {
            var claims = new[]
            {
                new Claim(JwtRegisteredClaimNames.Sub, userId.ToString()),
                new Claim("typ", "password_reset"),
                new Claim(ResetStampClaim, PasswordStamp(currentPasswordHash))
            };

            var key = new SymmetricSecurityKey(
                Encoding.UTF8.GetBytes(_config.OtpJwt.Key)
            );

            var creds = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);

            var token = new JwtSecurityToken(
                issuer: _config.Jwt.Issuer,
                audience: _config.Jwt.Audience,
                claims: claims,
                expires: DateTime.UtcNow.AddMinutes(_config.OtpJwt.ExpiryMinutes),
                signingCredentials: creds
            );

            return new JwtSecurityTokenHandler().WriteToken(token);
        }

        public PasswordResetClaims ValidatePasswordResetToken(string token)
        {
            var tokenHandler = new JwtSecurityTokenHandler();

            var parameters = new TokenValidationParameters
            {
                ValidateIssuer = true,
                ValidateAudience = true,
                ValidateLifetime = true,
                ValidateIssuerSigningKey = true,

                ValidIssuer = _config.Jwt.Issuer,
                ValidAudience = _config.Jwt.Audience,

                IssuerSigningKey = new SymmetricSecurityKey(
                    Encoding.UTF8.GetBytes(_config.OtpJwt.Key)
                ),

                ClockSkew = TimeSpan.Zero
            };

            var principal = tokenHandler.ValidateToken(token, parameters, out _);

            // 1️⃣ Validate token purpose
            var typeClaim = principal.FindFirst("typ");
            if (typeClaim == null || typeClaim.Value != "password_reset")
                throw new SecurityTokenException("Invalid token type");

            // 2️⃣ Extract userId correctly
            var userIdClaim = principal.FindFirst(ClaimTypes.NameIdentifier);
            if (userIdClaim == null)
                throw new SecurityTokenException("UserId missing");

            return new PasswordResetClaims(
                int.Parse(userIdClaim.Value),
                principal.FindFirst(ResetStampClaim)?.Value);
        }

        // ponytail: links emailed before the stamp existed carry no stamp; they keep working (as before) until
        // they expire after OtpJwt:ExpiryMinutes, so a deploy breaks no link. Only this server can sign tokens.
        public bool IsPasswordStampCurrent(PasswordResetClaims claims, string? currentPasswordHash) =>
            claims.PasswordStamp == null ||
            CryptographicOperations.FixedTimeEquals(
                Encoding.UTF8.GetBytes(claims.PasswordStamp),
                Encoding.UTF8.GetBytes(PasswordStamp(currentPasswordHash)));

        private const string ResetStampClaim = "reset_stamp";

        /// <summary>
        /// Keyed digest of the stored password hash: changes whenever the password changes, which makes
        /// a reset token single-use. Keyed so the (readable) token reveals nothing about the hash.
        /// </summary>
        private string PasswordStamp(string? passwordHash)
        {
            var digest = HMACSHA256.HashData(
                Encoding.UTF8.GetBytes(_config.OtpJwt.Key),
                Encoding.UTF8.GetBytes(passwordHash ?? string.Empty));
            return Convert.ToBase64String(digest, 0, 16);
        }

        public string GenerateRefreshToken()
        {
            var bytes = new byte[64];
            using var rng = RandomNumberGenerator.Create();
            rng.GetBytes(bytes);
            return Convert.ToBase64String(bytes);
        }

        public static string HashToken(string token)
        {
            var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(token));
            return Convert.ToBase64String(bytes);
        }
    }
}
