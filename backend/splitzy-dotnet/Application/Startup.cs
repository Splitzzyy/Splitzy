using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi;
using Middleware.APM;
using Serilog;
using Serilog.Context;
using splitzy_dotnet.Extensions;
using splitzy_dotnet.Models;
using splitzy_dotnet.Services;
using splitzy_dotnet.Services.BackgroundServices;
using splitzy_dotnet.Services.Interfaces;
using splitzy_dotnet.Services.Push;
using System.Reflection;
using System.Security.Claims;
using System.Text;
using System.Threading.RateLimiting;

namespace splitzy_dotnet.Application
{
    public class Startup
    {
        private readonly IConfiguration _config;
        private readonly IWebHostEnvironment _env;

        public Startup(IConfiguration config, IWebHostEnvironment env)
        {
            _config = config;
            _env = env;
        }

        /// <summary>
        /// Takes the client IP and scheme from X-Forwarded-For/-Proto only when the request comes from a private
        /// network (the ingress or reverse proxy in front of the API). A client that reaches the API directly
        /// cannot pick its own IP, which the rate limits are keyed on.
        /// </summary>
        // ponytail: trusts every private network; list the proxy's exact address if one ever sits on a public IP
        public static void ConfigureForwardedHeaders(ForwardedHeadersOptions options)
        {
            options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
            foreach (var network in new[]
                     {
                         // The middleware matches IPv4-mapped addresses (::ffff:10.x) against these as well
                         "10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16", "fc00::/7"
                     })
            {
                options.KnownIPNetworks.Add(System.Net.IPNetwork.Parse(network));
            }
        }

        /// <summary>
        /// The client IP for logs: the address UseForwardedHeaders resolved. Never the raw X-Forwarded-For header,
        /// which still holds whatever the client sent on top of what the trusted proxy appended.
        /// </summary>
        public static string ClientIp(HttpContext context) =>
            context.Connection.RemoteIpAddress?.ToString() ?? "unknown";

        /// <summary>
        /// Stops the start when a signing key is missing, a placeholder or shorter than HS256 needs (32 bytes), or when
        /// both keys are the same (a password-reset token must not be signed like an access token). The key of invite
        /// links is optional, but follows the same rules when it is set.
        /// </summary>
        public static void ValidateSigningKeys(string? jwtKey, string? otpJwtKey, string? inviteLinksKey = null)
        {
            // The placeholders in appsettings.json are shorter than 32 bytes, so the length check covers them
            static bool Usable(string? key) => !string.IsNullOrWhiteSpace(key) && Encoding.UTF8.GetByteCount(key) >= 32;

            if (!Usable(jwtKey) || !Usable(otpJwtKey) || jwtKey == otpJwtKey)
                throw new InvalidOperationException(
                    "Jwt:Key and OtpJwt:Key must both be set to different secrets of at least 32 bytes.");

            if (!string.IsNullOrEmpty(inviteLinksKey) && (!Usable(inviteLinksKey) || inviteLinksKey == jwtKey || inviteLinksKey == otpJwtKey))
                throw new InvalidOperationException(
                    "InviteLinks:Key must be a secret of at least 32 bytes that differs from Jwt:Key and OtpJwt:Key, or not be set.");
        }

        /// <summary>The client's correlation id when it is short and plain enough to log and echo, else a new one.</summary>
        public static string ResolveCorrelationId(string? header) =>
            header is { Length: > 0 and <= 64 } && header.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-')
                ? header
                : Guid.NewGuid().ToString();

        /// <summary>Swagger, everywhere except Production.</summary>
        public static void UseApiDocs(WebApplication app)
        {
            if (app.Environment.IsProduction())
                return;

            app.UseSwagger();
            app.UseSwaggerUI();
        }

        /// <summary>Rate limit policies, named in the controllers' [EnableRateLimiting] attributes.</summary>
        public static void ConfigureRateLimits(RateLimiterOptions options)
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

            // Auth endpoints: counted per client IP, so busy clients don't use up everyone else's quota
            options.AddPolicy("global", context => PerClientIp(context, 100));

            // Login, password reset, verification: strict, against password guessing
            options.AddPolicy("login", context => PerClientIp(context, 5));

