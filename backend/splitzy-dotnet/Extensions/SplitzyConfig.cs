
using Microsoft.Extensions.Options;

namespace splitzy_dotnet.Extensions
{
    public class GoogleSettings
    {
        public string ClientId { get; set; } = null!;
        public string? AndroidClientId { get; set; }
    }

    public class JwtSettings
    {
        public string Key { get; set; } = null!;
        public string Issuer { get; set; } = null!;
        public string Audience { get; set; } = null!;
        public int ExpiryMinutes { get; set; }
    }

    public class OtpJwtSettings
    {
        public string Key { get; set; } = null!;
        public int ExpiryMinutes { get; set; }
    }

    public class InviteLinkSettings
    {
        /// <summary>
        /// Secret the tokens of group invite links are made with. Without it they are made with Jwt:Key; changing the
        /// key in use replaces a group's link the next time a member opens it.
        /// </summary>
        public string? Key { get; set; }
    }

    public class EmailSettings
    {
        public string Address { get; set; } = null!;
        public string Token { get; set; } = null!;
        public string Host { get; set; } = "smtp.gmail.com";
        public int Port { get; set; } = 587;
        public string Name { get; set; } = "Splitzy";
        /// <summary>SMTP login, for a server where it isn't the sender address (Resend: "resend").</summary>
        public string? UserName { get; set; }
        public string Login => string.IsNullOrWhiteSpace(UserName) ? Address : UserName;
    }

    public class MessagingSettings
    {
        public string MainQueue { get; set; } = null!;
        public string RetryQueue { get; set; } = null!;
        public string DeadLetterQueue { get; set; } = null!;
        /// <summary>Wait before the first retry, in MILLISECONDS despite the name (renaming would break deployed settings).</summary>
        public int RetryDelayTimeoutSeconds { get; set; }
        public int MaxRetryCount { get; set; }
        public string HostName { get; set; } = default!;
        public int Port { get; set; }
        public string UserName { get; set; } = default!;
        public string Password { get; set; } = default!;
    }

    /// <summary>
    /// Public URLs of the web frontend. Bound from the "App" configuration section
    /// (environment variables: App__FrontendBaseUrl, App__AllowedOrigins__0, ...).
    /// </summary>
    public class AppSettings
    {
        /// <summary>Base URL of the web app, used for links in emails (e.g. https://splitzy.example.com).</summary>
        public string FrontendBaseUrl { get; set; } = null!;

        /// <summary>Origins allowed to call the API from a browser (CORS).</summary>
        public string[] AllowedOrigins { get; set; } = [];

        /// <summary>Builds an absolute frontend URL, e.g. FrontendUrl("verify-email?token=...").</summary>
        public string FrontendUrl(string path) => $"{FrontendBaseUrl.TrimEnd('/')}/{path.TrimStart('/')}";
    }

    /// <summary>
    /// Push notifications through Firebase Cloud Messaging, bound from the "Push" section. Off by default: devices
    /// and settings are still stored, but nothing is queued or sent until Enabled is true.
    /// </summary>
    public class PushSettings
    {
        public bool Enabled { get; set; }

        /// <summary>Firebase project id, as in https://fcm.googleapis.com/v1/projects/{ProjectId}/messages:send.</summary>
        public string ProjectId { get; set; } = string.Empty;

        /// <summary>Path of the service account key (JSON) allowed to send messages. A secret: mount it, never commit it.</summary>
        public string CredentialsFile { get; set; } = string.Empty;
    }

    public class MWSettings
    {
        public string ApiKey { get; set; } = null!;
        public string TargetUrl { get; set; } = null!;
        public string ServiceName { get; set; } = null!;
    }

    public interface ISplitzyConfig
    {
        GoogleSettings Google { get; }
        JwtSettings Jwt { get; }
        OtpJwtSettings OtpJwt { get; }
        InviteLinkSettings InviteLinks { get; }
        EmailSettings Email { get; }
        MessagingSettings Messaging { get; }
        AppSettings App { get; }
        PushSettings Push { get; }
    }

    public class SplitzyConfig : ISplitzyConfig
    {
        public GoogleSettings Google { get; }
        public JwtSettings Jwt { get; }
        public OtpJwtSettings OtpJwt { get; }
        public InviteLinkSettings InviteLinks { get; }
        public EmailSettings Email { get; }
        public MessagingSettings Messaging { get; }
        public AppSettings App { get; }
        public PushSettings Push { get; }

        public SplitzyConfig(
            IOptions<GoogleSettings> google,
            IOptions<JwtSettings> jwt,
            IOptions<OtpJwtSettings> otpJwt,
            IOptions<InviteLinkSettings> inviteLinks,
            IOptions<EmailSettings> email,
            IOptions<MessagingSettings> messaging,
            IOptions<AppSettings> app,
            IOptions<PushSettings> push)
        {
            Google = google.Value;
            Jwt = jwt.Value;
            OtpJwt = otpJwt.Value;
            InviteLinks = inviteLinks.Value;
            Email = email.Value;
            Messaging = messaging.Value;
            App = app.Value;
            Push = push.Value;
        }
    }
}
