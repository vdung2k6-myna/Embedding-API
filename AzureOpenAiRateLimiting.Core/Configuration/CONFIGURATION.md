# Azure OpenAI Rate Limiting - Configuration Reference

This document describes all available configuration options for the Hybrid Embedding Orchestrator.

## Table of Contents

- [Quick Start](#quick-start)
- [ConnectionStrings Section](#connectionstrings-section)
- [EmbeddingService Section](#embeddingservice-section)
- [RateLimiting Section](#ratelimiting-section)
- [Environment-Specific Settings](#environment-specific-settings)
- [Validation Rules](#validation-rules)

---

## Quick Start

Minimum required configuration:

```json
{
  "ConnectionStrings": {
    "Hangfire": "Server=(localdb)\\MSSQLLocalDB;Database=EmbeddingHangfire;Trusted_Connection=True;"
  },
  "EmbeddingService": {
    "Provider": "azure",
    "Azure": {
      "Endpoint": "https://your-resource.openai.azure.com",
      "DeploymentName": "text-embedding-3-large",
      "ApiKey": "your-api-key"
    }
  },
  "RateLimiting": {
    "TokensPerMinute": 150000,
    "RequestsPerMinute": 900
  }
}
```

---

## ConnectionStrings Section

Section name: `ConnectionStrings`

| Property | Type | Default | Description |
|----------|------|---------|-------------|
| `Hangfire` | string | *(empty)* | SQL Server connection string for Hangfire job storage and job state persistence |

### Example

```json
"ConnectionStrings": {
  "Hangfire": "Server=(localdb)\\MSSQLLocalDB;Database=EmbeddingHangfire;Trusted_Connection=True;MultipleActiveResultSets=true;TrustServerCertificate=true"
}
```

---

## EmbeddingService Section

Section name: `EmbeddingService`

Select the embedding provider (Azure OpenAI or Ollama) and configure provider-specific settings.

| Property | Type | Default | Description |
|----------|------|---------|-------------|
| `Provider` | string | `azure` | Provider to use: `azure` or `ollama` |
| `Azure` | object | *(null)* | Azure OpenAI configuration (required when Provider is `azure`) |
| `Ollama` | object | *(null)* | Ollama configuration (required when Provider is `ollama`) |

### Azure Configuration

| Property | Type | Default | Description |
|----------|------|---------|-------------|
| `Endpoint` | string | *(empty)* | Azure OpenAI endpoint URL |
| `DeploymentName` | string | `text-embedding-3-large` | Azure OpenAI embedding deployment name |
| `ApiKey` | string | *(empty)* | Azure OpenAI API key |
| `OutputDimensions` | int | `3072` | Output dimensions for embeddings |

### Ollama Configuration

| Property | Type | Default | Description |
|----------|------|---------|-------------|
| `Endpoint` | string | `http://localhost:11434` | Ollama server endpoint |
| `Model` | string | `mxbai-embed-large` | Ollama embedding model name |
| `OutputDimensions` | int | `1024` | Output dimensions for embeddings |
| `TimeoutSeconds` | int | `60` | Request timeout |

### Examples

**Azure OpenAI:**
```json
"EmbeddingService": {
  "Provider": "azure",
  "Azure": {
    "Endpoint": "https://my-resource.openai.azure.com",
    "DeploymentName": "text-embedding-3-large",
    "ApiKey": "your-key-here",
    "OutputDimensions": 3072
  }
}
```

**Ollama:**
```json
"EmbeddingService": {
  "Provider": "ollama",
  "Ollama": {
    "Endpoint": "http://localhost:11434",
    "Model": "mxbai-embed-large",
    "OutputDimensions": 1024,
    "TimeoutSeconds": 60
  }
}
```

---

## RateLimiting Section

Section name: `RateLimiting`

### Rate Limiter Mode

| Property | Type | Default | Description |
|----------|------|---------|-------------|
| `RateLimiterMode` | string | `Predictive` | Rate limiting strategy: `Predictive` (uses System.Threading.RateLimiting) or `Reactive` (uses Azure headers) |

**RateLimiterMode Options:**
- **Predictive**: Uses configured TPM/RPM limits with System.Threading.RateLimiting
- **Reactive**: Reads actual rate limit headers from Azure OpenAI responses

### Azure Service Limits

These should match your Azure OpenAI tier limits.

| Property | Type | Default | Description |
|----------|------|---------|-------------|
| `TokensPerMinute` | int | 150000 | Maximum tokens per minute (TPM) allowed by Azure |
| `RequestsPerMinute` | int | 900 | Maximum requests per minute (RPM) allowed by Azure |
| `RequestWindowSeconds` | int | 10 | Evaluation window for RPM rate limiting |

### Batching Configuration

| Property | Type | Default | Description |
|----------|------|---------|-------------|
| `BatchSize` | int | 16 | Maximum number of texts per embedding API call. **Azure limit: 96** |
| `MaxTokensPerChunk` | int | 600 | Maximum tokens per chunk |

**BatchSize Guidance:**
- Maximum allowed by Azure OpenAI: **96**
- Optimal for latency: 32-64
- Optimal for throughput: 64-96
- Higher batch sizes reduce total API calls but increase latency per call

### Concurrency Configuration

| Property | Type | Default | Description |
|----------|------|---------|-------------|
| `MaxConcurrency` | int | 5 | Maximum concurrent embedding requests in Standard pipeline |
| `ChannelCapacity` | int | 200 | Bounded channel buffer size for backpressure |

**Channel Capacity Guidance:**
- Higher values allow more buffering but use more memory
- Lower values provide faster backpressure
- Urgent pipeline always uses MaxDegreeOfParallelism=1 (exclusive)

### Capacity Thresholds

Controls health check status and monitoring.

| Property | Type | Default | Description |
|----------|------|---------|-------------|
| `MinTpmThreshold` | int | 5000 | Health check reports degraded when RemainingTpm < threshold |
| `MinRpmThreshold` | int | 10 | Health check reports degraded when RemainingRpm < threshold |

### Result Storage

| Property | Type | Default | Description |
|----------|------|---------|-------------|
| `ResultRetentionDuration` | TimeSpan | 01:00:00 | How long to keep completed Background job results (hours:minutes:seconds) |

**Result Storage Behavior:**
- Results stored in SQL Server for Background jobs
- Automatically cleaned up after retention duration
- Cleanup via `CleanupOldJobsAsync()` method

### Mock Service Configuration

For development without Azure credentials.

| Property | Type | Default | Description |
|----------|------|---------|-------------|
| `UseMockEmbeddingService` | bool | false | Use mock service instead of real Azure OpenAI |
| `MockSimulateSlidingWindows` | bool | true | Mock uses sliding windows like real Azure |
| `MockWindowSizeSeconds` | int | 10 | Mock window size in seconds |
| `MockMinLatencyMs` | int | 50 | Minimum mock response latency |
| `MockMaxLatencyMs` | int | 200 | Maximum mock response latency |

---

## Environment-Specific Settings

### Development (appsettings.Development.json)

```json
{
  "Logging": {
    "LogLevel": {
      "Default": "Information",
      "AzureOpenAiRateLimiting": "Debug"
    }
  },
  "ConnectionStrings": {
    "Hangfire": "Server=(localdb)\\MSSQLLocalDB;Database=EmbeddingHangfire_Dev;Trusted_Connection=True;TrustServerCertificate=true"
  },
  "EmbeddingService": {
    "Provider": "azure",
    "Azure": {
      "Endpoint": "https://your-resource.openai.azure.com",
      "DeploymentName": "text-embedding-3-large",
      "ApiKey": "your-api-key"
    }
  },
  "RateLimiting": {
    "TokensPerMinute": 150000,
    "RequestsPerMinute": 900,
    "UseMockEmbeddingService": true,
    "MockSimulateSlidingWindows": true,
    "MockWindowSizeSeconds": 10,
    "MockMinLatencyMs": 50,
    "MockMaxLatencyMs": 200
  }
}
```

### Production (appsettings.json)

```json
{
  "Logging": {
    "LogLevel": {
      "Default": "Information",
      "Microsoft.AspNetCore": "Warning"
    }
  },
  "ConnectionStrings": {
    "Hangfire": "Server=prod-sql;Database=EmbeddingHangfire;Trusted_Connection=True;"
  },
  "EmbeddingService": {
    "Provider": "azure",
    "Azure": {
      "Endpoint": "https://prod-oai.openai.azure.com",
      "DeploymentName": "text-embedding-3-large",
      "ApiKey": "${AZURE_OPENAI_KEY}"
    }
  },
  "RateLimiting": {
    "RateLimiterMode": "Predictive",
    "TokensPerMinute": 150000,
    "RequestsPerMinute": 900,
    "BatchSize": 16,
    "MaxConcurrency": 5,
    "ChannelCapacity": 200,
    "MinTpmThreshold": 5000,
    "MinRpmThreshold": 10,
    "ResultRetentionDuration": "01:00:00",
    "UseMockEmbeddingService": false
  }
}
```

---

## Validation Rules

The following validation rules are enforced at startup:

| Property | Rule | Error Message |
|----------|------|---------------|
| `TokensPerMinute` | > 0 | "TokensPerMinute must be greater than 0." |
| `RequestsPerMinute` | > 0 | "RequestsPerMinute must be greater than 0." |
| `BatchSize` | 1-96 | "BatchSize must be between 1 and 96." |
| `MaxTokensPerChunk` | > 0 | "MaxTokensPerChunk must be greater than 0." |
| `CircuitBreakerThreshold` | > 0 | "CircuitBreakerThreshold must be greater than 0." |
| `MaxRetryAttempts` | >= 0 | "MaxRetryAttempts must be non-negative." |
| `MaxConcurrency` | > 0 | "MaxConcurrency must be greater than 0." |
| `ChannelCapacity` | >= 1 | "ChannelCapacity must be at least 1." |

**EmbeddingService Options Validation:**

| Property | Rule | Error Message |
|----------|------|---------------|
| `Provider` | Must be "azure" or "ollama" | "Provider must be one of: azure, ollama." |
| `Azure.Endpoint` | Required when Provider=azure | "EmbeddingService:Azure:Endpoint is required." |
| `Azure.ApiKey` | Required when Provider=azure | "EmbeddingService:Azure:ApiKey is required." |
| `Azure.DeploymentName` | Required when Provider=azure | "EmbeddingService:Azure:DeploymentName is required." |
| `Ollama.Endpoint` | Required when Provider=ollama | "EmbeddingService:Ollama:Endpoint is required." |
| `Ollama.Model` | Required when Provider=ollama | "EmbeddingService:Ollama:Model is required." |

---

## Database Setup

### Required Tables

Hangfire tables are created automatically. Run this migration for Background job state:

```sql
-- 001_CreateEmbeddingJobStatesTable.sql
IF NOT EXISTS (SELECT * FROM sys.tables WHERE name = 'EmbeddingJobStates')
BEGIN
    CREATE TABLE EmbeddingJobStates (
        JobId NVARCHAR(50) NOT NULL PRIMARY KEY,
        [State] INT NOT NULL DEFAULT 0,
        CreatedAt DATETIME2 NOT NULL DEFAULT GETUTCDATE(),
        StartedAt DATETIME2 NULL,
        CompletedAt DATETIME2 NULL,
        UpdatedAt DATETIME2 NULL,
        TotalChunks INT NOT NULL DEFAULT 0,
        CompletedChunks INT NOT NULL DEFAULT 0,
        FailedChunks INT NOT NULL DEFAULT 0,
        PendingChunksJson NVARCHAR(MAX) NULL,
        CompletedResultsJson NVARCHAR(MAX) NULL,
        FailureReason NVARCHAR(MAX) NULL
    );

    CREATE INDEX IX_EmbeddingJobStates_State ON EmbeddingJobStates([State]);
    CREATE INDEX IX_EmbeddingJobStates_CreatedAt ON EmbeddingJobStates(CreatedAt);
END
```

---

## Example: Full Production Configuration

```json
{
  "ConnectionStrings": {
    "Hangfire": "Server=prod-sql;Database=EmbeddingHangfire;Trusted_Connection=True;MultipleActiveResultSets=true;TrustServerCertificate=true"
  },
  "EmbeddingService": {
    "Provider": "azure",
    "Azure": {
      "Endpoint": "https://prod-oai.openai.azure.com",
      "DeploymentName": "text-embedding-3-large",
      "ApiKey": "${AZURE_OPENAI_KEY}"
    }
  },
  "RateLimiting": {
    "RateLimiterMode": "Predictive",
    "TokensPerMinute": 150000,
    "RequestsPerMinute": 900,
    "RequestWindowSeconds": 10,
    "BatchSize": 16,
    "MaxTokensPerChunk": 600,
    "MaxConcurrency": 5,
    "ChannelCapacity": 200,
    "MinTpmThreshold": 5000,
    "MinRpmThreshold": 10,
    "ResultRetentionDuration": "01:00:00",
    "UseMockEmbeddingService": false,
    "MockSimulateSlidingWindows": true,
    "MockWindowSizeSeconds": 10,
    "MockMinLatencyMs": 50,
    "MockMaxLatencyMs": 200
  }
}
```

---

## Troubleshooting

### Database Connection Issues
- Verify SQL Server is running
- Check connection string TrustServerCertificate=true for LocalDB
- Ensure database exists or has permissions to create

### Hangfire Dashboard Access
- Development: No authentication required
- Production: Configure authorization filter
- Check firewall rules for dashboard port

### High Memory Usage
- Decrease `ChannelCapacity`
- Reduce `ResultRetentionDuration`
- Lower `MaxConcurrency`

### Slow Processing
- Increase `MaxConcurrency` (within Azure limits)
- Increase `BatchSize` (max 96)
- Switch to `Reactive` rate limiter mode

### Circuit Breaker Tripping
- Check Azure OpenAI service health
- Verify `Endpoint` and `ApiKey`
- Increase `CircuitBreakerThreshold`
- Check Azure rate limit metrics

---

*Last Updated: April 2026*
