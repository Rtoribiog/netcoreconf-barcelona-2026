using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Azure.Core.Diagnostics;
using System.Diagnostics.Tracing;
using OpenTelemetry.Resources;
using OpenTelemetry.Logs;
using OpenTelemetry.Trace;
using System.Diagnostics;
using Monitoring.Options;
using Monitoring.Demos;
using Monitoring;
using Microsoft.ApplicationInsights;

using var azureSdkListener = AzureEventSourceListener.CreateConsoleLogger(EventLevel.Informational);


using var host = Host.CreateDefaultBuilder(args)
    .ConfigureHostConfiguration(configHost =>
    {
        var currentDirectory = Directory.GetCurrentDirectory();
        configHost.SetBasePath(currentDirectory);
        configHost.AddJsonFile("hostsettings.json", optional: false);
        configHost.AddCommandLine(args);
    })
    .ConfigureServices((hostContext, services) =>
    {
        var configuration = hostContext.Configuration;

        services.AddOptions();
        services.AddOptions<OpenAiOptions>()
            .Bind(configuration.GetSection(OpenAiOptions.SettingsSectionName));

        services.AddSingleton<IDemo, AzureMonitorDemo>();

        services.AddApplicationInsightsTelemetryWorkerService(options =>
        {
            options.ConnectionString = configuration["ApplicationInsights:ConnectionString"];
            options.SamplingRatio = 1.0f;
            // The pinned exporter's log filter does not recognize .NET 10's additional RandomTraceId flag.
            options.EnableTraceBasedLogsSampler = false;
        });
        services.AddLogging(logging =>
        {
            logging.AddConsole();
            logging.AddFilter<OpenTelemetryLoggerProvider>("Microsoft.ApplicationInsights.TelemetryClient", LogLevel.Information);
            logging.AddFilter<OpenTelemetryLoggerProvider>("Monitoring", LogLevel.Information);
        });

        services.AddOpenTelemetry()
            .ConfigureResource(r => r.AddService(
                serviceName: Telemetry.ActivitySourceName,
                serviceVersion: "1.0.0"))
                .WithTracing(tracing =>
                {
                    tracing
                        // Your own ActivitySource spans (optional but recommended)
                        .AddSource(Telemetry.ActivitySourceName)

                        // Captures Azure SDK activities (many Azure SDKs emit Activity sources under "Azure.*")
                        .AddSource("Azure.*")

                        // Print spans to console
                        .AddConsoleExporter();
                });

        services.AddHttpClient();
    })
    .Build();

try
{
    await host.StartAsync();

    using var scope = host.Services.CreateScope();
    var demo = scope.ServiceProvider.GetRequiredService<IDemo>();

    using var root = Telemetry.ActivitySource.StartActivity($"Demo: {demo.Name}", ActivityKind.Server);
    root?.SetTag("demo.name", demo.Name);

    await demo.RunAsync(CancellationToken.None);
}
finally
{
    try
    {
        using var flushTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var telemetry = host.Services.GetRequiredService<TelemetryClient>();
        if (!await telemetry.FlushAsync(flushTimeout.Token))
        {
            throw new InvalidOperationException("Application Insights telemetry could not be flushed before shutdown.");
        }
    }
    finally
    {
        await host.StopAsync();
    }
}
