using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using splitzy_dotnet.Extensions;
using splitzy_dotnet.Models;
using splitzy_dotnet.Services.Interfaces;
using splitzy_dotnet.Templates;

namespace splitzy_dotnet.Services
{
    // OPS-4: email every verified user when Splitzy has been down for 5 minutes, and again when it is back.
    // Runs as a Kubernetes CronJob every minute (`dotnet splitzy-dotnet.dll --watchdog`): one probe, one decision,
    // maybe one round of emails, then exit. Not part of the API host. See deploy/k8s/watchdog.yaml.

    public enum WatchdogAction { None, SendDown, SendUp }

    /// <summary>An outage long enough to announce. Recipients are frozen when it opens.</summary>
    public sealed record WatchdogIncident
    {
        /// <summary>First failed probe (UTC).</summary>
        public DateTime Since { get; init; }
        /// <summary>When the outage was declared over (UTC): the second passing probe in a row.</summary>
        public DateTime? RecoveredAt { get; init; }
        public List<string> Recipients { get; init; } = [];
        public List<string> DownSentTo { get; init; } = [];
        public List<string> UpSentTo { get; init; } = [];
        /// <summary>Addresses the mail server refused for good: never retried, never sent the up email.</summary>
        public List<string> Rejected { get; init; } = [];
        /// <summary>Passing probes in a row since the last failure.</summary>
        public int Passes { get; init; }
        /// <summary>The daily cap was reached when it opened: nobody is emailed about it.</summary>
        public bool Capped { get; init; }
    }

    /// <summary>Everything the watchdog remembers between runs (a JSON file on a volume: it must work with the DB down).</summary>
    public sealed record WatchdogState
    {
        public DateTime? FailingSince { get; init; }
        public WatchdogIncident? Incident { get; init; }
        /// <summary>Verified users' emails, refreshed on every healthy run so the down email works when the DB is down.</summary>
        public List<string> Recipients { get; init; } = [];
        public DateOnly CapDay { get; init; }
        public int DownEmailsOnCapDay { get; init; }
    }

    /// <summary>The decision for one probe. Pure: no IO, no clock.</summary>
    public static class WatchdogPolicy
    {
        public static readonly TimeSpan DownAfter = TimeSpan.FromMinutes(5);
        public const int PassesToRecover = 2;
        public const int MaxDownEmailsPerDay = 3;

        public static (WatchdogState State, WatchdogAction Action) Decide(WatchdogState state, bool healthy, DateTime now)
        {
            var incident = state.Incident;

            if (healthy)
            {
                // A blip under 5 minutes, or an outage nobody was told about, ends silently
                if (incident == null || incident.DownSentTo.Count == 0)
                    return (Closed(state), WatchdogAction.None);

                var passes = incident.Passes + 1;
                incident = incident with { Passes = passes, RecoveredAt = passes == PassesToRecover ? now : incident.RecoveredAt };
                state = state with { Incident = incident };
                if (passes < PassesToRecover)
                    return (state, WatchdogAction.None);
                return UpPending(incident).Count > 0 ? (state, WatchdogAction.SendUp) : (Closed(state), WatchdogAction.None);
            }

            if (incident != null)
            {
                // Still (or again) down: finish a down email that didn't reach everyone, never repeat it
                state = state with { Incident = incident with { Passes = 0 } };
                return (state, !incident.Capped && DownPending(incident).Count > 0 ? WatchdogAction.SendDown : WatchdogAction.None);
            }

            var since = state.FailingSince ?? now;
            state = state with { FailingSince = since };
            if (now - since < DownAfter)
                return (state, WatchdogAction.None);

            var today = DateOnly.FromDateTime(now);
            var sentToday = state.CapDay == today ? state.DownEmailsOnCapDay : 0;
            var capped = sentToday >= MaxDownEmailsPerDay;
            state = state with
            {
                CapDay = today,
                DownEmailsOnCapDay = capped ? sentToday : sentToday + 1,
                Incident = new WatchdogIncident { Since = since, Recipients = [.. state.Recipients], Capped = capped }
            };
            return (state, capped || state.Recipients.Count == 0 ? WatchdogAction.None : WatchdogAction.SendDown);
        }

