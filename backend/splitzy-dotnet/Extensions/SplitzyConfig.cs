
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

    public class EmailSettings
    {
        public string Address { get; set; } = null!;
        public string Token { get; set; } = null!;
        public string Host { get; set; } = "smtp.gmail.com";
        public int Port { get; set; } = 587;
        public string Name { get; set; } = "Splitzy";
    }

    public class MessagingSettings
    {
        public string MainQueue { get; set; } = null!;
        public string RetryQueue { get; set; } = null!;
        public string DeadLetterQueue { get; set; } = null!;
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
        EmailSettings Email { get; }
        MessagingSettings Messaging { get; }
        MWSettings MW { get; }
        AppSettings App { get; }
    }

    public class SplitzyConfig : ISplitzyConfig
    {
        public GoogleSettings Google { get; }
        public JwtSettings Jwt { get; }
        public OtpJwtSettings OtpJwt { get; }
        public EmailSettings Email { get; }
        public MessagingSettings Messaging { get; }
        public MWSettings MW { get; }
        public AppSettings App { get; }

        public SplitzyConfig(
            IOptionsMonitor<GoogleSettings> google,
            IOptionsMonitor<JwtSettings> jwt,
            IOptionsMonitor<OtpJwtSettings> otpJwt,
            IOptionsMonitor<EmailSettings> email,
            IOptionsMonitor<MessagingSettings> messaging,
            IOptionsMonitor<MWSettings> mw,
            IOptionsMonitor<AppSettings> app)
        {
            Google = google.CurrentValue;
            Jwt = jwt.CurrentValue;
            OtpJwt = otpJwt.CurrentValue;
            Email = email.CurrentValue;
            Messaging = messaging.CurrentValue;
            MW = mw.CurrentValue;
            App = app.CurrentValue;
        }
    }
}
