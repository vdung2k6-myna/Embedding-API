using System.Data;
using System.Text.Json;
using AzureOpenAiRateLimiting.Core.Models;
using AzureOpenAiRateLimiting.Core.Orchestrator;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AzureOpenAiRateLimiting.Core.Services;

/// <summary>
/// SQL Server implementation of IJobStateStore for production use.
/// Provides persistent storage for background job state enabling resume capability.
/// </summary>
public class SqlServerJobStateStore : IJobStateStore
{
    private readonly string _connectionString;
    private readonly ILogger<SqlServerJobStateStore> _logger;
    private readonly JsonSerializerOptions _jsonOptions;

    public SqlServerJobStateStore(
        IOptions<SqlServerJobStateStoreOptions> options,
        ILogger<SqlServerJobStateStore> logger)
    {
        _connectionString = options.Value.ConnectionString
            ?? throw new ArgumentException("ConnectionString is required", nameof(options));
        _logger = logger;
        _jsonOptions = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = false
        };
    }

    public async Task<string> CreateAsync(
        IReadOnlyList<DocumentChunk> chunks,
        CancellationToken cancellationToken = default)
    {
        var jobId = Guid.NewGuid().ToString();

        const string sql = @"
            INSERT INTO EmbeddingJobStates (
                JobId, State, CreatedAt, TotalChunks, CompletedChunks, FailedChunks,
                PendingChunksJson, CompletedResultsJson, FailureReason, StartedAt, CompletedAt
            )
            VALUES (
                @JobId, @State, @CreatedAt, @TotalChunks, @CompletedChunks, @FailedChunks,
                @PendingChunksJson, @CompletedResultsJson, @FailureReason, @StartedAt, @CompletedAt
            )";

        var pendingChunksJson = JsonSerializer.Serialize(chunks, _jsonOptions);

        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);

        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@JobId", jobId);
        command.Parameters.AddWithValue("@State", (int)JobState.Pending);
        command.Parameters.AddWithValue("@CreatedAt", DateTime.UtcNow);
        command.Parameters.AddWithValue("@TotalChunks", chunks.Count);
        command.Parameters.AddWithValue("@CompletedChunks", 0);
        command.Parameters.AddWithValue("@FailedChunks", 0);
        command.Parameters.AddWithValue("@PendingChunksJson", pendingChunksJson);
        command.Parameters.AddWithValue("@CompletedResultsJson", DBNull.Value);
        command.Parameters.AddWithValue("@FailureReason", DBNull.Value);
        command.Parameters.AddWithValue("@StartedAt", DBNull.Value);
        command.Parameters.AddWithValue("@CompletedAt", DBNull.Value);

        await command.ExecuteNonQueryAsync(cancellationToken);

        _logger.LogInformation(
            "Created background job {JobId} with {Count} chunks in SQL Server",
            jobId, chunks.Count);

        return jobId;
    }

    public async Task SaveAsync(
        BackgroundJobState state,
        CancellationToken cancellationToken = default)
    {
        const string sql = @"
            UPDATE EmbeddingJobStates
            SET State = @State,
                CompletedChunks = @CompletedChunks,
                FailedChunks = @FailedChunks,
                PendingChunksJson = @PendingChunksJson,
                CompletedResultsJson = @CompletedResultsJson,
                FailureReason = @FailureReason,
                StartedAt = @StartedAt,
                CompletedAt = @CompletedAt,
                UpdatedAt = @UpdatedAt
            WHERE JobId = @JobId";

        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);

        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@JobId", state.JobId);
        command.Parameters.AddWithValue("@State", (int)state.State);
        command.Parameters.AddWithValue("@CompletedChunks", state.CompletedChunks);
        command.Parameters.AddWithValue("@FailedChunks", state.FailedChunks);
        command.Parameters.AddWithValue("@PendingChunksJson",
            JsonSerializer.Serialize(state.PendingChunks, _jsonOptions));
        command.Parameters.AddWithValue("@CompletedResultsJson",
            state.CompletedResults != null
                ? JsonSerializer.Serialize(state.CompletedResults, _jsonOptions)
                : DBNull.Value);
        command.Parameters.AddWithValue("@FailureReason",
            state.FailureReason != null ? (object)state.FailureReason : DBNull.Value);
        command.Parameters.AddWithValue("@StartedAt",
            state.StartedAt.HasValue ? (object)state.StartedAt.Value : DBNull.Value);
        command.Parameters.AddWithValue("@CompletedAt",
            state.CompletedAt.HasValue ? (object)state.CompletedAt.Value : DBNull.Value);
        command.Parameters.AddWithValue("@UpdatedAt", DateTime.UtcNow);

        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task<BackgroundJobState?> GetAsync(
        string jobId,
        CancellationToken cancellationToken = default)
    {
        const string sql = @"
            SELECT JobId, State, CreatedAt, TotalChunks, CompletedChunks, FailedChunks,
                   PendingChunksJson, CompletedResultsJson, FailureReason, StartedAt, CompletedAt
            FROM EmbeddingJobStates
            WHERE JobId = @JobId";

        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);

        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@JobId", jobId);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            return null;
        }

        return MapToBackgroundJobState(reader);
    }

    public async Task MarkCompleteAsync(
        string jobId,
        IReadOnlyList<EmbeddedChunk> results,
        CancellationToken cancellationToken = default)
    {
        const string sql = @"
            UPDATE EmbeddingJobStates
            SET State = @State,
                CompletedChunks = TotalChunks,
                PendingChunksJson = '[]',
                CompletedResultsJson = @CompletedResultsJson,
                CompletedAt = @CompletedAt,
                UpdatedAt = @UpdatedAt
            WHERE JobId = @JobId";

        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);

        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@JobId", jobId);
        command.Parameters.AddWithValue("@State", (int)JobState.Completed);
        command.Parameters.AddWithValue("@CompletedResultsJson",
            JsonSerializer.Serialize(results, _jsonOptions));
        command.Parameters.AddWithValue("@CompletedAt", DateTime.UtcNow);
        command.Parameters.AddWithValue("@UpdatedAt", DateTime.UtcNow);

        await command.ExecuteNonQueryAsync(cancellationToken);

        _logger.LogInformation(
            "Marked background job {JobId} as complete with {Count} results in SQL Server",
            jobId, results.Count);
    }

    public async Task<JobStatusInfo?> GetStatusAsync(
        string jobId,
        CancellationToken cancellationToken = default)
    {
        const string sql = @"
            SELECT JobId, State, TotalChunks, CompletedChunks, CreatedAt, StartedAt
            FROM EmbeddingJobStates
            WHERE JobId = @JobId";

        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);

        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@JobId", jobId);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            return null;
        }

        var state = (JobState)reader.GetInt32(1);
        var totalChunks = reader.GetInt32(2);
        var completedChunks = reader.GetInt32(3);

        return new JobStatusInfo
        {
            JobId = reader.GetString(0),
            State = state,
            TotalChunks = totalChunks,
            CompletedChunks = completedChunks,
            CreatedAt = reader.GetDateTime(4),
            StartedAt = reader.IsDBNull(5) ? null : reader.GetDateTime(5),
            EstimatedCompletionAt = CalculateEstimatedCompletion(
                state, totalChunks, completedChunks, reader.GetDateTime(4), reader.IsDBNull(5) ? null : reader.GetDateTime(5))
        };
    }

    public async Task<IReadOnlyList<EmbeddedChunk>?> GetResultsAsync(
        string jobId,
        CancellationToken cancellationToken = default)
    {
        const string sql = @"
            SELECT CompletedResultsJson
            FROM EmbeddingJobStates
            WHERE JobId = @JobId AND State = @CompletedState";

        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);

        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@JobId", jobId);
        command.Parameters.AddWithValue("@CompletedState", (int)JobState.Completed);

        var result = await command.ExecuteScalarAsync(cancellationToken);
        if (result == null || result == DBNull.Value)
        {
            return null;
        }

        var json = (string)result;
        return JsonSerializer.Deserialize<List<EmbeddedChunk>>(json, _jsonOptions);
    }

    public async Task<int> CleanupOldJobsAsync(
        TimeSpan olderThan,
        CancellationToken cancellationToken = default)
    {
        const string sql = @"
            DELETE FROM EmbeddingJobStates
            WHERE State = @CompletedState AND CompletedAt < @CutoffDate;

            SELECT @@ROWCOUNT;";

        var cutoff = DateTime.UtcNow.Subtract(olderThan);

        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);

        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@CompletedState", (int)JobState.Completed);
        command.Parameters.AddWithValue("@CutoffDate", cutoff);

        var result = await command.ExecuteScalarAsync(cancellationToken);
        var deletedCount = result != null && result != DBNull.Value ? (int)result : 0;

        _logger.LogInformation(
            "Cleaned up {Count} old background jobs from SQL Server",
            deletedCount);

        return deletedCount;
    }

    private BackgroundJobState MapToBackgroundJobState(SqlDataReader reader)
    {
        var pendingChunksJson = reader.IsDBNull(6) ? null : reader.GetString(6);
        var completedResultsJson = reader.IsDBNull(7) ? null : reader.GetString(7);

        var pendingChunks = !string.IsNullOrEmpty(pendingChunksJson)
            ? JsonSerializer.Deserialize<List<DocumentChunk>>(pendingChunksJson, _jsonOptions)
            : new List<DocumentChunk>();

        return new BackgroundJobState
        {
            JobId = reader.GetString(0),
            State = (JobState)reader.GetInt32(1),
            CreatedAt = reader.GetDateTime(2),
            TotalChunks = reader.GetInt32(3),
            CompletedChunks = reader.GetInt32(4),
            FailedChunks = reader.GetInt32(5),
            PendingChunks = pendingChunks ?? new List<DocumentChunk>(),
            CompletedResults = !string.IsNullOrEmpty(completedResultsJson)
                ? JsonSerializer.Deserialize<List<EmbeddedChunk>>(completedResultsJson, _jsonOptions)
                : null,
            FailureReason = reader.IsDBNull(8) ? null : reader.GetString(8),
            StartedAt = reader.IsDBNull(9) ? null : reader.GetDateTime(9),
            CompletedAt = reader.IsDBNull(10) ? null : reader.GetDateTime(10)
        };
    }

    private static DateTime? CalculateEstimatedCompletion(
        JobState state, int totalChunks, int completedChunks,
        DateTime createdAt, DateTime? startedAt)
    {
        if (state == JobState.Completed)
            return null;

        if (state != JobState.Running || !startedAt.HasValue || completedChunks <= 0)
            return null;

        var elapsed = DateTime.UtcNow - startedAt.Value;
        var remainingChunks = totalChunks - completedChunks;
        var rate = elapsed.TotalSeconds / completedChunks;
        var estimatedSeconds = rate * remainingChunks;

        return DateTime.UtcNow.AddSeconds(estimatedSeconds);
    }
}

/// <summary>
/// Options for configuring the SQL Server job state store.
/// </summary>
public class SqlServerJobStateStoreOptions
{
    /// <summary>
    /// The SQL Server connection string.
    /// </summary>
    public string? ConnectionString { get; set; }

    /// <summary>
    /// Duration to retain completed job results before cleanup. Default: 24 hours.
    /// </summary>
    public TimeSpan ResultRetentionDuration { get; set; } = TimeSpan.FromHours(24);
}
