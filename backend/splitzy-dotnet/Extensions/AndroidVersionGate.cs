using System.Globalization;

namespace splitzy_dotnet.Extensions
{
    /// <summary>
    /// Mandatory Android updates: Android requests (X-Android-Version-Code header) below the configured
    /// minimum get 426. Requests without the header (web, older Android builds) are never blocked.
    /// </summary>
    public static class AndroidVersionGate
    {
        public const string Header = "X-Android-Version-Code";
        public const string ConfigKey = "AppVersion:AndroidMinimumVersionCode";
        public const string PolicyPath = "/api/AppVersion";

        /// <summary>Minimum Android versionCode; 0 (also when missing, negative or invalid) disables enforcement.</summary>
        /// <remarks>Read on every request so a reloaded configuration applies without a restart.</remarks>
        public static int Minimum(IConfiguration config) => TryParseMinimum(config[ConfigKey], out var minimum) ? minimum : 0;

        // Surrounding whitespace is allowed here (env vars, hand-edited secrets), not in the header
        private static bool TryParseMinimum(string? value, out int minimum) =>
            int.TryParse(value, NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite, CultureInfo.InvariantCulture, out minimum);

        public static IApplicationBuilder UseAndroidVersionGate(this IApplicationBuilder app)
        {
            var logger = app.ApplicationServices.GetRequiredService<ILoggerFactory>().CreateLogger(nameof(AndroidVersionGate));

            // Fail open, but visibly: a mistyped minimum would otherwise turn the gate off without a trace
            var configured = app.ApplicationServices.GetRequiredService<IConfiguration>()[ConfigKey];
            if (!string.IsNullOrWhiteSpace(configured) && !TryParseMinimum(configured, out _))
                logger.LogWarning("{ConfigKey} is not a non-negative whole number; the Android version gate is off", ConfigKey);

            return app.Use(async (context, next) =>
            {
                var minimum = Minimum(context.RequestServices.GetRequiredService<IConfiguration>());

                // A malformed header counts as outdated: it only comes from Android, and its version is unknown.
                if (minimum > 0
                    && context.Request.Headers.TryGetValue(Header, out var raw)
                    && !context.Request.Path.StartsWithSegments(PolicyPath)
                    && !(int.TryParse(raw.ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out var versionCode)
                         && versionCode >= minimum))
                {
                    // Runs before request logging and rate limiting, so log the block here (header value capped, it's client-controlled).
                    // Debug only: anyone can trigger it without limit, so it must not fill the logs.
                    var sent = Helper.ForLog(raw.ToString());
                    logger.LogDebug("Blocked Android versionCode {VersionCode} below minimum {Minimum} on {Method} {Path}",
                        sent.Length > 16 ? sent[..16] + "…" : sent, minimum, Helper.ForLog(context.Request.Method), Helper.ForLog(context.Request.Path));

                    // 426 is an app-level contract with the Android app (#181), not an HTTP protocol upgrade: no Upgrade header on purpose
                    context.Response.StatusCode = StatusCodes.Status426UpgradeRequired;
                    context.Response.Headers.CacheControl = "no-store";
                    await context.Response.WriteAsJsonAsync(new { code = "UPDATE_REQUIRED", minimumVersionCode = minimum });
                    return;
                }

                await next();
            });
        }
    }
}
