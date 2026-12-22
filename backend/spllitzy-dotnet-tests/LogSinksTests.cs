using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Moq;
using splitzy_dotnet.Application;

namespace spllitzy_dotnet_tests
{
    /// <summary>#225: which log sinks run, and with which settings.</summary>
    [TestFixture]
    public class LogSinksTests
    {
        private static IConfiguration Config(params (string Key, string Value)[] values) =>
            new ConfigurationBuilder()
                .AddInMemoryCollection(values.ToDictionary(v => v.Key, v => (string?)v.Value))
                .Build();

        private static IHostEnvironment Env(string name) => Mock.Of<IHostEnvironment>(e => e.EnvironmentName == name);

        [Test]
        public void OpenTelemetry_IsOff_UnlessTargetAndKeyAreSet()
        {
            Assert.That(LogSinks.OpenTelemetry(Config()), Is.Null);
            Assert.That(LogSinks.OpenTelemetry(Config(("MW:TargetURL", "https://x"))), Is.Null);
            Assert.That(LogSinks.OpenTelemetry(Config(("MW:ApiKey", "k"))), Is.Null);
            Assert.That(LogSinks.OpenTelemetry(Config(("MW:TargetURL", "https://x"), ("MW:ApiKey", " "))), Is.Null);
        }

        [Test]
        public void OpenTelemetry_UsesTheSettings_AndEnvironmentVariablesWin()
        {
            var settings = new[] { ("MW:TargetURL", "https://x"), ("MW:ApiKey", "k"), ("MW:ServiceName", "splitzy") };

            Assert.That(LogSinks.OpenTelemetry(Config(settings)), Is.EqualTo(("https://x", "k", "splitzy")));
            Assert.That(LogSinks.OpenTelemetry(Config([.. settings, ("MW_TARGET", "https://y"), ("MW_API_KEY", "k2"), ("SERVICE_NAME", "beta")])),
                Is.EqualTo(("https://y", "k2", "beta")));
            // A secret file or environment variable often ends with a newline
            Assert.That(LogSinks.OpenTelemetry(Config(("MW_TARGET", " https://x\n"), ("MW_API_KEY", "k\r\n"), ("SERVICE_NAME", "splitzy "))),
                Is.EqualTo(("https://x", "k", "splitzy")));
        }

        [Test]
        public void File_IsOnlyWrittenInDevelopment_OrWhenAsked()
        {
            Assert.That(LogSinks.FilePath(Config(), Env("Production")), Is.Null);
            Assert.That(LogSinks.FilePath(Config(), Env("Beta")), Is.Null);
            Assert.That(LogSinks.FilePath(Config(("LOG_FILE", " ")), Env("Production")), Is.Null);
            Assert.That(LogSinks.FilePath(Config(), Env("Development")), Is.EqualTo("logs/splitzy-.log"));
            Assert.That(LogSinks.FilePath(Config(("LOG_FILE", "/logs/api-.log")), Env("Production")), Is.EqualTo("/logs/api-.log"));
        }
    }
}
