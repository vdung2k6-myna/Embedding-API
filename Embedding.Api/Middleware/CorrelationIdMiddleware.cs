using System.Collections.ObjectModel;

namespace Embedding.Api.Middleware;

/// <summary>
/// Middleware that adds a correlation/request ID to the logger scope for every request.
/// This ensures all logs emitted during a request are tagged with a consistent identifier.
/// </summary>
public sealed class CorrelationIdMiddleware : IMiddleware
{
    private readonly ILogger<CorrelationIdMiddleware> _logger;

    public CorrelationIdMiddleware(ILogger<CorrelationIdMiddleware> logger)
    {
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context, RequestDelegate next)
    {
        var requestId = context.TraceIdentifier;

        using (_logger.BeginScope(new ReadOnlyDictionary<string, object>(
            new Dictionary<string, object>
            {
                ["RequestId"] = requestId,
                ["RequestPath"] = context.Request.Path,
                ["RequestMethod"] = context.Request.Method
            })))
        {
            await next(context);
        }
    }
}
