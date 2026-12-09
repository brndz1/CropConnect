using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.ServiceDiscovery;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;

namespace Microsoft.Extensions.Hosting;

// Adds common Aspire services: service discovery, resilience, health checks, and OpenTelemetry.
// This project should be referenced by each service project in your solution.
// To learn more about using this project, see https://aka.ms/aspire/service-defaults
public static class Extensions
{
    // Readiness: every registered check (the database, RabbitMQ...) must pass before the service gets traffic.
    public const string ReadinessEndpointPath = "/health/ready";

    // Liveness: only the checks tagged "live" (the process answers), so an outage of a dependency does not make
    // the orchestrator restart a service that is fine.
    public const string LivenessEndpointPath = "/health/live";

    private const string HealthPathPrefix = "/health";

    public static TBuilder AddServiceDefaults<TBuilder>(this TBuilder builder) where TBuilder : IHostApplicationBuilder
    {
        builder.ConfigureOpenTelemetry();

        builder.AddDefaultHealthChecks();

        // Stateless services: ASP.NET Core would otherwise write a Data Protection key ring to the container's disk
        // (~/.aspnet/DataProtection-Keys) and lose it with the pod. No service protects data with it (the tokens
        // are JWTs signed with Auth's RSA key, one-time links are stored in the databases), so the keys only live
        // in memory and nothing is written to the container's file system.
        builder.Services.AddDataProtection().UseEphemeralDataProtectionProvider();

        // Its warnings at startup only say that the keys are not persisted, which is the intent here.
        builder.Logging.AddFilter("Microsoft.AspNetCore.DataProtection", LogLevel.Error);

        builder.Services.AddServiceDiscovery();

        // Kubernetes: each service has a headless Service whose DNS name lists every ready replica. Resolving it
        // here spreads the gRPC calls over the replicas one call at a time; through a ClusterIP, a long-lived
        // HTTP/2 connection would keep every call on the same pod.
        if (builder.Configuration.GetValue<bool>("ServiceDiscovery:UseDns"))
        {
            builder.Services.AddDnsServiceEndpointProvider(options =>
            {
                options.DefaultRefreshPeriod = TimeSpan.FromSeconds(10);
                options.ShouldApplyHostNameMetadata = _ => true;
            });
        }

        builder.Services.ConfigureHttpClientDefaults(http =>
        {
            // Turn on resilience by default, but only retry safe (idempotent) methods. Every gRPC call is an
            // HTTP POST, and a retry after a dropped connection could run it twice (e.g. create the same order).
            http.AddStandardResilienceHandler(options => options.Retry.DisableForUnsafeHttpMethods());

            // Turn on service discovery by default
            http.AddServiceDiscovery();
        });

        // Uncomment the following to restrict the allowed schemes for service discovery.
        // builder.Services.Configure<ServiceDiscoveryOptions>(options =>
        // {
        //     options.AllowedSchemes = ["https"];
        // });

        return builder;
    }

    public static TBuilder ConfigureOpenTelemetry<TBuilder>(this TBuilder builder) where TBuilder : IHostApplicationBuilder
    {
        builder.Logging.AddOpenTelemetry(logging =>
        {
            logging.IncludeFormattedMessage = true;
            logging.IncludeScopes = true;
        });

        builder.Services.AddOpenTelemetry()
            .WithMetrics(metrics =>
            {
                metrics.AddAspNetCoreInstrumentation()
                    .AddHttpClientInstrumentation()
                    .AddRuntimeInstrumentation()
                    .AddMeter("Npgsql");
            })
            .WithTracing(tracing =>
            {
                tracing.AddSource(builder.Environment.ApplicationName)
                    // Database commands (Npgsql) and RabbitMQ publish/consume, so a trace follows a request
                    // through PostgreSQL and the message broker, not only across HTTP and gRPC calls.
                    .AddSource("Npgsql")
                    .AddSource("RabbitMQ.Client.Publisher", "RabbitMQ.Client.Subscriber")
                    .AddAspNetCoreInstrumentation(tracing =>
                        // Exclude health check requests (/health/live and /health/ready) from tracing
                        tracing.Filter = context => !context.Request.Path.StartsWithSegments(HealthPathPrefix)
                    )
                    // Uncomment the following line to enable gRPC instrumentation (requires the OpenTelemetry.Instrumentation.GrpcNetClient package)
                    //.AddGrpcClientInstrumentation()
                    .AddHttpClientInstrumentation();
            });

        builder.AddOpenTelemetryExporters();

        return builder;
    }

    private static TBuilder AddOpenTelemetryExporters<TBuilder>(this TBuilder builder) where TBuilder : IHostApplicationBuilder
    {
        var useOtlpExporter = !string.IsNullOrWhiteSpace(builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"]);

        if (useOtlpExporter)
        {
            builder.Services.AddOpenTelemetry().UseOtlpExporter();
        }

        // Uncomment the following lines to enable the Azure Monitor exporter (requires the Azure.Monitor.OpenTelemetry.AspNetCore package)
        //if (!string.IsNullOrEmpty(builder.Configuration["APPLICATIONINSIGHTS_CONNECTION_STRING"]))
        //{
        //    builder.Services.AddOpenTelemetry()
        //       .UseAzureMonitor();
        //}

        return builder;
    }

    public static TBuilder AddDefaultHealthChecks<TBuilder>(this TBuilder builder) where TBuilder : IHostApplicationBuilder
    {
        builder.Services.AddHealthChecks()
            // Add a default liveness check to ensure app is responsive
            .AddCheck("self", () => HealthCheckResult.Healthy(), ["live"]);

        return builder;
    }

    public static WebApplication MapDefaultEndpoints(this WebApplication app)
    {
        // Mapped in every environment, so Docker and orchestrators can tell when a service is ready.
        // The response is only the overall status (Healthy/Unhealthy), never the individual checks or their errors.

        app.MapHealthChecks(ReadinessEndpointPath);
        app.MapHealthChecks(LivenessEndpointPath, new HealthCheckOptions
        {
            Predicate = r => r.Tags.Contains("live")
        });

        return app;
    }
}