        public static List<string> DownPending(WatchdogIncident incident) => incident.Recipients.Except(incident.DownSentTo).Except(incident.Rejected).ToList();

        /// <summary>The up email goes only to people who got the down email.</summary>
        public static List<string> UpPending(WatchdogIncident incident) => incident.DownSentTo.Except(incident.UpSentTo).Except(incident.Rejected).ToList();

        public static WatchdogState Closed(WatchdogState state) => state with { FailingSince = null, Incident = null };
    }

    /// <summary>Bound from the "Watchdog" section (env: Watchdog__ProbeUrls__0, Watchdog__StateFile, Watchdog__OnlyTo, Watchdog__OwnerEmail).</summary>
    public sealed class WatchdogOptions
    {
        /// <summary>Healthy only when every URL answers 2xx.</summary>
        public string[] ProbeUrls { get; set; } = [];
        public string StateFile { get; set; } = "/state/watchdog.json";
        /// <summary>For a manual test: email only this address. Empty means every verified user.</summary>
        public string? OnlyTo { get; set; }
        /// <summary>Gets the owner-only alerts about RabbitMQ (OwnerAlerts.cs). Empty turns that check off.</summary>
        public string? OwnerEmail { get; set; }
    }

    public enum WatchdogDeliveryKind { DownSent, UpSent, Rejected }

    /// <summary>What happened to one address: one line of the journal.</summary>
    public sealed record WatchdogDelivery(WatchdogDeliveryKind Kind, string To);

    /// <summary>
    /// Loads and atomically saves the state (temp file + rename). A missing or unreadable file means a clean state.
    /// While emails go out, each address is appended to a journal next to the file instead of rewriting the whole
    /// state; Load applies the journal and Save deletes it. Both files hold email addresses: only the owner may read them.
    /// </summary>
    public sealed class WatchdogStateFile(string path, ILogger logger)
    {
        private readonly string _journal = path + ".journal";

        public WatchdogState Load()
        {
            var state = LoadState();
            // A journal left by a crash between Save's rename and delete holds what the state already has: skipped here
            if (state.Incident is not { } incident || !File.Exists(_journal))
                return state;

            // An unreadable journal stops the run on purpose: without it, people who got the email would get it again
            var deliveries = File.ReadLines(_journal).Select(Parse).OfType<WatchdogDelivery>().ToLookup(d => d.Kind, d => d.To);
            return state with
            {
                Incident = incident with
                {
                    DownSentTo = [.. incident.DownSentTo.Union(deliveries[WatchdogDeliveryKind.DownSent])],
                    UpSentTo = [.. incident.UpSentTo.Union(deliveries[WatchdogDeliveryKind.UpSent])],
                    Rejected = [.. incident.Rejected.Union(deliveries[WatchdogDeliveryKind.Rejected])]
                }
            };
        }

        /// <summary>Records one delivery, so a crash or the job deadline right after it never emails that person again.</summary>
        public void Append(WatchdogDelivery delivery) => Write(_journal, FileMode.Append, JsonSerializer.Serialize(delivery) + "\n");

        /// <summary>Null for a line cut off by a crash.</summary>
        private static WatchdogDelivery? Parse(string line)
        {
            try
            {
                return JsonSerializer.Deserialize<WatchdogDelivery>(line);
            }
            catch (JsonException)
            {
                return null;
            }
        }

        private WatchdogState LoadState()
        {
            if (!File.Exists(path))
                return new WatchdogState();
            try
            {
                return JsonSerializer.Deserialize<WatchdogState>(File.ReadAllText(path)) ?? new WatchdogState();
            }
            catch (JsonException)
            {
                logger.LogWarning("Watchdog state file is unreadable; starting from a clean state");
                return new WatchdogState();
            }
        }

        public void Save(WatchdogState state)
        {
            Replace(path, JsonSerializer.Serialize(state));
            File.Delete(_journal);
        }

        /// <summary>Writes the whole file or nothing: temp file, then rename.</summary>
        internal static void Replace(string path, string text)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            var temp = path + ".tmp";
            File.Delete(temp); // the mode below only applies to a new file
            Write(temp, FileMode.CreateNew, text);
            File.Move(temp, path, overwrite: true);
        }

