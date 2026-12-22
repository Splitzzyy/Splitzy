namespace splitzy_dotnet.Application
{
    /// <summary>Decides which log sinks run besides the console. Environment variables are part of the configuration.</summary>
    public static class LogSinks
    {
        /// <summary>
        /// Where logs go in middleware.io, or null when the target or the API key is not set. The names and their
        /// order are the ones MW.APM uses for traces, so logs and traces share a service name.
        /// </summary>
        public static (string Endpoint, string ApiKey, string ServiceName)? OpenTelemetry(IConfiguration config)
        {
            var endpoint = FirstSet(config["MW_TARGET"], config["MW:TargetURL"]);
            var apiKey = FirstSet(config["MW_API_KEY"], config["MW:ApiKey"]);
            if (endpoint is null || apiKey is null)
                return null;

            return (endpoint, apiKey, FirstSet(config["SERVICE_NAME"], config["MW:ServiceName"]) ?? "unknown_service");
        }

        /// <summary>
        /// The rolling log file: <c>LOG_FILE</c> if set, a default in Development, else null. Containers log to
        /// stdout only, so they can run as non-root on a read-only file system.
        /// </summary>
        public static string? FilePath(IConfiguration config, IHostEnvironment env) =>
            FirstSet(config["LOG_FILE"]) ?? (env.IsDevelopment() ? "logs/splitzy-.log" : null);

        private static string? FirstSet(params string?[] values) =>
            values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))?.Trim(); // secrets often end with a newline
    }
}
