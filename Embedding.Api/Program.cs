using System.Text.Json.Serialization;
using Embedding.Api.Configuration;
using Embedding.Api.Endpoints;
using Embedding.Api.Middleware;
using Hangfire;
using Hangfire.Dashboard;
using OpenTelemetry.Exporter;
using OpenTelemetry.Logs;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

var builder = WebApplication.CreateBuilder(args);

// Configure JSON options for minimal APIs
builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase;
    options.SerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;
});

// Add Swagger
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    options.SwaggerDoc("v1", new()
    {
        Title = "Embedding API",
        Version = "v1",
        Description = "API for generating embeddings using Azure OpenAI"
    });
});

// Add health checks
builder.Services.AddHealthChecks();

// Add HTTP request/response logging
builder.Services.AddHttpLogging(options =>
{
    options.LoggingFields = Microsoft.AspNetCore.HttpLogging.HttpLoggingFields.RequestPropertiesAndHeaders
        | Microsoft.AspNetCore.HttpLogging.HttpLoggingFields.ResponsePropertiesAndHeaders;
});

// Register Core services with EmbeddingOrchestrator
builder.Services.AddEmbeddingEndpoints(builder.Configuration);

// Register middleware
builder.Services.AddSingleton<GlobalExceptionHandlingMiddleware>();
builder.Services.AddSingleton<CorrelationIdMiddleware>();

// Configure OpenTelemetry
builder.Services.AddOpenTelemetry()
    .WithTracing(tracing =>
    {
        var openTelemetryConfig = builder.Configuration.GetSection("OpenTelemetry").Get<OpenTelemetryOptions>()
            ?? new OpenTelemetryOptions();

        tracing
            .AddAspNetCoreInstrumentation()
            .AddHttpClientInstrumentation()
            .AddSqlClientInstrumentation()
            .AddSource("Embedding.Orchestrator")
            .AddSource("Embedding.Pipeline")
            .AddSource("Embedding.RateLimit")
            .AddSource("Embedding.Preemption")
            .AddSource("Embedding.Background")
            .SetResourceBuilder(ResourceBuilder.CreateDefault()
                .AddService(
                    serviceName: openTelemetryConfig.ServiceName,
                    serviceVersion: openTelemetryConfig.ServiceVersion)
                .AddAttributes(openTelemetryConfig.ResourceAttributes
                    .Select(kvp => new KeyValuePair<string, object>(kvp.Key, kvp.Value))
                    .ToArray()))
            .AddOtlpExporter(options =>
            {
                options.Endpoint = new Uri(openTelemetryConfig.OtlpEndpoint);
                options.Protocol = openTelemetryConfig.OtlpProtocol?.ToLower() == "grpc"
                    ? OtlpExportProtocol.Grpc
                    : OtlpExportProtocol.HttpProtobuf;
            });
    });

// Configure OpenTelemetry Logging
builder.Logging.AddOpenTelemetry(logging =>
{
    var openTelemetryConfig = builder.Configuration.GetSection("OpenTelemetry").Get<OpenTelemetryOptions>()
        ?? new OpenTelemetryOptions();

    logging.SetResourceBuilder(ResourceBuilder.CreateDefault()
        .AddService(
            serviceName: openTelemetryConfig.ServiceName,
            serviceVersion: openTelemetryConfig.ServiceVersion));

    // OTLP logs endpoint (replace /v1/traces with /v1/logs)
    var logsEndpoint = openTelemetryConfig.OtlpEndpoint.Replace("/v1/traces", "/v1/logs");
    logging.AddOtlpExporter(options =>
    {
        options.Endpoint = new Uri(logsEndpoint);
        options.Protocol = openTelemetryConfig.OtlpProtocol?.ToLower() == "grpc"
            ? OtlpExportProtocol.Grpc
            : OtlpExportProtocol.HttpProtobuf;
    });
});

var app = builder.Build();

// Configure the HTTP request pipeline
if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI(options =>
    {
        options.SwaggerEndpoint("/swagger/v1/swagger.json", "Embedding API v1");
        options.RoutePrefix = "swagger";
    });

    // Hangfire Dashboard - Development (no authentication required)
    app.UseHangfireDashboard("/hangfire", new DashboardOptions
    {
        DashboardTitle = "Embedding Background Jobs",
        Authorization = new[] { new AllowAllDashboardAuthorizationFilter() }
    });
}
else
{
    // Hangfire Dashboard - Production (requires authentication)
    // For production, configure with proper authentication
    app.UseHangfireDashboard("/hangfire", new DashboardOptions
    {
        DashboardTitle = "Embedding Background Jobs",
        Authorization = new[] { new AllowAllDashboardAuthorizationFilter() }
        // TODO: Replace with proper authentication for production
        // Authorization = new[] { new HangfireDashboardAuthorizationFilter() }
    });
}

// Correlation ID must be first so all downstream logs are scoped
app.UseMiddleware<CorrelationIdMiddleware>();

// HTTP logging after correlation so request logs include scoped context
app.UseHttpLogging();

app.UseMiddleware<GlobalExceptionHandlingMiddleware>();

app.UseHttpsRedirection();

// Map embedding endpoints
app.MapEmbeddingEndpoints();

// Map health checks endpoint
app.MapHealthChecks("/api/embedding/health", new()
{
    ResponseWriter = async (context, report) =>
    {
        var result = new { Status = report.Status.ToString().ToLowerInvariant() };
        await context.Response.WriteAsJsonAsync(result);
    }
});

app.Run();
