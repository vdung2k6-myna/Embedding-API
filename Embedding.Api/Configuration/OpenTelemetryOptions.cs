namespace Embedding.Api.Configuration;

/// <summary>
/// Configuration options for OpenTelemetry.
/// </summary>
public sealed class OpenTelemetryOptions
{
    /// <summary>
    /// Service name for trace identification.
    /// </summary>
    public string ServiceName { get; set; } = "embedding-api";

    /// <summary>
    /// Service version.
    /// </summary>
    public string ServiceVersion { get; set; } = "1.0.0";

    /// <summary>
    /// OpenSearch OTLP HTTP endpoint.
    /// </summary>
    public string OtlpEndpoint { get; set; } = "http://localhost:4318/v1/traces";

    /// <summary>
    /// OTLP protocol: HttpProtobuf or Grpc.
    /// </summary>
    public string OtlpProtocol { get; set; } = "HttpProtobuf";

    /// <summary>
    /// Trace sampling ratio (1.0 = 100%, 0.1 = 10%).
    /// </summary>
    public double SamplingRatio { get; set; } = 1.0;

    /// <summary>
    /// Max spans per batch.
    /// </summary>
    public int BatchSize { get; set; } = 512;

    /// <summary>
    /// Export interval in seconds.
    /// </summary>
    public int ExportIntervalSeconds { get; set; } = 5;

    /// <summary>
    /// Resource attributes for all traces.
    /// </summary>
    public Dictionary<string, string> ResourceAttributes { get; set; } = new();
}
