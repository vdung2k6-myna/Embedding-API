# Embedding API

A high-performance ASP.NET Core API for generating text embeddings using Azure OpenAI, featuring advanced rate limiting, multi-pipeline architecture, and background job processing.

## Overview

The Embedding API provides REST endpoints for generating vector embeddings from text using Azure OpenAI's embedding models. It implements a sophisticated rate limiting and pipeline system to handle varying workloads and priorities efficiently.

## Features

- **Three Processing Pipelines**: Urgent (exclusive capacity), Standard (shared capacity), and Background (async with persistence)
- **Advanced Rate Limiting**: Predictive and reactive rate limiting with circuit breaker patterns
- **Background Job Processing**: Using Hangfire for async embedding jobs with status tracking
- **OpenTelemetry Support**: Distributed tracing and logging to OpenSearch
- **Health Checks**: Endpoint monitoring for service health
- **Swagger/OpenAPI**: Interactive API documentation
- **Hangfire Dashboard**: Job monitoring UI

## Architecture

```
┌─────────────────────────────────────────────────────────────────────┐
│                         Embedding API                               │
├─────────────────────────────────────────────────────────────────────┤
│  ┌──────────────┐  ┌──────────────┐  ┌──────────────────────────┐   │
│  │   /urgent    │  │  /standard   │  │      /background         │   │
│  │   (Urgent)   │  │  (Standard)  │  │     (Background)         │   │
│  └──────┬───────┘  └──────┬───────┘  └──────────┬───────────────┘   │
│         │                 │                     │                   │
│         ▼                 ▼                     ▼                   │
│  ┌──────────────────────────────────────────────────────────┐       │
│  │                 IEmbeddingOrchestrator                   │       │
│  └──────────────────────────────────────────────────────────┘       │
│         │                 │                    │                    │
│         ▼                 ▼                    ▼                    │
│  ┌───────────┐      ┌─────────────┐       ┌──────────────┐          │
│  │  Urgent   │      │ Standard    │       │  Hangfire    │          │
│  │ Pipeline  │      │ Pipeline    │       │   Queue      │          │
│  │(exclusive)│      │(preemptible)│       │(persistence) │          │
│  └────┬──────┘      └────┬────────┘       └──────┬───────┘          │
│       │                  │                       │                  │
│       └──────────────────┼───────────────────────┘                  │
│                          ▼                                          │
│              ┌─────────────────────┐                                │
│              │ AzureOpenAIService  │                                │
│              │  (Rate Limited)     │                                │
│              └─────────────────────┘                                │
└─────────────────────────────────────────────────────────────────────┘
```

## API Endpoints

| Method | Endpoint | Description | Pipeline |
|--------|----------|-------------|----------|
| POST | `/api/embeddings/urgent` | Generate embedding from search text | Urgent (exclusive) |
| POST | `/api/embeddings/standard` | Generate embedding from document content | Standard (preemptible) |
| POST | `/api/embeddings/background` | Create background embedding job | Background (async) |
| GET | `/api/jobs/{jobId}` | Get job status | - |
| GET | `/api/jobs/{jobId}/results` | Get job results | - |
| GET | `/api/embedding/health` | Health check | - |

### POST /api/embeddings/urgent

Generate embedding from search text using the **Urgent pipeline** (exclusive capacity, fails immediately on timeout).

**Request:**
```json
{
  "text": "Your search text here",
  "timeoutSeconds": 30
}
```

**Response:**
```json
{
  "embeddings": [
    {
      "embedding": [0.023, -0.045, ...],
      "content": "Your search text here",
      "tokenCount": 12
    }
  ],
  "processingTimeMs": 245,
  "totalChunks": 1,
  "completedChunks": 1
}
```

### POST /api/embeddings/standard

Generate embedding from document content using the **Standard pipeline** (shared capacity, preemptible).

**Request:**
```json
{
  "content": "Document content to embed",
  "sectionHeader": "Introduction",
  "chunkIndex": 0,
  "pageNumbers": [1, 2],
  "timeoutSeconds": 60
}
```

**Response:**
```json
{
  "embeddings": [
    {
      "embedding": [0.023, -0.045, ...],
      "content": "Document content to embed",
      "tokenCount": 24,
      "sectionHeader": "Introduction",
      "chunkIndex": 0,
      "pageNumbers": [1, 2]
    }
  ],
  "processingTimeMs": 312,
  "totalChunks": 1,
  "completedChunks": 1
}
```

### POST /api/embeddings/background

Create a background embedding job. Returns immediately with a job ID for polling.

**Request:**
```json
{
  "content": "Document content to embed",
  "sectionHeader": "Introduction",
  "chunkIndex": 0,
  "pageNumbers": [1, 2]
}
```

**Response:**
```json
{
  "jobId": "abc123",
  "statusUrl": "/api/jobs/abc123",
  "state": "Pending"
}
```

### GET /api/jobs/{jobId}

Get the status of a background job.

**Response:**
```json
{
  "jobId": "abc123",
  "state": "Running",
  "totalChunks": 10,
  "completedChunks": 5,
  "progressPercentage": 50.0,
  "createdAt": "2025-01-15T10:30:00Z",
  "startedAt": "2025-01-15T10:30:05Z",
  "estimatedCompletionAt": "2025-01-15T10:35:00Z"
}
```

### GET /api/jobs/{jobId}/results

Get the results of a completed background job.

## Pipeline Characteristics

