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
        public static int Minimum(IConfiguration config) =>
            int.TryParse(config[ConfigKey], NumberStyles.None, CultureInfo.InvariantCulture, out var minimum) ? minimum : 0;

        public static IApplicationBuilder UseAndroidVersionGate(this IApplicationBuilder app) =>
            app.Use(async (context, next) =>
            {
                var minimum = Minimum(context.RequestServices.GetRequiredService<IConfiguration>());

                // A malformed header counts as outdated: it only comes from Android, and its version is unknown.
                if (minimum > 0
                    && context.Request.Headers.TryGetValue(Header, out var raw)
                    && !context.Request.Path.StartsWithSegments(PolicyPath)
                    && !(int.TryParse(raw.ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out var versionCode)
                         && versionCode >= minimum))
                {
                    // Runs before request logging, so log the block here to make rollouts visible
                    context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(nameof(AndroidVersionGate))
                        .LogInformation("Blocked Android versionCode {VersionCode} below minimum {Minimum} on {Method} {Path}",
                            raw.ToString(), minimum, context.Request.Method, context.Request.Path);

                    context.Response.StatusCode = StatusCodes.Status426UpgradeRequired;
                    context.Response.Headers.CacheControl = "no-store";
                    await context.Response.WriteAsJsonAsync(new { code = "UPDATE_REQUIRED", minimumVersionCode = minimum });
                    return;
                }

                await next();
            });
    }
}
