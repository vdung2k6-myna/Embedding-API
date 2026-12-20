# Azure OpenAI Rate Limiting Core

A high-performance .NET library for generating embeddings using Azure OpenAI with intelligent rate limiting, resilience, and job prioritization.

## Overview

This library provides a hybrid embedding orchestration system supporting three job types:

```
┌────────────────────────────────────────────────────────────────────────┐
│                     Hybrid Embedding Orchestrator                      │
├────────────────────────────────────────────────────────────────────────┤
│                                                                        │
│  ┌──────────────┐    ┌──────────────┐    ┌──────────────────┐          │
│  │    Urgent    │    │   Standard   │    │   Background     │          │
│  │   Pipeline   │    │   Pipeline   │    │   (Hangfire)     │          │
│  │              │    │              │    │                  │          │
│  │ • Exclusive  │    │ • Shared     │    │ • Persistent     │          │
│  │   capacity   │    │   capacity   │    │ • Resumable      │          │
│  │ • Eager      │    │ • Preemptible│    │ • Long-running   │          │
│  │   cancel     │    │              │    │                  │          │
│  └──────┬───────┘    └──────┬───────┘    └────────┬─────────┘          │
│         │                   │                     │                    │
│         └───────────────────┼─────────────────────┘                    │
│                             │                                          │
│                             ▼                                          │
│                   ┌────────────────────┐                               │
│                   │   IRateLimiter     │                               │
│                   │ (Shared across     │                               │
│                   │  all pipelines)    │                               │
│                   └────────┬───────────┘                               │
│                            │                                           │
│                            ▼                                           │
│                   ┌────────────────────┐                               │
│                   │ Embedding Service  │                               │
│                   │ (Azure OpenAI)     │                               │
│                   └────────────────────┘                               │
│                                                                        │
└────────────────────────────────────────────────────────────────────────┘
```

**Key Features:**
- **Urgent Jobs**: Exclusive capacity, immediate timeout enforcement
- **Standard Jobs**: Shared capacity, preemptible by Urgent jobs
- **Background Jobs**: Persistent via Hangfire/SQL Server, resumable after restart
- **Shared Rate Limiting**: `System.Threading.RateLimiting` for TPM/RPM limits
- **Circuit Breaker**: Polly for resilience

## Components

### HybridEmbeddingOrchestrator

Entry point for all embedding jobs. Routes to appropriate pipeline based on job type.

```csharp
public interface IEmbeddingOrchestrator
{
    // Urgent: High priority, exclusive capacity, fails immediately on timeout
    Task<IReadOnlyList<EmbeddedChunk>> SubmitUrgentAsync(
        IReadOnlyList<DocumentChunk> chunks,
        TimeSpan deadline,
        CancellationToken cancellationToken = default);

    // Standard: Normal priority, shared capacity, preemptible
    Task<IReadOnlyList<EmbeddedChunk>> SubmitStandardAsync(
        IReadOnlyList<DocumentChunk> chunks,
        TimeSpan deadline,
        CancellationToken cancellationToken = default);

    // Background: Persistent, no timeout, resumable
    Task<string> SubmitBackgroundAsync(
        IReadOnlyList<DocumentChunk> chunks,
        CancellationToken cancellationToken = default);

    // Status and results for background jobs
    Task<JobStatus?> GetJobStatusAsync(string jobId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<EmbeddedChunk>?> GetJobResultsAsync(string jobId, CancellationToken cancellationToken = default);
}
```

### PreemptionManager

Coordinates capacity between Urgent and Standard/Background jobs.

```csharp
public class PreemptionManager
{
    public Reservation ReserveUrgentCapacity();  // IDisposable pattern
    public CancellationToken PreemptionToken { get; }
    public bool IsPreemptionActive { get; }
}
```

### UrgentPipeline

Processes high-priority jobs with exclusive capacity.

- `Channel<ChunkBatch>` for queuing
- `ActionBlock` with `MaxDegreeOfParallelism=1`
- Eager cancellation via `CancellationToken.Register`
- Rate limit lease before Azure calls

### StandardPipeline

Processes normal-priority jobs with shared capacity.

- `Channel<ChunkBatch>` for queuing
- `ActionBlock` with configurable parallelism
- Preemption token checked at batch boundaries
- Throws `PreemptionException` when preempted

### BackgroundEmbeddingJob (Hangfire)

Long-running jobs with persistence and resume capability.

- SQL Server storage via Hangfire
- Checkpoint every 100 chunks
- Resumable after application restart
- Results stored with configurable TTL

### EmbeddingRateLimiter

Shared rate limiter using `System.Threading.RateLimiting`:

- **TPM (Tokens Per Minute)**: Token bucket for token-based limiting
- **RPM (Requests Per Minute)**: Sliding window for request-based limiting

```csharp
public interface IRateLimiter
{
    Task<TimeSpan> AcquireAsync(int tokenCount, CancellationToken cancellationToken = default);
    double GetAvailableTokens();
    double GetAvailableRequests();
}
```

### IJobStateStore

Persistent storage for background job state.

```csharp
public interface IJobStateStore
{
    Task<string> CreateAsync(IReadOnlyList<DocumentChunk> chunks, CancellationToken cancellationToken = default);
    Task SaveAsync(BackgroundJobState state, CancellationToken cancellationToken = default);
    Task<BackgroundJobState?> GetAsync(string jobId, CancellationToken cancellationToken = default);
    Task MarkCompleteAsync(string jobId, IReadOnlyList<EmbeddedChunk> results, CancellationToken cancellationToken = default);
    Task<JobStatusInfo?> GetStatusAsync(string jobId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<EmbeddedChunk>?> GetResultsAsync(string jobId, CancellationToken cancellationToken = default);
}
```