            // Token refresh: every signed-in client calls it, so looser than login
            options.AddPolicy("refresh", context => PerClientIp(context, 30));

            // Uptime monitors: apart from the auth endpoints, so neither uses up the other's quota
            options.AddPolicy("health", context => PerClientIp(context, 30));

            // Per signed-in user (the access token's NameIdentifier; set only for a validated token), else per IP.
            // The prefixes keep a user id and an IP out of each other's bucket.
            options.AddPolicy("per-user", context =>
            {
                var userId = context.User.FindFirstValue(ClaimTypes.NameIdentifier);
                var key = userId is not null ? $"user:{userId}" : $"ip:{context.Connection.RemoteIpAddress}";

                return RateLimitPartition.GetFixedWindowLimiter(
                    key,
                    _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = 60,
                        Window = TimeSpan.FromMinutes(1),
                        QueueLimit = 0
                    });
            });
        }

        /// <summary>
        /// A fixed one-minute window per client IP (the real client IP: UseForwardedHeaders runs first).
        /// </summary>
        private static RateLimitPartition<string> PerClientIp(HttpContext context, int permitLimit) =>
            RateLimitPartition.GetFixedWindowLimiter(
                context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = permitLimit,
                    Window = TimeSpan.FromMinutes(1),
                    QueueLimit = 0
                });

        // ============================
        // Configure Services
        // ============================
        public void ConfigureServices(IServiceCollection services)
        {
            if (!_env.IsDevelopment())
                ValidateSigningKeys(_config["Jwt:Key"], _config["OtpJwt:Key"], _config["InviteLinks:Key"]);

            services.AddControllers().AddJsonOptions(options => options.JsonSerializerOptions.Converters.Add(new StorableTextConverter()));
            services.AddMemoryCache();

            // ============================
            // Forwarded Headers (fixes ClientIp showing ::1 behind nginx/proxy)
            // ============================
            services.Configure<ForwardedHeadersOptions>(ConfigureForwardedHeaders);

            // Core services
            services.AddScoped<IEmailService, EMailService>();
            services.AddSingleton<IMessageProducer, RabbitMqProducer>();
            services.AddScoped<IJWTService, JWTService>();
            services.AddScoped<IRefreshTokenCleanupService, RefreshTokenCleanupService>();
            services.AddHostedService<EmailConsumer>();
            services.AddHostedService<RefreshTokenBackgroundCleanupService>();

            // Config bindings
            services.Configure<GoogleSettings>(_config.GetSection("Google"));
            services.Configure<JwtSettings>(_config.GetSection("Jwt"));
            services.Configure<OtpJwtSettings>(_config.GetSection("OtpJwt"));
            services.Configure<InviteLinkSettings>(_config.GetSection("InviteLinks"));
            services.Configure<EmailSettings>(_config.GetSection("Email"));
            services.Configure<MessagingSettings>(_config.GetSection("MessagingService"));
            services.Configure<AppSettings>(_config.GetSection("App"));
            services.Configure<PushSettings>(_config.GetSection("Push"));

            var appSettings = _config.GetSection("App").Get<AppSettings>();
            if (string.IsNullOrWhiteSpace(appSettings?.FrontendBaseUrl))
                throw new InvalidOperationException("Configuration value 'App:FrontendBaseUrl' is required.");
            var allowedOrigins = appSettings.AllowedOrigins
                .Where(o => !string.IsNullOrWhiteSpace(o))
                .Select(o => o.TrimEnd('/'))
                .ToArray();

            // Email templates are created with `new` throughout the code base, so give them the site URL once here.
            splitzy_dotnet.Templates.EmailTemplateBase.SiteUrl = appSettings.FrontendUrl("");

            // Push notifications (FCM). Controllers always queue through the notifier, which does nothing while
            // push is disabled; the sending side only exists when it is enabled.
            services.AddSingleton<IPushNotifier, PushNotifier>();
            var pushSettings = _config.GetSection("Push").Get<PushSettings>() ?? new PushSettings();
            if (pushSettings.Enabled)
            {
                if (string.IsNullOrWhiteSpace(pushSettings.ProjectId) || !File.Exists(pushSettings.CredentialsFile))
                    throw new InvalidOperationException(
                        "Push:Enabled requires Push:ProjectId and an existing Push:CredentialsFile.");

                services.AddSingleton<IFcmAccessTokenSource, GoogleFcmAccessTokenSource>();
                services.AddHttpClient<IFcmSender, FcmSender>(client => client.Timeout = TimeSpan.FromSeconds(15));
                services.AddScoped<PushDispatcher>();
                services.AddHostedService<PushConsumer>();
            }

            // ============================
            // MW Instrumentation
            // ============================
            var mwSettings = _config.GetSection("MW").Get<MWSettings>();
            if (mwSettings is not null)
            {
                Environment.SetEnvironmentVariable("MW_API_KEY", mwSettings.ApiKey);
                Environment.SetEnvironmentVariable("MW_TARGET", mwSettings.TargetUrl);
            }
            services.ConfigureMWInstrumentation(_config);

            services.AddSingleton<ISplitzyConfig, SplitzyConfig>();

            // Auth
            services.AddAuthentication(options =>
            {
                options.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
                options.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
            })
            .AddJwtBearer(options =>
            {
                options.Events = new JwtBearerEvents
                {
                    OnAuthenticationFailed = ctx =>
                    {
                        // Structured log instead of Console.WriteLine
                        Log.Warning("JWT authentication failed for {RequestPath}: {ErrorMessage}",
                            ctx.HttpContext.Request.Path,
                            ctx.Exception.Message);
                        return Task.CompletedTask;
                    },
                    OnTokenValidated = async ctx =>
                    {
                        var services = ctx.HttpContext.RequestServices;
                        if (await SessionRevocation.IsRevokedAsync(ctx.Principal!, services.GetRequiredService<SplitzyContext>(),
                                services.GetRequiredService<IMemoryCache>()))
                        {
                            ctx.Fail("The session was revoked");
                            return;
                        }

                        var userId = ctx.Principal?.FindFirstValue(ClaimTypes.NameIdentifier)
                                  ?? ctx.Principal?.FindFirstValue("sub")
                                  ?? "unknown";
                        Log.Debug("JWT token validated for UserId={UserId} on {RequestPath}",
                            userId,
                            ctx.HttpContext.Request.Path);
                    }
                };
            });

            services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
                .Configure<ISplitzyConfig>((options, config) =>
                    options.TokenValidationParameters = new TokenValidationParameters
                    {
                        ValidateIssuer = true,
                        ValidateAudience = true,
                        ValidateLifetime = true,
                        ValidateIssuerSigningKey = true,

                        ValidIssuer = config.Jwt.Issuer,
                        ValidAudience = config.Jwt.Audience,

                        IssuerSigningKey = new SymmetricSecurityKey(
                            Encoding.UTF8.GetBytes(config.Jwt.Key)
                        ),

                        ClockSkew = TimeSpan.Zero
                    });

            services.AddAuthorization(options =>
            {
                options.DefaultPolicy =
                    new AuthorizationPolicyBuilder()
                        .AddAuthenticationSchemes(JwtBearerDefaults.AuthenticationScheme)
                        .RequireAuthenticatedUser()
                        .Build();
            });

            // Swagger
            services.AddEndpointsApiExplorer();
            services.AddSwaggerGen(c =>
            {
                var xmlFile = $"{Assembly.GetExecutingAssembly().GetName().Name}.xml";
                c.IncludeXmlComments(Path.Combine(AppContext.BaseDirectory, xmlFile));

                c.SwaggerDoc("v1", new OpenApiInfo
                {
                    Title = "Splitzy API",
                    Version = "v1",
                    Description = "Splitzy API with JWT Authentication"
                });

                c.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
                {
                    Name = "Authorization",
                    Type = SecuritySchemeType.ApiKey,
                    Scheme = "Bearer",
                    BearerFormat = "JWT",
                    In = ParameterLocation.Header,
                    Description = "Bearer {your JWT token}"
                });

                c.AddSecurityRequirement(document => new OpenApiSecurityRequirement
                {
                    [new OpenApiSecuritySchemeReference("Bearer", document)] = []
                });
            });

            // CORS
            services.AddCors(options =>
            {
                options.AddPolicy("AllowFrontend", policy =>
                {
                    policy.WithOrigins(allowedOrigins)
                        .AllowAnyMethod()
                        .AllowAnyHeader()
                        .AllowCredentials();
                });
            });

            // Rate Limiting
            services.AddRateLimiter(ConfigureRateLimits);

            // DB
            services.AddDbContext<SplitzyContext>(options =>
            {
                var cs = _config["Postgres:ConnectionString"];
                if (string.IsNullOrWhiteSpace(cs))
                    throw new InvalidOperationException("Postgres connection string missing");

                options.UseNpgsql(cs);
            });

            services.AddHealthChecks()
                    .AddDbContextCheck<SplitzyContext>("postgres")
                    .AddCheck<QueueHealthCheck>(QueueHealthCheck.Name);
            services.AddSingleton<QueueHealthCheck>(); // one for all requests: it keeps its last answer

            if (_env.IsDevelopment())
            {
                services.AddMiniProfiler();
            }
        }

        // ============================
        // Configure Middleware
        // ============================
        public void Configure(WebApplication app)
        {
            // ============================
            // 1. Forwarded Headers — must be FIRST
            //    Fixes ClientIp showing ::1 behind nginx/reverse proxy
            // ============================
            app.UseForwardedHeaders();

            // ============================
            // 2. Exception Handler — catches unhandled exceptions
            //    Now with structured logging to middleware.io
            // ============================
            app.UseExceptionHandler(errorApp =>
            {
                errorApp.Run(async context =>
                {
                    var feature = context.Features.Get<IExceptionHandlerFeature>();
                    var exception = feature?.Error;

                    var userId = context.User?.FindFirstValue(ClaimTypes.NameIdentifier)
                              ?? context.User?.FindFirstValue("sub")
                              ?? "anonymous";

                    // Structured error log — all fields searchable in middleware.io
                    Log.Error(exception,
                        "Unhandled {ExceptionType} on {RequestMethod} {RequestPath} by UserId={UserId}",
                        exception?.GetType().Name,
                        context.Request.Method,
                        context.Request.Path,
                        userId);

                    var problem = new ProblemDetails
                    {
                        Type = "https://httpstatuses.com/500",
                        Title = "An unexpected error occurred",
                        Status = StatusCodes.Status500InternalServerError,
                        Detail = app.Environment.IsDevelopment()
                            ? exception?.Message
                            : "An internal server error occurred",
                        Instance = context.Request.Path
                    };

                    context.Response.StatusCode = problem.Status!.Value;
                    context.Response.ContentType = "application/problem+json";
                    await context.Response.WriteAsJsonAsync(problem);
                });
            });

            // ============================
            // 3. Correlation ID middleware
            //    Reads X-Correlation-Id header (if safe) or generates one,
            //    pushes into Serilog LogContext for every log in the request
            // ============================
            app.Use(async (context, next) =>
            {
                var correlationId = ResolveCorrelationId(context.Request.Headers["X-Correlation-Id"].FirstOrDefault());

                context.Response.Headers["X-Correlation-Id"] = correlationId;

                using (LogContext.PushProperty("CorrelationId", correlationId))
                {
                    await next();
                }
            });

            // ============================
            // 4. Authentication & Authorization
            //    Must run BEFORE LogEnrichmentMiddleware so context.User is populated
            // ============================

            // Outdated Android builds get 426 before anything else, so they see the update screen, not a 401
            app.UseAndroidVersionGate();
            if (Currency.Unknown(app.Configuration) is { Count: > 0 } unknown)
                app.Logger.LogWarning("{ConfigKey} has unknown currencies, which are ignored: {Unknown}", Currency.ConfigKey, unknown);

            app.UseCors("AllowFrontend");
            app.UseAuthentication();
            app.UseAuthorization();

            // ============================
            // 5. Serilog Request Logging
            //    EnrichDiagnosticContext runs AFTER auth, so UserId is always real
            //    This replaces LogEnrichmentMiddleware for request-scoped properties
            // ============================
            app.UseSerilogRequestLogging(options =>
            {
                options.MessageTemplate =
                    "HTTP {RequestMethod} {RequestPath} responded {StatusCode} in {Elapsed:0.0000} ms";

                options.EnrichDiagnosticContext = (diagnosticContext, httpContext) =>
                {
                    // User identity — populated because UseAuthentication ran first
                    var userId = httpContext.User?.FindFirstValue(ClaimTypes.NameIdentifier)
                              ?? httpContext.User?.FindFirstValue("sub")
                              ?? "anonymous";

                    var clientIp = ClientIp(httpContext);

                    diagnosticContext.Set("UserId", userId);
                    diagnosticContext.Set("ClientIp", clientIp);
                    diagnosticContext.Set("UserAgent", httpContext.Request.Headers["User-Agent"].FirstOrDefault() ?? "unknown");
                    diagnosticContext.Set("RequestHost", httpContext.Request.Host.Value);
                    diagnosticContext.Set("RequestScheme", httpContext.Request.Scheme);
                    diagnosticContext.Set("ContentType", httpContext.Request.ContentType ?? "none");
                };
            });

            // ============================
            // 6. Remaining middleware pipeline
            // ============================
            app.UseStatusCodePages();
            UseApiDocs(app);
            app.UseHttpsRedirection();
            app.UseRateLimiter();

            if (app.Environment.IsDevelopment())
            {
                app.UseMiniProfiler();
            }

            // Kubernetes asks /health, uptime monitors outside ask /api/health (nginx forwards only /api/*). The queues are
            // apart: the site works without them, and restarting the API wouldn't help. The answers are one word, never cached.
            var apiAndDatabase = new HealthCheckOptions { Predicate = check => check.Name != QueueHealthCheck.Name };
            app.MapHealthChecks("/health", apiAndDatabase).DisableRateLimiting();
            app.MapHealthChecks("/api/health", apiAndDatabase).RequireRateLimiting("health");
            app.MapHealthChecks("/api/health/queues", new HealthCheckOptions { Predicate = check => check.Name == QueueHealthCheck.Name })
                .RequireRateLimiting("health");
            app.MapControllers();

            if (string.IsNullOrWhiteSpace(_config["InviteLinks:Key"]))
                app.Logger.LogWarning("InviteLinks:Key is not set: group invite links are made with Jwt:Key, so changing that key replaces them");

            // ============================
            // 7. Auto DB Migration
            // ============================
            using (var scope = app.Services.CreateScope())
            {
                try
                {
                    var db = scope.ServiceProvider.GetRequiredService<SplitzyContext>();
                    db.Database.Migrate();
                }
                catch (Exception ex)
                {
                    var logger = scope.ServiceProvider.GetRequiredService<ILogger<Program>>();
                    logger.LogCritical(ex, "Database migration failed on startup");
                    throw;
                }

                try
                {
                    var added = scope.ServiceProvider.GetRequiredService<SplitzyContext>().BackfillExpensePayers();
                    if (added > 0)
                        scope.ServiceProvider.GetRequiredService<ILogger<Program>>()
                            .LogWarning("Added payer rows to {Count} expenses written by an older API", added);
                }
                catch (Exception ex)
                {
                    // Not fatal: another replica may have added the same rows; the next start retries
                    scope.ServiceProvider.GetRequiredService<ILogger<Program>>()
                        .LogError(ex, "Backfilling expense payers failed on startup");
                }

                try
                {
                    var logger = scope.ServiceProvider.GetRequiredService<ILogger<Program>>();
                    var repaired = scope.ServiceProvider.GetRequiredService<SplitzyContext>()
                        .RepairSplitRemainders(logger).GetAwaiter().GetResult();
                    if (repaired > 0)
                        logger.LogWarning("Repaired split rounding (#200) on {Count} expenses saved by an older API", repaired);
                }
                catch (Exception ex)
                {
                    // Not fatal: each expense is repaired in its own transaction; the next start picks up the rest
                    scope.ServiceProvider.GetRequiredService<ILogger<Program>>()
                        .LogError(ex, "Repairing split rounding failed on startup");
                }
            }
        }
    }
}