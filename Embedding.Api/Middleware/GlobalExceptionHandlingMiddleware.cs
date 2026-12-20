using Embedding.Api.Models;
using System.Text.Json;
using Microsoft.AspNetCore.Http;

namespace Embedding.Api.Middleware;

/// <summary>
/// Middleware for handling exceptions globally.
/// </summary>
public sealed class GlobalExceptionHandlingMiddleware : IMiddleware
{
    private readonly ILogger<GlobalExceptionHandlingMiddleware> _logger;

    public GlobalExceptionHandlingMiddleware(
        ILogger<GlobalExceptionHandlingMiddleware> logger)
    {
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context, RequestDelegate next)
    {
        try
        {
            await next(context);
        }
        catch (ArgumentException ex)
        {
            _logger.LogWarning(ex, "Validation error occurred");
            await WriteErrorResponseAsync(context, 400, ex.Message);
        }
        catch (InvalidOperationException ex)
        {
            _logger.LogError(ex, "Service unavailable");
            await WriteErrorResponseAsync(context, 503, ex.Message);
        }
        catch (TimeoutException ex)
        {
            _logger.LogWarning(ex, "Request timed out");
            await WriteErrorResponseAsync(context, 408, ex.Message);
        }
        catch (OperationCanceledException ex)
        {
            _logger.LogWarning(ex, "Request was canceled");
            await WriteErrorResponseAsync(context, 408, "Request timed out or was canceled");
        }
        catch (BadHttpRequestException ex)
        {
            _logger.LogWarning(ex, "Bad HTTP request");
            await WriteErrorResponseAsync(context, 400, $"Request error: {ex.Message}");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unhandled exception occurred");
            await WriteErrorResponseAsync(context, 500, $"An unexpected error occurred: {ex.Message}");
        }
    }

    private static async Task WriteErrorResponseAsync(
        HttpContext context,
        int statusCode,
        string message)
    {
        context.Response.StatusCode = statusCode;
        context.Response.ContentType = "application/json";

        var response = new ErrorResponse
        {
            Error = message,
            StatusCode = statusCode
        };

        await context.Response.WriteAsJsonAsync(response);
    }
}