        private static void Write(string file, FileMode mode, string text)
        {
            var options = new FileStreamOptions { Mode = mode, Access = FileAccess.Write };
            if (!OperatingSystem.IsWindows())
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite; // 0600
            using var writer = new StreamWriter(file, options);
            writer.Write(text);
            writer.Flush();
            ((FileStream)writer.BaseStream).Flush(flushToDisk: true); // outages include power cuts
        }
    }

    /// <summary>One watchdog run: probe, refresh the recipients while healthy, decide, send, record every email.</summary>
    public sealed class WatchdogRunner(
        Func<CancellationToken, Task<bool>> probe,
        SplitzyContext db,
        IEmailService mailer,
        WatchdogStateFile store,
        WatchdogOptions options,
        ILogger logger)
    {
        /// <summary>Returns false when an email could not be sent (the rest are retried next run).</summary>
        public async Task<bool> RunOnceAsync(DateTime nowUtc, CancellationToken ct = default)
        {
            var state = store.Load();
            var healthy = await probe(ct);

            if (healthy)
            {
                try
                {
                    state = state with { Recipients = await LoadRecipientsAsync(ct) };
                }
                catch (Exception ex)
                {
                    logger.LogWarning("Watchdog could not refresh recipients; keeping {Count} cached ({Error})", state.Recipients.Count, ex.GetType().Name);
                }
            }

            (state, var action) = WatchdogPolicy.Decide(state, healthy, nowUtc);
            store.Save(state);
            logger.LogInformation("Watchdog: healthy={Healthy} action={Action}", healthy, action);
            if (action == WatchdogAction.None)
                return true;

            var down = action == WatchdogAction.SendDown;
            var incident = state.Incident!;
            var targets = down ? WatchdogPolicy.DownPending(incident) : WatchdogPolicy.UpPending(incident);
            var (subject, html) = down
                ? (ServiceDownTemplate.Subject, new ServiceDownTemplate().Build(incident.Since))
                : (ServiceUpTemplate.Subject, new ServiceUpTemplate().Build(incident.Since, incident.RecoveredAt ?? nowUtc));

            int sent = 0, rejected = 0;
            try
            {
                await mailer.SendToEachAsync(targets, subject, html, to =>
                {
                    store.Append(new WatchdogDelivery(down ? WatchdogDeliveryKind.DownSent : WatchdogDeliveryKind.UpSent, to));
                    sent++;
                    return Task.CompletedTask;
                }, to =>
                {
                    store.Append(new WatchdogDelivery(WatchdogDeliveryKind.Rejected, to));
                    rejected++;
                    return Task.CompletedTask;
                });
            }
            catch (Exception ex)
            {
                logger.LogError("Watchdog: {Action} sent to {Sent} of {Total}; the rest are retried next run ({Error})", action, sent, targets.Count, ex.GetType().Name);
                return false;
            }

            if (!down)
            {
                state = WatchdogPolicy.Closed(state);
                store.Save(state);
            }
            logger.LogInformation("Watchdog: {Action} sent to {Sent} recipients, {Rejected} refused", action, sent, rejected);
            return true;
        }

        /// <summary>One query, emails only. OnlyTo (manual test) replaces the list without touching the DB.</summary>
        // In production this runs as the Postgres role splitzy_watchdog, which can SELECT only email, is_registered and
        // is_email_verified on users. A new column here needs a matching GRANT (deploy/k8s/README.md), or production
        // refuses the query and the runner silently keeps its cached list. PostgresTests runs it with the GRANTs of that file.
        private async Task<List<string>> LoadRecipientsAsync(CancellationToken ct) =>
            string.IsNullOrWhiteSpace(options.OnlyTo)
                ? await db.Users.AsNoTracking().Where(u => u.IsRegistered && u.IsEmailVerified).Select(u => u.Email).ToListAsync(ct)
                : [options.OnlyTo.Trim()];
    }

    /// <summary>Entry point of `--watchdog`: a minimal generic host that is never started (no web server, queue or background services).</summary>
    public static class WatchdogProgram
    {
        private const string Argument = "--watchdog";

        public static bool IsWatchdog(string[] args) => args.Contains(Argument);

        public static void ConfigureServices(IServiceCollection services, IConfiguration config)
        {
            services.Configure<EmailSettings>(config.GetSection("Email"));
            services.Configure<AppSettings>(config.GetSection("App"));
            services.Configure<MessagingSettings>(config.GetSection("MessagingService"));
            services.Configure<WatchdogOptions>(config.GetSection("Watchdog"));
            services.AddSingleton<ISplitzyConfig, SplitzyConfig>();
            services.AddSingleton<IEmailService, EMailService>();
            services.AddDbContext<SplitzyContext>(o => o.UseNpgsql(config["Postgres:ConnectionString"]));
        }

        public static async Task<int> RunAsync(string[] args)
        {
            var builder = Host.CreateApplicationBuilder(args.Where(a => a != Argument).ToArray());
            builder.Logging.AddFilter("Microsoft.EntityFrameworkCore", LogLevel.Critical); // the runner logs a one-line warning instead
            ConfigureServices(builder.Services, builder.Configuration);
            using var host = builder.Build();

            var logger = host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Watchdog");
            var options = host.Services.GetRequiredService<IOptions<WatchdogOptions>>().Value;
            var app = host.Services.GetRequiredService<ISplitzyConfig>().App;
            if (!string.IsNullOrWhiteSpace(app.FrontendBaseUrl))
                EmailTemplateBase.SiteUrl = app.FrontendUrl("");

            // Fits the CronJob's activeDeadlineSeconds (50): probes 10 s, then sends
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(45));
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            using var scope = host.Services.CreateScope();
            var runner = new WatchdogRunner(
                ct => ProbeAsync(http, options.ProbeUrls, ct),
                scope.ServiceProvider.GetRequiredService<SplitzyContext>(),
                scope.ServiceProvider.GetRequiredService<IEmailService>(),
                new WatchdogStateFile(options.StateFile, logger),
                options,
                logger);

            var sent = await runner.RunOnceAsync(DateTime.UtcNow, cts.Token);
            // Afterwards and on its own, so that it can't change or delay the outage emails
            sent &= await CheckForOwnerAsync(host.Services, options, logger, cts.Token);
            return sent ? 0 : 1;
        }

        /// <summary>The owner-only RabbitMQ check. Off without Watchdog:OwnerEmail. False when an email could not be sent.</summary>
        public static async Task<bool> CheckForOwnerAsync(IServiceProvider services, WatchdogOptions options, ILogger logger, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(options.OwnerEmail))
                return true;

            var config = services.GetRequiredService<ISplitzyConfig>();
            var messaging = config.Messaging;
            if (string.IsNullOrWhiteSpace(messaging.HostName) || string.IsNullOrWhiteSpace(messaging.DeadLetterQueue))
            {
                logger.LogWarning("Owner check: off, MessagingService:HostName or MessagingService:DeadLetterQueue is not set");
                return true;
            }

            try
            {
                return await new OwnerAlertRunner(
                    token => QueueHealthCheck.CheckBrokerAsync(QueueHealthCheck.NewFactory(messaging), messaging, config.Push.Enabled, logger, token),
                    services.GetRequiredService<IEmailService>(), options.OwnerEmail.Trim(),
                    Path.Combine(Path.GetDirectoryName(Path.GetFullPath(options.StateFile))!, "owner-alerts.json"), logger)
                    .RunOnceAsync(DateTime.UtcNow, ct);
            }
            catch (Exception ex)
            {
                logger.LogError("Owner check failed ({Error})", ex.GetType().Name);
                return false;
            }
        }

        private static bool IsHttpUrl(string url) =>
            Uri.TryCreate(url, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

        /// <summary>Healthy when every URL answers 2xx; probed in parallel.</summary>
        public static async Task<bool> ProbeAsync(HttpClient http, IReadOnlyList<string> urls, CancellationToken ct)
        {
            if (urls.Count == 0)
                throw new InvalidOperationException("Watchdog:ProbeUrls is empty");
            if (urls.FirstOrDefault(u => !IsHttpUrl(u)) is { } invalid)
                throw new InvalidOperationException($"Watchdog:ProbeUrls must be http or https URLs, not '{invalid}'");

            var results = await Task.WhenAll(urls.Select(async url =>
            {
                try
                {
                    using var response = await http.GetAsync(url, ct);
                    return response.IsSuccessStatusCode;
                }
                catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
                {
                    return false;
                }
            }));
            return results.All(ok => ok);
        }
    }
}
