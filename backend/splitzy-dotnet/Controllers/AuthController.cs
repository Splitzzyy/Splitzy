using System.ComponentModel.DataAnnotations;
using System.Security.Cryptography;
using Google.Apis.Auth;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.IdentityModel.Tokens;
using splitzy_dotnet.DTO;
using splitzy_dotnet.Extensions;
using splitzy_dotnet.Models;
using splitzy_dotnet.Services;
using splitzy_dotnet.Services.Interfaces;

namespace splitzy_dotnet.Controllers
{
    [Authorize]
    [EnableRateLimiting("global")]
    [ApiController]
    [Route("api/[controller]")]
    [Produces("application/json")]
    public class AuthController : ControllerBase
    {
        private readonly SplitzyContext _context;
        private readonly IJWTService _jWTService;
        private readonly ILogger<AuthController> _logger;
        private readonly IMessageProducer _messageProducer;
        private readonly ISplitzyConfig _config;
        private readonly IMemoryCache _cache;

        public AuthController(
            SplitzyContext context,
            IJWTService jWTService,
            ILogger<AuthController> logger,
            IMessageProducer messageProducer,
            ISplitzyConfig config,
            IMemoryCache cache)
        {
            _context = context;
            _jWTService = jWTService;
            _logger = logger;
            _messageProducer = messageProducer;
            _config = config;
            _cache = cache;
        }

        /// <summary>One password-reset or verification email per account in this time, whatever IP asks for it.</summary>
        // ponytail: in memory, so each replica allows one; store it in the database if that ever matters
        private static readonly TimeSpan EmailCooldown = TimeSpan.FromMinutes(2);

        private static readonly object CooldownLock = new();

        /// <summary>False while the account's last email of this kind is within the cooldown; otherwise starts a new one.</summary>
        private bool TryStartEmailCooldown((string Kind, int UserId) key)
        {
            // One step, so of several requests at once only one starts the cooldown
            lock (CooldownLock)
            {
                if (_cache.TryGetValue(key, out _))
                    return false;
                _cache.Set(key, true, EmailCooldown);
                return true;
            }
        }

        /// <summary>
        /// Queues the email. A broker failure is logged, not returned (a 500 would tell that the account exists), and
        /// ends the cooldown so the user can try again.
        /// </summary>
        private async Task TrySendAsync(EmailMessage message, (string Kind, int UserId) key)
        {
            try
            {
                await _messageProducer.SendMessageAsync(message);
            }
            catch (Exception ex)
            {
                _cache.Remove(key);
                _logger.LogError(ex, "Failed to queue {Kind} email. UserId={UserId}", key.Kind, key.UserId);
            }
        }

