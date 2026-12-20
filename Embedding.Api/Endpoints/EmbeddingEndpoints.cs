using AzureOpenAiRateLimiting.Core.Models;
using AzureOpenAiRateLimiting.Core.Orchestrator;
using AzureOpenAiRateLimiting.Core.Services;
using Embedding.Api.Models;
using Embedding.Api.Utils;
using Microsoft.AspNetCore.Mvc;

namespace Embedding.Api.Endpoints;

/// <summary>
/// Extension methods for registering embedding API endpoints.
/// </summary>
public static class EmbeddingEndpoints
{
    /// <summary>
    /// Maps embedding API endpoints to the route builder.
    /// </summary>
    public static IEndpointRouteBuilder MapEmbeddingEndpoints(this IEndpointRouteBuilder app)
    {
        // POST /api/embeddings/urgent - Generate embedding from search text (Urgent pipeline)
        app.MapPost("/api/embeddings/urgent", async (
            [FromBody] CreateSearchEmbeddingRequest request,
            HttpContext httpContext,
            CancellationToken cancellationToken) =>
        {
            // Validate input
            if (string.IsNullOrWhiteSpace(request.Text))
            {
                return Results.BadRequest(new ErrorResponse
                {
                    Error = "Search text is required",
                    StatusCode = 400
                });
            }

            var stopwatch = System.Diagnostics.Stopwatch.StartNew();

            try
            {
                // Get orchestrator from DI
                var orchestrator = httpContext.RequestServices.GetRequiredService<IEmbeddingOrchestrator>();

                // Create DocumentChunk from search text
                var tokenCount = TokenEstimator.EstimateTokens(request.Text);
                var chunks = new List<DocumentChunk>
                {
                    new()
                    {
                        Content = request.Text.Trim(),
                        ChunkIndex = 0,
                        TokenCount = tokenCount
                    }
                };

                // Submit via Urgent pipeline (high priority, preempts standard jobs, fails immediately on timeout)
                var timeout = TimeSpan.FromSeconds(request.TimeoutSeconds ?? 30);
                var embeddedChunks = await orchestrator.SubmitUrgentAsync(chunks, timeout, cancellationToken);

                stopwatch.Stop();

                // Map to response
                var embeddings = embeddedChunks.Select(c => new EmbeddingResult
                {
                    Embedding = c.Embedding.ToArray(),
                    Content = c.Content,
                    TokenCount = c.TokenCount
                }).ToList();

                var response = new EmbeddingResponse
                {
                    Embeddings = embeddings,
                    ProcessingTimeMs = stopwatch.ElapsedMilliseconds,
                    TotalChunks = chunks.Count,
                    CompletedChunks = embeddings.Count
                };

                return Results.Ok(response);
            }
            catch (TimeoutException)
            {
                stopwatch.Stop();
                return Results.Json(new ErrorResponse
                {
                    Error = "Embedding generation timed out",
                    Details = $"The request exceeded the timeout of {request.TimeoutSeconds ?? 30} seconds",
                    StatusCode = 408
                }, statusCode: 408);
            }
            catch (PreemptionException ex)
            {
                stopwatch.Stop();
                return Results.Json(new ErrorResponse
                {
                    Error = "Job was preempted",
                    Details = ex.Message,
                    StatusCode = 503
                }, statusCode: 503);
            }
        })
        .WithName("CreateUrgentEmbedding")
        .WithSummary("Generate urgent embedding from search text")
        .WithDescription("Creates a vector embedding for the provided search text using Azure OpenAI or Ollama. Uses Urgent pipeline (high priority, preempts standard jobs, fails immediately on timeout).")
        .Produces<EmbeddingResponse>(StatusCodes.Status200OK)
        .Produces<ErrorResponse>(StatusCodes.Status400BadRequest)
        .Produces<ErrorResponse>(StatusCodes.Status408RequestTimeout)
        .Produces<ErrorResponse>(StatusCodes.Status503ServiceUnavailable);

        // POST /api/embeddings/standard - Generate embedding from document content (Standard pipeline)
        app.MapPost("/api/embeddings/standard", async (
            [FromBody] CreateDocumentEmbeddingRequest request,
            HttpContext httpContext,
            CancellationToken cancellationToken) =>
        {
            // Validate input
            if (string.IsNullOrWhiteSpace(request.Content))
            {
                return Results.BadRequest(new ErrorResponse
                {
                    Error = "Document content is required",
                    StatusCode = 400
                });
            }

            var stopwatch = System.Diagnostics.Stopwatch.StartNew();

            try
            {
                // Get orchestrator from DI
                var orchestrator = httpContext.RequestServices.GetRequiredService<IEmbeddingOrchestrator>();

                // Create DocumentChunk from document content
                var tokenCount = TokenEstimator.EstimateTokens(request.Content);
                var chunks = new List<DocumentChunk>
                {
                    new()
                    {
                        Content = request.Content.Trim(),
                        SectionHeader = request.SectionHeader,
                        ChunkIndex = request.ChunkIndex ?? 0,
                        PageNumbers = request.PageNumbers ?? [],
                        TokenCount = tokenCount
                    }
                };

                // Submit via Standard pipeline (shared capacity, preemptible)
                var timeout = TimeSpan.FromSeconds(request.TimeoutSeconds ?? 60);
                var embeddedChunks = await orchestrator.SubmitStandardAsync(chunks, timeout, cancellationToken);

                stopwatch.Stop();

                // Map to response with metadata preserved
                var embeddings = embeddedChunks.Select(c => new EmbeddingResult
                {
                    Embedding = c.Embedding.ToArray(),
                    Content = c.Content,
                    TokenCount = c.TokenCount,
                    SectionHeader = c.SectionHeader,
                    ChunkIndex = c.ChunkIndex,
                    PageNumbers = c.PageNumbers?.ToList() ?? []
                }).ToList();

                var response = new EmbeddingResponse
                {
                    Embeddings = embeddings,
                    ProcessingTimeMs = stopwatch.ElapsedMilliseconds,
                    TotalChunks = chunks.Count,
                    CompletedChunks = embeddings.Count
                };

                return Results.Ok(response);
            }
            catch (TimeoutException)
            {
                stopwatch.Stop();
                return Results.Json(new ErrorResponse
                {
                    Error = "Embedding generation timed out",
                    Details = $"The request exceeded the timeout of {request.TimeoutSeconds ?? 60} seconds",
                    StatusCode = 408
                }, statusCode: 408);
            }
            catch (PreemptionException ex)
            {
                stopwatch.Stop();
                return Results.Json(new ErrorResponse
                {
                    Error = "Job was preempted",
                    Details = ex.Message,
                    StatusCode = 503
                }, statusCode: 503);
            }
        })
        .WithName("CreateStandardEmbedding")
        .WithSummary("Generate standard embedding from document content")
        .WithDescription("Creates a vector embedding for the provided document content using Azure OpenAI or Ollama. Uses Standard pipeline (shared capacity, preemptible). For high priority, use POST /api/embeddings/urgent.")
        .Produces<EmbeddingResponse>(StatusCodes.Status200OK)
        .Produces<ErrorResponse>(StatusCodes.Status400BadRequest)
        .Produces<ErrorResponse>(StatusCodes.Status408RequestTimeout)
        .Produces<ErrorResponse>(StatusCodes.Status503ServiceUnavailable);

        // POST /api/embeddings/background - Background embedding with persistence
        app.MapPost("/api/embeddings/background", async (
            [FromBody] CreateDocumentEmbeddingRequest request,
            HttpContext httpContext,
            CancellationToken cancellationToken) =>
        {
            // Validate input
            if (string.IsNullOrWhiteSpace(request.Content))
            {
                return Results.BadRequest(new ErrorResponse
                {
                    Error = "Document content is required",
                    StatusCode = 400
                });
            }

            // Get orchestrator from DI
            var orchestrator = httpContext.RequestServices.GetRequiredService<IEmbeddingOrchestrator>();

            // Create DocumentChunk from document content (same as /standard but for background)
            var tokenCount = TokenEstimator.EstimateTokens(request.Content);
            var chunks = new List<DocumentChunk>
            {
                new()
                {
                    Content = request.Content.Trim(),
                    SectionHeader = request.SectionHeader,
                    ChunkIndex = request.ChunkIndex ?? 0,
                    PageNumbers = request.PageNumbers ?? [],
                    TokenCount = tokenCount
                }
            };

            // Submit background job (returns immediately, timeout is ignored)
            var jobId = await orchestrator.SubmitBackgroundAsync(chunks, cancellationToken);

            var response = new CreateJobResponse
            {
                JobId = jobId,
                StatusUrl = $"/api/jobs/{jobId}",
                State = "Pending"
            };

            return Results.Accepted($"/api/jobs/{jobId}", response);
        })
        .WithName("CreateBackgroundEmbedding")
        .WithSummary("Background embedding with persistence")
        .WithDescription("Creates a background job for embedding generation. Returns immediately with job ID for polling. Timeout field is ignored - background jobs run until completion.")
        .Produces<CreateJobResponse>(StatusCodes.Status202Accepted)
        .Produces<ErrorResponse>(StatusCodes.Status400BadRequest);

        // GET /api/jobs/{jobId} - Get job status
        app.MapGet("/api/jobs/{jobId}", async (
            string jobId,
            HttpContext httpContext,
            CancellationToken cancellationToken) =>
        {
            // Get orchestrator from DI
            var orchestrator = httpContext.RequestServices.GetRequiredService<IEmbeddingOrchestrator>();

            // Get job status
            var status = await orchestrator.GetJobStatusAsync(jobId, cancellationToken);

            if (status == null)
            {
                return Results.NotFound(new ErrorResponse
                {
                    Error = "Job not found",
                    StatusCode = 404
                });
            }

            var response = new JobStatusResponse
            {
                JobId = status.Id,
                State = status.State,
                TotalChunks = status.TotalChunks,
                CompletedChunks = status.CompletedChunks,
                ProgressPercentage = status.ProgressPercentage,
                CreatedAt = status.CreatedAt,
                StartedAt = status.StartedAt,
                EstimatedCompletionAt = status.EstimatedCompletionAt
            };

            return Results.Ok(response);
        })
        .WithName("GetJobStatus")
        .WithSummary("Get job status")
        .WithDescription("Returns the current status of a background embedding job.")
        .Produces<JobStatusResponse>(StatusCodes.Status200OK)
        .Produces<ErrorResponse>(StatusCodes.Status404NotFound);

        // GET /api/jobs/{jobId}/results - Get job results
        app.MapGet("/api/jobs/{jobId}/results", async (
            string jobId,
            HttpContext httpContext,
            CancellationToken cancellationToken) =>
        {
            // Get orchestrator from DI
            var orchestrator = httpContext.RequestServices.GetRequiredService<IEmbeddingOrchestrator>();

            // Get job status first
            var status = await orchestrator.GetJobStatusAsync(jobId, cancellationToken);

            if (status == null)
            {
                return Results.NotFound(new ErrorResponse
                {
                    Error = "Job not found",
                    StatusCode = 404
                });
            }

            // Check if job is completed
            if (status.State != JobState.Completed)
            {
                return Results.BadRequest(new ErrorResponse
                {
                    Error = "Job not complete",
                    Details = $"Job is in {status.State} state. Results only available when state is Completed.",
                    StatusCode = 400
                });
            }

            // Get results
            var results = await orchestrator.GetJobResultsAsync(jobId, cancellationToken);

            if (results == null)
            {
                return Results.NotFound(new ErrorResponse
                {
                    Error = "Results not found",
                    StatusCode = 404
                });
            }

            // Map to response
            var embeddings = results.Select(c => new EmbeddingResult
            {
                Embedding = c.Embedding.ToArray(),
                Content = c.Content,
                TokenCount = c.TokenCount,
                SectionHeader = c.SectionHeader,
                ChunkIndex = c.ChunkIndex
            }).ToList();

            var response = new EmbeddingResponse
            {
                Embeddings = embeddings,
                TotalChunks = status.TotalChunks,
                CompletedChunks = results.Count
            };

            return Results.Ok(response);
        })
        .WithName("GetJobResults")
        .WithSummary("Get job results")
        .WithDescription("Returns the embeddings for a completed background job.")
        .Produces<EmbeddingResponse>(StatusCodes.Status200OK)
        .Produces<ErrorResponse>(StatusCodes.Status400BadRequest)
        .Produces<ErrorResponse>(StatusCodes.Status404NotFound);

        return app;
    }
}
