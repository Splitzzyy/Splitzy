using Middleware.APM;
using Serilog;
using Serilog.Events;
using Serilog.Sinks.OpenTelemetry;
using splitzy_dotnet.Application;
using splitzy_dotnet.Services;

// OPS-4: the outage watchdog (a CronJob) runs one check with the same image and exits; it never builds the API host
if (WatchdogProgram.IsWatchdog(args))
{
    Environment.ExitCode = await WatchdogProgram.RunAsync(args);
    return;
}

try
{
    var builder = WebApplication.CreateBuilder(args);

    // ============================
    // Serilog bootstrap logger
    // ============================
    var loggerConfiguration = new LoggerConfiguration()
        .MinimumLevel.Override("Microsoft", LogEventLevel.Warning)
        .MinimumLevel.Override("Microsoft.AspNetCore", LogEventLevel.Warning)
        .Enrich.FromLogContext()
        .Enrich.WithEnvironmentName()
        .Enrich.WithMachineName()           // adds MachineName
        .Enrich.WithProcessId()             // adds ProcessId
        .Enrich.WithProcessName()           // adds ProcessName
        .Enrich.WithThreadId()
        .WriteTo.Console(
            outputTemplate:
            "[{Timestamp:HH:mm:ss} {Level:u3}] {CorrelationId} {Message:lj}{NewLine}{Exception}");

    if (LogSinks.FilePath(builder.Configuration, builder.Environment) is { } logFile)
    {
        loggerConfiguration.WriteTo.File(
            path: logFile,
            rollingInterval: RollingInterval.Day,
            retainedFileCountLimit: 14,
            shared: true);
    }

    if (LogSinks.OpenTelemetry(builder.Configuration) is { } otel)
    {
        loggerConfiguration.WriteTo.OpenTelemetry(options =>
        {
            options.Endpoint = otel.Endpoint;
            options.Protocol = OtlpProtocol.HttpProtobuf;
            options.Headers = new Dictionary<string, string>
            {
                ["Authorization"] = $"Bearer {otel.ApiKey}"
            };
            options.ResourceAttributes = new Dictionary<string, object>
            {
                ["service.name"] = otel.ServiceName
            };
        });
    }

    Log.Logger = loggerConfiguration.CreateLogger();

    // Replace default logging with Serilog
    builder.Host.UseSerilog();

    Log.Information("Environment: {EnvironmentName}", builder.Environment.EnvironmentName);

    // ============================
    // Startup.cs integration
    // ============================
    var startup = new Startup(builder.Configuration, builder.Environment);
    startup.ConfigureServices(builder.Services);

    var app = builder.Build();

    Logger.Init(app.Services.GetRequiredService<ILoggerFactory>());

    startup.Configure(app);

    Logger.LogInformation("Starting Splitzy API...");

    app.Run();
}
catch (Exception ex) when (ex is not HostAbortedException && ex.Source != "Microsoft.EntityFrameworkCore.Design")
{
    Log.Fatal(ex, "Application terminated unexpectedly");
}
finally
{
    Log.CloseAndFlush();
}
