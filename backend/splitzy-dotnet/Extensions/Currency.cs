namespace splitzy_dotnet.Extensions
{
    /// <summary>
    /// The currencies a group can have (#328). All of them have two decimals, which <see cref="Helper.Normalize"/> and the
    /// money columns rely on. Amounts in different currencies are never added up or converted.
    /// </summary>
    public static class Currency
    {
        public const string Default = "INR";

        /// <summary>In the order they are listed to people.</summary>
        public static readonly string[] All = [Default, "USD", "EUR", "GBP", "AED", "THB", "SGD"];

        public static bool IsKnown(string code) => All.Contains(code);

        /// <summary>What goes before an amount. Codes for those whose sign is unknown to most or shared, like the dollar sign.</summary>
        public static string Symbol(string? code) => code switch
        {
            null or Default => "₹",
            "USD" => "$",
            "EUR" => "€",
            "GBP" => "£",
            _ => code + " "
        };

        public const string ConfigKey = "Currencies";

        /// <summary>
        /// What new groups, and groups changing their currency, can choose: INR and the ones in the setting, e.g. "USD, EUR".
        /// Groups that have another one keep it. Installed Android apps without currencies show ₹ for every group, so raise
        /// <see cref="AndroidVersionGate.ConfigKey"/> before adding any.
        /// </summary>
        /// <remarks>Read on every request so a reloaded configuration applies without a restart.</remarks>
        public static List<string> Allowed(IConfiguration? config)
        {
            var configured = Configured(config);
            return [.. All.Where(c => c == Default || configured.Contains(c))];
        }

        /// <summary>Values of the setting that are no known currency, for a warning at startup.</summary>
        public static List<string> Unknown(IConfiguration config) => [.. Configured(config).Where(c => !IsKnown(c))];

        private static string[] Configured(IConfiguration? config) =>
            (config?[ConfigKey] ?? "").ToUpperInvariant().Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
    }
}