| Pipeline | Use Case | Capacity | Preemptible | Timeout Behavior |
|----------|----------|----------|-------------|------------------|
| **Urgent** | Search queries, real-time requests | Exclusive (dedicated workers) | No | Fails immediately on timeout |
| **Standard** | Document processing, indexing | Shared | Yes | Can be preempted by urgent jobs |
| **Background** | Bulk processing, imports | Persistent storage | N/A | Runs until completion |

## Getting Started

### Prerequisites

- .NET 10 SDK
- SQL Server or LocalDB (for Hangfire persistence)
- Azure OpenAI service **OR** Ollama (local embeddings)

### Embedding Providers

The API supports multiple embedding providers via a unified interface:

| Provider | Use Case | Dimensions | Quality |
|----------|----------|------------|---------|
| **Azure OpenAI** | Production | 3072 (text-embedding-3-large) | State-of-the-art |
| **Ollama (MXBAI)** | Local development | 1024 (mxbai-embed-large) | Excellent (SOTA on MTEB) |

Switch providers via configuration (see `EmbeddingService` below).

### Configuration

The API uses the following configuration sections in `appsettings.json`:

#### Embedding Service (Provider Selection)
```json
{
  "EmbeddingService": {
    "Provider": "ollama",
    "Azure": {
      "Endpoint": "https://your-resource.openai.azure.com/",
      "DeploymentName": "text-embedding-3-large",
      "ApiKey": "your-api-key",
      "OutputDimensions": 3072
    },
    "Ollama": {
      "Endpoint": "http://localhost:11434",
      "Model": "mxbai-embed-large",
      "OutputDimensions": 1024,
      "TimeoutSeconds": 60
    }
  }
}
```

Set `Provider` to `"azure"` or `"ollama"`. See the Ollama documentation at https://ollama.com for local setup instructions.

#### Rate Limiting
```json
{
  "RateLimiting": {
    "RateLimiterMode": "Predictive",
    "Strategy": "Hybrid",
    "RequestsPerMinute": 900,
    "TokensPerMinute": 150000,
    "BatchSize": 16,
    "MaxConcurrency": 5,
    "UseMockEmbeddingService": false
  }
}
```

#### OpenTelemetry
```json
{
  "OpenTelemetry": {
    "ServiceName": "embedding-api",
    "OtlpEndpoint": "http://localhost:4318/v1/traces",
    "OtlpProtocol": "HttpProtobuf",
    "SamplingRatio": 0.1
  }
}
```

### Running Locally

1. Clone the repository
2. Configure your `appsettings.Development.json` with Azure OpenAI credentials or set `UseMockEmbeddingService: true`
3. Ensure SQL Server LocalDB is running (for Hangfire)
4. Run the application:
   ```bash
   dotnet run --project Embedding.Api
   ```

### Development Mode

When running in development mode (`ASPNETCORE_ENVIRONMENT=Development`):
- Swagger UI is available at `/swagger`
- Hangfire Dashboard is available at `/hangfire` (no authentication)
- Mock embedding service can be enabled for testing

### Production Mode

In production:
- Swagger is disabled
- Hangfire Dashboard requires authentication (configure `HangfireDashboardAuthorizationFilter`)
- Use real Azure OpenAI service

## Error Responses

All endpoints return a standard error response:

```json
{
  "error": "Error message",
  "details": "Additional details",
  "statusCode": 400
}
```

Common HTTP status codes:
- `400` - Bad Request (invalid input)
- `404` - Not Found (job not found)
- `408` - Request Timeout (embedding generation timed out)
- `503` - Service Unavailable (job preempted or service unavailable)

## Observability

### Health Checks

The `/api/embedding/health` endpoint returns:
```json
{
  "status": "healthy"
}
```

### OpenTelemetry

The API exports traces and logs to an OTLP-compatible backend (e.g., OpenSearch). Traced operations include:
- Embedding requests
- Rate limiting decisions
- Pipeline processing
- Background job execution

Trace sources:
- `Embedding.Orchestrator`
- `Embedding.Pipeline`
- `Embedding.RateLimit`
- `Embedding.Preemption`
- `Embedding.Background`

### Hangfire Dashboard

Monitor background jobs at `/hangfire`:
- View job queue
- Retry failed jobs
- Check job history
- Monitor processing times

## Project Structure

```
Embedding.Api/
├── Configuration/
│   ├── EndpointServiceExtensions.cs    # DI registration
│   ├── HangfireDashboardAuthorization.cs # Dashboard auth
│   └── OpenTelemetryOptions.cs         # Telemetry config
├── Endpoints/
│   └── EmbeddingEndpoints.cs           # API route definitions
├── Middleware/
│   └── GlobalExceptionHandlingMiddleware.cs
├── Models/
│   ├── CreateDocumentEmbeddingRequest.cs
│   ├── CreateSearchEmbeddingRequest.cs
│   ├── CreateJobResponse.cs
│   ├── EmbeddingResponse.cs
│   ├── EmbeddingResult.cs
│   ├── JobStatusResponse.cs
│   └── ErrorResponse.cs
├── Utils/
│   └── TokenEstimator.cs                 # Token count estimation
├── appsettings.json
├── appsettings.Development.json
└── Program.cs
```

## Dependencies

- `Azure.AI.OpenAI` - Azure OpenAI SDK
- `Swashbuckle.AspNetCore` - Swagger/OpenAPI
- `Hangfire.AspNetCore` - Background job processing
- `OpenTelemetry.*` - Observability and tracing
- `AzureOpenAiRateLimiting.Core` - Core rate limiting and orchestration (internal project)

## License

See the [LICENSE](LICENSE) file for details.
