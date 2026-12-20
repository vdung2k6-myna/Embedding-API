using System.Text.Json.Serialization;

namespace Embedding.Api.Models;

/// <summary>
/// Standard error response model.
/// </summary>
public sealed record ErrorResponse
{
    /// <summary>
    /// The error message.
    /// </summary>
    [JsonPropertyName("error")]
    public required string Error { get; init; }

    /// <summary>
    /// Additional details about the error.
    /// </summary>
    [JsonPropertyName("details")]
    public string? Details { get; init; }

    /// <summary>
    /// The HTTP status code.
    /// </summary>
    [JsonPropertyName("statusCode")]
    public required int StatusCode { get; init; }
}