        private static string NewVerificationToken() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));

        /// <summary>
        /// Health check endpoint for Auth API.
        /// </summary>
        [HttpGet("index")]
        [ProducesResponseType(typeof(string), StatusCodes.Status200OK)]
        public IActionResult Index()
        {
            _logger.LogInformation("Auth health check endpoint hit");
            return Ok("Welcome to Splitzy Auth API!");
        }

        /// <summary>
        /// Authenticates a user using email and password.
        /// </summary>
        /// <remarks>
        /// Validates credentials and returns a JWT token if authentication succeeds.
        /// </remarks>
        [AllowAnonymous]
        [EnableRateLimiting("login")]
        [HttpPost("login")]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status200OK)]
        [ProducesResponseType(typeof(ApiResponse<string>), StatusCodes.Status400BadRequest)]
        [ProducesResponseType(typeof(ApiResponse<string>), StatusCodes.Status401Unauthorized)]
        public async Task<IActionResult> Login([FromBody] LoginRequestDTO user)
        {
            if (!ModelState.IsValid)
            {
                _logger.LogError("Invalid login request payload");
                return BadRequest(new ApiResponse<string>
                {
                    Success = false,
                    Message = "Invalid request"
                });
            }

            user.Email = Helper.NormalizeEmail(user.Email);
            var loginUser = await _context.Users.FirstOrDefaultAsync(u => u.Email == user.Email);
            // Always checks a password, so the response time does not tell whether the account exists
            var passwordMatches = HashingService.VerifyPassword(
                user.Password, loginUser?.PasswordHash ?? HashingService.DummyHash, out var needsRehash);

            // Placeholders (invited, never signed up) have no password: same response as unknown email
            if (loginUser == null || loginUser.PasswordHash == null)
            {
                _logger.LogWarning("Login failed: no account with a password for this email");
                return Unauthorized(new ApiResponse<string>
                {
                    Success = false,
                    Message = "Invalid credentials"
                });
            }

            if (!passwordMatches)
            {
                _logger.LogWarning("Login failed: Incorrect password. UserId={UserId}", loginUser.UserId);

                return Unauthorized(new ApiResponse<string>
                {
                    Success = false,
                    Message = "Invalid credentials"
                });
            }

            // Only after the password check: anyone else must not learn that the account exists
            if (!loginUser.IsEmailVerified)
            {
                return Unauthorized(new ApiResponse<string>
                {
                    Success = false,
                    Message = "Please verify your email before logging in"
                });
            }

            // Upgrade legacy (unsalted SHA-256) hashes now that the plain password is known
            if (needsRehash)
            {
                loginUser.PasswordHash = HashingService.HashPassword(user.Password);
                try
                {
                    await _context.SaveChangesAsync();
                }
                catch (DbUpdateConcurrencyException)
                {
                    // The password changed after it was checked (e.g. a reset committed meanwhile): the password
                    // just verified is stale, so the login is refused and the rehash never overwrites the new hash.
                    _logger.LogWarning("Login aborted: password changed during login. UserId={UserId}", loginUser.UserId);
                    return Unauthorized(new ApiResponse<string>
                    {
                        Success = false,
                        Message = "Invalid credentials"
                    });
                }
            }

            var accessToken = _jWTService.GenerateAccessToken(loginUser.UserId);
            var refreshToken = _jWTService.GenerateRefreshToken();

            _context.RefreshTokens.Add(new RefreshToken
            {
                Id = Guid.NewGuid(),
                UserId = loginUser.UserId,
                TokenHash = JWTService.HashToken(refreshToken),
                ExpiresAt = DateTime.UtcNow.AddDays(30),
                CreatedAt = DateTime.UtcNow
            });

            await _context.SaveChangesAsync();

            Response.Cookies.Append("refresh_token", refreshToken,
            new CookieOptions
            {
                HttpOnly = true,
                Secure = true,
                SameSite = SameSiteMode.None,
                Expires = DateTime.UtcNow.AddDays(30)
            });

            _logger.LogInformation(
                "Login successful. UserId={UserId}",
                loginUser.UserId);

            var isMobile = Request.Headers["X-Platform"].ToString() == "mobile";
            return Ok(new ApiResponse<object>
            {
                Success = true,
                Message = "Login successful",
                Data = isMobile
                    ? new { Id = loginUser.UserId, Token = accessToken, RefreshToken = refreshToken }
                    : new { Id = loginUser.UserId, Token = accessToken, RefreshToken = (string?)null }
            });
        }

        /// <summary>
        /// Registers a new user using email and password.
        /// </summary>
        /// <remarks>
        /// Creates a new user account and returns the created user ID.
        /// </remarks>
        [AllowAnonymous]
        [EnableRateLimiting("login")]
        [HttpPost("signup")]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status201Created)]
        [ProducesResponseType(typeof(ApiResponse<string>), StatusCodes.Status400BadRequest)]
        public async Task<IActionResult> Signup([FromBody] SignupRequestDTO request)
        {
            if (!ModelState.IsValid)
            {
                _logger.LogWarning("Invalid signup request payload");
                return BadRequest(new ApiResponse<string>
                {
                    Success = false,
                    Message = "Invalid input"
                });
            }

            request.Email = Helper.NormalizeEmail(request.Email);

            var existing = await _context.Users.FirstOrDefaultAsync(u => u.Email == request.Email);

            if (existing is { IsRegistered: true })
            {
                _logger.LogWarning("Signup failed: Email already exists. UserId={UserId}", existing.UserId);
                return BadRequest(new ApiResponse<string>
                {
                    Success = false,
                    Message = "Email already exists"
                });
            }

            var hashedPassword = HashingService.HashPassword(request.Password);

            await using var transaction = await _context.Database.BeginTransactionAsync();

            try
            {
                if (existing != null)
                {
                    // Serialize concurrent claims of the same placeholder and re-check under the lock
                    await _context.LockUserAsync(existing.UserId);
                    await _context.Entry(existing).ReloadAsync();

                    if (existing.IsRegistered)
                    {
                        await transaction.RollbackAsync();
                        return BadRequest(new ApiResponse<string>
                        {
                            Success = false,
                            Message = "Email already exists"
                        });
                    }
                }

                // An invited placeholder is claimed in place so its expenses and balances carry over.
                // It stays unregistered until the email is verified.
                var user = existing ?? new User
                {
                    Email = request.Email,
                    CreatedAt = DateTime.SpecifyKind(DateTime.UtcNow, DateTimeKind.Unspecified)
                };

                user.Name = request.Name;
                user.PasswordHash = hashedPassword;
                user.IsEmailVerified = false;

                if (existing == null)
                {
                    _context.Users.Add(user);
                }
                else
                {
                    // Only the latest claimant's verification link may complete the claim
                    _context.EmailVerifications.RemoveRange(await _context.EmailVerifications
                        .Where(v => v.UserId == user.UserId && !v.IsUsed)
                        .ToListAsync());
                }

                await _context.SaveChangesAsync();

                var verification = new EmailVerification
                {
                    UserId = user.UserId,
                    Token = NewVerificationToken(),
                    ExpiresAt = DateTime.UtcNow.AddHours(24),
                    IsUsed = false,
                    CreatedAt = DateTime.UtcNow
                };

                _context.EmailVerifications.Add(verification);

                await _context.SaveChangesAsync();

                await transaction.CommitAsync();

                _logger.LogInformation(
                   "Signup successful. UserId={UserId}",
                   user.UserId);

                var emailEvent = new EmailMessage
                {
                    ToEmail = user.Email,
                    TemplateType = "Welcome",
                    Payload = new
                    {
                        UserName = user.Name,
                        VerificationLink =
                            _config.App.FrontendUrl($"verify-email?token={verification.Token}")
                    }
                };

                // Account is committed: a broker failure must not report "Signup failed" (a retry would
                // then hit "Email already exists"). The user can use resend-verification instead.
                try
                {
                    await _messageProducer.SendMessageAsync(emailEvent);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Failed to queue verification email. UserId={UserId}", user.UserId);
                }

                return CreatedAtAction(nameof(Signup), new ApiResponse<object>
                {
                    Success = true,
                    Message = "Signup successful",
                    Data = new { Id = user.UserId }
                });
            }
            catch (Exception ex)
            {
                await transaction.RollbackAsync();

                _logger.LogError(ex, "Signup failed");

                return StatusCode(
                    StatusCodes.Status500InternalServerError,
                    new ApiResponse<string> { Success = false, Message = "Signup failed. Please try again." });
            }
        }

        /// <summary>
        /// Logs out the current user.
        /// </summary>
        /// <remarks>
        /// Deletes the session's refresh token (from the cookie, or from the body with <c>X-Platform: mobile</c>) and
        /// clears the cookie. The access token is not revoked: the client drops it, and it expires on its own.
        /// </remarks>
        [HttpPost("logout")]
        [ProducesResponseType(typeof(ApiResponse<string>), StatusCodes.Status200OK)]
        public async Task<IActionResult> Logout([FromBody] MobileRefreshRequest? request = null)
        {
            var isMobile = Request.Headers["X-Platform"].ToString() == "mobile";
            var refreshToken = isMobile && request != null
                ? request.RefreshToken
                : Request.Cookies["refresh_token"];
            if (string.IsNullOrEmpty(refreshToken))
                return Ok(new { Message = "Already logged out" });

            var tokenHash = JWTService.HashToken(refreshToken);

            var storedToken = await _context.RefreshTokens
                .FirstOrDefaultAsync(t =>
                    t.TokenHash == tokenHash &&
                    !t.IsRevoked
                );

            if (storedToken != null)
            {
                // Deleted, not revoked: a revoked row means "rotated by Refresh", which is what reuse detection looks for
                _context.RefreshTokens.Remove(storedToken);
                await SaveDeletingTokensAsync();
            }

            // Clearing the refresh token cookie for the particular device
            DeleteRefreshCookie();

            return Ok(new ApiResponse<string>
            {
                Success = true,
                Message = "Logout successful"
            });
        }

        /// <summary>
        /// Authenticates a user using a ID token value.
        /// </summary>
        /// <remarks>
        /// UI sends the ID token.
        /// Backend validates the token using public keys and client ID.
        /// If the user does not exist, a new account is created.
        /// Returns a JWT token for API access.
        /// </remarks>
        [AllowAnonymous]
        [EnableRateLimiting("login")]
        [HttpPost("google-login")]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status200OK)]
        [ProducesResponseType(typeof(ApiResponse<string>), StatusCodes.Status400BadRequest)]
        [ProducesResponseType(typeof(ApiResponse<string>), StatusCodes.Status401Unauthorized)]
        public async Task<IActionResult> GoogleLogin([FromBody] GoogleLoginRequestDTO request)
        {
            if (request == null || string.IsNullOrWhiteSpace(request.IdToken))
            {
                _logger.LogWarning("Google login failed: Missing IdToken");
                return BadRequest(new ApiResponse<string>
                {
                    Success = false,
                    Message = "IdToken is required"
                });
            }

            var googleClientId = _config.Google.ClientId;

            if (string.IsNullOrWhiteSpace(googleClientId))
            {
                _logger.LogError("Google ClientId not configured");
                return StatusCode(500, new ApiResponse<string>
                {
                    Success = false,
                    Message = "Google ClientId not configured"
                });
            }

            // Accept both web and Android client IDs as valid audiences
            var validAudiences = new List<string> { googleClientId };
            if (!string.IsNullOrWhiteSpace(_config.Google.AndroidClientId))
            {
                validAudiences.Add(_config.Google.AndroidClientId);
            }

            GoogleJsonWebSignature.Payload payload;

            try
            {
                payload = await GoogleJsonWebSignature.ValidateAsync(
                    request.IdToken,
                    new GoogleJsonWebSignature.ValidationSettings
                    {
                        Audience = validAudiences
                    });

                _logger.LogInformation("Google token validated successfully");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Invalid Google token received");
                return Unauthorized(new ApiResponse<string>
                {
                    Success = false,
                    Message = "Invalid Google token"
                });
            }

            if (!payload.EmailVerified)
            {
                _logger.LogWarning("Google login failed: Email not verified");

                return Unauthorized(new ApiResponse<string>
                {
                    Success = false,
                    Message = "Google email not verified"
                });
            }

            var user = await UpsertGoogleUserAsync(payload.Email, payload.Name);

            var accessToken = _jWTService.GenerateAccessToken(user.UserId);
            var refreshToken = _jWTService.GenerateRefreshToken();

            _context.RefreshTokens.Add(new RefreshToken
            {
                Id = Guid.NewGuid(),
                UserId = user.UserId,
                TokenHash = JWTService.HashToken(refreshToken),
                ExpiresAt = DateTime.UtcNow.AddDays(30),
                CreatedAt = DateTime.UtcNow
            });

            await _context.SaveChangesAsync();

            Response.Cookies.Append(
            "refresh_token",
            refreshToken,
            new CookieOptions
            {
                HttpOnly = true,
                Secure = true,
                SameSite = SameSiteMode.None,
                Expires = DateTime.UtcNow.AddDays(30)
            });


            _logger.LogInformation(
                "Google login successful. UserId={UserId}",
                user.UserId);

            var isMobileGoogle = Request.Headers["X-Platform"].ToString() == "mobile";
            return Ok(new ApiResponse<object>
            {
                Success = true,
                Message = "Login successful",
                Data = isMobileGoogle
                    ? new { Id = user.UserId, Token = accessToken, RefreshToken = refreshToken }
                    : new { Id = user.UserId, Token = accessToken, RefreshToken = (string?)null }
            });
        }

        /// <summary>
        /// Initiates the password reset process for a user by sending a password reset link to the specified email
        /// address.
        /// </summary>
        /// <remarks>This endpoint does not require authentication. If the provided email address is
        /// associated with a user account, a password reset link is sent to that email. For security reasons, the
        /// response does not reveal whether the email is registered beyond the success or failure message.</remarks>
        /// <param name="request">The request containing the user's email address for which the password reset link should be generated.
        /// Cannot be null.</param>
        /// <returns>An IActionResult indicating the outcome of the operation. Returns a success response if the password reset
        /// link is sent; otherwise, returns the same response when the email has no account.</returns>
        [AllowAnonymous]
        [EnableRateLimiting("login")]
        [HttpPost("forget-password")]
        public async Task<IActionResult> ForgetPassword([FromBody] ForgetPasswordRequestUser request)
        {
            request.Email = Helper.NormalizeEmail(request.Email ?? "");
            var user = await _context.Users
                .FirstOrDefaultAsync(x => x.Email == request.Email);

            // Same answer whether or not the email has an account, so this can't be used to find out who is registered
            var response = new
            {
                success = true,
                message = "If an account exists for this email, a password reset link has been sent to it"
            };

            if (user == null || user.PasswordHash == null)
                return Ok(response);

            var cooldown = ("password reset", user.UserId);
            if (!TryStartEmailCooldown(cooldown))
                return Ok(response);

            // Generate reset token
            var token = _jWTService.GeneratePasswordResetToken(user.UserId, user.PasswordHash);

            var resetLink =
                _config.App.FrontendUrl($"setup-password?token={token}");

            var emailEvent = new EmailMessage
            {
                ToEmail = request.Email,
                TemplateType = "ForgotPassword",
                Payload = new { ResetLink = resetLink }
            };

            await TrySendAsync(emailEvent, cooldown);
            return Ok(response);
        }

        /// <summary>
        /// Resets a user's password using a password reset token and a new password provided in the request.
        /// </summary>
        /// <remarks>This endpoint does not require authentication. The reset token is validated before
        /// updating the user's password. Ensure that the new password meets any required password policies.</remarks>
        /// <param name="request">The password reset request containing the reset token and the new password to set for the user. Cannot be
        /// null.</param>
        /// <returns>An <see cref="IActionResult"/> indicating the result of the password reset operation. Returns 200 OK if the
        /// password is successfully updated; otherwise, returns 401 Unauthorized if the token is invalid or the user is
        /// not found.</returns>
        [AllowAnonymous]
        [EnableRateLimiting("login")]
        [HttpPost("verify")]
        public async Task<IActionResult> ResetPassword([FromBody] ResetPasswordRequest request)
        {
            if (!ModelState.IsValid)
            {
                return BadRequest(new
                {
                    success = false,
                    message = "Password must be 8 to 128 characters"
                });
            }

            PasswordResetClaims claims;

            try
            {
                claims = _jWTService.ValidatePasswordResetToken(request.Token);
            }
            catch (Exception ex) when (ex is SecurityTokenException or ArgumentException)
            {
                _logger.LogWarning("Password reset rejected: {Error}", ex.GetType().Name);
                return Unauthorized(new
                {
                    success = false,
                    message = "Invalid or expired reset token"
                });
            }

            var userId = claims.UserId;
            var user = await _context.Users.FindAsync(userId);
            if (user == null)
                return Unauthorized(new
                {
                    success = false,
                    message = "User not found"
                });

            // The token is bound to the password it was issued for: once used (or the password changed), it is dead
            if (!_jWTService.IsPasswordStampCurrent(claims, user.PasswordHash))
                return Unauthorized(new
                {
                    success = false,
                    message = "This reset link has already been used. Please request a new one."
                });

            user.PasswordHash = HashingService.HashPassword(request.NewPassword);

            // Locked like Refresh, so a refresh can't issue a successor between loading and deleting the tokens
            await using var transaction = await _context.Database.BeginTransactionAsync();
            await _context.LockUserAsync(userId);

            // Every session ends, rotated rows included: an old copy presented after the reset is just unknown,
            // so it can't trigger a reuse sweep that would log out the user's fresh logins
            _context.RefreshTokens.RemoveRange(await _context.RefreshTokens
                .Where(t => t.UserId == userId)
                .ToListAsync());
            // ...and no phone keeps receiving their notifications: each installation registers again after login
            _context.PushDevices.RemoveRange(await _context.PushDevices
                .Where(d => d.UserId == userId)
                .ToListAsync());
            user.SessionsRevokedAt = DateTime.SpecifyKind(DateTime.UtcNow, DateTimeKind.Unspecified);

            try
            {
                await SaveDeletingTokensAsync();
                await transaction.CommitAsync();
                SessionRevocation.Forget(_cache, userId);
            }
            catch (DbUpdateConcurrencyException)
            {
                // Another request with the same link (or any password change) committed first: only one wins
                return Unauthorized(new
                {
                    success = false,
                    message = "This reset link has already been used. Please request a new one."
                });
            }

            // Clear the refresh token cookie
            Response.Cookies.Delete(
                "refresh_token",
                new CookieOptions
                {
                    HttpOnly = true,
                    Secure = true,
                    SameSite = SameSiteMode.None
                }
            );


            return Ok(new
            {
                success = true,
                message = "Password updated successfully"
            });
        }

        /// <summary>
        /// Finds or creates the user for a Google-verified email. A placeholder (or an unverified
        /// signup) is claimed in place: Google has proven inbox ownership, so the account becomes
        /// registered and verified, and any password set by an unverified claimant is discarded.
        /// </summary>
        [NonAction]
        public async Task<User> UpsertGoogleUserAsync(string email, string name)
        {
            email = Helper.NormalizeEmail(email);
            var user = await _context.Users.FirstOrDefaultAsync(u => u.Email == email);

            if (user is { IsRegistered: true, IsEmailVerified: true })
                return user;

            await using var transaction = await _context.Database.BeginTransactionAsync();

            if (user != null)
            {
                // Serialize with concurrent signups/verifications of this account and re-check under the lock
                await _context.LockUserAsync(user.UserId);
                await _context.Entry(user).ReloadAsync();

                if (user is { IsRegistered: true, IsEmailVerified: true })
                    return user;
            }

            if (user == null)
            {
                _logger.LogInformation("Creating new user via Google login");
                user = new User
                {
                    Email = email,
                    CreatedAt = DateTime.SpecifyKind(DateTime.UtcNow, DateTimeKind.Unspecified)
                };
                _context.Users.Add(user);
            }
            else
            {
                _logger.LogInformation("Account claimed via Google login. UserId={UserId}", user.UserId);
                _context.EmailVerifications.RemoveRange(await _context.EmailVerifications
                    .Where(v => v.UserId == user.UserId && !v.IsUsed)
                    .ToListAsync());
            }

            user.Name = name;
            user.IsEmailVerified = true;
            user.IsRegistered = true;
            // A real hash of a random secret nobody knows: password login fails until the user sets one via reset
            user.PasswordHash = HashingService.HashPassword(Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)));

            await _context.SaveChangesAsync();
            await transaction.CommitAsync();

            try
            {
                await _messageProducer.SendMessageAsync(new EmailMessage
                {
                    ToEmail = user.Email,
                    TemplateType = "WelcomeGoogle",
                    Payload = new { UserName = name },
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to queue Google welcome email. UserId={UserId}", user.UserId);
            }

            return user;
        }

        /// <summary>
        /// Exchanges a valid refresh token for a new access token and refresh token pair.
        /// </summary>
        /// <remarks>This endpoint allows clients to obtain a new access token when the current one
        /// expires, using a valid, unexpired, and non-revoked refresh token. The provided refresh token is invalidated
        /// after use, and a new refresh token is issued. This endpoint does not require authentication.</remarks>
        /// <param name="request">The refresh token request containing the refresh token to validate and exchange. Cannot be null.</param>
        /// <returns>An <see cref="IActionResult"/> containing the new access token and refresh token if the provided refresh
        /// token is valid; otherwise, an unauthorized response.</returns>
        [AllowAnonymous]
        [EnableRateLimiting("refresh")]
        [HttpPost("refresh")]
        public async Task<IActionResult> Refresh([FromBody] MobileRefreshRequest? request = null)
        {
            var isMobile = Request.Headers["X-Platform"].ToString() == "mobile";
            // Mobile answers carry the new refresh token in the body, so the old one must come from the body too: with
            // the cookie, a script on the page could send the header and read the HttpOnly token
            var refreshToken = isMobile ? request?.RefreshToken : Request.Cookies["refresh_token"];
            if (string.IsNullOrEmpty(refreshToken))
                return Unauthorized();

            var tokenHash = JWTService.HashToken(refreshToken);

            var storedToken = await _context.RefreshTokens
                .FirstOrDefaultAsync(t => t.TokenHash == tokenHash);

            if (storedToken == null)
                return RefreshRejected("Invalid refresh token");

            // One refresh, reuse sweep or password reset per user at a time, and the token re-read under the lock:
            // two requests with the same token can't both rotate it, and a reset can't miss a successor
            await using var transaction = await _context.Database.BeginTransactionAsync();
            await _context.LockUserAsync(storedToken.UserId);
            await _context.Entry(storedToken).ReloadAsync();
            if (_context.Entry(storedToken).State == EntityState.Detached)
                return RefreshRejected("Invalid refresh token"); // deleted meanwhile (logout, reset, sweep)

            // Only Refresh leaves revoked rows (logout, password reset and the sweep delete them), so this token was
            // rotated, and its ExpiresAt is the moment it was rotated
            if (storedToken.IsRevoked)
            {
                var now = DateTime.UtcNow;

                // A rotation time is never in the future: this row was revoked before rotation times were recorded
                // (logout or reset in an older release). Dead, but no proof of theft.
                if (storedToken.ExpiresAt > now)
                    return RefreshRejected("Invalid refresh token");

                if (storedToken.ExpiresAt >= now - RefreshReuseGrace)
                {
                    // Loser of a concurrent refresh: keep the cookie, the winner's response has just set the new one
                    _logger.LogInformation("Refresh token reused within the grace period. UserId={UserId}", storedToken.UserId);
                    return Unauthorized("Invalid refresh token");
                }

                await RevokeAllOnReuseAsync(storedToken);
                await transaction.CommitAsync();
                SessionRevocation.Forget(_cache, storedToken.UserId);
                return RefreshRejected("Invalid refresh token");
            }

            if (storedToken.ExpiresAt < DateTime.UtcNow)
                return RefreshRejected("Refresh token expired");

            storedToken.IsRevoked = true;
            storedToken.ExpiresAt = DateTime.UtcNow; // rotated tokens expire at rotation; the grace is measured from it

            var newAccessToken =
                _jWTService.GenerateAccessToken(storedToken.UserId);

            var newRefreshToken =
                _jWTService.GenerateRefreshToken();

            _context.RefreshTokens.Add(new RefreshToken
            {
                Id = Guid.NewGuid(),
                UserId = storedToken.UserId,
                TokenHash = JWTService.HashToken(newRefreshToken),
                ExpiresAt = DateTime.UtcNow.AddDays(30),
                CreatedAt = DateTime.UtcNow
            });

            try
            {
                await _context.SaveChangesAsync();
                await transaction.CommitAsync();
            }
            catch (DbUpdateConcurrencyException)
            {
                // Logout deleted the token after the reload (it doesn't take the lock): no new session
                return RefreshRejected("Invalid refresh token");
            }

            Response.Cookies.Append(
            "refresh_token",
            newRefreshToken,
            new CookieOptions
            {
                HttpOnly = true,
                Secure = true,
                SameSite = SameSiteMode.None,
                Expires = DateTime.UtcNow.AddDays(30)
            });

            return Ok(isMobile
                ? new { AccessToken = newAccessToken, RefreshToken = newRefreshToken }
                : new { AccessToken = newAccessToken, RefreshToken = (string?)null });
        }

        /// <summary>
        /// A token presented again within this time after it was rotated is the loser of a concurrent refresh (two tabs,
        /// parallel 401s, a retry), not theft. Measured from the presented token's rotation, so other sessions can't
        /// extend it. Trade-off: a client that lost a refresh response and retries later than this logs out every device.
        /// </summary>
        public static readonly TimeSpan RefreshReuseGrace = TimeSpan.FromMinutes(1);

        /// <summary>
        /// A rotated refresh token was presented again: a copy of it is in someone else's hands, so end every session of
        /// the user. Rows are deleted, so presenting any of them again is just an unknown token and sweeps nothing.
        /// Access tokens already issued stop working within a minute (SessionRevocation).
        /// Called by Refresh while it holds the user lock.
        /// </summary>
        private async Task RevokeAllOnReuseAsync(RefreshToken presented)
        {
            var tokens = await _context.RefreshTokens.Where(t => t.UserId == presented.UserId).ToListAsync();
            _context.RefreshTokens.RemoveRange(tokens);
            // A stolen session may have registered a phone for push notifications: stop them too, and keep its
            // still-valid access token from registering one again
            _context.PushDevices.RemoveRange(await _context.PushDevices
                .Where(d => d.UserId == presented.UserId)
                .ToListAsync());
            if (await _context.Users.FindAsync(presented.UserId) is { } user)
                user.SessionsRevokedAt = DateTime.SpecifyKind(DateTime.UtcNow, DateTimeKind.Unspecified);
            await SaveDeletingTokensAsync();

            _logger.LogWarning(
                "Refresh token reuse detected: ended {Count} sessions. UserId={UserId} TokenId={TokenId} ClientIp={ClientIp} Platform={Platform}",
                tokens.Count(t => !t.IsRevoked), presented.UserId, presented.Id,
                HttpContext.Connection.RemoteIpAddress?.ToString(),
                Request.Headers["X-Platform"].ToString() is { Length: > 0 } platform ? Helper.ForLog(platform) : "web");
        }

        /// <summary>
        /// SaveChanges that skips refresh tokens and push devices a concurrent request already deleted (or a push
        /// device re-registered with a new token): they are gone or someone else's change wins either way.
        /// Any other conflict (such as the user's password hash) is rethrown.
        /// </summary>
        private async Task SaveDeletingTokensAsync()
        {
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    await _context.SaveChangesAsync();
                    return;
                }
                catch (DbUpdateConcurrencyException ex) when (attempt < 3 && ex.Entries.Count > 0
                    && ex.Entries.All(e => (e.Entity is RefreshToken or PushDevice) && e.State == EntityState.Deleted))
                {
                    foreach (var entry in ex.Entries)
                        entry.State = EntityState.Detached;
                }
            }
        }

        /// <summary>
        /// 401 that also deletes the refresh cookie, so a browser stops presenting a dead token on every page load.
        /// Not for the loser of a concurrent refresh: its cookie jar already holds the winner's new token.
        /// </summary>
        private UnauthorizedObjectResult RefreshRejected(string message)
        {
            DeleteRefreshCookie();
            return Unauthorized(message);
        }

        private void DeleteRefreshCookie() =>
            Response.Cookies.Delete("refresh_token",
                new CookieOptions { HttpOnly = true, Secure = true, SameSite = SameSiteMode.None });

        /// <summary>
        /// Verifies a user's email address using the specified verification token.
        /// </summary>
        /// <remarks>This endpoint can be accessed without authentication. Once a token is used or
        /// expired, it cannot be reused for verification.</remarks>
        /// <param name="request">The token from the emailed link. In the body, so it stays out of proxy logs.</param>
        /// <returns>An <see cref="IActionResult"/> indicating the result of the verification. Returns a success response if the
        /// token is valid and the email is verified; otherwise, returns a bad request response if the token is invalid
        /// or expired.</returns>
        [AllowAnonymous]
        [EnableRateLimiting("login")]
        [HttpPost("verify-email")]
        public async Task<IActionResult> VerifyEmail([FromBody] VerifyEmailRequest request)
        {
            var token = request.Token;

            // Lock the user before reading the token: a concurrent signup claiming the same
            // account deletes superseded tokens under this lock, so a stale link is rejected
            // instead of activating the newer claimant's password.
            var userId = await _context.EmailVerifications
                .Where(x => x.Token == token)
                .Select(x => (int?)x.UserId)
                .FirstOrDefaultAsync();

            await using var transaction = await _context.Database.BeginTransactionAsync();

            if (userId != null)
                await _context.LockUserAsync(userId.Value);

            var record = await _context.EmailVerifications
                .Include(x => x.User)
                .FirstOrDefaultAsync(x => x.Token == token);

            if (record == null)
                return BadRequest(new
                {
                    code = "TOKEN_INVALID",
                    message = "Invalid verification link"
                });

            if (record.IsUsed)
                return Ok(new
                {
                    code = "ALREADY_VERIFIED",
                    message = "Email already verified"
                });

            if (record.ExpiresAt < DateTime.UtcNow)
                return BadRequest(new
                {
                    code = "TOKEN_EXPIRED",
                    message = "Verification link expired"
                });

            record.IsUsed = true;
            record.User.IsEmailVerified = true;
            if (record.User.PasswordHash != null)
                record.User.IsRegistered = true;

            await _context.SaveChangesAsync();
            await transaction.CommitAsync();

            return Ok(new
            {
                code = "VERIFIED",
                message = "Email verified successfully"
            });
        }

        /// <summary>Same as the POST, for clients that still send the token in the query string.</summary>
        // Remove once no supported Android version calls it
        [Obsolete("Use POST: a token in the URL ends up in proxy logs")]
        [AllowAnonymous]
        [EnableRateLimiting("login")]
        [HttpGet("verify-email")]
        public Task<IActionResult> VerifyEmailFromLink([MaxLength(200)] string token) => VerifyEmail(new VerifyEmailRequest { Token = token });

        /// <summary>
        /// Initiates the process to resend an email verification link to the specified email address if the user exists
        /// and has not yet verified their email.
        /// </summary>
        /// <remarks>This method does not reveal whether the provided email address is associated with a
        /// user account or whether the email is already verified, in order to prevent email enumeration attacks. If the
        /// user exists and their email is unverified, a new verification token is generated and a verification email is
        /// sent.</remarks>
        /// <param name="email">The email address, for clients that still send it in the query string.</param>
        /// <param name="request">The email address of the user to whom the verification link should be sent.</param>
        /// <returns>An HTTP 200 OK response regardless of whether the email exists or is already verified. No information is
        /// disclosed about the existence or verification status of the email address.</returns>
        [AllowAnonymous]
        [EnableRateLimiting("login")]
        [HttpPost("resend-verification")]
        public async Task<IActionResult> ResendVerification(
            [FromQuery, MaxLength(150)] string? email = null, [FromBody] ResendVerificationRequest? request = null)
        {
            email = Helper.NormalizeEmail(request?.Email ?? email ?? "");
            if (email.Length == 0)
                return BadRequest("Email is required");

            var user = await _context.Users.FirstOrDefaultAsync(x => x.Email == email);

            if (user == null || user.IsEmailVerified || user.PasswordHash == null)
                return Ok(); // avoid email enumeration; placeholders have nothing to verify

            var cooldown = ("verification", user.UserId);
            if (!TryStartEmailCooldown(cooldown))
                return Ok();

            // Same lock as signup and verify-email, so only the newest link works and a verification that
            // happens meanwhile is seen
            await using var transaction = await _context.Database.BeginTransactionAsync();
            await _context.LockUserAsync(user.UserId);
            await _context.Entry(user).ReloadAsync();
            if (user.IsEmailVerified)
                return Ok();

            _context.EmailVerifications.RemoveRange(await _context.EmailVerifications
                .Where(v => v.UserId == user.UserId && !v.IsUsed)
                .ToListAsync());

            var token = NewVerificationToken();

            _context.EmailVerifications.Add(new EmailVerification
            {
                UserId = user.UserId,
                Token = token,
                ExpiresAt = DateTime.UtcNow.AddHours(24),
                CreatedAt = DateTime.UtcNow
            });

            await _context.SaveChangesAsync();
            await transaction.CommitAsync();

            var emailEvent = new EmailMessage
            {
                ToEmail = user.Email,
                TemplateType = "Welcome",
                Payload = new
                {
                    UserName = user.Name,
                    VerificationLink =
                            _config.App.FrontendUrl($"verify-email?token={token}")
                }
            };

            await TrySendAsync(emailEvent, cooldown);

            return Ok();
        }

        /// <summary>
        /// Triggers the cleanup process for expired or invalid refresh tokens via the provided cleanup service.
        /// </summary>
        /// <param name="cleanupService">The service responsible for performing refresh token cleanup operations. This parameter is provided by
        /// dependency injection and cannot be null.</param>
        /// <returns>An IActionResult indicating the outcome of the cleanup operation. Returns a 200 OK response with a
        /// confirmation message upon successful execution.</returns>
        [DevelopmentOnly] // the background service already cleans up every hour
        [HttpPost("cleanup-refresh-tokens")]
        public async Task<IActionResult> CleanupRefreshTokens(
               [FromServices] IRefreshTokenCleanupService cleanupService)
        {
            await cleanupService.CleanupAsync();
            return Ok(new { Message = "Refresh token cleanup executed" });
        }

    }
}