Implementations:
- `SqlServerJobStateStore` - Production persistence with JSON columns
- `InMemoryJobStateStore` - Development/testing

## Configuration

```csharp
// appsettings.json
{
  "ConnectionStrings": {
    "Hangfire": "Server=(localdb)\\MSSQLLocalDB;Database=EmbeddingHangfire_Dev;Trusted_Connection=True;"
  },
  "AzureOpenAI": {
    "Endpoint": "https://your-resource.openai.azure.com/",
    "ApiKey": "your-api-key",
    "EmbeddingDeploymentName": "text-embedding-3-large"
  },
  "RateLimiting": {
    "RateLimiterMode": "Predictive",  // or "Reactive"
    "TokensPerMinute": 150000,
    "RequestsPerMinute": 900,
    "BatchSize": 16,
    "MaxConcurrency": 5,
    "UseMockEmbeddingService": false
  },
  "Resilience": {
    "MaxRetryAttempts": 5,
    "CircuitBreakerThreshold": 5,
    "CircuitBreakerBreakDurationSeconds": 30
  }
}
```

## Usage

### Basic Setup

```csharp
services.AddAzureOpenAiRateLimiting(configuration);
services.AddHangfireServices(configuration);
```

### Submitting Urgent Jobs

```csharp
var orchestrator = serviceProvider.GetRequiredService<IEmbeddingOrchestrator>();

// High priority, exclusive capacity, 30-second deadline
var results = await orchestrator.SubmitUrgentAsync(
    chunks,
    TimeSpan.FromSeconds(30),
    cancellationToken);
```

### Submitting Standard Jobs

```csharp
// Normal priority, shared capacity, preemptible
var results = await orchestrator.SubmitStandardAsync(
    chunks,
    TimeSpan.FromSeconds(60),
    cancellationToken);
```

### Submitting Background Jobs

```csharp
// Returns immediately with job ID
var jobId = await orchestrator.SubmitBackgroundAsync(chunks, cancellationToken);

// Poll for status
var status = await orchestrator.GetJobStatusAsync(jobId);

// Get results when completed
if (status?.State == JobState.Completed)
{
    var results = await orchestrator.GetJobResultsAsync(jobId);
}
```

### Monitoring

```csharp
var monitor = serviceProvider.GetRequiredService<ICapacityMonitor>();

Console.WriteLine($"Remaining TPM: {monitor.RemainingTpm}");
Console.WriteLine($"Remaining RPM: {monitor.RemainingRpm}");
Console.WriteLine($"Rate Limiter Mode: {monitor.RateLimiterMode}");
```

## Database Schema

### EmbeddingJobStates Table

```sql
CREATE TABLE EmbeddingJobStates (
    JobId NVARCHAR(50) NOT NULL PRIMARY KEY,
    [State] INT NOT NULL DEFAULT 0,  -- 0=Pending, 1=Running, 2=Paused, 3=Completed, 4=Failed
    CreatedAt DATETIME2 NOT NULL DEFAULT GETUTCDATE(),
    StartedAt DATETIME2 NULL,
    CompletedAt DATETIME2 NULL,
    UpdatedAt DATETIME2 NULL,
    TotalChunks INT NOT NULL DEFAULT 0,
    CompletedChunks INT NOT NULL DEFAULT 0,
    FailedChunks INT NOT NULL DEFAULT 0,
    PendingChunksJson NVARCHAR(MAX) NULL,      -- JSON array
    CompletedResultsJson NVARCHAR(MAX) NULL,   -- JSON array
    FailureReason NVARCHAR(MAX) NULL
);

CREATE INDEX IX_EmbeddingJobStates_State ON EmbeddingJobStates([State]);
CREATE INDEX IX_EmbeddingJobStates_CreatedAt ON EmbeddingJobStates(CreatedAt);
```

Hangfire tables are created automatically.

## Thread Safety

All components are thread-safe:

| Component | Thread Safety Mechanism |
|-----------|------------------------|
| `HybridEmbeddingOrchestrator` | Scoped service, no shared state |
| `PreemptionManager` | `Interlocked` operations |
| `UrgentPipeline` | `Channel` + `ActionBlock` |
| `StandardPipeline` | `Channel` + `ActionBlock` |
| `EmbeddingRateLimiter` | `PartitionedRateLimiter` (thread-safe) |
| `SqlServerJobStateStore` | Database concurrency |

## Performance

Typical throughput characteristics:

| Job Type | Throughput | Latency | Use Case |
|----------|-----------|---------|----------|
| Urgent | Excl. capacity | <30s | Real-time search |
| Standard | Shared capacity | <60s | Document processing |
| Background | Queue-based | Minutes-hours | Bulk ingestion |

## Hangfire Dashboard

Access at `/hangfire` to monitor background jobs:
- Job queues and processing status
- Failed jobs and retries
- Scheduled jobs
- Real-time metrics

Authorization:
- Development: Allow all
- Production: Role-based or IP-based

## Dependencies

```xml
<PackageReference Include="System.Threading.RateLimiting" Version="10.0.0" />
<PackageReference Include="Microsoft.Extensions.Resilience" Version="10.0.0" />
<PackageReference Include="Hangfire.AspNetCore" Version="1.8.23" />
<PackageReference Include="Hangfire.SqlServer" Version="1.8.23" />
<PackageReference Include="Azure.AI.OpenAI" Version="2.2.0" />
<PackageReference Include="Microsoft.Data.SqlClient" Version="6.0.1" />
```

## See Also

- [Configuration Guide](Configuration/CONFIGURATION.md)
- [JMeter Load Tests](../tests/jmeter/)

## License

MIT
